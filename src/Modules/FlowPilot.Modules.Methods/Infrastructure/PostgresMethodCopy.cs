using Dapper;
using FlowPilot.Modules.Methods.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods
{
    private sealed record CreationDestination(Guid? FolderId, CreateWavelengthScanMethodResult? Error = null);

    private sealed record MethodSourceDraft(long DraftVersion, bool IsArchived);

    private sealed record MethodOriginSnapshot(string MethodType, string InstrumentModel, string DraftConfigurationJson);

    internal static bool IsValidFolderName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 200 &&
        name is not ("." or "..") && !name.Contains('/') && !name.Contains((char)92) && !name.Any(char.IsControl);

    private static CreationDestination InvalidDestination(string field, string code, string message) =>
        new(null, new(Issues: [new(field, code, message)]));

    private static async Task<CreationDestination> PrepareCreationAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid? folderId, CreateMethodFolderRequest? newFolder,
        MethodDraftOrigin? origin, MethodConfiguration configuration, bool allowPeakThresholdPair, CancellationToken ct)
    {
        if (newFolder is not null && folderId is not null)
            return InvalidDestination("folderId", "AmbiguousMethodDestination", "请选择现有文件夹或新建文件夹，不能同时指定。");
        if (newFolder is not null && !IsValidFolderName(newFolder.Name))
            return InvalidDestination("newFolder.name", "InvalidFolderName", "新建文件夹名称无效。");

        // Match the folder command's lock order, including deletion/reassignment: assignment
        // takes a shared hierarchy lock before a destination or source row; staging needs an
        // exclusive hierarchy writer lock because it also inserts a folder.
        if (newFolder is not null)
            await connection.ExecuteAsync(new CommandDefinition("LOCK TABLE method_folders IN SHARE ROW EXCLUSIVE MODE;", transaction: transaction, cancellationToken: ct));
        else if (folderId is not null)
            await connection.ExecuteAsync(new CommandDefinition("LOCK TABLE method_folders IN SHARE MODE;", transaction: transaction, cancellationToken: ct));
        var parent = newFolder is null ? folderId : newFolder.ParentFolderId;
        if (parent is { } destination && await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT folder_id FROM method_folders WHERE folder_id = @FolderId FOR KEY SHARE;
            """, new { FolderId = destination }, transaction, cancellationToken: ct)) is null)
            return InvalidDestination("folderId", "DestinationFolderNotFound", "目标文件夹不存在。");

        if (origin is not null)
        {
            if (origin.Operation is not ("Clone" or "SaveAs") || origin.SourceMethodId == Guid.Empty || origin.SourceDraftVersion <= 0)
                return InvalidDestination("origin", "InvalidMethodOrigin", "复制来源或来源草稿版本无效。");
            var source = await connection.QuerySingleOrDefaultAsync<MethodSourceDraft>(new CommandDefinition("""
                SELECT draft_version AS DraftVersion, archived_at_utc IS NOT NULL AS IsArchived
                FROM wavelength_scan_methods WHERE method_id = @SourceMethodId FOR SHARE;
                """, origin, transaction, cancellationToken: ct));
            if (source is null)
                return InvalidDestination("origin", "MethodOriginNotFound", "找不到来源方法。");
            if (origin.Operation == "Clone" && source.IsArchived)
                return new(null, new(Conflict: new("MethodCloneSourceArchived", "来源方法已归档。请选择其他方法后再克隆。")));
            if (origin.Operation == "Clone" && source.DraftVersion != origin.SourceDraftVersion)
                return new(null, new(Conflict: new("MethodCloneSourceChanged", $"来源方法已更新到草稿 r{source.DraftVersion}。请重新选择来源后再克隆。")));

            var snapshot = await connection.QuerySingleOrDefaultAsync<MethodOriginSnapshot>(new CommandDefinition("""
                SELECT draft_configuration->>'methodType' AS MethodType, draft_configuration->>'instrumentModel' AS InstrumentModel,
                       draft_configuration::text AS DraftConfigurationJson
                FROM wavelength_scan_method_draft_versions
                WHERE method_id = @SourceMethodId AND draft_version = @SourceDraftVersion;
                """, origin, transaction, cancellationToken: ct));
            if (snapshot is null || snapshot.MethodType != configuration.Type || snapshot.InstrumentModel != configuration.InstrumentModel)
                return InvalidDestination("origin", "InvalidMethodOriginSnapshot", "找不到对应来源草稿，或复制的方法类型和型号与来源不一致。");

            if (configuration is ScanMethodConfiguration &&
                MethodPeakThresholdPair.HasAny(Deserialize<MethodConfiguration>(snapshot.DraftConfigurationJson).Processing))
            {
                if (!allowPeakThresholdPair)
                    return InvalidDestination("origin", MethodPeakThresholdPair.ClientUnsupportedCode, MethodPeakThresholdPair.ClientUnsupportedMessage);
                if (!MethodPeakThresholdPair.HasAny(configuration.Processing))
                    return InvalidDestination("origin", "MethodPeakThresholdsCopyUnavailable",
                        "复制来源包含独立峰阈值。请先保留阈值完成复制，再在副本中删除峰表。");
            }

            if (configuration is ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration)
            {
                var current = await ReadMethodRowAsync(connection, origin.SourceMethodId, ct, transaction);
                if (configuration.SampleTemplate?.RequiresPreparationClient == true ||
                    current is not null && Deserialize<MethodConfiguration>(current.DraftConfigurationJson).SampleTemplate?.RequiresPreparationClient == true)
                    return InvalidDestination("origin", "MethodPreparedCopyUnavailable", "本版本不支持克隆或另存为包含样品制备的定量方法。");
            }
        }

        if (newFolder is null) return new(folderId);

        var createdFolder = Guid.NewGuid();
        try
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO method_folders (folder_id, parent_folder_id, name)
                VALUES (@FolderId, @ParentFolderId, @Name);
                """, new { FolderId = createdFolder, newFolder.Name, newFolder.ParentFolderId }, transaction, cancellationToken: ct));
            return new(createdFolder);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation &&
            (ex.ConstraintName is "ux_method_folders_root_name" or "ux_method_folders_sibling_name"))
        {
            return new(null, new(Conflict: new("MethodDestinationFolderConflict", "此目录下已有同名文件夹。请选择现有目录或更改新目录名称。")));
        }
    }
}
