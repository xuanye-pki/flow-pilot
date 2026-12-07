using System.Globalization;
using FlowPilot.DeviceHost.Protocol;
using Microsoft.Data.Sqlite;

namespace FlowPilot.DeviceHost.Storage;

public enum JournalExecutionState
{
    PreInvokeJournaled = 1,
    InFlight = 2,
    Completed = 3,
    Interrupted = 4,
    Failed = 5,
    Unknown = 6,
    NotExecuted = 7,
    SemanticConflict = 8,
}

public enum PreInvokeJournalOutcome
{
    Journaled = 1,
    IdempotentReplay = 2,
    SemanticConflict = 3,
    StaleGeneration = 4,
    JournalWriteFailed = 5,
}

public sealed record CommandJournalRecord(
    string DeviceCommandId,
    string OperationId,
    string ActionType,
    string ActionVersion,
    string SemanticDigest,
    long HostGeneration,
    long ConnectionGeneration,
    JournalExecutionState State,
    uint ObservedPoints,
    bool EvidenceGap,
    string? Detail,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    bool RequiresRecoveryConfirmation = false,
    string? OpticalEvidenceJson = null);

public sealed record PreInvokeJournalResult(
    PreInvokeJournalOutcome Outcome,
    CommandJournalRecord? Record,
    string? ErrorDetail = null);

public sealed record SemanticConflictRecord(
    long ConflictId,
    string DeviceCommandId,
    string OperationId,
    string ExistingDigest,
    string ConflictingDigest,
    DateTimeOffset RecordedUtc);

public sealed record SpoolChunkRecord(
    string OperationId,
    string StreamId,
    uint ChunkIndex,
    uint StartPointIndex,
    uint PointCount,
    byte[] Payload,
    string ChunkDigest,
    bool IsFinalChunk);

public sealed record SpoolChunkBatch(
    IReadOnlyList<SpoolChunkRecord> Chunks,
    bool HasMore,
    uint TotalUnackedRemaining);

public sealed record SqlitePragmaSnapshot(
    string JournalMode,
    long Synchronous,
    long AutoVacuum);

public sealed record WalCheckpointResult(
    int Busy,
    int LogFrames,
    int CheckpointedFrames);

