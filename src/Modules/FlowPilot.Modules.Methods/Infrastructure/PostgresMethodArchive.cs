using System.Data;
using Dapper;
using FlowPilot.Modules.Methods.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods
{
    public async Task<bool> IsMethodArchivedAsync(Guid methodId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (
                SELECT 1 FROM method_heads WHERE method_id = @MethodId AND archived_at_utc IS NOT NULL);
            """, new { MethodId = methodId }, cancellationToken: ct));
    }

    public async Task<MethodLibraryResult<MethodArchiveSource>> GetArchiveSourceAsync(Guid methodId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var row = await connection.QuerySingleOrDefaultAsync<MethodArchiveRow>(new CommandDefinition("""
            SELECT name AS Name, draft_version AS DraftVersion, library_version AS LibraryVersion, folder_id AS FolderId,
                latest_published_revision_id AS LatestPublishedRevisionId, archived_at_utc AS ArchivedAtUtc,
                lifecycle_status NOT IN ('draft', 'unlocked') AS IsReadOnly
            FROM method_heads WHERE method_id = @MethodId;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct));
        if (row is null)
            return new(Error: MethodLibraryError.MethodNotFound);
        if (row.ArchivedAtUtc is not null)
            return new(Error: MethodLibraryError.MethodArchived);
        if (row.IsReadOnly)
            return new(Error: MethodLibraryError.MethodReadOnly);
        var revisions = await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT revision_id FROM method_revisions WHERE method_id = @MethodId ORDER BY revision_id;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return new(Value: new(methodId, row.Name, new(row.DraftVersion, row.LibraryVersion, row.FolderId, row.LatestPublishedRevisionId), revisions.ToArray()));
    }

    public async Task<MethodLibraryResult<MethodArchiveReceipt>> ArchiveMethodAsync(
        Guid methodId, MethodArchiveVersion expected, string actor, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock(hashtextextended('methods.binding', 0))",
            transaction: transaction, cancellationToken: ct));
        var updated = await connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition("""
            UPDATE method_heads
            SET archived_at_utc = NOW(), archived_by = @Actor, library_version = library_version + 1
            WHERE method_id = @MethodId AND archived_at_utc IS NULL
              AND lifecycle_status IN ('draft', 'unlocked')
              AND draft_version = @DraftVersion AND library_version = @LibraryVersion
              AND folder_id IS NOT DISTINCT FROM CAST(@FolderId AS uuid)
              AND latest_published_revision_id IS NOT DISTINCT FROM CAST(@LatestPublishedRevisionId AS uuid)
            RETURNING archived_at_utc;
            """, new { MethodId = methodId, expected.DraftVersion, expected.LibraryVersion, expected.FolderId, expected.LatestPublishedRevisionId, Actor = actor }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        if (updated is not null)
            return new(Value: new(methodId, ToUtcOffset(updated.Value), actor));

        var current = await GetArchiveSourceAsync(methodId, ct);
        return new(Error: current.Error ?? MethodLibraryError.MethodArchiveVersionChanged);
    }

    public async Task<bool> RestoreAsync(Guid id, RestoreMethodRequest request, string actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200 || request.Name.Contains('\0'))
            return false;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await LockFolderAssignmentsAsync(connection, tx, ct);
        if (!await FolderExistsAsync(connection, request.FolderId, tx, ct)) return false;
        if (await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE methods SET archived_at_utc = NULL, archived_by = NULL, name = @Name, folder_id = @FolderId,
                updated_at_utc = now(), updated_by = @actor, library_version = library_version + 1
            WHERE method_id = @id AND archived_at_utc IS NOT NULL AND library_version = @ExpectedLibraryVersion;
            """, new { id, request.ExpectedLibraryVersion, Name = request.Name.Trim(), request.FolderId, actor }, tx, cancellationToken: ct)) != 1)
            return false;
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<bool> DeleteUnpublishedAsync(Guid id, long expectedLibraryVersion, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return await connection.ExecuteAsync(new CommandDefinition("""
            DELETE FROM methods WHERE method_id = @id AND library_version = @expectedLibraryVersion
                AND archived_at_utc IS NULL AND lifecycle_status IN ('draft','unlocked')
                AND NOT EXISTS (SELECT FROM method_revisions WHERE method_id = @id);
            """, new { id, expectedLibraryVersion }, cancellationToken: ct)) == 1;
    }

    public async Task<bool> MoveManyAsync(MoveMethodsRequest request, string? actor, CancellationToken ct)
    {
        if (request.Targets is not { Count: > 0 } || request.Targets.Any(t => t is null) ||
            request.Targets.DistinctBy(t => t.MethodId).Count() != request.Targets.Count) return false;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await LockFolderAssignmentsAsync(connection, tx, ct);
        if (!await FolderExistsAsync(connection, request.FolderId, tx, ct)) return false;
        foreach (var target in request.Targets.OrderBy(t => t.MethodId))
        {
            if (await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE methods SET folder_id = @FolderId, updated_at_utc = now(), updated_by = @actor,
                    library_version = library_version + 1
                WHERE method_id = @MethodId AND library_version = @ExpectedLibraryVersion AND archived_at_utc IS NULL;
                """, new { target.MethodId, target.ExpectedLibraryVersion, request.FolderId, actor }, tx, cancellationToken: ct)) != 1)
                return false;
        }
        await tx.CommitAsync(ct);
        return true;
    }

    public Task<bool> EditRevisionAsync(Guid id, EditRevisionRequest request, string? actor, CancellationToken ct) =>
        ReplaceDraftAsync(id, request.ExpectedLibraryVersion, request.ReplaceDraftVersion, request.RevisionId, actor, ct);

    public Task<bool> DiscardDraftAsync(Guid id, DiscardDraftRequest request, string? actor, CancellationToken ct) =>
        ReplaceDraftAsync(id, request.ExpectedLibraryVersion, request.ExpectedDraftVersion, null, actor, ct);

    private async Task<bool> ReplaceDraftAsync(Guid id, long version, long? expectedDraft, Guid? revision, string? actor, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        var args = new { id, version, expectedDraft, revision, actor };
        if (await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE methods SET library_version = library_version + 1, draft_version = draft_version + 1,
                updated_at_utc = now(), updated_by = @actor
            WHERE method_id = @id AND library_version = @version AND archived_at_utc IS NULL
                AND lifecycle_status IN ('draft','unlocked')
                AND (SELECT draft_version FROM method_drafts WHERE method_id = @id)
                    IS NOT DISTINCT FROM CAST(@expectedDraft AS bigint)
                AND EXISTS (SELECT FROM method_revisions WHERE method_id = @id);
            """, args, tx, cancellationToken: ct)) != 1) return false;
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM method_drafts WHERE method_id = @id", args, tx, cancellationToken: ct));
        if (revision.HasValue && await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO method_drafts (method_id, draft_version, base_revision_id, configuration, updated_by)
            SELECT m.method_id, m.draft_version, r.revision_id, r.configuration, @actor
            FROM methods m JOIN method_revisions r USING (method_id)
            WHERE m.method_id = @id AND r.revision_id = @revision;
            """, args, tx, cancellationToken: ct)) != 1) return false;
        await tx.CommitAsync(ct);
        return true;
    }

    private sealed record MethodArchiveRow(string Name, long DraftVersion, long LibraryVersion, Guid? FolderId, Guid? LatestPublishedRevisionId, DateTime? ArchivedAtUtc, bool IsReadOnly);
}
