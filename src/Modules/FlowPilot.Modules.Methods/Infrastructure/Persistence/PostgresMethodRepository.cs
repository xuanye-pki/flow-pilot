using Dapper;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure.Persistence;

internal sealed class PostgresMethodRepository(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction) : IMethodRepository
{
    public Task<DateTime> GetCurrentUtcTimestampAsync(CancellationToken ct = default) =>
        connection.QuerySingleAsync<DateTime>(new CommandDefinition(
            "SELECT now()",
            transaction: transaction,
            cancellationToken: ct));

    public async Task<MethodHeadState?> GetHeadAsync(Guid methodId, CancellationToken ct = default)
    {
        var row = await ReadMethodRowAsync(methodId, ct).ConfigureAwait(false);
        return row is null ? null : MethodRowMappings.ToHeadState(row);
    }

    public async Task<MethodHeadState?> LockForUpdateAndGetHeadAsync(Guid methodId, CancellationToken ct = default)
    {
        var lockedId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT method_id FROM methods WHERE method_id = @MethodId FOR UPDATE;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return lockedId is null ? null : await GetHeadAsync(methodId, ct).ConfigureAwait(false);
    }

    public async Task<MethodHeadState?> LockForNoKeyUpdateAndGetHeadAsync(Guid methodId, CancellationToken ct = default)
    {
        var lockedId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT method_id FROM methods WHERE method_id = @MethodId FOR NO KEY UPDATE;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return lockedId is null ? null : await GetHeadAsync(methodId, ct).ConfigureAwait(false);
    }

    public async Task<MethodHeadState?> LockForShareAndGetHeadAsync(Guid methodId, CancellationToken ct = default)
    {
        var lockedId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT method_id FROM methods WHERE method_id = @MethodId FOR SHARE;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return lockedId is null ? null : await GetHeadAsync(methodId, ct).ConfigureAwait(false);
    }

    public async Task<bool> LockActiveForShareAsync(Guid methodId, CancellationToken ct = default)
    {
        var lockedId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT method_id FROM methods WHERE method_id = @MethodId AND archived_at_utc IS NULL FOR SHARE;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return lockedId is not null;
    }

