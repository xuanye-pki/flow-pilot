using Dapper;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure.Persistence;

internal sealed class PostgresMethodFolderRepository(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction) : IMethodFolderRepository
{
    public Task LockHierarchyExclusiveAsync(CancellationToken ct = default) =>
        connection.ExecuteAsync(new CommandDefinition(
            "LOCK TABLE method_folders IN SHARE ROW EXCLUSIVE MODE;",
            transaction: transaction,
            cancellationToken: ct));

    // Wait before validating a folder or locking a method row. A delete takes the conflicting
    // hierarchy lock to preview, reassign and remove a whole branch without concurrent inserts.
    public Task LockAssignmentsSharedAsync(CancellationToken ct = default) =>
        connection.ExecuteAsync(new CommandDefinition(
            "LOCK TABLE method_folders IN SHARE MODE;",
            transaction: transaction,
            cancellationToken: ct));

    public Task<MethodFolderSummary?> GetByIdAsync(Guid folderId, CancellationToken ct = default) =>
        connection.QuerySingleOrDefaultAsync<MethodFolderSummary>(new CommandDefinition($"""
            SELECT {MethodRowMappings.FolderColumns} FROM method_folders WHERE folder_id = @FolderId;
            """, new { FolderId = folderId }, transaction, cancellationToken: ct));

    public async Task<bool> ExistsAsync(Guid? folderId, CancellationToken ct = default) =>
        folderId is null || await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM method_folders WHERE folder_id = @FolderId);
            """, new { FolderId = folderId }, transaction, cancellationToken: ct)).ConfigureAwait(false);

    public async Task<bool> ExistsForKeyShareAsync(Guid folderId, CancellationToken ct = default)
    {
        var found = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT folder_id FROM method_folders WHERE folder_id = @FolderId FOR KEY SHARE;
            """, new { FolderId = folderId }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        return found is not null;
    }

    public Task<bool> IsDescendantAsync(Guid folderId, Guid candidateParentId, CancellationToken ct = default) =>
        connection.QuerySingleAsync<bool>(new CommandDefinition(MethodRowMappings.FolderSubtree + "\n" + """
            SELECT EXISTS (SELECT 1 FROM descendants WHERE folder_id = @ParentId);
            """, new { FolderId = folderId, ParentId = candidateParentId }, transaction, cancellationToken: ct));

    public async Task<MethodFolderDeleteImpact> ReadDeleteImpactAsync(Guid folderId, CancellationToken ct = default)
    {
        await using var command = new NpgsqlCommand(MethodRowMappings.FolderSubtree + "\n" + """
            SELECT ARRAY(SELECT folder_id FROM descendants ORDER BY folder_id),
                   ARRAY(SELECT m.method_id FROM method_heads m
                         JOIN descendants d ON m.folder_id = d.folder_id ORDER BY m.method_id);
            """, connection, transaction);
        command.Parameters.AddWithValue("FolderId", folderId);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return new(reader.GetFieldValue<Guid[]>(0), reader.GetFieldValue<Guid[]>(1));
    }

    public Task<MethodFolderWriteOutcome> InsertAsync(
        Guid folderId,
        Guid? parentFolderId,
        string name,
        CancellationToken ct = default) =>
        ExecuteFolderWriteAsync(
            $"INSERT INTO method_folders (folder_id, parent_folder_id, name) VALUES (@FolderId, @ParentId, @Name) RETURNING {MethodRowMappings.FolderColumns};",
            new { FolderId = folderId, ParentId = parentFolderId, Name = name },
            ct);

    public Task<MethodFolderWriteOutcome> RenameAsync(
        Guid folderId,
        string name,
        CancellationToken ct = default) =>
        ExecuteFolderWriteAsync(
            $"UPDATE method_folders SET name = @Name, library_version = library_version + 1 WHERE folder_id = @FolderId RETURNING {MethodRowMappings.FolderColumns};",
            new { FolderId = folderId, Name = name },
            ct);

    public Task<MethodFolderWriteOutcome> MoveAsync(
        Guid folderId,
        Guid? parentFolderId,
        CancellationToken ct = default) =>
        ExecuteFolderWriteAsync(
            $"UPDATE method_folders SET parent_folder_id = @ParentId, library_version = library_version + 1 WHERE folder_id = @FolderId RETURNING {MethodRowMappings.FolderColumns};",
            new { FolderId = folderId, ParentId = parentFolderId },
            ct);

    public Task DeleteByIdsAsync(Guid[] folderIds, CancellationToken ct = default) =>
        connection.ExecuteAsync(new CommandDefinition("""
            DELETE FROM method_folders WHERE folder_id = ANY(@FolderIds);
            """, new { FolderIds = folderIds }, transaction, cancellationToken: ct));

    private async Task<MethodFolderWriteOutcome> ExecuteFolderWriteAsync(string sql, object args, CancellationToken ct)
    {
        try
        {
            var saved = await connection.QuerySingleAsync<MethodFolderSummary>(new CommandDefinition(
                sql, args, transaction, cancellationToken: ct)).ConfigureAwait(false);
            return new(Folder: saved);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation &&
            ex.ConstraintName == "uq_folder_sibling_name")
        {
            return new(NameConflict: true);
        }
    }
}
