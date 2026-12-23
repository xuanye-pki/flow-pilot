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
                SELECT 1 FROM wavelength_scan_methods WHERE method_id = @MethodId AND archived_at_utc IS NOT NULL);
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
            FROM wavelength_scan_methods WHERE method_id = @MethodId;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct));
        if (row is null)
            return new(Error: MethodLibraryError.MethodNotFound);
        if (row.ArchivedAtUtc is not null)
            return new(Error: MethodLibraryError.MethodArchived);
        if (row.IsReadOnly)
            return new(Error: MethodLibraryError.MethodReadOnly);
        var revisions = await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT revision_id FROM wavelength_scan_method_revisions WHERE method_id = @MethodId ORDER BY revision_id;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return new(Value: new(methodId, row.Name, new(row.DraftVersion, row.LibraryVersion, row.FolderId, row.LatestPublishedRevisionId), revisions.ToArray()));
    }

    public async Task<MethodLibraryResult<MethodArchiveReceipt>> ArchiveMethodAsync(
        Guid methodId, MethodArchiveVersion expected, string actor, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        await using var connection = new NpgsqlConnection(connectionString);
        var updated = await connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition("""
            UPDATE wavelength_scan_methods
            SET archived_at_utc = NOW(), archived_by = @Actor, library_version = library_version + 1
            WHERE method_id = @MethodId AND archived_at_utc IS NULL
              AND lifecycle_status IN ('draft', 'unlocked')
              AND draft_version = @DraftVersion AND library_version = @LibraryVersion
              AND folder_id IS NOT DISTINCT FROM CAST(@FolderId AS uuid)
              AND latest_published_revision_id IS NOT DISTINCT FROM CAST(@LatestPublishedRevisionId AS uuid)
            RETURNING archived_at_utc;
            """, new { MethodId = methodId, expected.DraftVersion, expected.LibraryVersion, expected.FolderId, expected.LatestPublishedRevisionId, Actor = actor }, cancellationToken: ct));
        if (updated is not null)
            return new(Value: new(methodId, ToUtcOffset(updated.Value), actor));

        var current = await GetArchiveSourceAsync(methodId, ct);
        return new(Error: current.Error ?? MethodLibraryError.MethodArchiveVersionChanged);
    }

    private sealed record MethodArchiveRow(string Name, long DraftVersion, long LibraryVersion, Guid? FolderId, Guid? LatestPublishedRevisionId, DateTime? ArchivedAtUtc, bool IsReadOnly);
}