    public async Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListRevisionSummariesAsync(
        Guid methodId,
        CancellationToken ct = default)
    {
        var rows = await connection.QueryAsync<MethodRowMappings.RevisionSummaryRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.RevisionSummaryColumns}
            FROM method_revisions
            WHERE method_id = @MethodId
            ORDER BY revision_number DESC;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return rows.Select(MethodRowMappings.ToRevisionSummary).ToArray();
    }

    public async Task<WavelengthScanMethodRevision> GetRevisionRequiredAsync(
        Guid revisionId,
        CancellationToken ct = default)
    {
        var row = await connection.QuerySingleAsync<MethodRowMappings.RevisionRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.RevisionFullColumns} FROM method_revisions WHERE revision_id = @RevisionId;
            """, new { RevisionId = revisionId }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return MethodRowMappings.ToRevision(row);
    }

    public async Task<bool> TryInsertMethodAsync(InsertMethodRecord record, CancellationToken ct = default)
    {
        var created = await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO methods (method_id, instrument_model, acquisition_type, method_type, name, description,
                created_at_utc, updated_at_utc, folder_id, updated_by, copied_from_method_id, copied_from_draft_version, copy_operation,
                source_revision_id)
            VALUES (@MethodId, @InstrumentModel, @AcquisitionType, @MethodType, @Name, @Description,
                @CreatedAtUtc, @UpdatedAtUtc, @FolderId, @UpdatedBy, @CopiedFromMethodId, @CopiedFromDraftVersion, @CopyOperation,
                (SELECT revision_id FROM method_revisions WHERE method_id = @CopiedFromMethodId AND draft_version = @CopiedFromDraftVersion))
            ON CONFLICT DO NOTHING;
            """, record, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return created == 1;
    }

    public Task UpsertDraftAsync(UpsertMethodDraftRecord record, CancellationToken ct = default) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO method_drafts (method_id, draft_version, configuration, updated_at_utc, updated_by, base_revision_id)
            SELECT @MethodId, @DraftVersion, CAST(@Configuration AS jsonb) - 'instrumentModel', @UpdatedAtUtc, @UpdatedBy,
                (SELECT revision_id FROM method_revisions WHERE method_id = @MethodId ORDER BY revision_number DESC LIMIT 1)
            ON CONFLICT (method_id) DO UPDATE SET draft_version = excluded.draft_version,
                configuration = excluded.configuration, updated_at_utc = excluded.updated_at_utc, updated_by = excluded.updated_by;
            """, new
        {
            record.MethodId,
            record.DraftVersion,
            record.UpdatedAtUtc,
            record.UpdatedBy,
            Configuration = record.ConfigurationJson,
        }, transaction, cancellationToken: ct));

    public Task<MethodHeadState?> UpdateDraftHeadAsync(UpdateMethodDraftHeadRecord record, CancellationToken ct = default) =>
        ExecuteWithMethodNameConflictAsync(async () =>
        {
            var updated = await connection.QuerySingleOrDefaultAsync<MethodRowMappings.MethodRow>(new CommandDefinition($"""
                UPDATE method_heads
                SET name = @Name,
                    description = @Description,
                    draft_version = draft_version + 1,
                    library_version = library_version + 1,
                    acquisition_type = @AcquisitionType,
                    updated_at_utc = NOW(),
                    updated_by = @UpdatedBy
                WHERE method_id = @MethodId
                  AND archived_at_utc IS NULL
                  AND draft_version = @ExpectedDraftVersion
                  AND library_version = COALESCE(@ExpectedLibraryVersion, library_version)
                  AND lifecycle_status IN ('draft', 'unlocked')
                  AND method_type = @MethodType
                  AND instrument_model = @InstrumentModel
                RETURNING {MethodRowMappings.MethodColumns};
                """, record, transaction, cancellationToken: ct)).ConfigureAwait(false);
            return updated is null ? null : MethodRowMappings.ToHeadState(updated);
        });

    public async Task<WavelengthScanMethodRevision> PublishRevisionAsync(
        PublishMethodRevisionRecord record,
        CancellationToken ct = default)
    {
        var inserted = await connection.QuerySingleAsync<MethodRowMappings.RevisionRow>(new CommandDefinition($"""
            INSERT INTO method_revisions (
                revision_id,
                method_id,
                configuration, instrument_model, base_revision_id, published_by,
                method_name,
                method_description,
                acquisition_type,
                method_type,
                revision_number,
                draft_version,
                parameters,
                effective_lamp_switch_wavelength_nm,
                expected_point_count,
                semantic_digest,
                publication
            )
            SELECT
                @RevisionId,
                @MethodId,
                (SELECT configuration FROM method_drafts WHERE method_id = @MethodId),
                @InstrumentModel, (SELECT base_revision_id FROM method_drafts WHERE method_id = @MethodId), @UpdatedBy,
                @MethodName,
                @MethodDescription,
                @AcquisitionType,
                @MethodType,
                COALESCE(MAX(revision_number), 0) + 1,
                @DraftVersion,
                CAST(@ParametersJson AS jsonb),
                @EffectiveSwitchNm,
                @ExpectedPointCount,
                @SemanticDigest,
                CAST(@PublicationJson AS jsonb)
            FROM method_revisions
            WHERE method_id = @MethodId
            RETURNING {MethodRowMappings.RevisionFullColumns};
            """, record, transaction, cancellationToken: ct)).ConfigureAwait(false);

        var removed = await connection.ExecuteAsync(new CommandDefinition("""
            DELETE FROM method_drafts WHERE method_id = @MethodId AND draft_version = @ExpectedDraftVersion;
            """, new { record.MethodId, record.ExpectedDraftVersion }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        if (removed != 1)
            throw new InvalidOperationException("The published draft changed during publication.");

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE methods SET library_version = library_version + 1, updated_at_utc = now(), updated_by = @UpdatedBy
            WHERE method_id = @MethodId;
            """, new { record.MethodId, record.UpdatedBy }, transaction, cancellationToken: ct)).ConfigureAwait(false);

        return MethodRowMappings.ToRevision(inserted);
    }

    public async Task<DateTimeOffset?> TryArchiveAsync(
        Guid methodId,
        MethodArchiveVersion expected,
        string actor,
        CancellationToken ct = default)
    {
        var updated = await connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition("""
            UPDATE method_heads
            SET archived_at_utc = NOW(), archived_by = @Actor, library_version = library_version + 1
            WHERE method_id = @MethodId AND archived_at_utc IS NULL
              AND lifecycle_status IN ('draft', 'unlocked')
              AND draft_version = @DraftVersion AND library_version = @LibraryVersion
              AND folder_id IS NOT DISTINCT FROM CAST(@FolderId AS uuid)
              AND latest_published_revision_id IS NOT DISTINCT FROM CAST(@LatestPublishedRevisionId AS uuid)
            RETURNING archived_at_utc;
            """, new
        {
            MethodId = methodId,
            expected.DraftVersion,
            expected.LibraryVersion,
            expected.FolderId,
            expected.LatestPublishedRevisionId,
            Actor = actor,
        }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return updated is null ? null : MethodRowMappings.ToUtcOffset(updated.Value);
    }

    public Task<bool> TryRestoreAsync(
        Guid methodId,
        long expectedLibraryVersion,
        string name,
        Guid? folderId,
        string actor,
        CancellationToken ct = default) =>
        ExecuteWithMethodNameConflictAsync(async () =>
        {
            var affected = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE methods SET archived_at_utc = NULL, archived_by = NULL, name = @Name, folder_id = @FolderId,
                    updated_at_utc = now(), updated_by = @actor, library_version = library_version + 1
                WHERE method_id = @id AND archived_at_utc IS NOT NULL AND library_version = @ExpectedLibraryVersion;
                """, new { id = methodId, ExpectedLibraryVersion = expectedLibraryVersion, Name = name, FolderId = folderId, actor },
                transaction, cancellationToken: ct)).ConfigureAwait(false);
            return affected == 1;
        });

    public async Task<bool> TryDeleteUnpublishedAsync(
        Guid methodId,
        long expectedLibraryVersion,
        CancellationToken ct = default)
    {
        var affected = await connection.ExecuteAsync(new CommandDefinition("""
            DELETE FROM methods WHERE method_id = @id AND library_version = @expectedLibraryVersion
                AND archived_at_utc IS NULL AND lifecycle_status IN ('draft','unlocked')
                AND NOT EXISTS (SELECT FROM method_revisions WHERE method_id = @id);
            """, new { id = methodId, expectedLibraryVersion }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return affected == 1;
    }

    public Task<MethodHeadState> UpdateFolderAsync(
        Guid methodId,
        Guid? folderId,
        string? updatedBy,
        CancellationToken ct = default) =>
        ExecuteWithMethodNameConflictAsync(async () =>
        {
            var updated = await connection.QuerySingleAsync<MethodRowMappings.MethodRow>(new CommandDefinition($"""
                UPDATE method_heads
                SET folder_id = @FolderId, updated_at_utc = NOW(), updated_by = @UpdatedBy, library_version = library_version + 1
                WHERE method_id = @MethodId
                RETURNING {MethodRowMappings.MethodColumns};
                """, new { MethodId = methodId, FolderId = folderId, UpdatedBy = updatedBy }, transaction, cancellationToken: ct)).ConfigureAwait(false);
            return MethodRowMappings.ToHeadState(updated);
        });

    public Task<bool> TryMoveWithVersionAsync(
        Guid methodId,
        long expectedLibraryVersion,
        Guid? folderId,
        string? actor,
        CancellationToken ct = default) =>
        ExecuteWithMethodNameConflictAsync(async () =>
        {
            var affected = await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE methods SET folder_id = @FolderId, updated_at_utc = now(), updated_by = @actor,
                    library_version = library_version + 1
                WHERE method_id = @MethodId AND library_version = @ExpectedLibraryVersion AND archived_at_utc IS NULL;
                """, new { MethodId = methodId, ExpectedLibraryVersion = expectedLibraryVersion, FolderId = folderId, actor },
                transaction, cancellationToken: ct)).ConfigureAwait(false);
            return affected == 1;
        });

    public async Task<bool> TryReplaceDraftAsync(
        Guid methodId,
        long expectedLibraryVersion,
        long? expectedDraftVersion,
        Guid? revisionId,
        string? actor,
        CancellationToken ct = default)
    {
        var args = new { id = methodId, version = expectedLibraryVersion, expectedDraft = expectedDraftVersion, revision = revisionId, actor };
        if (await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE methods SET library_version = library_version + 1, draft_version = draft_version + 1,
                updated_at_utc = now(), updated_by = @actor
            WHERE method_id = @id AND library_version = @version AND archived_at_utc IS NULL
                AND lifecycle_status IN ('draft','unlocked')
                AND (SELECT draft_version FROM method_drafts WHERE method_id = @id)
                    IS NOT DISTINCT FROM CAST(@expectedDraft AS bigint)
                AND EXISTS (SELECT FROM method_revisions WHERE method_id = @id);
            """, args, transaction, cancellationToken: ct)).ConfigureAwait(false) != 1)
            return false;

        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM method_drafts WHERE method_id = @id", args, transaction, cancellationToken: ct)).ConfigureAwait(false);

        if (revisionId.HasValue && await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO method_drafts (method_id, draft_version, base_revision_id, configuration, updated_by)
            SELECT m.method_id, m.draft_version, r.revision_id, r.configuration, @actor
            FROM methods m JOIN method_revisions r USING (method_id)
            WHERE m.method_id = @id AND r.revision_id = @revision;
            """, args, transaction, cancellationToken: ct)).ConfigureAwait(false) != 1)
            return false;

        return true;
    }

    public Task SetFavoriteAsync(
        Guid methodId,
        MethodVerifiedPrincipal owner,
        bool isFavorite,
        CancellationToken ct = default)
    {
        var sql = isFavorite
            ? "INSERT INTO method_favorites (issuer, subject, method_id) VALUES (@Issuer, @Subject, @MethodId) ON CONFLICT DO NOTHING;"
            : "DELETE FROM method_favorites WHERE issuer = @Issuer AND subject = @Subject AND method_id = @MethodId;";
        return connection.ExecuteAsync(new CommandDefinition(
            sql,
            new { MethodId = methodId, owner.Issuer, owner.Subject },
            transaction,
            cancellationToken: ct));
    }

    public async Task<MethodHeadState> UpdateLifecycleStateAsync(
        Guid methodId,
        string toStatus,
        int toVersion,
        string actorName,
        CancellationToken ct = default)
    {
        var updated = await connection.QuerySingleAsync<MethodRowMappings.MethodRow>(new CommandDefinition($"""
            UPDATE method_heads
            SET lifecycle_status = @ToStatus,
                method_version = @ToVersion,
                updated_at_utc = NOW(),
                updated_by = @ActorName
            WHERE method_id = @MethodId
            RETURNING {MethodRowMappings.MethodColumns};
            """, new { MethodId = methodId, ToStatus = toStatus, ToVersion = toVersion, ActorName = actorName },
            transaction, cancellationToken: ct)).ConfigureAwait(false);
        return MethodRowMappings.ToHeadState(updated);
    }

    public async Task<MethodLifecycleEvent> AppendLifecycleEventAsync(
        AppendLifecycleEventRecord record,
        CancellationToken ct = default)
    {
        var inserted = await connection.QuerySingleAsync<MethodRowMappings.LifecycleEventRow>(new CommandDefinition($"""
            UPDATE methods SET approvals = approvals || jsonb_build_object(
                'event_id', @EventId, 'action', @Action, 'from_status', @FromStatus, 'to_status', @ToStatus,
                'from_version', @FromVersion, 'to_version', @ToVersion, 'draft_version', @DraftVersion,
                'revision_id', CAST(@RevisionId AS uuid), 'actor_name', @ActorName,
                'actor_issuer', CAST(@ActorIssuer AS text), 'actor_subject', CAST(@ActorSubject AS text),
                'auth_mode', @AuthMode, 'reason', @Reason, 'request_id', CAST(@RequestId AS uuid),
                'request_digest', CAST(@RequestDigest AS bytea), 'created_at_utc', now())
            WHERE method_id = @MethodId;
            SELECT {MethodRowMappings.LifecycleEventColumns}, request_digest AS RequestDigest
            FROM method_approvals WHERE method_id = @MethodId AND event_id = @EventId;
            """, record, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return MethodRowMappings.ToLifecycleEvent(inserted);
    }

    private Task<MethodRowMappings.MethodRow?> ReadMethodRowAsync(Guid methodId, CancellationToken ct) =>
        connection.QuerySingleOrDefaultAsync<MethodRowMappings.MethodRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.MethodColumns}
            FROM method_heads
            WHERE method_id = @MethodId;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct));

    private static async Task<T> ExecuteWithMethodNameConflictAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation &&
            ex.ConstraintName == "uq_active_method_name")
        {
            throw new MethodNameConflictException(MethodNameConflictException.DefaultMessage, ex);
        }
    }
}
