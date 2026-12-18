using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed class PostgresWavelengthScanMethods(string connectionString) : IWavelengthScanMethods
{
    private const string MethodColumns = """
        method_id AS MethodId,
        method_code AS MethodCode,
        name AS Name,
        description AS Description,
        acquisition_type AS AcquisitionType,
        method_type AS MethodType,
        draft_version AS DraftVersion,
        draft_parameters::text AS DraftParametersJson,
        latest_published_revision_id AS LatestPublishedRevisionId,
        latest_published_revision_number AS LatestPublishedRevisionNumber,
        latest_published_draft_version AS LatestPublishedDraftVersion,
        latest_published_at_utc AS LatestPublishedAtUtc,
        created_at_utc AS CreatedAtUtc,
        updated_at_utc AS UpdatedAtUtc,
        folder_id AS FolderId,
        updated_by AS UpdatedBy
        """;

    private const string RevisionSummaryColumns = """
        revision_id AS RevisionId,
        method_id AS MethodId,
        method_code AS MethodCode,
        method_name AS MethodName,
        acquisition_type AS AcquisitionType,
        method_type AS MethodType,
        revision_number AS RevisionNumber,
        draft_version AS DraftVersion,
        parameters::text AS ParametersJson,
        effective_lamp_switch_wavelength_nm AS EffectiveLampSwitchWavelengthNm,
        expected_point_count AS ExpectedPointCount,
        published_at_utc AS PublishedAtUtc
        """;

    private const string RevisionFullColumns = """
        revision_id AS RevisionId,
        method_id AS MethodId,
        method_code AS MethodCode,
        method_name AS MethodName,
        method_description AS MethodDescription,
        acquisition_type AS AcquisitionType,
        method_type AS MethodType,
        revision_number AS RevisionNumber,
        draft_version AS DraftVersion,
        parameters::text AS ParametersJson,
        effective_lamp_switch_wavelength_nm AS EffectiveLampSwitchWavelengthNm,
        expected_point_count AS ExpectedPointCount,
        semantic_digest AS SemanticDigest,
        published_at_utc AS PublishedAtUtc
        """;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private const string FolderColumns = "folder_id AS FolderId, parent_folder_id AS ParentFolderId, name AS Name";

    public async Task<IReadOnlyList<MethodFolderSummary>> ListFoldersAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var folders = await connection.QueryAsync<MethodFolderSummary>(new CommandDefinition($"""
            SELECT {FolderColumns} FROM method_folders ORDER BY lower(name), folder_id;
            """, cancellationToken: ct));
        return folders.ToArray();
    }

    public Task<MethodLibraryResult<MethodFolderSummary>> CreateFolderAsync(CreateMethodFolderRequest request, CancellationToken ct = default) =>
        WriteFolderAsync(null, request.Name, request.ParentFolderId, changeParent: true, ct);

    public Task<MethodLibraryResult<MethodFolderSummary>> RenameFolderAsync(Guid folderId, RenameMethodFolderRequest request, CancellationToken ct = default) =>
        WriteFolderAsync(folderId, request.Name, null, changeParent: false, ct);

    public Task<MethodLibraryResult<MethodFolderSummary>> MoveFolderAsync(Guid folderId, MoveMethodFolderRequest request, CancellationToken ct = default) =>
        WriteFolderAsync(folderId, null, request.ParentFolderId, changeParent: true, ct);

    private async Task<MethodLibraryResult<MethodFolderSummary>> WriteFolderAsync(
        Guid? folderId, string? name, Guid? parentId, bool changeParent, CancellationToken ct)
    {
        var move = folderId.HasValue && changeParent;
        var normalizedName = name?.Trim();
        if (!move && (string.IsNullOrWhiteSpace(normalizedName) || normalizedName.Length > 200 ||
            normalizedName is "." or ".." || normalizedName.Contains('/') || normalizedName.Contains('\\') || normalizedName.Any(char.IsControl)))
        {
            return new(Error: MethodLibraryError.InvalidFolderName);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // Serialize hierarchy writes: independent moves can otherwise form a cycle.
        await connection.ExecuteAsync(new CommandDefinition("LOCK TABLE method_folders IN SHARE ROW EXCLUSIVE MODE;", transaction: transaction, cancellationToken: ct));

        MethodFolderSummary? existing = null;
        if (folderId is { } key)
        {
            existing = await connection.QuerySingleOrDefaultAsync<MethodFolderSummary>(new CommandDefinition($"""
                SELECT {FolderColumns} FROM method_folders WHERE folder_id = @FolderId;
                """, new { FolderId = key }, transaction, cancellationToken: ct));
            if (existing is null)
            {
                return new(Error: MethodLibraryError.FolderNotFound);
            }
        }

        if (changeParent && !await FolderExistsAsync(connection, parentId, transaction, ct))
        {
            return new(Error: MethodLibraryError.DestinationFolderNotFound);
        }

        if (move && parentId == existing!.ParentFolderId)
        {
            return new(Error: MethodLibraryError.FolderUnchanged);
        }

        if (move && parentId is { } proposedParent && await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            WITH RECURSIVE descendants(folder_id) AS (
                SELECT folder_id FROM method_folders WHERE folder_id = @FolderId
                UNION
                SELECT f.folder_id FROM method_folders f JOIN descendants d ON f.parent_folder_id = d.folder_id
            )
            SELECT EXISTS (SELECT 1 FROM descendants WHERE folder_id = @ParentId);
            """, new { FolderId = folderId, ParentId = proposedParent }, transaction, cancellationToken: ct)))
        {
            return new(Error: MethodLibraryError.InvalidFolderMove);
        }

        try
        {
            var command = existing is null
                ? $"INSERT INTO method_folders (folder_id, parent_folder_id, name) VALUES (@FolderId, @ParentId, @Name) RETURNING {FolderColumns};"
                : move
                    ? $"UPDATE method_folders SET parent_folder_id = @ParentId WHERE folder_id = @FolderId RETURNING {FolderColumns};"
                    : $"UPDATE method_folders SET name = @Name WHERE folder_id = @FolderId RETURNING {FolderColumns};";
            var saved = await connection.QuerySingleAsync<MethodFolderSummary>(new CommandDefinition(command, new
            {
                FolderId = folderId ?? Guid.NewGuid(), ParentId = parentId, Name = normalizedName,
            }, transaction, cancellationToken: ct));
            await transaction.CommitAsync(ct);
            return new(Value: saved);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation &&
            (ex.ConstraintName is "ux_method_folders_root_name" or "ux_method_folders_sibling_name"))
        {
            return new(Error: MethodLibraryError.FolderNameConflict);
        }
    }

    public async Task<MethodLibraryResult<WavelengthScanMethodSummary>> MoveMethodAsync(
        Guid methodId, MoveMethodRequest request, CancellationToken ct = default, string? updatedBy = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        if (!await FolderExistsAsync(connection, request.FolderId, null, ct))
        {
            return new(Error: MethodLibraryError.DestinationFolderNotFound);
        }

        var updated = await connection.QuerySingleOrDefaultAsync<MethodRow>(new CommandDefinition($"""
            UPDATE wavelength_scan_methods
            SET folder_id = @FolderId, updated_at_utc = NOW(), updated_by = @UpdatedBy
            WHERE method_id = @MethodId AND folder_id IS DISTINCT FROM @FolderId
            RETURNING {MethodColumns};
            """, new { MethodId = methodId, request.FolderId, UpdatedBy = updatedBy }, cancellationToken: ct));
        if (updated is not null)
        {
            return new(Value: ToSummary(updated));
        }

        var exists = await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM wavelength_scan_methods WHERE method_id = @MethodId);
            """, new { MethodId = methodId }, cancellationToken: ct));
        return new(Error: exists ? MethodLibraryError.FolderUnchanged : MethodLibraryError.MethodNotFound);
    }

    private static async Task<bool> FolderExistsAsync(NpgsqlConnection connection, Guid? folderId, NpgsqlTransaction? transaction, CancellationToken ct) =>
        folderId is null || await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM method_folders WHERE folder_id = @FolderId);
            """, new { FolderId = folderId }, transaction, cancellationToken: ct));

    public Lambda35PeakCapabilities GetLambda35PeakCapabilities() => MpWavelengthScanMethodRules.Capabilities;

    public MethodValidationResult ValidateDraft(ValidateWavelengthScanMethodRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return MpWavelengthScanMethodRules.ValidateForPublish(request.Name, request.Description, request.Parameters);
    }

    public bool TryResolveSlitPositionIndex(double slitBandwidthNm, out int positionIndex) =>
        MpWavelengthScanMethodRules.TryResolveSlitPositionIndex(slitBandwidthNm, out positionIndex);

    public async Task<IReadOnlyList<WavelengthScanMethodSummary>> ListAsync(string? query = null, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var trimmedQuery = query?.Trim();
        IEnumerable<MethodRow> rows;

        if (string.IsNullOrEmpty(trimmedQuery))
        {
            rows = await connection.QueryAsync<MethodRow>(new CommandDefinition($"""
                SELECT {MethodColumns}
                FROM wavelength_scan_methods
                ORDER BY updated_at_utc DESC, method_code ASC;
                """, cancellationToken: ct));
        }
        else
        {
            var escaped = trimmedQuery
                .Replace(@"\", @"\\", StringComparison.Ordinal)
                .Replace("%", @"\%", StringComparison.Ordinal)
                .Replace("_", @"\_", StringComparison.Ordinal);
            var pattern = $"%{escaped}%";

            rows = await connection.QueryAsync<MethodRow>(new CommandDefinition($"""
                SELECT {MethodColumns}
                FROM wavelength_scan_methods
                WHERE name ILIKE @Pattern ESCAPE '\'
                   OR method_code ILIKE @Pattern ESCAPE '\'
                ORDER BY updated_at_utc DESC, method_code ASC;
                """, new { Pattern = pattern }, cancellationToken: ct));
        }

        return rows.Select(ToSummary).ToArray();
    }

    public async Task<CreateWavelengthScanMethodResult> CreateAsync(CreateWavelengthScanMethodRequest request, CancellationToken ct = default, string? updatedBy = null)
    {
        var methodType = request.MethodType ?? WavelengthScanMethodConstants.DefaultMethodType;
        if (methodType is not (WavelengthScanMethodConstants.DefaultMethodType or "ScanningQuant" or "Timedrive" or "WavelengthQuant" or "WavelengthProgram"))
        {
            return new CreateWavelengthScanMethodResult(Issues: [new("methodType", "InvalidMethodType", "方法类型无效。")]);
        }

        var name = string.IsNullOrWhiteSpace(request.Name) ? "新建波长扫描方法" : request.Name.Trim();
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        var parameters = request.Parameters ?? MpWavelengthScanMethodRules.DefaultParameters;

        var issues = MpWavelengthScanMethodRules.CheckDraft(name, description, parameters);
        if (issues.Count > 0)
        {
            return new CreateWavelengthScanMethodResult(Issues: issues);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        if (!await FolderExistsAsync(connection, request.FolderId, transaction, ct))
        {
            return new CreateWavelengthScanMethodResult(Issues: [new("folderId", "DestinationFolderNotFound", "目标文件夹不存在。")]);
        }

        var seq = await connection.QuerySingleAsync<long>(new CommandDefinition(
            "SELECT nextval('wavelength_scan_method_code_seq');",
            transaction: transaction,
            cancellationToken: ct));

        var methodId = Guid.NewGuid();
        var methodCode = $"M-{seq:D3}";
        var row = await connection.QuerySingleAsync<MethodRow>(new CommandDefinition($"""
            INSERT INTO wavelength_scan_methods (
                method_id,
                method_code,
                acquisition_type,
                method_type,
                name,
                description,
                draft_version,
                draft_parameters,
                folder_id,
                updated_by
            )
            VALUES (
                @MethodId,
                @MethodCode,
                @AcquisitionType,
                @MethodType,
                @Name,
                @Description,
                1,
                CAST(@DraftParametersJson AS jsonb),
                @FolderId,
                @UpdatedBy
            )
            RETURNING {MethodColumns};
            """, new
        {
            MethodId = methodId,
            MethodCode = methodCode,
            AcquisitionType = WavelengthScanMethodConstants.MpAcquisitionType,
            MethodType = methodType,
            Name = name,
            Description = description,
            DraftParametersJson = JsonSerializer.Serialize(parameters, JsonOptions),
            request.FolderId,
            UpdatedBy = updatedBy,
        }, transaction: transaction, cancellationToken: ct));

        await transaction.CommitAsync(ct);
        return new CreateWavelengthScanMethodResult(Method: ToDetail(row, []));
    }

    public async Task<WavelengthScanMethodDetail?> GetMethodAsync(Guid methodId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<MethodRow>(new CommandDefinition($"""
            SELECT {MethodColumns}
            FROM wavelength_scan_methods
            WHERE method_id = @MethodId;
            """, new { MethodId = methodId }, cancellationToken: ct));

        if (row is null)
        {
            return null;
        }

        var revisions = await ListMethodRevisionSummariesAsync(connection, null, methodId, ct);
        return ToDetail(row, revisions);
    }

    public async Task<SaveWavelengthScanMethodDraftResult> SaveDraftAsync(
        Guid methodId,
        SaveWavelengthScanMethodDraftRequest request,
        CancellationToken ct = default,
        string? updatedBy = null)
    {
        var normalizedName = request.Name?.Trim() ?? string.Empty;
        var normalizedDescription = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        var issues = MpWavelengthScanMethodRules.CheckDraft(normalizedName, normalizedDescription, request.Parameters);
        if (issues.Count > 0)
        {
            return new SaveWavelengthScanMethodDraftResult(Issues: issues);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        var updated = await connection.QuerySingleOrDefaultAsync<MethodRow>(new CommandDefinition($"""
            UPDATE wavelength_scan_methods
            SET name = @Name,
                description = @Description,
                draft_version = draft_version + 1,
                draft_parameters = CAST(@DraftParametersJson AS jsonb),
                updated_at_utc = NOW(),
                updated_by = @UpdatedBy
            WHERE method_id = @MethodId
              AND draft_version = @ExpectedDraftVersion
            RETURNING {MethodColumns};
            """, new
        {
            MethodId = methodId,
            ExpectedDraftVersion = request.ExpectedDraftVersion,
            Name = normalizedName,
            Description = normalizedDescription,
            DraftParametersJson = JsonSerializer.Serialize(request.Parameters, JsonOptions),
            UpdatedBy = updatedBy,
        }, cancellationToken: ct));

        if (updated is null)
        {
            var current = await GetMethodAsync(methodId, ct);
            return current is null
                ? new SaveWavelengthScanMethodDraftResult(NotFound: true)
                : new SaveWavelengthScanMethodDraftResult(CurrentMethod: current);
        }

        var revisions = await ListMethodRevisionSummariesAsync(connection, null, methodId, ct);
        return new SaveWavelengthScanMethodDraftResult(Method: ToDetail(updated, revisions));
    }

    public async Task<MethodValidationResult?> ValidateMethodDraftAsync(
        Guid methodId,
        ValidateWavelengthScanMethodRequest? request = null,
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<MethodRow>(new CommandDefinition($"""
            SELECT {MethodColumns}
            FROM wavelength_scan_methods
            WHERE method_id = @MethodId;
            """, new { MethodId = methodId }, cancellationToken: ct));

        if (row is null)
        {
            return null;
        }

        if (request is not null)
        {
            return MpWavelengthScanMethodRules.ValidateForPublish(
                request.Name,
                request.Description,
                request.Parameters);
        }

        var draftParams = Deserialize<MpWavelengthScanParameters>(row.DraftParametersJson);
        return MpWavelengthScanMethodRules.ValidateForPublish(row.Name, row.Description, draftParams);
    }

    public async Task<PublishWavelengthScanMethodResult> PublishAsync(
        Guid methodId,
        PublishWavelengthScanMethodRequest request,
        CancellationToken ct = default,
        string? updatedBy = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        var methodRow = await connection.QuerySingleOrDefaultAsync<MethodRow>(new CommandDefinition($"""
            SELECT {MethodColumns}
            FROM wavelength_scan_methods
            WHERE method_id = @MethodId
            FOR UPDATE;
            """, new { MethodId = methodId }, transaction: transaction, cancellationToken: ct));

        if (methodRow is null)
        {
            return new PublishWavelengthScanMethodResult(NotFound: true);
        }

        if (methodRow.DraftVersion != request.ExpectedDraftVersion)
        {
            var revisions = await ListMethodRevisionSummariesAsync(connection, transaction, methodId, ct);
            var currentMethod = ToDetail(methodRow, revisions);
            await transaction.CommitAsync(ct);
            return new PublishWavelengthScanMethodResult(CurrentMethod: currentMethod);
        }

        var existingRevision = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition($"""
            SELECT {RevisionFullColumns}
            FROM wavelength_scan_method_revisions
            WHERE method_id = @MethodId
              AND draft_version = @ExpectedDraftVersion;
            """, new { MethodId = methodId, request.ExpectedDraftVersion }, transaction: transaction, cancellationToken: ct));

        if (existingRevision is not null)
        {
            await transaction.CommitAsync(ct);
            return new PublishWavelengthScanMethodResult(Revision: ToRevision(existingRevision));
        }

        var draftParams = Deserialize<MpWavelengthScanParameters>(methodRow.DraftParametersJson);
        var validation = MpWavelengthScanMethodRules.ValidateForPublish(
            methodRow.Name,
            methodRow.Description,
            draftParams);

        if (!validation.IsValid || validation.ExpectedPointCount is not { } expectedPointCount)
        {
            await transaction.CommitAsync(ct);
            return new PublishWavelengthScanMethodResult(Issues: validation.Issues);
        }

        var revisionId = Guid.NewGuid();
        var effectiveSwitch = validation.EffectiveLampSwitchWavelengthNm;
        var semanticDigest = MpWavelengthScanMethodRules.ComputeSemanticDigest(draftParams, effectiveSwitch);

        var inserted = await connection.QuerySingleAsync<RevisionRow>(new CommandDefinition($"""
            INSERT INTO wavelength_scan_method_revisions (
                revision_id,
                method_id,
                method_code,
                method_name,
                method_description,
                acquisition_type,
                method_type,
                revision_number,
                draft_version,
                parameters,
                effective_lamp_switch_wavelength_nm,
                expected_point_count,
                semantic_digest
            )
            SELECT
                @RevisionId,
                @MethodId,
                @MethodCode,
                @MethodName,
                @MethodDescription,
                @AcquisitionType,
                @MethodType,
                COALESCE(MAX(revision_number), 0) + 1,
                @DraftVersion,
                CAST(@ParametersJson AS jsonb),
                @EffectiveSwitchNm,
                @ExpectedPointCount,
                @SemanticDigest
            FROM wavelength_scan_method_revisions
            WHERE method_id = @MethodId
            RETURNING {RevisionFullColumns};
            """, new
        {
            RevisionId = revisionId,
            MethodId = methodRow.MethodId,
            MethodCode = methodRow.MethodCode,
            MethodName = methodRow.Name,
            MethodDescription = methodRow.Description,
            AcquisitionType = methodRow.AcquisitionType,
            methodRow.MethodType,
            DraftVersion = methodRow.DraftVersion,
            ParametersJson = JsonSerializer.Serialize(draftParams, JsonOptions),
            EffectiveSwitchNm = effectiveSwitch,
            ExpectedPointCount = expectedPointCount,
            SemanticDigest = semanticDigest,
        }, transaction: transaction, cancellationToken: ct));

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE wavelength_scan_methods
            SET latest_published_revision_id = @RevisionId,
                latest_published_revision_number = @RevisionNumber,
                latest_published_draft_version = @DraftVersion,
                latest_published_at_utc = @PublishedAtUtc,
                updated_at_utc = NOW(),
                updated_by = @UpdatedBy
            WHERE method_id = @MethodId;
            """, new
        {
            MethodId = methodRow.MethodId,
            RevisionId = inserted.RevisionId,
            RevisionNumber = inserted.RevisionNumber,
            DraftVersion = inserted.DraftVersion,
            PublishedAtUtc = inserted.PublishedAtUtc,
            UpdatedBy = updatedBy,
        }, transaction: transaction, cancellationToken: ct));

        await transaction.CommitAsync(ct);
        return new PublishWavelengthScanMethodResult(Revision: ToRevision(inserted));
    }

    public async Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListPublishedRevisionsAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<RevisionSummaryRow>(new CommandDefinition($"""
            SELECT {RevisionSummaryColumns}
            FROM wavelength_scan_method_revisions
            ORDER BY published_at_utc DESC, revision_number DESC;
            """, cancellationToken: ct));
        return rows.Select(ToRevisionSummary).ToArray();
    }

    public async Task<WavelengthScanMethodRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition($"""
            SELECT {RevisionFullColumns}
            FROM wavelength_scan_method_revisions
            WHERE revision_id = @RevisionId;
            """, new { RevisionId = revisionId }, cancellationToken: ct));
        return row is null ? null : ToRevision(row);
    }

    private static async Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListMethodRevisionSummariesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        Guid methodId,
        CancellationToken ct)
    {
        var rows = await connection.QueryAsync<RevisionSummaryRow>(new CommandDefinition($"""
            SELECT {RevisionSummaryColumns}
            FROM wavelength_scan_method_revisions
            WHERE method_id = @MethodId
            ORDER BY revision_number DESC;
            """, new { MethodId = methodId }, transaction: transaction, cancellationToken: ct));
        return rows.Select(ToRevisionSummary).ToArray();
    }

    private static WavelengthScanMethodSummary ToSummary(MethodRow row) =>
        new(
            MethodId: row.MethodId,
            MethodCode: row.MethodCode,
            Name: row.Name,
            Description: row.Description,
            AcquisitionType: row.AcquisitionType,
            DraftVersion: row.DraftVersion,
            LatestPublishedRevisionNumber: row.LatestPublishedRevisionNumber,
            LatestPublishedRevisionId: row.LatestPublishedRevisionId,
            LatestPublishedAtUtc: row.LatestPublishedAtUtc is { } dt ? ToUtcOffset(dt) : null,
            HasUnpublishedChanges: row.LatestPublishedRevisionId is null || row.LatestPublishedDraftVersion != row.DraftVersion,
            UpdatedAtUtc: ToUtcOffset(row.UpdatedAtUtc),
            MethodType: row.MethodType,
            FolderId: row.FolderId,
            UpdatedBy: row.UpdatedBy);

    private static WavelengthScanMethodDetail ToDetail(
        MethodRow row,
        IReadOnlyList<WavelengthScanMethodRevisionSummary> revisions)
    {
        var parameters = Deserialize<MpWavelengthScanParameters>(row.DraftParametersJson);
        var latestSummary = revisions.FirstOrDefault();
        return new WavelengthScanMethodDetail(
            MethodId: row.MethodId,
            MethodCode: row.MethodCode,
            Name: row.Name,
            Description: row.Description,
            AcquisitionType: row.AcquisitionType,
            DraftVersion: row.DraftVersion,
            DraftParameters: parameters,
            EffectiveLampSwitchWavelengthNm: MpWavelengthScanMethodRules.ResolveEffectiveLampSwitchWavelengthNm(parameters),
            HasUnpublishedChanges: row.LatestPublishedRevisionId is null || row.LatestPublishedDraftVersion != row.DraftVersion,
            LatestPublishedRevision: latestSummary,
            Revisions: revisions,
            CreatedAtUtc: ToUtcOffset(row.CreatedAtUtc),
            UpdatedAtUtc: ToUtcOffset(row.UpdatedAtUtc),
            MethodType: row.MethodType,
            FolderId: row.FolderId,
            UpdatedBy: row.UpdatedBy);
    }

    private static WavelengthScanMethodRevisionSummary ToRevisionSummary(RevisionSummaryRow row)
    {
        var parameters = Deserialize<MpWavelengthScanParameters>(row.ParametersJson);
        return new(
            RevisionId: row.RevisionId,
            MethodId: row.MethodId,
            MethodCode: row.MethodCode,
            MethodName: row.MethodName,
            AcquisitionType: row.AcquisitionType,
            RevisionNumber: row.RevisionNumber,
            DraftVersion: row.DraftVersion,
            Parameters: parameters,
            EffectiveLampSwitchWavelengthNm: row.EffectiveLampSwitchWavelengthNm,
            ExpectedPointCount: row.ExpectedPointCount,
            ScanSpeedNmPerMin: MpWavelengthScanMethodRules.ResolveSpeedNmPerMin(parameters.ScanSpeedCode),
            ResultUnit: MpWavelengthScanMethodRules.ResolveResultUnit(parameters.MeasurementMode),
            PublishedAtUtc: ToUtcOffset(row.PublishedAtUtc),
            MethodType: row.MethodType);
    }

    private static WavelengthScanMethodRevision ToRevision(RevisionRow row)
    {
        var parameters = Deserialize<MpWavelengthScanParameters>(row.ParametersJson);
        return new(
            RevisionId: row.RevisionId,
            MethodId: row.MethodId,
            MethodCode: row.MethodCode,
            MethodName: row.MethodName,
            MethodDescription: row.MethodDescription,
            AcquisitionType: row.AcquisitionType,
            RevisionNumber: row.RevisionNumber,
            DraftVersion: row.DraftVersion,
            Parameters: parameters,
            EffectiveLampSwitchWavelengthNm: row.EffectiveLampSwitchWavelengthNm,
            ExpectedPointCount: row.ExpectedPointCount,
            ScanSpeedNmPerMin: MpWavelengthScanMethodRules.ResolveSpeedNmPerMin(parameters.ScanSpeedCode),
            ResultUnit: MpWavelengthScanMethodRules.ResolveResultUnit(parameters.MeasurementMode),
            SemanticDigest: row.SemanticDigest,
            PublishedAtUtc: ToUtcOffset(row.PublishedAtUtc),
            MethodType: row.MethodType);
    }

    private static DateTimeOffset ToUtcOffset(DateTime dt) =>
        new(DateTime.SpecifyKind(dt, DateTimeKind.Utc));

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, JsonOptions) ?? throw new InvalidDataException($"Missing stored {typeof(T).Name}.");

    private sealed class MethodRow
    {
        public Guid MethodId { get; init; }
        public string MethodCode { get; init; } = "";
        public string Name { get; init; } = "";
        public string? Description { get; init; }
        public string AcquisitionType { get; init; } = "";
        public string MethodType { get; init; } = "";
        public long DraftVersion { get; init; }
        public string DraftParametersJson { get; init; } = "";
        public Guid? LatestPublishedRevisionId { get; init; }
        public int? LatestPublishedRevisionNumber { get; init; }
        public long? LatestPublishedDraftVersion { get; init; }
        public DateTime? LatestPublishedAtUtc { get; init; }
        public DateTime CreatedAtUtc { get; init; }
        public DateTime UpdatedAtUtc { get; init; }
        public Guid? FolderId { get; init; }
        public string? UpdatedBy { get; init; }
    }

    private sealed class RevisionSummaryRow
    {
        public Guid RevisionId { get; init; }
        public Guid MethodId { get; init; }
        public string MethodCode { get; init; } = "";
        public string MethodName { get; init; } = "";
        public string AcquisitionType { get; init; } = "";
        public string MethodType { get; init; } = "";
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public string ParametersJson { get; init; } = "";
        public int? EffectiveLampSwitchWavelengthNm { get; init; }
        public int ExpectedPointCount { get; init; }
        public DateTime PublishedAtUtc { get; init; }
    }

    private sealed class RevisionRow
    {
        public Guid RevisionId { get; init; }
        public Guid MethodId { get; init; }
        public string MethodCode { get; init; } = "";
        public string MethodName { get; init; } = "";
        public string? MethodDescription { get; init; }
        public string AcquisitionType { get; init; } = "";
        public string MethodType { get; init; } = "";
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public string ParametersJson { get; init; } = "";
        public int? EffectiveLampSwitchWavelengthNm { get; init; }
        public int ExpectedPointCount { get; init; }
        public string SemanticDigest { get; init; } = "";
        public DateTime PublishedAtUtc { get; init; }
    }
}
