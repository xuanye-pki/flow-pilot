using Dapper;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificData.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace FlowPilot.Modules.ScientificData.Infrastructure.Storage;

internal sealed class ManagedSpectrumStorage : IManagedSpectrumStorage
{
    private readonly ManagedStorageOptions _options;
    private readonly ISpSpectrumCodec _codec;
    private readonly IDurableFilePublisher _publisher;
    private readonly IScientificDataCommitObserver _observer;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ManagedSpectrumStorage> _logger;

    public ManagedSpectrumStorage(
        ManagedStorageOptions options,
        ISpSpectrumCodec codec,
        IDurableFilePublisher publisher,
        IScientificDataCommitObserver observer,
        TimeProvider timeProvider,
        ILogger<ManagedSpectrumStorage>? logger = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        _observer = observer ?? throw new ArgumentNullException(nameof(observer));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? NullLogger<ManagedSpectrumStorage>.Instance;
    }

    public async Task<CommitOperationSnapshot> EnsureCommitOperationAsync(
        BeginCommitOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CommitOperationId == Guid.Empty)
        {
            throw new ArgumentException("CommitOperationId must not be empty.", nameof(request));
        }

        if (request.OperationId == Guid.Empty)
        {
            throw new ArgumentException("OperationId must not be empty.", nameof(request));
        }

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);
            var row = await EnsureAndLockCommitOperationRowAsync(
                conn,
                tx,
                request.CommitOperationId,
                request.OperationId,
                cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return MapCommitOperation(row);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ChunkReceiveResult> ReceiveChunkAsync(
        ReceiveSpectrumChunkRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CommitOperationId == Guid.Empty)
        {
            throw new ArgumentException("CommitOperationId must not be empty.", nameof(request));
        }

        if (request.OperationId == Guid.Empty)
        {
            throw new ArgumentException("OperationId must not be empty.", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.StreamId);
        ArgumentOutOfRangeException.ThrowIfNegative(request.ChunkIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(request.StartIndex);
        ArgumentNullException.ThrowIfNull(request.Points);

        byte[] payload = ChunkBinaryCodec.Encode(request.Points);
        string computedSha256 = ChunkBinaryCodec.ComputeSha256Hex(payload);

        if (!string.IsNullOrWhiteSpace(request.ExpectedChunkSha256) &&
            !string.Equals(request.ExpectedChunkSha256, computedSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new ChunkReceiveResult(
                ChunkReceiveStatus.RejectedDigestMismatch,
                Ack: null,
                DiagnosticMessage:
                    $"Chunk digest mismatch for ({request.CommitOperationId:D}, {request.StreamId}, {request.ChunkIndex}): " +
                    $"expected '{request.ExpectedChunkSha256}', computed '{computedSha256}'.");
        }

        DurableChunkAck committedAck;
        CommitStageContext stageContext;

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);

            var opRow = await EnsureAndLockCommitOperationRowAsync(
                conn,
                tx,
                request.CommitOperationId,
                request.OperationId,
                cancellationToken).ConfigureAwait(false);

            // Check logical key (CommitOperationId, StreamId, ChunkIndex) for idempotency or conflict.
            var existingChunk = await conn.QuerySingleOrDefaultAsync<StagingChunkRow>(new CommandDefinition(
                """
                SELECT commit_operation_id AS CommitOperationId,
                       stream_id           AS StreamId,
                       chunk_index         AS ChunkIndex,
                       start_index         AS StartIndex,
                       point_count         AS PointCount,
                       chunk_sha256        AS ChunkSha256,
                       byte_offset         AS ByteOffset,
                       byte_length         AS ByteLength
                FROM scientific_data.staging_chunks
                WHERE commit_operation_id = @CommitOperationId
                  AND stream_id = @StreamId
                  AND chunk_index = @ChunkIndex;
                """,
                new { request.CommitOperationId, request.StreamId, request.ChunkIndex },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (existingChunk is not null)
            {
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

                bool matches = ChunkIntegrityRules.IsIdempotentReplay(
                    ToManifestEntry(existingChunk),
                    computedSha256,
                    request.StartIndex,
                    request.Points.Count,
                    payload.Length);

                if (matches)
                {
                    return new ChunkReceiveResult(
                        ChunkReceiveStatus.IdempotentReplay,
                        MapChunkAck(existingChunk));
                }

                _logger.LogWarning(
                    "Quarantined conflicting chunk for CommitOperationId={CommitOperationId}, StreamId={StreamId}, ChunkIndex={ChunkIndex}.",
                    request.CommitOperationId,
                    request.StreamId,
                    request.ChunkIndex);

                return new ChunkReceiveResult(
                    ChunkReceiveStatus.ConflictQuarantined,
                    Ack: null,
                    DiagnosticMessage:
                        $"Conflicting payload for existing chunk key ({request.CommitOperationId:D}, {request.StreamId}, {request.ChunkIndex}).");
            }

            var currentState = ParseState(opRow.State);
            if (!CommitLifecyclePolicy.CanAcceptChunks(currentState))
            {
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new ChunkReceiveResult(
                    ChunkReceiveStatus.RejectedOperationNotStaging,
                    Ack: null,
                    DiagnosticMessage:
                        $"CommitOperation '{request.CommitOperationId:D}' is in state '{currentState}' and cannot accept new chunks.");
            }

            // Verify stream continuity (chunk_index and start_index).
            var lastStreamChunk = await conn.QuerySingleOrDefaultAsync<StagingChunkRow>(new CommandDefinition(
                """
                SELECT commit_operation_id AS CommitOperationId,
                       stream_id           AS StreamId,
                       chunk_index         AS ChunkIndex,
                       start_index         AS StartIndex,
                       point_count         AS PointCount,
                       chunk_sha256        AS ChunkSha256,
                       byte_offset         AS ByteOffset,
                       byte_length         AS ByteLength
                FROM scientific_data.staging_chunks
                WHERE commit_operation_id = @CommitOperationId
                  AND stream_id = @StreamId
                ORDER BY chunk_index DESC
                LIMIT 1;
                """,
                new { request.CommitOperationId, request.StreamId },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (!ChunkIntegrityRules.ValidateContinuity(
                    request.StreamId,
                    lastStreamChunk is null ? null : ToManifestEntry(lastStreamChunk),
                    request.ChunkIndex,
                    request.StartIndex,
                    out string? continuityError))
            {
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new ChunkReceiveResult(
                    ChunkReceiveStatus.RejectedContinuityViolation,
                    Ack: null,
                    DiagnosticMessage: continuityError);
            }

            // Deterministic offset serialized by the FOR UPDATE lock on commit_operations.
            long byteOffset = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
                """
                SELECT COALESCE(MAX(byte_offset + byte_length), 0)
                FROM scientific_data.staging_chunks
                WHERE commit_operation_id = @CommitOperationId;
                """,
                new { request.CommitOperationId },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

            bool useDbStagingFallback = _publisher.Capabilities.RequiresDatabaseStagingFallback;
            if (!useDbStagingFallback)
            {
                string chunksFilePath = ManagedStoragePathLayout.ResolveRelativePath(_options.StorageRoot, opRow.StagingPath);

                // Staging creation barrier (dir metadata fsync on Linux) on initial chunk / missing file,
                // followed by deterministic offset write + Flush(true).
                if (byteOffset == 0 || !File.Exists(chunksFilePath))
                {
                    await _publisher.EnsureFileCreatedDurableAsync(chunksFilePath, cancellationToken).ConfigureAwait(false);
                }

                await _publisher.WriteAtOffsetDurableAsync(chunksFilePath, byteOffset, payload, cancellationToken).ConfigureAwait(false);
            }

            stageContext = new CommitStageContext(
                request.CommitOperationId,
                opRow.OperationId,
                ArtifactId: opRow.ArtifactId,
                StreamId: request.StreamId,
                ChunkIndex: request.ChunkIndex);

            // Seam A (Crash Window 1): file flushed, DB chunk not yet committed.
            await _observer.OnAfterChunkFileFlushedBeforeDbCommitAsync(stageContext, cancellationToken).ConfigureAwait(false);

            var nowUtc = _timeProvider.GetUtcNow();
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO scientific_data.staging_chunks
                    (commit_operation_id, stream_id, chunk_index, start_index, point_count, chunk_sha256, byte_offset, byte_length, payload_bytes, received_at_utc)
                VALUES
                    (@CommitOperationId, @StreamId, @ChunkIndex, @StartIndex, @PointCount, @ChunkSha256, @ByteOffset, @ByteLength, @PayloadBytes, @ReceivedAtUtc);
                """,
                new
                {
                    request.CommitOperationId,
                    request.StreamId,
                    request.ChunkIndex,
                    request.StartIndex,
                    PointCount = request.Points.Count,
                    ChunkSha256 = computedSha256,
                    ByteOffset = byteOffset,
                    ByteLength = payload.Length,
                    PayloadBytes = useDbStagingFallback ? payload : null,
                    ReceivedAtUtc = nowUtc,
                },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            committedAck = new DurableChunkAck(
                request.CommitOperationId,
                request.StreamId,
                request.ChunkIndex,
                request.StartIndex,
                request.Points.Count,
                computedSha256,
                byteOffset,
                payload.Length,
                ChunkAckLevel.StagingDurable);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }

        // Seam A (Crash Window 2): DB chunk committed, before returning ACK to caller.
        await _observer.OnAfterChunkDbCommittedBeforeAckAsync(stageContext, cancellationToken).ConfigureAwait(false);

        return new ChunkReceiveResult(ChunkReceiveStatus.Accepted, committedAck);
    }

    public async Task<SealAndPublishResult> SealAndPublishAsync(
        SealAndPublishRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CommitOperationId == Guid.Empty)
        {
            throw new ArgumentException("CommitOperationId must not be empty.", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.StreamId);
        ArgumentNullException.ThrowIfNull(request.Metadata);

        Guid operationId;
        Guid artifactId;
        string artifactDatePartition;
        string stagingRelativePath;
        long sealingVersion;
        List<StagingChunkRow> chunks;

        // Step B1: Short DB transaction — inspect state, validate manifest, transition Staging -> Sealing, freeze ArtifactId.
        await using (var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);

                var opRow = await LockCommitOperationRowOrDefaultAsync(
                    conn,
                    tx,
                    request.CommitOperationId,
                    cancellationToken).ConfigureAwait(false);

                if (opRow is null)
                {
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new SealAndPublishResult(
                        SealAndPublishStatus.RejectedNotFound,
                        Receipt: null,
                        DiagnosticMessage: $"CommitOperation '{request.CommitOperationId:D}' was not found.");
                }

                var currentState = ParseState(opRow.State);
                if (currentState == CommitOperationState.Committed)
                {
                    var existingArtifact = await QueryArtifactByCommitOperationAsync(
                        conn,
                        tx,
                        request.CommitOperationId,
                        cancellationToken).ConfigureAwait(false);
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

                    if (existingArtifact is null)
                    {
                        throw new InvalidOperationException(
                            $"CommitOperation '{request.CommitOperationId:D}' is Committed but has no artifacts row.");
                    }

                    return new SealAndPublishResult(
                        SealAndPublishStatus.IdempotentReplay,
                        new ArtifactCommitReceipt(MapArtifact(existingArtifact), opRow.Version, IsIdempotentReplay: true));
                }

                if (currentState == CommitOperationState.ClosedFailed)
                {
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new SealAndPublishResult(
                        SealAndPublishStatus.RejectedClosedFailed,
                        Receipt: null,
                        DiagnosticMessage: $"CommitOperation '{request.CommitOperationId:D}' is already ClosedFailed.");
                }

                var publicationReadiness = await _publisher
                    .GetFormalPublicationReadinessAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (!publicationReadiness.IsReady)
                {
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new SealAndPublishResult(
                        SealAndPublishStatus.DeferredDurabilityUnavailable,
                        Receipt: null,
                        DiagnosticMessage: publicationReadiness.Reason ??
                            "Durable formal artifact publication is unavailable on this host.");
                }

                chunks = (await conn.QueryAsync<StagingChunkRow>(new CommandDefinition(
                    """
                    SELECT commit_operation_id AS CommitOperationId,
                           stream_id           AS StreamId,
                           chunk_index         AS ChunkIndex,
                           start_index         AS StartIndex,
                           point_count         AS PointCount,
                           chunk_sha256        AS ChunkSha256,
                           byte_offset         AS ByteOffset,
                           byte_length         AS ByteLength,
                           payload_bytes       AS PayloadBytes
                    FROM scientific_data.staging_chunks
                    WHERE commit_operation_id = @CommitOperationId
                      AND stream_id = @StreamId
                    ORDER BY chunk_index ASC;
                    """,
                    new { request.CommitOperationId, request.StreamId },
                    transaction: tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();

                if (!TryValidateManifest(chunks, request.ExpectedChunkCount, request.ExpectedPointCount, out string? manifestError))
                {
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new SealAndPublishResult(
                        SealAndPublishStatus.RejectedInvalidManifest,
                        Receipt: null,
                        DiagnosticMessage: manifestError);
                }

                operationId = opRow.OperationId;
                artifactDatePartition = opRow.ArtifactDatePartition;
                stagingRelativePath = opRow.StagingPath;

                if (currentState == CommitOperationState.Staging)
                {
                    artifactId = opRow.ArtifactId ?? Guid.NewGuid();
                    var nowUtc = _timeProvider.GetUtcNow();
                    int updated = await conn.ExecuteAsync(new CommandDefinition(
                        """
                        UPDATE scientific_data.commit_operations
                        SET state = 'Sealing',
                            artifact_id = @ArtifactId,
                            version = version + 1,
                            updated_at_utc = @NowUtc
                        WHERE commit_operation_id = @CommitOperationId
                          AND state = 'Staging'
                          AND version = @ExpectedVersion;
                        """,
                        new
                        {
                            request.CommitOperationId,
                            ArtifactId = artifactId,
                            ExpectedVersion = opRow.Version,
                            NowUtc = nowUtc,
                        },
                        transaction: tx,
                        cancellationToken: cancellationToken)).ConfigureAwait(false);

                    if (updated != 1)
                    {
                        await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                        return new SealAndPublishResult(
                            SealAndPublishStatus.RejectedConcurrencyConflict,
                            Receipt: null,
                            DiagnosticMessage: $"Concurrent state change while sealing '{request.CommitOperationId:D}'.");
                    }

                    sealingVersion = opRow.Version + 1;
                }
                else
                {
                    artifactId = opRow.ArtifactId
                        ?? throw new InvalidOperationException(
                            $"CommitOperation '{request.CommitOperationId:D}' is in Sealing state without a frozen artifact_id.");
                    sealingVersion = opRow.Version;
                }

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }

        // Step B2: Outside DB transaction — assemble .sp in same-dir .tmp, Flush(true), atomic no-replace publish.
        string artifactDir = ManagedStoragePathLayout.GetArtifactPartitionDirectoryPath(_options.StorageRoot, artifactDatePartition);
        string relativePath = ManagedStoragePathLayout.GetArtifactRelativePath(artifactDatePartition, artifactId);
        string finalPath = ManagedStoragePathLayout.GetArtifactFinalFilePath(_options.StorageRoot, artifactDatePartition, artifactId);
        string tmpPath = ManagedStoragePathLayout.GetArtifactTempFilePath(_options.StorageRoot, artifactDatePartition, artifactId, request.CommitOperationId);

        var stageContext = new CommitStageContext(
            request.CommitOperationId,
            operationId,
            ArtifactId: artifactId,
            StreamId: request.StreamId,
            TempFilePath: tmpPath,
            FinalFilePath: finalPath);

        string authoritativeSha256;
        long authoritativeByteLength;
        int authoritativePointCount;

        if (File.Exists(finalPath))
        {
            // Crash Window 4 recovery: final .sp already published on disk; enforce full directory chain
            // persistence barrier (in case prior run crashed between mkdir/rename and fsync), verify checksum,
            // and reconcile DB without overwriting.
            await _publisher.EnsureDirectoryDurableAsync(artifactDir, cancellationToken).ConfigureAwait(false);
            await _publisher.SyncDirectoryAsync(artifactDir, cancellationToken).ConfigureAwait(false);
            (authoritativeSha256, authoritativeByteLength, authoritativePointCount) =
                await VerifyPublishedSpFileAsync(finalPath, cancellationToken).ConfigureAwait(false);
            TryDeleteTempFileOnly(tmpPath);
        }
        else
        {
            string chunksFilePath = ManagedStoragePathLayout.ResolveRelativePath(_options.StorageRoot, stagingRelativePath);
            if (!TryReadAndVerifyChunks(chunksFilePath, chunks, out double[] wavelengths, out double[] signals, out string? chunkError))
            {
                return new SealAndPublishResult(
                    SealAndPublishStatus.RejectedChunkIntegrityMismatch,
                    Receipt: null,
                    DiagnosticMessage: chunkError);
            }

            var document = BuildSpectrumDocument(request, wavelengths, signals);
            var encoded = _codec.EncodeWithSha256(document);

            await _publisher.EnsureDirectoryDurableAsync(artifactDir, cancellationToken).ConfigureAwait(false);
            TryDeleteTempFileOnly(tmpPath);
            await _publisher.WriteAtOffsetDurableAsync(tmpPath, 0, encoded.Payload, cancellationToken).ConfigureAwait(false);

            // Seam A (Crash Window 3): .tmp flushed, before renameat2(RENAME_NOREPLACE).
            await _observer.OnAfterTmpFlushedBeforeRenameAsync(stageContext, cancellationToken).ConfigureAwait(false);

            var publishOutcome = await _publisher.PublishNoReplaceAsync(tmpPath, finalPath, cancellationToken).ConfigureAwait(false);
            if (publishOutcome == DurablePublishOutcome.AlreadyExists)
            {
                await _publisher.SyncDirectoryAsync(artifactDir, cancellationToken).ConfigureAwait(false);
                (authoritativeSha256, authoritativeByteLength, authoritativePointCount) =
                    await VerifyPublishedSpFileAsync(finalPath, cancellationToken).ConfigureAwait(false);
                TryDeleteTempFileOnly(tmpPath);
            }
            else
            {
                authoritativeSha256 = encoded.Sha256Hex;
                authoritativeByteLength = encoded.ByteLength;
                authoritativePointCount = wavelengths.Length;
            }

            // Seam A (Crash Window 4): rename completed, before PostgreSQL commit.
            await _observer.OnAfterRenameBeforeDbCommitAsync(stageContext, cancellationToken).ConfigureAwait(false);
        }

        // Seam A (Crash Window 6): synchronization point before publish DB CAS commit.
        await _observer.OnBeforePublishDbCommitAsync(stageContext, cancellationToken).ConfigureAwait(false);

        // Step B3: Short DB transaction — CAS/Fence Sealing -> Committed & insert artifacts.
        ArtifactCommitReceipt receipt;
        await using (var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);

                var lockedOp = await LockCommitOperationRowOrDefaultAsync(
                    conn,
                    tx,
                    request.CommitOperationId,
                    cancellationToken).ConfigureAwait(false);

                if (lockedOp is null)
                {
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new SealAndPublishResult(
                        SealAndPublishStatus.RejectedNotFound,
                        Receipt: null,
                        DiagnosticMessage: $"CommitOperation '{request.CommitOperationId:D}' disappeared before commit.");
                }

                var lockedState = ParseState(lockedOp.State);
                if (lockedState == CommitOperationState.Committed)
                {
                    var existingArtifact = await QueryArtifactByCommitOperationAsync(
                        conn,
                        tx,
                        request.CommitOperationId,
                        cancellationToken).ConfigureAwait(false);
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

                    if (existingArtifact is null)
                    {
                        throw new InvalidOperationException(
                            $"CommitOperation '{request.CommitOperationId:D}' is Committed without an artifact row.");
                    }

                    return new SealAndPublishResult(
                        SealAndPublishStatus.IdempotentReplay,
                        new ArtifactCommitReceipt(MapArtifact(existingArtifact), lockedOp.Version, IsIdempotentReplay: true));
                }

                if (lockedState == CommitOperationState.ClosedFailed)
                {
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new SealAndPublishResult(
                        SealAndPublishStatus.RejectedClosedFailed,
                        Receipt: null,
                        DiagnosticMessage: $"CommitOperation '{request.CommitOperationId:D}' was closed as ClosedFailed before publish commit.");
                }

                if (lockedState != CommitOperationState.Sealing || lockedOp.Version != sealingVersion)
                {
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new SealAndPublishResult(
                        SealAndPublishStatus.RejectedConcurrencyConflict,
                        Receipt: null,
                        DiagnosticMessage:
                            $"CAS/Fence rejected publish for '{request.CommitOperationId:D}': expected Sealing v{sealingVersion}, observed {lockedState} v{lockedOp.Version}.");
                }

                var nowUtc = _timeProvider.GetUtcNow();
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO scientific_data.artifacts
                        (artifact_id, commit_operation_id, format_id, relative_path, content_sha256, byte_length, is_partial, point_count, created_at_utc)
                    VALUES
                        (@ArtifactId, @CommitOperationId, @FormatId, @RelativePath, @ContentSha256, @ByteLength, @IsPartial, @PointCount, @CreatedAtUtc);
                    """,
                    new
                    {
                        ArtifactId = artifactId,
                        request.CommitOperationId,
                        FormatId = ManagedStorageOptions.DefaultArtifactFormatId,
                        RelativePath = relativePath,
                        ContentSha256 = authoritativeSha256,
                        ByteLength = authoritativeByteLength,
                        request.IsPartial,
                        PointCount = authoritativePointCount,
                        CreatedAtUtc = nowUtc,
                    },
                    transaction: tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                int updated = await conn.ExecuteAsync(new CommandDefinition(
                    """
                    UPDATE scientific_data.commit_operations
                    SET state = 'Committed',
                        content_sha256 = @ContentSha256,
                        version = version + 1,
                        updated_at_utc = @NowUtc
                    WHERE commit_operation_id = @CommitOperationId
                      AND state = 'Sealing'
                      AND version = @ExpectedVersion;
                    """,
                    new
                    {
                        request.CommitOperationId,
                        ContentSha256 = authoritativeSha256,
                        ExpectedVersion = sealingVersion,
                        NowUtc = nowUtc,
                    },
                    transaction: tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                if (updated != 1)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return new SealAndPublishResult(
                        SealAndPublishStatus.RejectedConcurrencyConflict,
                        Receipt: null,
                        DiagnosticMessage: $"CommitOperation '{request.CommitOperationId:D}' failed CAS transition Sealing -> Committed.");
                }

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

                var artifactRecord = new ArtifactRecord(
                    artifactId,
                    request.CommitOperationId,
                    ManagedStorageOptions.DefaultArtifactFormatId,
                    relativePath,
                    authoritativeSha256,
                    authoritativeByteLength,
                    request.IsPartial,
                    authoritativePointCount,
                    nowUtc);
                receipt = new ArtifactCommitReceipt(artifactRecord, sealingVersion + 1, IsIdempotentReplay: false);
            }
            catch
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }

        // Seam A (Crash Window 5): DB committed, before returning receipt to caller.
        await _observer.OnAfterArtifactDbCommittedBeforeReceiptAsync(stageContext, cancellationToken).ConfigureAwait(false);

        return new SealAndPublishResult(SealAndPublishStatus.Committed, receipt);
    }

    public async Task<CommitOperationSnapshot?> GetCommitOperationAsync(
        Guid commitOperationId,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await conn.QuerySingleOrDefaultAsync<CommitOperationRow>(new CommandDefinition(
            """
            SELECT commit_operation_id     AS CommitOperationId,
                   operation_id            AS OperationId,
                   artifact_date_partition AS ArtifactDatePartition,
                   state                   AS State,
                   artifact_id             AS ArtifactId,
                   content_sha256          AS ContentSha256,
                   staging_path            AS StagingPath,
                   version                 AS Version,
                   created_at_utc          AS CreatedAtUtc,
                   updated_at_utc          AS UpdatedAtUtc
            FROM scientific_data.commit_operations
            WHERE commit_operation_id = @CommitOperationId;
            """,
            new { CommitOperationId = commitOperationId },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : MapCommitOperation(row);
    }

    public async Task<ArtifactRecord?> GetArtifactByCommitOperationAsync(
        Guid commitOperationId,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await QueryArtifactByCommitOperationAsync(conn, tx: null, commitOperationId, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : MapArtifact(row);
    }

    public async Task<ArtifactRecord?> GetArtifactAsync(
        Guid artifactId,
        CancellationToken cancellationToken = default)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await conn.QuerySingleOrDefaultAsync<ArtifactRow>(new CommandDefinition(
            """
            SELECT artifact_id         AS ArtifactId,
                   commit_operation_id AS CommitOperationId,
                   format_id           AS FormatId,
                   relative_path       AS RelativePath,
                   content_sha256      AS ContentSha256,
                   byte_length         AS ByteLength,
                   is_partial          AS IsPartial,
                   point_count         AS PointCount,
                   created_at_utc      AS CreatedAtUtc
            FROM scientific_data.artifacts
            WHERE artifact_id = @ArtifactId;
            """,
            new { ArtifactId = artifactId },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return row is null ? null : MapArtifact(row);
    }

    public async Task<SpSpectrumDocument> ReadArtifactSpectrumAsync(
        Guid artifactId,
        SpDecodeOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var artifact = await GetArtifactAsync(artifactId, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"Artifact '{artifactId:D}' was not found in PostgreSQL.");

        string fullPath = ManagedStoragePathLayout.ResolveRelativePath(_options.StorageRoot, artifact.RelativePath);
        byte[] bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);

        string actualSha256 = _codec.ComputeSha256Hex(bytes);
        if (!string.Equals(actualSha256, artifact.ContentSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Artifact '{artifactId:D}' SHA-256 integrity mismatch: expected '{artifact.ContentSha256}', actual '{actualSha256}'.");
        }

        return _codec.Decode(bytes, options);
    }

    public async Task<(ArtifactRecord Artifact, byte[] Content)?> ReadArtifactBytesAsync(
        Guid artifactId,
        CancellationToken cancellationToken = default)
    {
        var artifact = await GetArtifactAsync(artifactId, cancellationToken).ConfigureAwait(false);
        if (artifact is null)
        {
            return null;
        }

        string fullPath = ManagedStoragePathLayout.ResolveRelativePath(_options.StorageRoot, artifact.RelativePath);
        if (!File.Exists(fullPath))
        {
            return null;
        }

        byte[] bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
        string actualSha256 = _codec.ComputeSha256Hex(bytes);
        if (!string.Equals(actualSha256, artifact.ContentSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Artifact '{artifactId:D}' SHA-256 integrity mismatch: expected '{artifact.ContentSha256}', actual '{actualSha256}'.");
        }

        return (artifact, bytes);
    }

    public async Task<IReadOnlyList<SpectrumChunkPoint>> ReadStagedSpectrumPointsAsync(
        Guid commitOperationId,
        string streamId,
        CancellationToken cancellationToken = default)
    {
        if (commitOperationId == Guid.Empty || string.IsNullOrWhiteSpace(streamId))
        {
            return [];
        }

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var stagingPath = await conn.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            """
            SELECT staging_path
            FROM scientific_data.commit_operations
            WHERE commit_operation_id = @CommitOperationId;
            """,
            new { CommitOperationId = commitOperationId },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(stagingPath))
        {
            return [];
        }

        var chunks = (await conn.QueryAsync<StagingChunkRow>(new CommandDefinition(
            """
            SELECT commit_operation_id AS CommitOperationId,
                   stream_id           AS StreamId,
                   chunk_index         AS ChunkIndex,
                   start_index         AS StartIndex,
                   point_count         AS PointCount,
                   chunk_sha256        AS ChunkSha256,
                   byte_offset         AS ByteOffset,
                   byte_length         AS ByteLength,
                   payload_bytes       AS PayloadBytes
            FROM scientific_data.staging_chunks
            WHERE commit_operation_id = @CommitOperationId
              AND stream_id = @StreamId
            ORDER BY chunk_index ASC;
            """,
            new { CommitOperationId = commitOperationId, StreamId = streamId },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        if (chunks.Count == 0)
        {
            return [];
        }

        string fullPath = ManagedStoragePathLayout.ResolveRelativePath(_options.StorageRoot, stagingPath);
        if (!TryReadAndVerifyChunks(fullPath, chunks, out var xs, out var ys, out _))
        {
            return [];
        }

        var points = new SpectrumChunkPoint[xs.Length];
        for (int i = 0; i < xs.Length; i++)
        {
            points[i] = new SpectrumChunkPoint(xs[i], ys[i]);
        }

        return points;
    }

    public async Task<CloseFailedResult> CloseFailedAsync(
        CloseFailedRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CommitOperationId == Guid.Empty)
        {
            throw new ArgumentException("CommitOperationId must not be empty.", nameof(request));
        }

        await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);

            var opRow = await LockCommitOperationRowOrDefaultAsync(
                conn,
                tx,
                request.CommitOperationId,
                cancellationToken).ConfigureAwait(false);

            if (opRow is null)
            {
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new CloseFailedResult(CloseFailedStatus.NotFound, Operation: null);
            }

            var currentState = ParseState(opRow.State);
            if (currentState == CommitOperationState.Committed)
            {
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new CloseFailedResult(
                    CloseFailedStatus.RejectedAlreadyCommitted,
                    MapCommitOperation(opRow),
                    $"CommitOperation '{request.CommitOperationId:D}' is already Committed.");
            }

            if (currentState == CommitOperationState.ClosedFailed)
            {
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new CloseFailedResult(
                    CloseFailedStatus.AlreadyClosedFailed,
                    MapCommitOperation(opRow));
            }

            if (request.ExpectedVersion.HasValue && opRow.Version != request.ExpectedVersion.Value)
            {
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new CloseFailedResult(
                    CloseFailedStatus.RejectedConcurrencyConflict,
                    MapCommitOperation(opRow),
                    $"Expected version {request.ExpectedVersion.Value}, observed version {opRow.Version}.");
            }

            // Hard invariant (ADR-0005): a published .sp file with unknown DB commit MUST enter reconciliation
            // and must NEVER be closed as failed or deleted as an orphan.
            if (opRow.ArtifactId.HasValue)
            {
                string finalPath = ManagedStoragePathLayout.GetArtifactFinalFilePath(
                    _options.StorageRoot,
                    opRow.ArtifactDatePartition,
                    opRow.ArtifactId.Value);

                if (File.Exists(finalPath))
                {
                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new CloseFailedResult(
                        CloseFailedStatus.RequiresReconciliationPublishedFileExists,
                        MapCommitOperation(opRow),
                        $"Published artifact file '{finalPath}' already exists on disk; reconciliation is required.");
                }
            }

            var nowUtc = _timeProvider.GetUtcNow();
            int updated = await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE scientific_data.commit_operations
                SET state = 'ClosedFailed',
                    version = version + 1,
                    updated_at_utc = @NowUtc
                WHERE commit_operation_id = @CommitOperationId
                  AND state IN ('Staging', 'Sealing')
                  AND version = @ExpectedVersion;
                """,
                new
                {
                    request.CommitOperationId,
                    ExpectedVersion = opRow.Version,
                    NowUtc = nowUtc,
                },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (updated != 1)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new CloseFailedResult(
                    CloseFailedStatus.RejectedConcurrencyConflict,
                    Operation: null,
                    $"CAS transition to ClosedFailed conflicted for '{request.CommitOperationId:D}'.");
            }

            var updatedRow = await LockCommitOperationRowOrDefaultAsync(
                conn,
                tx,
                request.CommitOperationId,
                cancellationToken).ConfigureAwait(false);

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            return new CloseFailedResult(
                CloseFailedStatus.ClosedFailed,
                updatedRow is null ? null : MapCommitOperation(updatedRow));
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ReconciliationSummary> ReconcilePendingOperationsAsync(
        CancellationToken cancellationToken = default)
    {
        var entries = new List<ReconciledOperationEntry>();
        List<CommitOperationRow> sealingOps;

        await using (var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            sealingOps = (await conn.QueryAsync<CommitOperationRow>(new CommandDefinition(
                """
                SELECT commit_operation_id     AS CommitOperationId,
                       operation_id            AS OperationId,
                       artifact_date_partition AS ArtifactDatePartition,
                       state                   AS State,
                       artifact_id             AS ArtifactId,
                       content_sha256          AS ContentSha256,
                       staging_path            AS StagingPath,
                       version                 AS Version,
                       created_at_utc          AS CreatedAtUtc,
                       updated_at_utc          AS UpdatedAtUtc
                FROM scientific_data.commit_operations
                WHERE state = 'Sealing'
                ORDER BY created_at_utc ASC;
                """,
                cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
        }

        foreach (var op in sealingOps)
        {
            if (!op.ArtifactId.HasValue)
            {
                entries.Add(new ReconciledOperationEntry(op.CommitOperationId, null, "SealingMissingArtifactId"));
                continue;
            }

            var artifactId = op.ArtifactId.Value;
            string relativePath = ManagedStoragePathLayout.GetArtifactRelativePath(op.ArtifactDatePartition, artifactId);
            string finalPath = ManagedStoragePathLayout.GetArtifactFinalFilePath(_options.StorageRoot, op.ArtifactDatePartition, artifactId);
            string tmpPath = ManagedStoragePathLayout.GetArtifactTempFilePath(_options.StorageRoot, op.ArtifactDatePartition, artifactId, op.CommitOperationId);

            if (File.Exists(finalPath))
            {
                // Crash Window 4 recovery: enforce full directory chain fsync barrier before verifying
                // published .sp file and completing DB commit under original CommitOperationId.
                string artifactDir = Path.GetDirectoryName(finalPath)
                    ?? throw new InvalidOperationException($"Cannot determine directory for '{finalPath}'.");
                await _publisher.EnsureDirectoryDurableAsync(artifactDir, cancellationToken).ConfigureAwait(false);
                await _publisher.SyncDirectoryAsync(artifactDir, cancellationToken).ConfigureAwait(false);

                byte[] bytes = await File.ReadAllBytesAsync(finalPath, cancellationToken).ConfigureAwait(false);
                var doc = _codec.Decode(bytes, SpDecodeOptions.Default);
                if (!doc.DSets.TryGetValue(SpDSetNames.Spectrum, out var dset))
                {
                    entries.Add(new ReconciledOperationEntry(
                        op.CommitOperationId,
                        artifactId,
                        "PublishedFileInvalid",
                        $"Published file '{finalPath}' missing Spectrum DSet."));
                    continue;
                }

                string sha256 = _codec.ComputeSha256Hex(bytes);
                bool isPartial = doc.AcquisitionMetadata?.IsPartial ?? false;

                await using var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
                await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await SetSynchronousCommitOnAsync(conn, tx, cancellationToken).ConfigureAwait(false);
                    var lockedOp = await LockCommitOperationRowOrDefaultAsync(
                        conn,
                        tx,
                        op.CommitOperationId,
                        cancellationToken).ConfigureAwait(false);

                    if (lockedOp is null)
                    {
                        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    var lockedState = ParseState(lockedOp.State);
                    if (lockedState == CommitOperationState.Committed)
                    {
                        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                        entries.Add(new ReconciledOperationEntry(op.CommitOperationId, artifactId, "AlreadyCommitted"));
                        continue;
                    }

                    if (lockedState != CommitOperationState.Sealing)
                    {
                        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                        entries.Add(new ReconciledOperationEntry(
                            op.CommitOperationId,
                            artifactId,
                            $"SkippedState_{lockedState}"));
                        continue;
                    }

                    var nowUtc = _timeProvider.GetUtcNow();
                    await conn.ExecuteAsync(new CommandDefinition(
                        """
                        INSERT INTO scientific_data.artifacts
                            (artifact_id, commit_operation_id, format_id, relative_path, content_sha256, byte_length, is_partial, point_count, created_at_utc)
                        VALUES
                            (@ArtifactId, @CommitOperationId, @FormatId, @RelativePath, @ContentSha256, @ByteLength, @IsPartial, @PointCount, @CreatedAtUtc)
                        ON CONFLICT (commit_operation_id) DO NOTHING;
                        """,
                        new
                        {
                            ArtifactId = artifactId,
                            op.CommitOperationId,
                            FormatId = ManagedStorageOptions.DefaultArtifactFormatId,
                            RelativePath = relativePath,
                            ContentSha256 = sha256,
                            ByteLength = bytes.LongLength,
                            IsPartial = isPartial,
                            PointCount = dset.PointCount,
                            CreatedAtUtc = nowUtc,
                        },
                        transaction: tx,
                        cancellationToken: cancellationToken)).ConfigureAwait(false);

                    await conn.ExecuteAsync(new CommandDefinition(
                        """
                        UPDATE scientific_data.commit_operations
                        SET state = 'Committed',
                            content_sha256 = @ContentSha256,
                            version = version + 1,
                            updated_at_utc = @NowUtc
                        WHERE commit_operation_id = @CommitOperationId
                          AND state = 'Sealing'
                          AND version = @ExpectedVersion;
                        """,
                        new
                        {
                            op.CommitOperationId,
                            ContentSha256 = sha256,
                            ExpectedVersion = lockedOp.Version,
                            NowUtc = nowUtc,
                        },
                        transaction: tx,
                        cancellationToken: cancellationToken)).ConfigureAwait(false);

                    await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                    TryDeleteTempFileOnly(tmpPath);
                    entries.Add(new ReconciledOperationEntry(op.CommitOperationId, artifactId, "ReconciledCommitted"));
                }
                catch
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    throw;
                }
            }
            else if (File.Exists(tmpPath))
            {
                entries.Add(new ReconciledOperationEntry(
                    op.CommitOperationId,
                    artifactId,
                    "PendingTempFileResumable",
                    tmpPath));
            }
            else
            {
                entries.Add(new ReconciledOperationEntry(
                    op.CommitOperationId,
                    artifactId,
                    "SealingNoPublishedFile"));
            }
        }

        // Scan artifacts/ for any .sp files without a DB artifacts record: NEVER delete them; report for reconciliation.
        var uncommittedFiles = new List<string>();
        string artifactsRoot = Path.Combine(_options.StorageRoot, ManagedStoragePathLayout.ArtifactsRootSegment);
        if (Directory.Exists(artifactsRoot))
        {
            HashSet<string> knownPaths;
            await using (var conn = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                var rows = await conn.QueryAsync<string>(new CommandDefinition(
                    "SELECT relative_path FROM scientific_data.artifacts;",
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
                knownPaths = new HashSet<string>(rows, StringComparer.Ordinal);
            }

            foreach (var filePath in Directory.EnumerateFiles(artifactsRoot, "*.sp", SearchOption.AllDirectories))
            {
                if (filePath.EndsWith(".sp.tmp", StringComparison.Ordinal))
                {
                    continue;
                }

                string rel = Path.GetRelativePath(_options.StorageRoot, filePath)
                    .Replace(Path.DirectorySeparatorChar, '/');
                if (!knownPaths.Contains(rel))
                {
                    uncommittedFiles.Add(rel);
                }
            }
        }

        return new ReconciliationSummary(entries, uncommittedFiles);
    }

    public async Task<StagingCleanupResult> CleanupStagingAsync(
        StagingCleanupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.RetentionDecision);
        if (request.CommitOperationId == Guid.Empty)
        {
            throw new ArgumentException("CommitOperationId must not be empty.", nameof(request));
        }

        if (!request.RetentionDecision.RetentionObligationSatisfied)
        {
            return new StagingCleanupResult(
                StagingCleanupStatus.BlockedByRetentionObligation,
                $"Cleanup blocked: raw-data retention obligation is not satisfied ({request.RetentionDecision.Reason}).");
        }

        CommitOperationSnapshot? op = await GetCommitOperationAsync(request.CommitOperationId, cancellationToken)
            .ConfigureAwait(false);
        if (op is null)
        {
            return new StagingCleanupResult(StagingCleanupStatus.NotFound);
        }

        if (op.State is CommitOperationState.Staging or CommitOperationState.Sealing)
        {
            return new StagingCleanupResult(
                StagingCleanupStatus.BlockedByOperationState,
                $"Cleanup blocked: CommitOperation '{request.CommitOperationId:D}' is still in state '{op.State}'.");
        }

        if (op.State == CommitOperationState.Committed)
        {
            var artifact = await GetArtifactByCommitOperationAsync(request.CommitOperationId, cancellationToken)
                .ConfigureAwait(false);
            if (artifact is null)
            {
                return new StagingCleanupResult(
                    StagingCleanupStatus.BlockedPublishedFileMissing,
                    $"Cleanup blocked: Committed operation '{request.CommitOperationId:D}' has no artifact row.");
            }

            string finalPath = ManagedStoragePathLayout.ResolveRelativePath(_options.StorageRoot, artifact.RelativePath);
            if (!File.Exists(finalPath))
            {
                return new StagingCleanupResult(
                    StagingCleanupStatus.BlockedPublishedFileMissing,
                    $"Cleanup blocked: Published artifact file '{finalPath}' is missing.");
            }

            if (op.ArtifactId.HasValue)
            {
                string tmpPath = ManagedStoragePathLayout.GetArtifactTempFilePath(
                    _options.StorageRoot,
                    op.ArtifactDatePartition,
                    op.ArtifactId.Value,
                    op.CommitOperationId);
                TryDeleteTempFileOnly(tmpPath);
            }
        }
        else if (op.State == CommitOperationState.ClosedFailed && op.ArtifactId.HasValue)
        {
            string finalPath = ManagedStoragePathLayout.GetArtifactFinalFilePath(
                _options.StorageRoot,
                op.ArtifactDatePartition,
                op.ArtifactId.Value);

            if (File.Exists(finalPath))
            {
                return new StagingCleanupResult(
                    StagingCleanupStatus.BlockedPublishedFileRequiresReconciliation,
                    $"Cleanup blocked: Published file '{finalPath}' exists on disk for ClosedFailed operation; never delete as orphan.");
            }

            string tmpPath = ManagedStoragePathLayout.GetArtifactTempFilePath(
                _options.StorageRoot,
                op.ArtifactDatePartition,
                op.ArtifactId.Value,
                op.CommitOperationId);
            TryDeleteTempFileOnly(tmpPath);
        }

        string stagingDir = ManagedStoragePathLayout.GetStagingDirectoryPath(_options.StorageRoot, op.CommitOperationId);
        if (!Directory.Exists(stagingDir))
        {
            return new StagingCleanupResult(StagingCleanupStatus.AlreadyCleaned);
        }

        Directory.Delete(stagingDir, recursive: true);
        return new StagingCleanupResult(StagingCleanupStatus.Cleaned);
    }

    private async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var conn = new NpgsqlConnection(_options.ConnectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
        return conn;
    }

    private static Task SetSynchronousCommitOnAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        CancellationToken cancellationToken) =>
        conn.ExecuteAsync(new CommandDefinition(
            "SET LOCAL synchronous_commit = on;",
            transaction: tx,
            cancellationToken: cancellationToken));

    private async Task<CommitOperationRow> EnsureAndLockCommitOperationRowAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid commitOperationId,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var nowUtc = _timeProvider.GetUtcNow();
        var partition = ManagedStoragePathLayout.FormatDatePartition(nowUtc);
        var stagingRelativePath = ManagedStoragePathLayout.GetStagingRelativePath(commitOperationId);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO scientific_data.commit_operations
                (commit_operation_id, operation_id, artifact_date_partition, state, staging_path, created_at_utc, updated_at_utc)
            VALUES
                (@CommitOperationId, @OperationId, @ArtifactDatePartition, 'Staging', @StagingPath, @NowUtc, @NowUtc)
            ON CONFLICT (commit_operation_id) DO NOTHING;
            """,
            new
            {
                CommitOperationId = commitOperationId,
                OperationId = operationId,
                ArtifactDatePartition = partition,
                StagingPath = stagingRelativePath,
                NowUtc = nowUtc,
            },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return await conn.QuerySingleAsync<CommitOperationRow>(new CommandDefinition(
            """
            SELECT commit_operation_id     AS CommitOperationId,
                   operation_id            AS OperationId,
                   artifact_date_partition AS ArtifactDatePartition,
                   state                   AS State,
                   artifact_id             AS ArtifactId,
                   content_sha256          AS ContentSha256,
                   staging_path            AS StagingPath,
                   version                 AS Version,
                   created_at_utc          AS CreatedAtUtc,
                   updated_at_utc          AS UpdatedAtUtc
            FROM scientific_data.commit_operations
            WHERE commit_operation_id = @CommitOperationId
            FOR UPDATE;
            """,
            new { CommitOperationId = commitOperationId },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private static Task<CommitOperationRow?> LockCommitOperationRowOrDefaultAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid commitOperationId,
        CancellationToken cancellationToken) =>
        conn.QuerySingleOrDefaultAsync<CommitOperationRow>(new CommandDefinition(
            """
            SELECT commit_operation_id     AS CommitOperationId,
                   operation_id            AS OperationId,
                   artifact_date_partition AS ArtifactDatePartition,
                   state                   AS State,
                   artifact_id             AS ArtifactId,
                   content_sha256          AS ContentSha256,
                   staging_path            AS StagingPath,
                   version                 AS Version,
                   created_at_utc          AS CreatedAtUtc,
                   updated_at_utc          AS UpdatedAtUtc
            FROM scientific_data.commit_operations
            WHERE commit_operation_id = @CommitOperationId
            FOR UPDATE;
            """,
            new { CommitOperationId = commitOperationId },
            transaction: tx,
            cancellationToken: cancellationToken));

    private static Task<ArtifactRow?> QueryArtifactByCommitOperationAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        Guid commitOperationId,
        CancellationToken cancellationToken) =>
        conn.QuerySingleOrDefaultAsync<ArtifactRow>(new CommandDefinition(
            """
            SELECT artifact_id         AS ArtifactId,
                   commit_operation_id AS CommitOperationId,
                   format_id           AS FormatId,
                   relative_path       AS RelativePath,
                   content_sha256      AS ContentSha256,
                   byte_length         AS ByteLength,
                   is_partial          AS IsPartial,
                   point_count         AS PointCount,
                   created_at_utc      AS CreatedAtUtc
            FROM scientific_data.artifacts
            WHERE commit_operation_id = @CommitOperationId;
            """,
            new { CommitOperationId = commitOperationId },
            transaction: tx,
            cancellationToken: cancellationToken));

    private static ChunkManifestEntry ToManifestEntry(StagingChunkRow row) =>
        new(row.ChunkIndex, row.StartIndex, row.PointCount, row.ChunkSha256, row.ByteLength);

    private static bool TryValidateManifest(
        IReadOnlyList<StagingChunkRow> chunks,
        int? expectedChunkCount,
        int? expectedPointCount,
        out string? error)
    {
        var entries = new ChunkManifestEntry[chunks.Count];
        for (int i = 0; i < chunks.Count; i++)
        {
            entries[i] = ToManifestEntry(chunks[i]);
        }

        return ChunkIntegrityRules.ValidateManifest(entries, expectedChunkCount, expectedPointCount, out error);
    }

    private static bool TryReadAndVerifyChunks(
        string chunksFilePath,
        IReadOnlyList<StagingChunkRow> chunks,
        out double[] wavelengths,
        out double[] signals,
        out string? error)
    {
        wavelengths = [];
        signals = [];

        bool needsDiskFile = chunks.Any(c => c.PayloadBytes is null);
        if (needsDiskFile && !File.Exists(chunksFilePath))
        {
            error = $"Staging chunks file '{chunksFilePath}' is missing.";
            return false;
        }

        int totalPoints = 0;
        foreach (var c in chunks)
        {
            totalPoints = checked(totalPoints + c.PointCount);
        }

        var xs = new double[totalPoints];
        var ys = new double[totalPoints];

        using var fs = needsDiskFile
            ? new FileStream(chunksFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
            : null;
        int cursor = 0;
        foreach (var chunk in chunks)
        {
            byte[] buffer;
            if (chunk.PayloadBytes is not null)
            {
                if (chunk.PayloadBytes.Length != chunk.ByteLength)
                {
                    error = $"DB-staged chunk {chunk.ChunkIndex} length mismatch: expected {chunk.ByteLength}, actual {chunk.PayloadBytes.Length}.";
                    return false;
                }

                buffer = chunk.PayloadBytes;
            }
            else
            {
                buffer = new byte[chunk.ByteLength];
                fs!.Seek(chunk.ByteOffset, SeekOrigin.Begin);
                int totalRead = 0;
                while (totalRead < buffer.Length)
                {
                    int read = fs.Read(buffer, totalRead, buffer.Length - totalRead);
                    if (read == 0)
                    {
                        error = $"Unexpected EOF reading chunk {chunk.ChunkIndex} at offset {chunk.ByteOffset} (length {chunk.ByteLength}).";
                        return false;
                    }

                    totalRead += read;
                }
            }

            string actualSha = ChunkBinaryCodec.ComputeSha256Hex(buffer);
            if (!string.Equals(actualSha, chunk.ChunkSha256, StringComparison.OrdinalIgnoreCase))
            {
                error =
                    $"Chunk {chunk.ChunkIndex} integrity mismatch: expected '{chunk.ChunkSha256}', actual '{actualSha}'.";
                return false;
            }

            ChunkBinaryCodec.DecodeInto(
                buffer,
                chunk.PointCount,
                xs.AsSpan(cursor, chunk.PointCount),
                ys.AsSpan(cursor, chunk.PointCount));
            cursor += chunk.PointCount;
        }

        wavelengths = xs;
        signals = ys;
        error = null;
        return true;
    }

    private static SpSpectrumDocument BuildSpectrumDocument(
        SealAndPublishRequest request,
        double[] wavelengths,
        double[] signals)
    {
        var meta = request.Metadata;
        var xDim = new SpDimensionData(meta.XDimensionName, meta.XUnitType, wavelengths.AsSpan());
        var yDim = new SpDimensionData(meta.YDimensionName, meta.YUnitType, signals.AsSpan());
        var dset = new SpDSet2D(xDim, yDim);

        var acqMeta = meta.AcquisitionMetadata is not null
            ? meta.AcquisitionMetadata with
            {
                IsPartial = request.IsPartial,
                ReceivedPointCount = wavelengths.Length,
                ActualStartWavelengthNm = wavelengths.Length > 0 ? wavelengths[0] : meta.AcquisitionMetadata.ActualStartWavelengthNm,
                ActualEndWavelengthNm = wavelengths.Length > 0 ? wavelengths[^1] : meta.AcquisitionMetadata.ActualEndWavelengthNm,
            }
            : null;

        return new SpSpectrumDocument
        {
            Id = string.IsNullOrWhiteSpace(meta.SpectrumId) ? request.CommitOperationId.ToString("D") : meta.SpectrumId,
            Alias = meta.Alias,
            Technique = meta.Technique,
            IsCopyrighted = meta.IsCopyrighted,
            SavePermission = meta.SavePermission,
            IncludeEsChecksum = meta.IncludeEsChecksum,
            HistoryRecords = meta.HistoryRecords,
            InstHeaders = meta.InstHeaders,
            QcItems = meta.QcItems,
            CustomFields = meta.CustomFields,
            DSets = new Dictionary<string, SpDSet2D>(StringComparer.Ordinal)
            {
                [SpDSetNames.Spectrum] = dset,
            },
            AcquisitionMetadata = acqMeta,
        };
    }

    private async Task<(string Sha256, long ByteLength, int PointCount)> VerifyPublishedSpFileAsync(
        string finalPath,
        CancellationToken cancellationToken)
    {
        byte[] bytes = await File.ReadAllBytesAsync(finalPath, cancellationToken).ConfigureAwait(false);
        var doc = _codec.Decode(bytes, SpDecodeOptions.Default);
        if (!doc.DSets.TryGetValue(SpDSetNames.Spectrum, out var dset))
        {
            throw new InvalidDataException($"Published .sp file '{finalPath}' does not contain a '{SpDSetNames.Spectrum}' DSet.");
        }

        string sha256 = _codec.ComputeSha256Hex(bytes);
        return (sha256, bytes.LongLength, dset.PointCount);
    }

    private static void TryDeleteTempFileOnly(string tmpPath)
    {
        try
        {
            if (tmpPath.EndsWith(".sp.tmp", StringComparison.Ordinal) && File.Exists(tmpPath))
            {
                File.Delete(tmpPath);
            }
        }
        catch
        {
            // Best-effort cleanup of .tmp file only; never touches final .sp files.
        }
    }

    private static ArtifactRecord MapArtifact(ArtifactRow row) =>
        new(
            row.ArtifactId,
            row.CommitOperationId,
            row.FormatId,
            row.RelativePath,
            row.ContentSha256,
            row.ByteLength,
            row.IsPartial,
            row.PointCount,
            row.CreatedAtUtc);

    private static CommitOperationState ParseState(string state) =>
        CommitLifecyclePolicy.ParseState(state);

    private static CommitOperationSnapshot MapCommitOperation(CommitOperationRow row) =>
        new(
            row.CommitOperationId,
            row.OperationId,
            row.ArtifactDatePartition,
            ParseState(row.State),
            row.ArtifactId,
            row.ContentSha256,
            row.StagingPath,
            row.Version,
            row.CreatedAtUtc,
            row.UpdatedAtUtc);

    private static DurableChunkAck MapChunkAck(StagingChunkRow row) =>
        new(
            row.CommitOperationId,
            row.StreamId,
            row.ChunkIndex,
            row.StartIndex,
            row.PointCount,
            row.ChunkSha256,
            row.ByteOffset,
            row.ByteLength,
            ChunkAckLevel.StagingDurable);

    private sealed class CommitOperationRow
    {
        public Guid CommitOperationId { get; init; }
        public Guid OperationId { get; init; }
        public string ArtifactDatePartition { get; init; } = string.Empty;
        public string State { get; init; } = string.Empty;
        public Guid? ArtifactId { get; init; }
        public string? ContentSha256 { get; init; }
        public string StagingPath { get; init; } = string.Empty;
        public long Version { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
        public DateTimeOffset UpdatedAtUtc { get; init; }
    }

    private sealed class StagingChunkRow
    {
        public Guid CommitOperationId { get; init; }
        public string StreamId { get; init; } = string.Empty;
        public int ChunkIndex { get; init; }
        public int StartIndex { get; init; }
        public int PointCount { get; init; }
        public string ChunkSha256 { get; init; } = string.Empty;
        public long ByteOffset { get; init; }
        public int ByteLength { get; init; }
        public byte[]? PayloadBytes { get; init; }
    }

    private sealed class ArtifactRow
    {
        public Guid ArtifactId { get; init; }
        public Guid CommitOperationId { get; init; }
        public string FormatId { get; init; } = string.Empty;
        public string RelativePath { get; init; } = string.Empty;
        public string ContentSha256 { get; init; } = string.Empty;
        public long ByteLength { get; init; }
        public bool IsPartial { get; init; }
        public int PointCount { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
    }
}