/// <summary>
/// DeviceHost-exclusive single SQLite database storing HostGeneration, ConnectionGeneration,
/// pre-invoke Command Journal (with SemanticDigest conflict detection), and chunked Spool (ADR-0002).
/// </summary>
public sealed class DeviceHostStore : ICommandJournal, ISpoolStore, IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<string> _unknownOperationIds = [];
    private long _hostGeneration;
    private long _connectionGeneration;
    private string _hostSessionId = string.Empty;
    private string _connectionSessionId = string.Empty;
    private volatile bool _hasUnreconciledState;
    private volatile bool _hasRecoveryConfirmationFlag;

    private DeviceHostStore(
        string databasePath,
        SqliteConnection connection)
    {
        DatabasePath = databasePath;
        _connection = connection;
    }

    public string DatabasePath { get; }
    public long HostGeneration => Volatile.Read(ref _hostGeneration);
    public long ConnectionGeneration => Volatile.Read(ref _connectionGeneration);
    public string HostSessionId => _hostSessionId;
    public string ConnectionSessionId => _connectionSessionId;
    public bool HasUnreconciledState
    {
        get => _hasUnreconciledState;
        private set => _hasUnreconciledState = value;
    }

    public bool RequiresRecoveryConfirmationFlag => _hasRecoveryConfirmationFlag;

    public IReadOnlyList<string> RecoveredUnknownOperationIds { get; private set; } = [];
    public IReadOnlyList<string> PendingSpoolOperationIds { get; private set; } = [];

    public static async Task<DeviceHostStore> OpenAndRecoverAsync(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        LocalDirectoryPermissionGuard.EnsureSecureDirectory(databasePath);
        var fullPath = Path.GetFullPath(databasePath);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // auto_vacuum must be configured before creating tables on a brand-new database.
            await ExecuteNonQueryAsync(connection, "PRAGMA auto_vacuum = INCREMENTAL;", cancellationToken).ConfigureAwait(false);
            await ExecuteNonQueryAsync(connection, "PRAGMA journal_mode = WAL;", cancellationToken).ConfigureAwait(false);
            await ExecuteNonQueryAsync(connection, "PRAGMA synchronous = FULL;", cancellationToken).ConfigureAwait(false);
            await ExecuteNonQueryAsync(connection, "PRAGMA foreign_keys = ON;", cancellationToken).ConfigureAwait(false);
            await ExecuteNonQueryAsync(connection, "PRAGMA busy_timeout = 5000;", cancellationToken).ConfigureAwait(false);

            var store = new DeviceHostStore(fullPath, connection);
            await store.EnsureSchemaAndRecoverAsync(cancellationToken).ConfigureAwait(false);
            return store;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<SqlitePragmaSnapshot> InspectPragmasAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var journalMode = await ExecuteScalarStringAsync(_connection, "PRAGMA journal_mode;", cancellationToken).ConfigureAwait(false);
            var synchronous = await ExecuteScalarInt64Async(_connection, "PRAGMA synchronous;", cancellationToken).ConfigureAwait(false);
            var autoVacuum = await ExecuteScalarInt64Async(_connection, "PRAGMA auto_vacuum;", cancellationToken).ConfigureAwait(false);
            return new SqlitePragmaSnapshot(journalMode, synchronous, autoVacuum);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WalCheckpointResult> CheckpointTruncateAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new WalCheckpointResult(
                    Busy: reader.GetInt32(0),
                    LogFrames: reader.GetInt32(1),
                    CheckpointedFrames: reader.GetInt32(2));
            }

            return new WalCheckpointResult(0, 0, 0);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(long ConnectionGeneration, string ConnectionSessionId)> IncrementConnectionGenerationAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var tx = _connection.BeginTransaction();
            var nextGen = _connectionGeneration + 1;
            var nextSessionId = $"conn-{nextGen}-{Guid.NewGuid():N}";
            var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            await using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE host_state
                SET connection_generation = $connGen,
                    connection_session_id = $connSession,
                    updated_utc = $now
                WHERE id = 1;
                """;
            cmd.Parameters.AddWithValue("$connGen", nextGen);
            cmd.Parameters.AddWithValue("$connSession", nextSessionId);
            cmd.Parameters.AddWithValue("$now", now);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            tx.Commit();

            Volatile.Write(ref _connectionGeneration, nextGen);
            _connectionSessionId = nextSessionId;
            return (nextGen, nextSessionId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PreInvokeJournalResult> TryJournalPreInvokeAsync(
        string operationId,
        string deviceCommandId,
        string actionType,
        string actionVersion,
        string semanticDigest,
        long? expectedHostGeneration = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceCommandId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(semanticDigest);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var tx = _connection.BeginTransaction();

            // Check existing command by DeviceCommandId first for idempotency / semantic conflict.
            var existing = await ReadCommandByIdInternalAsync(deviceCommandId, tx, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                if (string.Equals(existing.SemanticDigest, semanticDigest, StringComparison.Ordinal))
                {
                    tx.Commit();
                    return new PreInvokeJournalResult(PreInvokeJournalOutcome.IdempotentReplay, existing);
                }

                // Same DeviceCommandId with different SemanticDigest -> persist SemanticConflict and reject.
                await using var conflictCmd = _connection.CreateCommand();
                conflictCmd.Transaction = tx;
                conflictCmd.CommandText = """
                    INSERT INTO semantic_conflicts (
                        device_command_id, operation_id, existing_digest, conflicting_digest, recorded_utc
                    ) VALUES (
                        $cmdId, $opId, $existingDigest, $conflictingDigest, $now
                    );
                    """;
                conflictCmd.Parameters.AddWithValue("$cmdId", deviceCommandId);
                conflictCmd.Parameters.AddWithValue("$opId", operationId);
                conflictCmd.Parameters.AddWithValue("$existingDigest", existing.SemanticDigest);
                conflictCmd.Parameters.AddWithValue("$conflictingDigest", semanticDigest);
                conflictCmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                await conflictCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                tx.Commit();

                return new PreInvokeJournalResult(
                    PreInvokeJournalOutcome.SemanticConflict,
                    existing,
                    $"SemanticDigest mismatch for DeviceCommandId '{deviceCommandId}'.");
            }

            // Enforce HostGeneration match only when explicitly requested (e.g., direct store tests).
            // New gRPC scan dispatch validates HostSessionId + frozen permit triplet instead of duplicating HostGeneration.
            if (expectedHostGeneration.HasValue && expectedHostGeneration.Value != _hostGeneration)
            {
                tx.Rollback();
                return new PreInvokeJournalResult(
                    PreInvokeJournalOutcome.StaleGeneration,
                    null,
                    $"Expected HostGeneration {expectedHostGeneration.Value} does not match current {_hostGeneration}.");
            }

            var now = DateTimeOffset.UtcNow;
            var nowStr = now.ToString("O", CultureInfo.InvariantCulture);

            await using var insertCmd = _connection.CreateCommand();
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT INTO command_journal (
                    device_command_id, operation_id, action_type, action_version, semantic_digest,
                    host_generation, connection_generation, state, observed_points, evidence_gap,
                    detail, created_utc, updated_utc, requires_recovery_confirmation
                ) VALUES (
                    $cmdId, $opId, $actionType, $actionVersion, $digest,
                    $hostGen, $connGen, $state, 0, 0,
                    NULL, $now, $now, 0
                );
                """;
            insertCmd.Parameters.AddWithValue("$cmdId", deviceCommandId);
            insertCmd.Parameters.AddWithValue("$opId", operationId);
            insertCmd.Parameters.AddWithValue("$actionType", actionType);
            insertCmd.Parameters.AddWithValue("$actionVersion", actionVersion);
            insertCmd.Parameters.AddWithValue("$digest", semanticDigest);
            insertCmd.Parameters.AddWithValue("$hostGen", _hostGeneration);
            insertCmd.Parameters.AddWithValue("$connGen", _connectionGeneration);
            insertCmd.Parameters.AddWithValue("$state", JournalExecutionState.PreInvokeJournaled.ToString());
            insertCmd.Parameters.AddWithValue("$now", nowStr);
            await insertCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            tx.Commit();

            var created = new CommandJournalRecord(
                deviceCommandId,
                operationId,
                actionType,
                actionVersion,
                semanticDigest,
                _hostGeneration,
                _connectionGeneration,
                JournalExecutionState.PreInvokeJournaled,
                0,
                false,
                null,
                now,
                now);

            return new PreInvokeJournalResult(PreInvokeJournalOutcome.Journaled, created);
        }
        catch (SqliteException ex)
        {
            return new PreInvokeJournalResult(
                PreInvokeJournalOutcome.JournalWriteFailed,
                null,
                $"SQLite journal write failed: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PreInvokeJournalResult> TryJournalStopAsync(
        string stopOperationId,
        string targetOperationId,
        string reason,
        string? technicalOriginSummary = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stopOperationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetOperationId);

        var stopCommandId = $"stop:{stopOperationId}";
        var digest = ChunkDigestCalculator.ComputeSha256Hex(
            System.Text.Encoding.UTF8.GetBytes($"CancelStop|v1|{targetOperationId}"));

        var result = await TryJournalPreInvokeAsync(
            operationId: stopOperationId,
            deviceCommandId: stopCommandId,
            actionType: "CancelStop",
            actionVersion: "1",
            semanticDigest: digest,
            expectedHostGeneration: _hostGeneration,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.Outcome == PreInvokeJournalOutcome.Journaled)
        {
            var detail = string.IsNullOrWhiteSpace(technicalOriginSummary)
                ? $"Stop target={targetOperationId}; reason={reason}"
                : $"Stop target={targetOperationId}; reason={reason}; origin={technicalOriginSummary}";
            await TransitionOperationStateAsync(
                stopOperationId,
                JournalExecutionState.InFlight,
                detail: detail,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public Task TransitionOperationStateAsync(
        string operationId,
        JournalExecutionState newState,
        uint? observedPoints = null,
        bool? evidenceGap = null,
        string? detail = null,
        CancellationToken cancellationToken = default,
        bool? requiresRecoveryConfirmation = null)
        => TransitionOperationStateWithEvidenceAsync(
            operationId,
            newState,
            opticalEvidenceJson: null,
            observedPoints,
            evidenceGap,
            detail,
            cancellationToken,
            requiresRecoveryConfirmation);

    public async Task TransitionOperationStateWithEvidenceAsync(
        string operationId,
        JournalExecutionState newState,
        string? opticalEvidenceJson,
        uint? observedPoints = null,
        bool? evidenceGap = null,
        string? detail = null,
        CancellationToken cancellationToken = default,
        bool? requiresRecoveryConfirmation = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var tx = _connection.BeginTransaction();

            // Never overwrite a real Completed natural scan result with a racing Interrupted/Unknown stop outcome.
            if (newState is JournalExecutionState.Interrupted or JournalExecutionState.Unknown)
            {
                await using var checkCmd = _connection.CreateCommand();
                checkCmd.Transaction = tx;
                checkCmd.CommandText = "SELECT state FROM command_journal WHERE operation_id = $opId LIMIT 1;";
                checkCmd.Parameters.AddWithValue("$opId", operationId);
                var currentState = (string?)await checkCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (string.Equals(currentState, nameof(JournalExecutionState.Completed), StringComparison.Ordinal))
                {
                    tx.Commit();
                    return;
                }
            }

            var markRecovery = (requiresRecoveryConfirmation ?? false) || newState == JournalExecutionState.Unknown;

            await using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE command_journal
                SET state = $state,
                    observed_points = COALESCE($points, observed_points),
                    evidence_gap = COALESCE($gap, evidence_gap),
                    detail = COALESCE($detail, detail),
                    optical_evidence_json = COALESCE($opticalEvidenceJson, optical_evidence_json),
                    requires_recovery_confirmation = CASE
                        WHEN $markRecovery = 1 THEN 1
                        ELSE requires_recovery_confirmation
                    END,
                    updated_utc = $now
                WHERE operation_id = $opId;
                """;
            cmd.Parameters.AddWithValue("$state", newState.ToString());
            cmd.Parameters.AddWithValue("$points", observedPoints.HasValue ? (object)(long)observedPoints.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("$gap", evidenceGap.HasValue ? (object)(evidenceGap.Value ? 1 : 0) : DBNull.Value);
            cmd.Parameters.AddWithValue("$detail", detail is not null ? (object)detail : DBNull.Value);
            cmd.Parameters.AddWithValue("$opticalEvidenceJson", opticalEvidenceJson is not null ? (object)opticalEvidenceJson : DBNull.Value);
            cmd.Parameters.AddWithValue("$markRecovery", markRecovery ? 1 : 0);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$opId", operationId);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            tx.Commit();

            if (newState == JournalExecutionState.Unknown)
            {
                if (!_unknownOperationIds.Contains(operationId, StringComparer.Ordinal))
                {
                    _unknownOperationIds.Add(operationId);
                    RecoveredUnknownOperationIds = _unknownOperationIds.ToArray();
                }

                HasUnreconciledState = true;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpdateOperationOpticalEvidenceAsync(
        string operationId,
        string opticalEvidenceJson,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(opticalEvidenceJson);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var tx = _connection.BeginTransaction();
            await using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE command_journal
                SET optical_evidence_json = $opticalEvidenceJson,
                    updated_utc = $now
                WHERE operation_id = $opId;
                """;
            cmd.Parameters.AddWithValue("$opticalEvidenceJson", opticalEvidenceJson);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$opId", operationId);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            tx.Commit();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CommandJournalRecord?> GetOperationAsync(
        string operationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT device_command_id, operation_id, action_type, action_version, semantic_digest,
                       host_generation, connection_generation, state, observed_points, evidence_gap,
                       detail, created_utc, updated_utc, requires_recovery_confirmation, optical_evidence_json
                FROM command_journal
                WHERE operation_id = $opId
                ORDER BY created_utc DESC
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$opId", operationId);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return ReadJournalRecord(reader);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CommandJournalRecord?> GetCommandAsync(
        string deviceCommandId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceCommandId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT device_command_id, operation_id, action_type, action_version, semantic_digest,
                       host_generation, connection_generation, state, observed_points, evidence_gap,
                       detail, created_utc, updated_utc, requires_recovery_confirmation, optical_evidence_json
                FROM command_journal
                WHERE device_command_id = $cmdId
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$cmdId", deviceCommandId);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return ReadJournalRecord(reader);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> HasPendingInFlightCommandsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var count = await ExecuteScalarInt64Async(
                _connection,
                "SELECT COUNT(*) FROM command_journal WHERE state IN ('PreInvokeJournaled', 'InFlight');",
                cancellationToken).ConfigureAwait(false);
            return count > 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<SemanticConflictRecord>> GetSemanticConflictsAsync(
        string deviceCommandId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceCommandId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var results = new List<SemanticConflictRecord>();
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT conflict_id, device_command_id, operation_id, existing_digest, conflicting_digest, recorded_utc
                FROM semantic_conflicts
                WHERE device_command_id = $cmdId
                ORDER BY conflict_id ASC;
                """;
            cmd.Parameters.AddWithValue("$cmdId", deviceCommandId);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results.Add(new SemanticConflictRecord(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AppendSpoolChunkAsync(
        string operationId,
        string streamId,
        uint chunkIndex,
        uint startPointIndex,
        uint pointCount,
        byte[] payload,
        string chunkDigest,
        bool isFinalChunk,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentException.ThrowIfNullOrWhiteSpace(chunkDigest);

        if (payload.Length > DeviceHostProtocolLimits.MaxChunkBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(payload),
                payload.Length,
                $"Spool chunk exceeds MaxChunkBytes ({DeviceHostProtocolLimits.MaxChunkBytes}).");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var tx = _connection.BeginTransaction();

            await using var checkCmd = _connection.CreateCommand();
            checkCmd.Transaction = tx;
            checkCmd.CommandText = """
                SELECT chunk_digest
                FROM spool_chunks
                WHERE operation_id = $opId AND stream_id = $streamId AND chunk_index = $chunkIdx;
                """;
            checkCmd.Parameters.AddWithValue("$opId", operationId);
            checkCmd.Parameters.AddWithValue("$streamId", streamId);
            checkCmd.Parameters.AddWithValue("$chunkIdx", (long)chunkIndex);
            var existingDigest = (string?)await checkCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (existingDigest is not null)
            {
                if (string.Equals(existingDigest, chunkDigest, StringComparison.Ordinal))
                {
                    tx.Commit();
                    return;
                }

                throw new InvalidOperationException(
                    $"Conflicting spool chunk digest for ({operationId}, {streamId}, {chunkIndex}).");
            }

            await using var insertCmd = _connection.CreateCommand();
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT INTO spool_chunks (
                    operation_id, stream_id, chunk_index, start_point_index, point_count,
                    payload, chunk_digest, is_final_chunk, created_utc
                ) VALUES (
                    $opId, $streamId, $chunkIdx, $startPt, $ptCount,
                    $payload, $digest, $isFinal, $now
                );
                """;
            insertCmd.Parameters.AddWithValue("$opId", operationId);
            insertCmd.Parameters.AddWithValue("$streamId", streamId);
            insertCmd.Parameters.AddWithValue("$chunkIdx", (long)chunkIndex);
            insertCmd.Parameters.AddWithValue("$startPt", (long)startPointIndex);
            insertCmd.Parameters.AddWithValue("$ptCount", (long)pointCount);
            insertCmd.Parameters.AddWithValue("$payload", payload);
            insertCmd.Parameters.AddWithValue("$digest", chunkDigest);
            insertCmd.Parameters.AddWithValue("$isFinal", isFinalChunk ? 1 : 0);
            insertCmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await insertCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            tx.Commit();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SpoolChunkBatch> FetchSpoolChunksAsync(
        string operationId,
        string streamId,
        uint fromChunkIndex,
        int maxChunks,
        int maxBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);

        // Enforce BOTH protocol caps simultaneously: <= 64 chunks AND <= 1 MiB.
        var effectiveMaxChunks = Math.Clamp(maxChunks <= 0 ? DeviceHostProtocolLimits.MaxBatchChunks : maxChunks, 1, DeviceHostProtocolLimits.MaxBatchChunks);
        var effectiveMaxBytes = Math.Clamp(maxBytes <= 0 ? DeviceHostProtocolLimits.MaxBatchBytes : maxBytes, 1, DeviceHostProtocolLimits.MaxBatchBytes);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var totalUnacked = await CountUnackedChunksInternalAsync(operationId, streamId, cancellationToken).ConfigureAwait(false);
            var chunks = new List<SpoolChunkRecord>();
            var accumulatedBytes = 0;
            var hasMore = false;

            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT operation_id, stream_id, chunk_index, start_point_index, point_count,
                       payload, chunk_digest, is_final_chunk
                FROM spool_chunks
                WHERE operation_id = $opId AND stream_id = $streamId AND chunk_index >= $fromIdx
                ORDER BY chunk_index ASC
                LIMIT $limitPlusOne;
                """;
            cmd.Parameters.AddWithValue("$opId", operationId);
            cmd.Parameters.AddWithValue("$streamId", streamId);
            cmd.Parameters.AddWithValue("$fromIdx", (long)fromChunkIndex);
            cmd.Parameters.AddWithValue("$limitPlusOne", effectiveMaxChunks + 1);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (chunks.Count >= effectiveMaxChunks)
                {
                    hasMore = true;
                    break;
                }

                var payload = (byte[])reader.GetValue(5);
                if (chunks.Count > 0 && accumulatedBytes + payload.Length > effectiveMaxBytes)
                {
                    hasMore = true;
                    break;
                }

                accumulatedBytes += payload.Length;
                chunks.Add(new SpoolChunkRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    (uint)reader.GetInt64(2),
                    (uint)reader.GetInt64(3),
                    (uint)reader.GetInt64(4),
                    payload,
                    reader.GetString(6),
                    reader.GetInt32(7) != 0));
            }

            return new SpoolChunkBatch(chunks, hasMore, (uint)totalUnacked);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<uint> AckSpoolRangeAsync(
        string operationId,
        string streamId,
        uint fromChunkIndex,
        uint toChunkIndexInclusive,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(streamId);

        if (toChunkIndexInclusive < fromChunkIndex)
        {
            throw new ArgumentOutOfRangeException(
                nameof(toChunkIndexInclusive),
                "toChunkIndexInclusive must be >= fromChunkIndex.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int deleted;
            using (var tx = _connection.BeginTransaction())
            {
                await using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    DELETE FROM spool_chunks
                    WHERE operation_id = $opId
                      AND stream_id = $streamId
                      AND chunk_index >= $fromIdx
                      AND chunk_index <= $toIdx;
                    """;
                cmd.Parameters.AddWithValue("$opId", operationId);
                cmd.Parameters.AddWithValue("$streamId", streamId);
                cmd.Parameters.AddWithValue("$fromIdx", (long)fromChunkIndex);
                cmd.Parameters.AddWithValue("$toIdx", (long)toChunkIndexInclusive);
                deleted = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                tx.Commit();
            }

            if (deleted > 0)
            {
                await ExecuteNonQueryAsync(_connection, "PRAGMA incremental_vacuum(64);", cancellationToken).ConfigureAwait(false);
            }

            return (uint)deleted;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<uint> CountTotalUnackedSpoolChunksAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var count = await ExecuteScalarInt64Async(_connection, "SELECT COUNT(*) FROM spool_chunks;", cancellationToken).ConfigureAwait(false);
            return (uint)count;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<uint> CountUnackedSpoolChunksForOperationAsync(
        string operationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM spool_chunks WHERE operation_id = $opId;";
            cmd.Parameters.AddWithValue("$opId", operationId);
            var count = Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            return (uint)count;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<long> GetTotalUnackedSpoolBytesAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var bytes = await ExecuteScalarInt64Async(
                _connection,
                "SELECT COALESCE(SUM(LENGTH(payload)), 0) FROM spool_chunks;",
                cancellationToken).ConfigureAwait(false);
            return bytes;
        }
        finally
        {
            _gate.Release();
        }
    }

    public long GetDatabaseAndWalBytes()
    {
        long total = 0;
        foreach (var path in new[] { DatabasePath, DatabasePath + "-wal", DatabasePath + "-shm" })
        {
            try
            {
                if (File.Exists(path))
                {
                    total += new FileInfo(path).Length;
                }
            }
            catch
            {
                // Best-effort file size inspection.
            }
        }

        return total;
    }

    public async Task RecordLocalCliInterventionAsync(
        LocalCliInterventionRecord intervention,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intervention);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var tx = _connection.BeginTransaction();
            await using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO local_cli_interventions (
                    stop_operation_id, target_operation_id, action, reason,
                    local_user, caller_pid, machine_name, recorded_utc
                ) VALUES (
                    $stopOpId, $targetOpId, $action, $reason,
                    $localUser, $callerPid, $machineName, $recordedUtc
                );
                """;
            cmd.Parameters.AddWithValue("$stopOpId", intervention.StopOperationId);
            cmd.Parameters.AddWithValue("$targetOpId", intervention.TargetOperationId);
            cmd.Parameters.AddWithValue("$action", intervention.Action);
            cmd.Parameters.AddWithValue("$reason", intervention.Reason);
            cmd.Parameters.AddWithValue("$localUser", intervention.LocalUser);
            cmd.Parameters.AddWithValue("$callerPid", intervention.CallerPid);
            cmd.Parameters.AddWithValue("$machineName", intervention.MachineName);
            cmd.Parameters.AddWithValue("$recordedUtc", intervention.RecordedUtc.ToString("O", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            tx.Commit();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<LocalCliInterventionRecord>> GetLocalCliInterventionsAsync(
        string? targetOperationId = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var results = new List<LocalCliInterventionRecord>();
            await using var cmd = _connection.CreateCommand();
            if (string.IsNullOrWhiteSpace(targetOperationId))
            {
                cmd.CommandText = """
                    SELECT intervention_id, stop_operation_id, target_operation_id, action, reason,
                           local_user, caller_pid, machine_name, recorded_utc
                    FROM local_cli_interventions
                    ORDER BY intervention_id ASC;
                    """;
            }
            else
            {
                cmd.CommandText = """
                    SELECT intervention_id, stop_operation_id, target_operation_id, action, reason,
                           local_user, caller_pid, machine_name, recorded_utc
                    FROM local_cli_interventions
                    WHERE target_operation_id = $targetOpId
                    ORDER BY intervention_id ASC;
                    """;
                cmd.Parameters.AddWithValue("$targetOpId", targetOperationId);
            }

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results.Add(new LocalCliInterventionRecord(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetInt32(6),
                    reader.GetString(7),
                    DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task MarkRequiresRecoveryConfirmationAsync(
        string reason,
        CancellationToken cancellationToken = default) =>
        MarkRequiresRecoveryConfirmationAsync(reason, includePendingSpoolOperations: false, cancellationToken);

    internal async Task MarkRequiresRecoveryConfirmationAsync(
        string reason,
        bool includePendingSpoolOperations,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var tx = _connection.BeginTransaction();
            await using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO recovery_flags (id, requires_confirmation, reason, updated_utc)
                VALUES (1, 1, $reason, $now)
                ON CONFLICT(id) DO UPDATE SET
                    requires_confirmation = 1,
                    reason = excluded.reason,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$reason", reason);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (includePendingSpoolOperations)
            {
                cmd.CommandText = """
                    UPDATE command_journal
                    SET requires_recovery_confirmation = 1
                    WHERE operation_id IN (SELECT DISTINCT operation_id FROM spool_chunks);
                    """;
                cmd.Parameters.Clear();
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            tx.Commit();
            _hasRecoveryConfirmationFlag = true;
            HasUnreconciledState = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearRecoveryConfirmationAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var tx = _connection.BeginTransaction();
            await ReconcileRecoveryFlagsAndCommitAsync(tx, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RecordConfirmedRecoveryOperationsAsync(
        IReadOnlyList<string> operationIds,
        string confirmationId,
        DateTimeOffset confirmedUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operationIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(confirmationId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var tx = _connection.BeginTransaction();
            var confirmedStr = confirmedUtc.ToString("O", CultureInfo.InvariantCulture);

            foreach (var rawId in operationIds)
            {
                if (string.IsNullOrWhiteSpace(rawId))
                {
                    continue;
                }

                await using var insertCmd = _connection.CreateCommand();
                insertCmd.Transaction = tx;
                insertCmd.CommandText = """
                    INSERT INTO confirmed_recovery_operations (operation_id, confirmation_id, confirmed_utc)
                    VALUES ($opId, $confId, $confirmedUtc)
                    ON CONFLICT(operation_id) DO NOTHING;
                    """;
                insertCmd.Parameters.AddWithValue("$opId", rawId.Trim());
                insertCmd.Parameters.AddWithValue("$confId", confirmationId.Trim());
                insertCmd.Parameters.AddWithValue("$confirmedUtc", confirmedStr);
                await insertCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await ReconcileRecoveryFlagsAndCommitAsync(tx, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReconcileRecoveryFlagsAndCommitAsync(
        SqliteTransaction tx,
        CancellationToken cancellationToken)
    {
        var unconfirmedUnknown = await QueryUnconfirmedUnknownOperationIdsInternalAsync(tx, cancellationToken).ConfigureAwait(false);
        var pendingConfirmations = await QueryRecoveryOperationIdsAsync(tx, includeInterventions: true, cancellationToken).ConfigureAwait(false);
        var pendingSpoolOps = await QueryPendingSpoolOperationIdsInternalAsync(tx, cancellationToken).ConfigureAwait(false);
        var pendingSpoolCount = await ExecuteScalarInt64Async(
            _connection,
            "SELECT COUNT(*) FROM spool_chunks;",
            cancellationToken,
            tx).ConfigureAwait(false);

        var unsettledInFlightCount = await ExecuteScalarInt64Async(
            _connection,
            "SELECT COUNT(*) FROM command_journal WHERE state IN ('PreInvokeJournaled', 'InFlight');",
            cancellationToken,
            tx).ConfigureAwait(false);

        var clearRecoveryHold = pendingSpoolCount == 0 && unsettledInFlightCount == 0 && pendingConfirmations.Count == 0;
        if (clearRecoveryHold)
        {
            await using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE recovery_flags
                SET requires_confirmation = 0,
                    updated_utc = $now
                WHERE id = 1;
                """;
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        tx.Commit();
        if (clearRecoveryHold)
        {
            _hasRecoveryConfirmationFlag = false;
        }

        PendingSpoolOperationIds = pendingSpoolOps;
        _unknownOperationIds.Clear();
        _unknownOperationIds.AddRange(unconfirmedUnknown);
        RecoveredUnknownOperationIds = unconfirmedUnknown;

        HasUnreconciledState = pendingSpoolCount > 0 || unsettledInFlightCount > 0 ||
            pendingConfirmations.Count > 0 || _hasRecoveryConfirmationFlag;
    }

    public async Task<IReadOnlyList<ConfirmedRecoveryOperationRecord>> GetConfirmedRecoveryOperationsAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var results = new List<ConfirmedRecoveryOperationRecord>();
            await using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT operation_id, confirmation_id, confirmed_utc
                FROM confirmed_recovery_operations
                ORDER BY confirmed_utc DESC;
                """;
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                results.Add(new ConfirmedRecoveryOperationRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture)));
            }

            return results;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Purges ONLY settled historical command_journal entries older than cutoff that have ZERO unacked spool chunks.
    /// Unsettled (PreInvokeJournaled, InFlight), Unknown, or unacked records are NEVER deleted (ADR-0002).
    /// </summary>
    public async Task<int> PurgeSettledHistoryAsync(
        DateTimeOffset olderThanUtc,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int deleted;
            using (var tx = _connection.BeginTransaction())
            {
                await using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    DELETE FROM command_journal
                    WHERE state IN ('Completed', 'Interrupted', 'Failed', 'NotExecuted')
                      AND updated_utc < $cutoff
                      AND NOT EXISTS (
                          SELECT 1 FROM spool_chunks sc WHERE sc.operation_id = command_journal.operation_id
                      );
                    """;
                cmd.Parameters.AddWithValue("$cutoff", olderThanUtc.ToString("O", CultureInfo.InvariantCulture));
                deleted = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                tx.Commit();
            }

            if (deleted > 0)
            {
                await ExecuteNonQueryAsync(_connection, "PRAGMA incremental_vacuum(64);", cancellationToken).ConfigureAwait(false);
            }

            return deleted;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task EnsureSchemaAndRecoverAsync(CancellationToken cancellationToken)
    {
        using var tx = _connection.BeginTransaction();

        await ExecuteNonQueryAsync(_connection, """
            CREATE TABLE IF NOT EXISTS host_state (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                host_generation INTEGER NOT NULL,
                connection_generation INTEGER NOT NULL,
                host_session_id TEXT NOT NULL,
                connection_session_id TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS command_journal (
                device_command_id TEXT PRIMARY KEY,
                operation_id TEXT NOT NULL,
                action_type TEXT NOT NULL,
                action_version TEXT NOT NULL,
                semantic_digest TEXT NOT NULL,
                host_generation INTEGER NOT NULL,
                connection_generation INTEGER NOT NULL,
                state TEXT NOT NULL,
                observed_points INTEGER NOT NULL,
                evidence_gap INTEGER NOT NULL,
                detail TEXT NULL,
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL,
                requires_recovery_confirmation INTEGER NOT NULL DEFAULT 0,
                optical_evidence_json TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_command_journal_operation_id
                ON command_journal(operation_id);

            CREATE TABLE IF NOT EXISTS semantic_conflicts (
                conflict_id INTEGER PRIMARY KEY AUTOINCREMENT,
                device_command_id TEXT NOT NULL,
                operation_id TEXT NOT NULL,
                existing_digest TEXT NOT NULL,
                conflicting_digest TEXT NOT NULL,
                recorded_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS spool_chunks (
                operation_id TEXT NOT NULL,
                stream_id TEXT NOT NULL,
                chunk_index INTEGER NOT NULL,
                start_point_index INTEGER NOT NULL,
                point_count INTEGER NOT NULL,
                payload BLOB NOT NULL,
                chunk_digest TEXT NOT NULL,
                is_final_chunk INTEGER NOT NULL,
                created_utc TEXT NOT NULL,
                PRIMARY KEY (operation_id, stream_id, chunk_index)
            );

            CREATE TABLE IF NOT EXISTS local_cli_interventions (
                intervention_id INTEGER PRIMARY KEY AUTOINCREMENT,
                stop_operation_id TEXT NOT NULL,
                target_operation_id TEXT NOT NULL,
                action TEXT NOT NULL,
                reason TEXT NOT NULL,
                local_user TEXT NOT NULL,
                caller_pid INTEGER NOT NULL,
                machine_name TEXT NOT NULL,
                recorded_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS recovery_flags (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                requires_confirmation INTEGER NOT NULL,
                reason TEXT NULL,
                updated_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS confirmed_recovery_operations (
                operation_id TEXT PRIMARY KEY,
                confirmation_id TEXT NOT NULL,
                confirmed_utc TEXT NOT NULL
            );
            """, cancellationToken, tx).ConfigureAwait(false);

        var hasRequiresRecoveryColumn = false;
        var hasOpticalEvidenceColumn = false;
        await using (var pragmaCmd = _connection.CreateCommand())
        {
            pragmaCmd.Transaction = tx;
            pragmaCmd.CommandText = "PRAGMA table_info(command_journal);";
            await using var reader = await pragmaCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var colName = reader.GetString(1);
                if (string.Equals(colName, "requires_recovery_confirmation", StringComparison.OrdinalIgnoreCase))
                {
                    hasRequiresRecoveryColumn = true;
                }
                else if (string.Equals(colName, "optical_evidence_json", StringComparison.OrdinalIgnoreCase))
                {
                    hasOpticalEvidenceColumn = true;
                }
            }
        }

        if (!hasRequiresRecoveryColumn)
        {
            await ExecuteNonQueryAsync(
                _connection,
                "ALTER TABLE command_journal ADD COLUMN requires_recovery_confirmation INTEGER NOT NULL DEFAULT 0;",
                cancellationToken,
                tx).ConfigureAwait(false);
        }

        if (!hasOpticalEvidenceColumn)
        {
            await ExecuteNonQueryAsync(
                _connection,
                "ALTER TABLE command_journal ADD COLUMN optical_evidence_json TEXT NULL;",
                cancellationToken,
                tx).ConfigureAwait(false);
        }

        var nowStr = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        long currentHostGen = 0;
        long currentConnGen = 0;
        await using (var selectCmd = _connection.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = "SELECT host_generation, connection_generation FROM host_state WHERE id = 1;";
            await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                currentHostGen = reader.GetInt64(0);
                currentConnGen = reader.GetInt64(1);
            }
        }

        var nextHostGen = currentHostGen + 1;
        var nextHostSession = $"host-{nextHostGen}-{Guid.NewGuid():N}";
        var nextConnSession = currentConnGen == 0 ? "conn-0-unconnected" : $"conn-{currentConnGen}-unconnected";

        await using (var upsertCmd = _connection.CreateCommand())
        {
            upsertCmd.Transaction = tx;
            upsertCmd.CommandText = """
                INSERT INTO host_state (id, host_generation, connection_generation, host_session_id, connection_session_id, updated_utc)
                VALUES (1, $hostGen, $connGen, $hostSession, $connSession, $now)
                ON CONFLICT(id) DO UPDATE SET
                    host_generation = excluded.host_generation,
                    host_session_id = excluded.host_session_id,
                    updated_utc = excluded.updated_utc;
                """;
            upsertCmd.Parameters.AddWithValue("$hostGen", nextHostGen);
            upsertCmd.Parameters.AddWithValue("$connGen", currentConnGen);
            upsertCmd.Parameters.AddWithValue("$hostSession", nextHostSession);
            upsertCmd.Parameters.AddWithValue("$connSession", nextConnSession);
            upsertCmd.Parameters.AddWithValue("$now", nowStr);
            await upsertCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Recover any unsettled operations from prior process lifetime -> transition to Unknown.
        await using (var markUnknown = _connection.CreateCommand())
        {
            markUnknown.Transaction = tx;
            markUnknown.CommandText = """
                UPDATE command_journal
                SET state = 'Unknown',
                    requires_recovery_confirmation = 1,
                    detail = COALESCE(detail, 'Recovered unsettled operation after DeviceHost restart'),
                    updated_utc = $now
                WHERE state IN ('PreInvokeJournaled', 'InFlight');
                """;
            markUnknown.Parameters.AddWithValue("$now", nowStr);
            await markUnknown.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Load ONLY unconfirmed Unknown operations (never mutate command_journal Unknown rows).
        var recoveredUnknown = await QueryUnconfirmedUnknownOperationIdsInternalAsync(tx, cancellationToken).ConfigureAwait(false);
        var pendingSpoolOps = await QueryPendingSpoolOperationIdsInternalAsync(tx, cancellationToken).ConfigureAwait(false);

        var recoveryFlagCount = await ExecuteScalarInt64Async(
            _connection,
            "SELECT COUNT(*) FROM recovery_flags WHERE id = 1 AND requires_confirmation = 1;",
            cancellationToken,
            tx).ConfigureAwait(false);

        tx.Commit();

        Volatile.Write(ref _hostGeneration, nextHostGen);
        Volatile.Write(ref _connectionGeneration, currentConnGen);
        _hostSessionId = nextHostSession;
        _connectionSessionId = nextConnSession;
        _unknownOperationIds.Clear();
        _unknownOperationIds.AddRange(recoveredUnknown);
        RecoveredUnknownOperationIds = recoveredUnknown;
        PendingSpoolOperationIds = pendingSpoolOps;
        _hasRecoveryConfirmationFlag = recoveryFlagCount > 0;
        HasUnreconciledState = recoveredUnknown.Count > 0 || pendingSpoolOps.Count > 0 || recoveryFlagCount > 0;
    }

    public async Task<IReadOnlyList<string>> GetPendingRecoveryOperationIdsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await QueryRecoveryOperationIdsAsync(null, includeInterventions: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task<List<string>> QueryUnconfirmedUnknownOperationIdsInternalAsync(
        SqliteTransaction tx,
        CancellationToken cancellationToken) =>
        QueryRecoveryOperationIdsAsync(tx, includeInterventions: false, cancellationToken);

    private async Task<List<string>> QueryRecoveryOperationIdsAsync(
        SqliteTransaction? tx,
        bool includeInterventions,
        CancellationToken cancellationToken)
    {
        var results = new List<string>();
        await using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT cj.operation_id
            FROM command_journal cj
            WHERE (cj.state = 'Unknown' OR ($includeInterventions AND cj.requires_recovery_confirmation = 1))
              AND NOT EXISTS (
                  SELECT 1
                  FROM confirmed_recovery_operations cro
                  WHERE cro.operation_id = cj.operation_id
              )
            ORDER BY cj.created_utc ASC;
            """;
        cmd.Parameters.AddWithValue("$includeInterventions", includeInterventions);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(reader.GetString(0));
        }

        return results;
    }

    private async Task<List<string>> QueryPendingSpoolOperationIdsInternalAsync(
        SqliteTransaction tx,
        CancellationToken cancellationToken)
    {
        var results = new List<string>();
        await using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT DISTINCT operation_id FROM spool_chunks ORDER BY operation_id ASC;";
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(reader.GetString(0));
        }

        return results;
    }

    private async Task<CommandJournalRecord?> ReadCommandByIdInternalAsync(
        string deviceCommandId,
        SqliteTransaction tx,
        CancellationToken cancellationToken)
    {
        await using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT device_command_id, operation_id, action_type, action_version, semantic_digest,
                   host_generation, connection_generation, state, observed_points, evidence_gap,
                   detail, created_utc, updated_utc, requires_recovery_confirmation, optical_evidence_json
            FROM command_journal
            WHERE device_command_id = $cmdId;
            """;
        cmd.Parameters.AddWithValue("$cmdId", deviceCommandId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadJournalRecord(reader);
    }

    private async Task<long> CountUnackedChunksInternalAsync(
        string operationId,
        string streamId,
        CancellationToken cancellationToken)
    {
        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*)
            FROM spool_chunks
            WHERE operation_id = $opId AND stream_id = $streamId;
            """;
        cmd.Parameters.AddWithValue("$opId", operationId);
        cmd.Parameters.AddWithValue("$streamId", streamId);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static CommandJournalRecord ReadJournalRecord(SqliteDataReader reader) =>
        new(
            DeviceCommandId: reader.GetString(0),
            OperationId: reader.GetString(1),
            ActionType: reader.GetString(2),
            ActionVersion: reader.GetString(3),
            SemanticDigest: reader.GetString(4),
            HostGeneration: reader.GetInt64(5),
            ConnectionGeneration: reader.GetInt64(6),
            State: Enum.Parse<JournalExecutionState>(reader.GetString(7), ignoreCase: false),
            ObservedPoints: (uint)reader.GetInt64(8),
            EvidenceGap: reader.GetInt32(9) != 0,
            Detail: reader.IsDBNull(10) ? null : reader.GetString(10),
            CreatedUtc: DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            UpdatedUtc: DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            RequiresRecoveryConfirmation: reader.GetInt32(13) != 0,
            OpticalEvidenceJson: reader.IsDBNull(14) ? null : reader.GetString(14));

    private static async Task ExecuteNonQueryAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken,
        SqliteTransaction? tx = null)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ExecuteScalarStringAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static async Task<long> ExecuteScalarInt64Async(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken,
        SqliteTransaction? tx = null)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }
}
