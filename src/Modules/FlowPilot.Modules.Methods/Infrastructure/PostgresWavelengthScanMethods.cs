using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods(string connectionString) : IWavelengthScanMethods
{
    private const string MethodColumns = """
        method_id AS MethodId,
        method_code AS MethodCode,
        name AS Name,
        description AS Description,
        acquisition_type AS AcquisitionType,
        method_type AS MethodType,
        draft_version AS DraftVersion,
        library_version AS LibraryVersion,
        lifecycle_status AS LifecycleStatus,
        method_version AS MethodVersion,
        draft_configuration::text AS DraftConfigurationJson,
        has_draft AS HasDraft,
        latest_published_revision_id AS LatestPublishedRevisionId,
        latest_published_revision_number AS LatestPublishedRevisionNumber,
        latest_published_draft_version AS LatestPublishedDraftVersion,
        latest_published_at_utc AS LatestPublishedAtUtc,
        created_at_utc AS CreatedAtUtc,
        updated_at_utc AS UpdatedAtUtc,
        folder_id AS FolderId,
        updated_by AS UpdatedBy,
        copied_from_method_id AS CopiedFromMethodId,
        copied_from_draft_version AS CopiedFromDraftVersion,
        copy_operation AS CopyOperation,
        archived_at_utc AS ArchivedAtUtc
        """;

    private const string RevisionSummaryColumns = """
        revision_id AS RevisionId,
        method_id AS MethodId,
        method_id::text AS MethodCode,
        method_name AS MethodName,
        acquisition_type AS AcquisitionType,
        method_type AS MethodType,
        revision_number AS RevisionNumber,
        draft_version AS DraftVersion,
        (configuration || jsonb_build_object('instrumentModel', instrument_model))::text AS ConfigurationJson,
        base_revision_id AS BaseRevisionId,
        parameters::text AS ParametersJson,
        effective_lamp_switch_wavelength_nm AS EffectiveLampSwitchWavelengthNm,
        expected_point_count AS ExpectedPointCount,
        publication::text AS PublicationJson,
        published_at_utc AS PublishedAtUtc,
        EXISTS (
            SELECT 1 FROM method_heads m
            WHERE m.method_id = method_revisions.method_id AND m.archived_at_utc IS NOT NULL
        ) AS IsArchived
        """;

    private const string RevisionFullColumns = """
        revision_id AS RevisionId,
        method_id AS MethodId,
        method_id::text AS MethodCode,
        method_name AS MethodName,
        method_description AS MethodDescription,
        acquisition_type AS AcquisitionType,
        method_type AS MethodType,
        revision_number AS RevisionNumber,
        draft_version AS DraftVersion,
        (configuration || jsonb_build_object('instrumentModel', instrument_model))::text AS ConfigurationJson,
        base_revision_id AS BaseRevisionId,
        parameters::text AS ParametersJson,
        effective_lamp_switch_wavelength_nm AS EffectiveLampSwitchWavelengthNm,
        expected_point_count AS ExpectedPointCount,
        publication::text AS PublicationJson,
        semantic_digest AS SemanticDigest,
        published_at_utc AS PublishedAtUtc
        """;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { AllowOutOfOrderMetadataProperties = true };
    private static readonly JsonSerializerOptions ReceiptComparisonOptions = new(JsonOptions)
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private const string FolderColumns = "folder_id AS FolderId, parent_folder_id AS ParentFolderId, name AS Name, library_version AS LibraryVersion";

    private const string FolderSubtree = """
        WITH RECURSIVE descendants(folder_id) AS (
            SELECT folder_id FROM method_folders WHERE folder_id = @FolderId
            UNION
            SELECT f.folder_id FROM method_folders f JOIN descendants d ON f.parent_folder_id = d.folder_id
        )
        """;

    public async Task<IReadOnlyList<MethodFolderSummary>> ListFoldersAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var folders = await connection.QueryAsync<MethodFolderSummary>(new CommandDefinition($"""
            SELECT {FolderColumns} FROM method_folders ORDER BY lower(name), folder_id;
            """, cancellationToken: ct));
        return folders.ToArray();
    }

    public Task<MethodLibraryResult<MethodFolderSummary>> CreateFolderAsync(CreateMethodFolderRequest request, CancellationToken ct = default) =>
        WriteFolderAsync(null, request.Name, request.ParentFolderId, changeParent: true, expectedVersion: null, ct);

    public Task<MethodLibraryResult<MethodFolderSummary>> RenameFolderAsync(Guid folderId, RenameMethodFolderRequest request, CancellationToken ct = default) =>
        WriteFolderAsync(folderId, request.Name, null, changeParent: false, request.ExpectedLibraryVersion, ct);

    public Task<MethodLibraryResult<MethodFolderSummary>> MoveFolderAsync(Guid folderId, MoveMethodFolderRequest request, CancellationToken ct = default) =>
        WriteFolderAsync(folderId, null, request.ParentFolderId, changeParent: true, request.ExpectedLibraryVersion, ct);

    private async Task<MethodLibraryResult<MethodFolderSummary>> WriteFolderAsync(
        Guid? folderId, string? name, Guid? parentId, bool changeParent, long? expectedVersion, CancellationToken ct)
    {
        if (expectedVersion is <= 0)
            return new(Error: MethodLibraryError.InvalidLibraryVersion);
        var move = folderId.HasValue && changeParent;
        var normalizedName = name?.Trim();
        if (!move && !IsValidFolderName(normalizedName))
        {
            return new(Error: MethodLibraryError.InvalidFolderName);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        // Serialize hierarchy writes: independent moves can otherwise form a cycle.
        await LockFolderHierarchyAsync(connection, transaction, ct);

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
            if (existing.LibraryVersion != expectedVersion)
                return new(Current: existing);
        }

        if (changeParent && !await FolderExistsAsync(connection, parentId, transaction, ct))
        {
            return new(Error: MethodLibraryError.DestinationFolderNotFound);
        }

        if (move && parentId == existing!.ParentFolderId)
        {
            return new(Error: MethodLibraryError.FolderUnchanged);
        }

        if (move && parentId is { } proposedParent && await connection.QuerySingleAsync<bool>(new CommandDefinition(FolderSubtree + "\n" + """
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
                    ? $"UPDATE method_folders SET parent_folder_id = @ParentId, library_version = library_version + 1 WHERE folder_id = @FolderId RETURNING {FolderColumns};"
                    : $"UPDATE method_folders SET name = @Name, library_version = library_version + 1 WHERE folder_id = @FolderId RETURNING {FolderColumns};";
            var saved = await connection.QuerySingleAsync<MethodFolderSummary>(new CommandDefinition(command, new
            {
                FolderId = folderId ?? Guid.NewGuid(), ParentId = parentId, Name = normalizedName,
            }, transaction, cancellationToken: ct));
            await transaction.CommitAsync(ct);
            return new(Value: saved);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation &&
            ex.ConstraintName == "uq_folder_sibling_name")
        {
            return new(Error: MethodLibraryError.FolderNameConflict);
        }
    }

    public async Task<MethodLibraryResult<MethodFolderDeleteImpact>> GetFolderDeleteImpactAsync(Guid folderId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        var impact = await ReadFolderDeleteImpactAsync(connection, folderId, null, ct);
        return impact.FolderIds.Length == 0 ? new(Error: MethodLibraryError.FolderNotFound) : new(Value: impact);
    }

    public async Task<MethodLibraryResult<MethodFolderDeleteImpact>> DeleteFolderAsync(
        Guid folderId, DeleteMethodFolderRequest request, CancellationToken ct = default, string? updatedBy = null)
    {
        if (request.ExpectedImpact is not { FolderIds: not null, MethodIds: not null } expected ||
            !expected.FolderIds.Contains(folderId))
        {
            return new(Error: MethodLibraryError.InvalidFolderDeletePreview);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await LockFolderHierarchyAsync(connection, transaction, ct);
        var impact = await ReadFolderDeleteImpactAsync(connection, folderId, transaction, ct);
        if (impact.FolderIds.Length == 0)
            return new(Error: MethodLibraryError.FolderNotFound);
        if (request.ReassignFolderId is { } destination && impact.FolderIds.Contains(destination))
            return new(Error: MethodLibraryError.InvalidFolderMove);
        if (!await FolderExistsAsync(connection, request.ReassignFolderId, transaction, ct))
            return new(Error: MethodLibraryError.DestinationFolderNotFound);
        if (expected.FolderIds.Length != impact.FolderIds.Length || expected.MethodIds.Length != impact.MethodIds.Length ||
            !expected.FolderIds.ToHashSet().SetEquals(impact.FolderIds) || !expected.MethodIds.ToHashSet().SetEquals(impact.MethodIds))
        {
            return new(Error: MethodLibraryError.FolderDeleteImpactChanged);
        }

        if (impact.MethodIds.Length != 0 || impact.FolderIds.Length != 1 || request.ReassignFolderId is not null)
            return new(Error: MethodLibraryError.FolderDeleteImpactChanged);

        await connection.ExecuteAsync(new CommandDefinition("""
            DELETE FROM method_folders WHERE folder_id = ANY(@FolderIds);
            """, new { impact.FolderIds }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return new(Value: impact);
    }

    private static async Task<MethodFolderDeleteImpact> ReadFolderDeleteImpactAsync(
        NpgsqlConnection connection, Guid folderId, NpgsqlTransaction? transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(FolderSubtree + "\n" + """
            SELECT ARRAY(SELECT folder_id FROM descendants ORDER BY folder_id),
                   ARRAY(SELECT m.method_id FROM method_heads m
                         JOIN descendants d ON m.folder_id = d.folder_id ORDER BY m.method_id);
            """, connection, transaction);
        command.Parameters.AddWithValue("FolderId", folderId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new(reader.GetFieldValue<Guid[]>(0), reader.GetFieldValue<Guid[]>(1));
    }

    private static Task<int> LockFolderHierarchyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct) =>
        connection.ExecuteAsync(new CommandDefinition("LOCK TABLE method_folders IN SHARE ROW EXCLUSIVE MODE;", transaction: transaction, cancellationToken: ct));

    // Wait before validating a folder or locking a method row. A delete takes the conflicting
    // hierarchy lock to preview, reassign and remove a whole branch without concurrent inserts.
    private static Task<int> LockFolderAssignmentsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct) =>
        connection.ExecuteAsync(new CommandDefinition("LOCK TABLE method_folders IN SHARE MODE;", transaction: transaction, cancellationToken: ct));

    public async Task<MethodLibraryResult<WavelengthScanMethodSummary>> MoveMethodAsync(
        Guid methodId, MoveMethodRequest request, CancellationToken ct = default, string? updatedBy = null)
    {
        if (request.ExpectedLibraryVersion <= 0)
            return new(Error: MethodLibraryError.InvalidLibraryVersion);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await LockFolderAssignmentsAsync(connection, transaction, ct);

        var lockedId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT method_id FROM methods WHERE method_id = @MethodId FOR NO KEY UPDATE;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct));
        if (lockedId is null)
            return new(Error: MethodLibraryError.MethodNotFound);
        var existing = await ReadMethodRowAsync(connection, methodId, ct, transaction);
        if (existing is null)
            return new(Error: MethodLibraryError.MethodNotFound);
        if (existing.ArchivedAtUtc is not null)
            return new(Error: MethodLibraryError.MethodArchived);
        if (existing.LibraryVersion != request.ExpectedLibraryVersion)
            return new(Current: ToSummary(existing));
        if (existing.FolderId == request.FolderId)
            return new(Error: MethodLibraryError.FolderUnchanged);
        if (!await FolderExistsAsync(connection, request.FolderId, transaction, ct))
            return new(Error: MethodLibraryError.DestinationFolderNotFound);

        var updated = await connection.QuerySingleAsync<MethodRow>(new CommandDefinition($"""
            UPDATE method_heads
            SET folder_id = @FolderId, updated_at_utc = NOW(), updated_by = @UpdatedBy, library_version = library_version + 1
            WHERE method_id = @MethodId
            RETURNING {MethodColumns};
            """, new { MethodId = methodId, request.FolderId, UpdatedBy = updatedBy }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return new(Value: ToSummary(updated));
    }

    private static async Task<bool> FolderExistsAsync(NpgsqlConnection connection, Guid? folderId, NpgsqlTransaction? transaction, CancellationToken ct) =>
        folderId is null || await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM method_folders WHERE folder_id = @FolderId);
            """, new { FolderId = folderId }, transaction, cancellationToken: ct));

    public Lambda35PeakCapabilities GetLambda35PeakCapabilities() =>
        MpWavelengthScanMethodRules.Capabilities with
        {
            LinearCellChangerSlotCounts = MethodAccessoryRules.CellCounts(MethodConfigurationRules.ScanModel),
            ReferenceAutoSampler = MethodAutoSamplerRules.GetCapability(MethodConfigurationRules.ScanModel),
            ReferenceFluidics = MethodFluidicRules.GetCapability(MethodConfigurationRules.ScanModel),
            QuantDissolvedSolidPreparationVersion = 1,
            QuantDissolvedAndDilutionPreparationVersion = 1,
            QuantDissolvedSolidCloneVersion = 1,
            QuantDissolvedAndDilutionCloneVersion = 1,
            QuantPreparedSampleSaveAsVersion = 1,
            QuantPreparedCalibrationSaveAsVersion = 2,
            QuantManualConcentrationCopyVersion = 1,
            QuantManualDormantCopyVersion = 1,
            QuantManualDormantScanSampleSaveAsVersion = 1,
            QuantPreparedSampleTextEditsVersion = 1,
            QuantPreparedSampleDisplayEditsVersion = 1,
            WaveDormantBaselineEditsVersion = 1,
            WaveDormantAnalyticalEditsVersion = 1,
            QuantPreparedQuantFieldsSaveAsVersion = 3,
            QuantPreparedCompositionSaveAsVersion = 4,
            QuantPreparedStandardControlSaveAsVersion = 5,
            QuantPreparedWorkingCopySaveAsVersion = 6,
            QuantPreparedWorkingCopySettingsVersion = 1,
            QuantPreparedCalibrationAppendVersion = 1,
            QuantPreparedWaveAnalysisVersion = 1,
            QuantManualDormantAnalyteSaveAsVersion = 1,
            QuantPreparedWaveAnalysisTransitionsVersion = 1,
            QuantManualDormantSampleOpticsSaveAsVersion = 1,
        };

    public ReferenceScanProfile? GetReferenceScanProfile(string instrumentModel) =>
        ReferenceScanRules.GetProfile(instrumentModel) is { } profile
            ? profile with
            {
                LinearCellChangerSlotCounts = MethodAccessoryRules.CellCounts(instrumentModel),
                ReferenceTemperature = MethodPeltierRules.GetCapability(instrumentModel),
                ReferenceAutoSampler = MethodAutoSamplerRules.GetCapability(instrumentModel),
                ReferenceFluidics = MethodFluidicRules.GetCapability(instrumentModel),
            }
            : null;

    private static WavelengthScanMethodDetail ProjectDecimalWire(WavelengthScanMethodDetail detail)
    {
        detail = WavelengthDecimalWire.Project(detail);
        detail = TimeDriveDecimalWire.Project(detail);
        detail = ScanningQuantDecimalWire.Project(detail);
        detail = ThermalDecimalWire.Project(detail);
        detail = SipperDecimalWire.Project(detail);
        detail = AutoSamplerDecimalWire.Project(detail);
        return PeltierDecimalWire.Project(detail);
    }

    private static (MethodConfiguration Configuration, MethodValidationIssue? Issue) ReadDecimalWire(
        MethodConfiguration configuration, IReadOnlyList<MethodWavelengthDecimalText>? wavelengths,
        IReadOnlyList<MethodTimeDriveDecimalText>? timeDrive, ScanningQuantDecimalText? scanningQuant, ThermalDecimalText? thermal, SipperDecimalText? sipper, AutoSamplerDecimalText? sampler, PeltierDecimalText? peltier)
    {
        var (normalized, issue) = WavelengthDecimalWire.Read(configuration, wavelengths);
        if (issue is not null) return (normalized, issue);
        (normalized, issue) = TimeDriveDecimalWire.Read(normalized, timeDrive);
        if (issue is not null) return (normalized, issue);
        (normalized, issue) = ScanningQuantDecimalWire.Read(normalized, scanningQuant);
        if (issue is not null) return (normalized, issue);
        (normalized, issue) = ThermalDecimalWire.Read(normalized, thermal);
        if (issue is not null) return (normalized, issue);
        (normalized, issue) = SipperDecimalWire.Read(normalized, sipper);
        if (issue is not null) return (normalized, issue);
        (normalized, issue) = AutoSamplerDecimalWire.Read(normalized, sampler);
        return issue is null ? PeltierDecimalWire.Read(normalized, peltier) : (normalized, issue);
    }

    private static readonly MethodValidationIssue PeakThresholdPairClientIssue = new(
        "configuration.processing", MethodPeakThresholdPair.ClientUnsupportedCode, MethodPeakThresholdPair.ClientUnsupportedMessage);

    public MethodValidationResult ValidateDraft(ValidateMethodDraftRequest request, MethodPreparationSupport preparationSupport = MethodPreparationSupport.None, bool allowPeakThresholdPair = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Configuration is { SampleTemplate: { } template } &&
            MethodSamplePreparationRules.ClientIssue(template, preparationSupport) is { } unsupported)
            return new(false, null, null, [unsupported]);
        var (configuration, precisionIssue) = ReadDecimalWire(request.Configuration, request.WavelengthDecimalText, request.TimeDriveDecimalText, request.ScanningQuantDecimalText, request.ThermalDecimalText, request.SipperDecimalText, request.AutoSamplerDecimalText, request.PeltierDecimalText);
        if (!allowPeakThresholdPair && configuration is { } submitted && MethodPeakThresholdPair.HasAny(submitted.Processing))
            return new(false, null, null, [PeakThresholdPairClientIssue]);
        return precisionIssue is null
            ? MethodConfigurationRules.Validate(request.Name?.Trim(), request.Description?.Trim(), configuration)
            : new(false, null, null, [precisionIssue]);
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
                FROM method_heads WHERE archived_at_utc IS NULL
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
                FROM method_heads
                WHERE archived_at_utc IS NULL AND (
                    name ILIKE @Pattern ESCAPE '\' OR method_code ILIKE @Pattern ESCAPE '\'
                )
                ORDER BY updated_at_utc DESC, method_code ASC;
                """, new { Pattern = pattern }, cancellationToken: ct));
        }

        return rows.Select(ToSummary).ToArray();
    }

    public async Task<CreateWavelengthScanMethodResult> CreateAsync(CreateMethodDraftRequest request, CancellationToken ct = default, string? updatedBy = null,
        MethodVerifiedPrincipal? principal = null, MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false, int preparedCopyVersion = 0, bool manualDormantCopy = false)
    {
        if (request.Configuration is { SampleTemplate: { } template } &&
            MethodSamplePreparationRules.ClientIssue(template, preparationSupport) is { } unsupported)
            return new(Issues: [unsupported]);
        if (request.RequestId == Guid.Empty)
            return new(Issues: [new("requestId", "InvalidRequestId", "必须提供有效的保存请求标识。")]);

        var name = request.Name?.Trim() ?? string.Empty;
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        var (configuration, precisionIssue) = ReadDecimalWire(request.Configuration, request.WavelengthDecimalText, request.TimeDriveDecimalText, request.ScanningQuantDecimalText, request.ThermalDecimalText, request.SipperDecimalText, request.AutoSamplerDecimalText, request.PeltierDecimalText);
        if (precisionIssue is not null) return new(Issues: [precisionIssue]);
        if (!allowPeakThresholdPair && configuration is { } submitted && MethodPeakThresholdPair.HasAny(submitted.Processing))
            return new(Issues: [PeakThresholdPairClientIssue]);
        var origin = request.Origin;
        var quantEdits = request.PreparedQuantEdits;
        var modelEdits = request.PreparedCalibrationModelEdits;
        var settingsEdits = request.PreparedWorkingCopySettingsEdits;
        var calibrationAppends = request.PreparedCalibrationAppends;
        if (manualDormantCopy && (origin?.Operation is not ("Clone" or "SaveAs") || configuration is null ||
            !IsManualDormantCopy(configuration) || preparedCopyVersion != 0 || request.PreparedCalibrationEdits is not null ||
            quantEdits is not null || modelEdits is not null || settingsEdits is not null || calibrationAppends is not null))
            return new(Issues: [new("origin", "MethodManualDormantCopyUnavailable",
                "仅可使用独立的手工浓度复制请求保留已保存的停用制备数据。")]);
        bool EligiblePreparedCopy() => origin?.Operation == "SaveAs" && configuration is not null &&
            ClonePreparation(configuration) != MethodPreparationSupport.None;
        var allowSampleTextEdits = request.PreparedSampleTextEditsVersion == 1;
        if (request.PreparedSampleTextEditsVersion is not null &&
            (!allowSampleTextEdits || origin?.Operation != "SaveAs" ||
             !(manualDormantCopy || (preparedCopyVersion == 6 && EligiblePreparedCopy()))))
            return new(Issues: [new("preparedSampleTextEditsVersion", "MethodPreparedSampleTextEditsUnavailable",
                "当前请求不支持另存现有普通样品的文本修改。")]);
        var allowWaveDormantBaselineEdits = request.PreparedWaveDormantBaselineEditsVersion == 1;
        if (request.PreparedWaveDormantBaselineEditsVersion is not null &&
            (!allowWaveDormantBaselineEdits || !manualDormantCopy || origin?.Operation != "SaveAs" ||
             configuration is not WavelengthQuantMethodConfiguration))
            return new(Issues: [new("preparedWaveDormantBaselineEditsVersion", "MethodPreparedWaveDormantBaselineEditsUnavailable",
                "仅可在保留停用制备数据的离散波长定量工作副本另存中修改基线点引用。")]);
        var allowWaveDormantAnalyticalEdits = request.PreparedWaveDormantAnalyticalEditsVersion == 1;
        if (request.PreparedWaveDormantAnalyticalEditsVersion is not null &&
            (!allowWaveDormantAnalyticalEdits || !manualDormantCopy || origin?.Operation != "SaveAs" ||
             configuration is not WavelengthQuantMethodConfiguration))
            return new(Issues: [new("preparedWaveDormantAnalyticalEditsVersion", "MethodPreparedWaveDormantAnalyticalEditsUnavailable",
                "仅可在保留停用制备数据的离散波长定量工作副本另存中修改分析波长引用。")]);
        var allowSampleDisplayEdits = request.PreparedSampleDisplayEditsVersion == 1;
        if (request.PreparedSampleDisplayEditsVersion is not null &&
            (!allowSampleDisplayEdits || origin?.Operation != "SaveAs" ||
             !(manualDormantCopy || (preparedCopyVersion == 6 && EligiblePreparedCopy()))))
            return new(Issues: [new("preparedSampleDisplayEditsVersion", "MethodPreparedSampleDisplayEditsUnavailable",
                "仅可在兼容的定量工作副本另存中保留已应用的样品表显示设置。")]);
        if ((preparedCopyVersion == 6 || modelEdits is not null || settingsEdits is not null || calibrationAppends is not null) &&
            (preparedCopyVersion != 6 || !EligiblePreparedCopy()))
            return new(Issues: [new("configuration", "MethodPreparedWorkingCopyUnavailable",
                "仅支持通过兼容客户端另存当前已启用制备的定量工作副本。")]);
        if (preparedCopyVersion == 5 &&
            (!EligiblePreparedCopy() || quantEdits is not null || request.PreparedCalibrationEdits is not null))
            return new(Issues: [new("configuration", "MethodPreparedStandardControlCopyUnavailable",
                "此另存仅带入样品制备输入，不能同时更改校准设置、响应或定量字段。")]);
        if ((preparedCopyVersion != 6 && (preparedCopyVersion is 3 or 4) != (quantEdits is not null)) ||
            (quantEdits is not null && !EligiblePreparedCopy()))
            return new(Issues: [new("preparedQuantEdits", "MethodPreparedQuantCopyUnavailable",
                "仅支持通过兼容客户端另存已启用制备的指定定量编辑，且必须明确提交修改范围。")]);
        if (preparedCopyVersion is not (4 or 6) && quantEdits is not null && request.PreparedCalibrationEdits is not null)
            return new(Issues: [new("preparedQuantEdits", "MethodPreparedQuantEditsCombinationUnavailable",
                "暂不支持在同一次另存中同时提交定量和校准修改。")]);
        if (request.PreparedCalibrationEdits is not null &&
            (preparedCopyVersion is not (2 or 4 or 6) || !EligiblePreparedCopy()))
            return new(Issues: [new("preparedCalibrationEdits", "MethodPreparedCalibrationCopyUnavailable",
                "仅支持通过当前客户端另存已有的样品制备校准响应。")]);

        var newFolder = request.NewFolder is { } proposed ? proposed with { Name = proposed.Name?.Trim() } : null;
        // Legacy first-save receipt comparison requires the original JSON shape when no C5 options were supplied.
        object requestContent = principal is not null
            ? new { Name = name, Description = description, Configuration = configuration, request.FolderId, Origin = origin, NewFolder = newFolder }
            : origin is null && newFolder is null
            ? new { Name = name, Description = description, Configuration = configuration, request.FolderId, Actor = (string?)null }
            : new { Name = name, Description = description, Configuration = configuration, request.FolderId, Actor = (string?)null, Origin = origin, NewFolder = newFolder };
        if (request.PreparedCalibrationEdits is { } explicitEdits)
            requestContent = new { Draft = requestContent, PreparedCalibrationEdits = explicitEdits };
        if (quantEdits is not null)
            requestContent = new { Draft = requestContent, PreparedQuantEdits = quantEdits };
        if (modelEdits is not null)
            requestContent = new { Draft = requestContent, PreparedCalibrationModelEdits = modelEdits };
        if (settingsEdits is not null)
            requestContent = new { Draft = requestContent, PreparedWorkingCopySettingsEdits = settingsEdits };
        if (calibrationAppends is not null)
            requestContent = new { Draft = requestContent, PreparedCalibrationAppends = calibrationAppends };
        // Later opt-ins must not match an older receipt with one intent removed.
        if (preparedCopyVersion is 4 or 5 or 6)
            requestContent = new { Draft = requestContent, PreparedSaveAsVersion = preparedCopyVersion };
        if (manualDormantCopy)
            requestContent = new { Draft = requestContent, ManualDormantCopyVersion = 1 };
        if (allowSampleTextEdits)
            requestContent = new { Draft = requestContent, PreparedSampleTextEditsVersion = 1 };
        if (allowSampleDisplayEdits)
            requestContent = new { Draft = requestContent, PreparedSampleDisplayEditsVersion = 1 };
        if (allowWaveDormantBaselineEdits)
            requestContent = new { Draft = requestContent, PreparedWaveDormantBaselineEditsVersion = 1 };
        if (allowWaveDormantAnalyticalEdits)
            requestContent = new { Draft = requestContent, PreparedWaveDormantAnalyticalEditsVersion = 1 };
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        // Serialize concurrent first saves for this key, including the comparison of the original input.
        await connection.ExecuteAsync(new CommandDefinition("""
            SELECT pg_advisory_xact_lock(hashtextextended('methods.create:' || CAST(@RequestId AS text), 0));
            """, new { request.RequestId }, transaction, cancellationToken: ct));

        var replay = await ReadCreationReceiptAsync(connection, transaction, request.RequestId, principal, ct);
        var candidate = principal is not null || replay is not null
            ? JsonSerializer.SerializeToElement(requestContent, ReceiptComparisonOptions) : default;
        var requestDigest = principal is null ? null : CommandDigest(candidate);
        if (replay is not null)
        {
            // Compare without casting unvalidated payload to JSONB, including legacy pre-upgrade receipts.
            if (requestDigest is not null && !requestDigest.AsSpan().SequenceEqual(replay.Digest) ||
                !JsonElement.DeepEquals(Deserialize<JsonElement>(replay.RequestJson), candidate))
                return new(RequestConflict: true);

            var original = Deserialize<WavelengthScanMethodDetail>(replay.ResponseJson);
            await transaction.CommitAsync(ct);
            return new(Method: ProjectDecimalWire(original));
        }

        // Never take an old receipt as evidence for a guessed issuer, or repeat a verified
        // operation in the legacy lane after authentication was lost.
        if (await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM method_create_receipts
                WHERE create_request_id = @RequestId AND (
                    (create_issuer IS NULL) <> @Legacy
                    OR (create_issuer IS NULL AND create_request->>'actor' IS NOT NULL)
                ));
            """, new { request.RequestId, Legacy = principal is null }, transaction, cancellationToken: ct)))
            return new(RequestConflict: true);

        if (request.InstrumentTier != "mid-range")
            return new(Issues: [new("instrumentTier", "InvalidInstrumentTier", "仪器档次与型号不匹配。")]);
        var validation = MethodConfigurationRules.Validate(name, description, configuration, draftOnly: true);
        if (!validation.IsValid)
            return new(Issues: validation.Issues);

        // Legacy producers may omit exact numeric companions on ordinary saves. This
        // protected copy operations require all of the same typed optical values to be proven.
        var preparedCopyPrecision = configuration switch
        {
            ScanningQuantMethodConfiguration => request.ScanningQuantDecimalText is not null,
            WavelengthQuantMethodConfiguration discrete => request.WavelengthDecimalText?.Count == discrete.Wavelengths.Count,
            _ => false,
        };
        var destination = await PrepareCreationAsync(connection, transaction, request.FolderId, newFolder, origin,
            configuration, preparationSupport, allowPeakThresholdPair, preparedCopyVersion, preparedCopyPrecision,
            request.PreparedCalibrationEdits, quantEdits, modelEdits, settingsEdits, calibrationAppends, manualDormantCopy, allowSampleTextEdits, allowSampleDisplayEdits, allowWaveDormantBaselineEdits, allowWaveDormantAnalyticalEdits, ct);
        if (destination.Error is { } error) return error;
        configuration = destination.ExactSource ?? configuration;

        var id = Guid.NewGuid();
        var timestamp = await connection.QuerySingleAsync<DateTime>(new CommandDefinition(
            "SELECT now()", transaction: transaction, cancellationToken: ct));
        var row = new MethodRow
        {
            MethodId = id,
            MethodCode = id.ToString(),
            HasDraft = true,
            Name = name,
            Description = description,
            AcquisitionType = MethodConfigurationRules.IsExecutableScan(configuration) ? WavelengthScanMethodConstants.MpAcquisitionType : null,
            MethodType = configuration.Type,
            DraftVersion = 1,
            LibraryVersion = 1,
            DraftConfigurationJson = JsonSerializer.Serialize(configuration, JsonOptions),
            CreatedAtUtc = timestamp,
            UpdatedAtUtc = timestamp,
            FolderId = destination.FolderId,
            UpdatedBy = updatedBy,
            CopiedFromMethodId = origin?.SourceMethodId,
            CopiedFromDraftVersion = origin?.SourceDraftVersion,
            CopyOperation = origin?.Operation,
        };
        var originalResponse = ToDetail(row, [], projectDecimalText: false);
        var created = await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO methods (method_id, instrument_model, acquisition_type, method_type, name, description,
                created_at_utc, updated_at_utc, folder_id, updated_by, copied_from_method_id, copied_from_draft_version, copy_operation,
                source_revision_id)
            VALUES (@MethodId, @InstrumentModel, @AcquisitionType, @MethodType, @Name, @Description,
                @CreatedAtUtc, @UpdatedAtUtc, @FolderId, @UpdatedBy, @CopiedFromMethodId, @CopiedFromDraftVersion, @CopyOperation,
                (SELECT revision_id FROM method_revisions WHERE method_id = @CopiedFromMethodId AND draft_version = @CopiedFromDraftVersion))
            ON CONFLICT DO NOTHING;
            """, new
        {
            row.MethodId, configuration.InstrumentModel, row.AcquisitionType, row.MethodType, row.Name, row.Description,
            row.CreatedAtUtc, row.UpdatedAtUtc, row.FolderId, row.UpdatedBy, Issuer = principal?.Issuer, Subject = principal?.Subject, Digest = requestDigest,
            row.CopiedFromMethodId, row.CopiedFromDraftVersion, row.CopyOperation,
        }, transaction: transaction, cancellationToken: ct));

        if (created != 1)
            return new(Conflict: new("MethodNameConflict", "目录中已有同名方法。"));
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO method_create_receipts (create_request_id, create_request, create_response, create_issuer, create_subject, create_request_digest)
            VALUES (@RequestId, CAST(@RequestJson AS jsonb), CAST(@ResponseJson AS jsonb), @Issuer, @Subject, @Digest);
            """, new
        {
            request.RequestId, RequestJson = JsonSerializer.Serialize(requestContent, JsonOptions),
            ResponseJson = JsonSerializer.Serialize(originalResponse, JsonOptions),
            Issuer = principal?.Issuer, Subject = principal?.Subject, Digest = requestDigest,
        }, transaction, cancellationToken: ct));
        await WriteDraftAsync(connection, transaction, row, ct);
        await transaction.CommitAsync(ct);
        return new(Method: ProjectDecimalWire(originalResponse));
    }

    public async Task<WavelengthScanMethodDetail?> GetMethodAsync(Guid methodId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return await ReadMethodAsync(connection, methodId, ct);
    }

    private static Task<MethodRow?> ReadMethodRowAsync(NpgsqlConnection connection, Guid methodId, CancellationToken ct,
        NpgsqlTransaction? transaction = null) =>
        connection.QuerySingleOrDefaultAsync<MethodRow>(new CommandDefinition($"""
            SELECT {MethodColumns}
            FROM method_heads
            WHERE method_id = @MethodId;
            """, new { MethodId = methodId }, transaction: transaction, cancellationToken: ct));

    private static async Task<WavelengthScanMethodDetail?> ReadMethodAsync(NpgsqlConnection connection, Guid methodId, CancellationToken ct)
    {
        var row = await ReadMethodRowAsync(connection, methodId, ct);
        if (row is null)
        {
            return null;
        }

        var revisions = await ListMethodRevisionSummariesAsync(connection, null, methodId, ct);
        return ToDetail(row, revisions);
    }

    public async Task<SaveWavelengthScanMethodDraftResult> SaveDraftAsync(
        Guid methodId,
        SaveMethodDraftRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None, bool allowPeakThresholdPair = false)
    {
        if (request.Configuration is { SampleTemplate: { } template } &&
            MethodSamplePreparationRules.ClientIssue(template, preparationSupport) is { } unsupported)
            return new(Issues: [unsupported]);

        var normalizedName = request.Name?.Trim() ?? string.Empty;
        var normalizedDescription = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        var (configuration, precisionIssue) = ReadDecimalWire(request.Configuration, request.WavelengthDecimalText, request.TimeDriveDecimalText, request.ScanningQuantDecimalText, request.ThermalDecimalText, request.SipperDecimalText, request.AutoSamplerDecimalText, request.PeltierDecimalText);
        if (precisionIssue is not null) return new(Issues: [precisionIssue]);
        if (!allowPeakThresholdPair && configuration is { } submitted && MethodPeakThresholdPair.HasAny(submitted.Processing))
            return new(Issues: [PeakThresholdPairClientIssue]);
        var validation = MethodConfigurationRules.Validate(normalizedName, normalizedDescription, configuration, draftOnly: true);
        if (!validation.IsValid)
        {
            return new SaveWavelengthScanMethodDraftResult(Issues: validation.Issues);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        // Old clients can submit a valid whole draft missing newer fields even if their own
        // preparation marker is intact. The expected-version predicate still guards the write
        // against a concurrent opt-in after this check.
        var omittedPreparation = configuration.SampleTemplate?.PreparationMode is null;
        var checkPreparation = (configuration is ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration)
            && (omittedPreparation || preparationSupport < MethodPreparationSupport.DissolvedAndDilution);
        var checkPeakThresholdPair = configuration is ScanMethodConfiguration && !allowPeakThresholdPair;
        if (checkPreparation || checkPeakThresholdPair)
        {
            var current = await ReadMethodRowAsync(connection, methodId, ct);
            if (current is { ArchivedAtUtc: null } && current.DraftVersion == request.ExpectedDraftVersion)
            {
                var saved = Deserialize<MethodConfiguration>(current.DraftConfigurationJson);
                if (checkPeakThresholdPair && MethodPeakThresholdPair.HasAny(saved.Processing))
                    return new(Issues: [PeakThresholdPairClientIssue]);
                if (checkPreparation && saved.SampleTemplate is { RequiresPreparationClient: true } currentTemplate)
                {
                    var issue = MethodSamplePreparationRules.ClientIssue(currentTemplate, preparationSupport);
                    if (issue is not null) return new(Issues: [issue]);
                    if (omittedPreparation) return new(Issues: [MethodSamplePreparationRules.MissingMarker]);
                }
            }
        }

        await using var transaction = await connection.BeginTransactionAsync(ct);
        var updated = await connection.QuerySingleOrDefaultAsync<MethodRow>(new CommandDefinition($"""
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
            RETURNING {MethodColumns};
            """, new
        {
            MethodId = methodId,
            request.ExpectedDraftVersion, request.ExpectedLibraryVersion,
            Name = normalizedName,
            Description = normalizedDescription,
            DraftConfigurationJson = JsonSerializer.Serialize(configuration, JsonOptions),
            MethodType = configuration.Type,
            AcquisitionType = MethodConfigurationRules.IsExecutableScan(configuration)
                ? WavelengthScanMethodConstants.MpAcquisitionType : null,
            configuration.InstrumentModel,
            UpdatedBy = updatedBy,
        }, transaction: transaction, cancellationToken: ct));

        if (updated is null)
        {
            await transaction.RollbackAsync(ct);
            var current = await ReadMethodAsync(connection, methodId, ct);
            if (current is null) return new(NotFound: true);
            if (current.ArchivedAtUtc is not null) return new(Archived: true);
            if (new MethodLifecycle(current.LifecycleStatus ?? "", current.MethodVersion ?? 0).IsReadOnly)
                return new(Issues: [new("lifecycleStatus", "MethodReadOnly", "受控方法不能修改。")]);
            return current.Configuration.Type != configuration.Type ||
                current.Configuration.InstrumentModel != configuration.InstrumentModel
                ? new(Issues: [new("configuration", "MethodConfigurationIdentityMismatch", "已保存方法的仪器型号和方法类型不能更改。")])
                : new(CurrentMethod: current);
        }

        updated.DraftConfigurationJson = JsonSerializer.Serialize(configuration, JsonOptions);
        updated.HasDraft = true;
        await WriteDraftAsync(connection, transaction, updated, ct);
        var revisions = await ListMethodRevisionSummariesAsync(connection, transaction, methodId, ct);
        await transaction.CommitAsync(ct);
        return new SaveWavelengthScanMethodDraftResult(Method: ToDetail(updated, revisions));
    }

    private static Task WriteDraftAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, MethodRow row, CancellationToken ct) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO method_drafts (method_id, draft_version, configuration, updated_at_utc, updated_by, base_revision_id)
            SELECT @MethodId, @DraftVersion, CAST(@Configuration AS jsonb) - 'instrumentModel', @UpdatedAtUtc, @UpdatedBy,
                (SELECT revision_id FROM method_revisions WHERE method_id = @MethodId ORDER BY revision_number DESC LIMIT 1)
            ON CONFLICT (method_id) DO UPDATE SET draft_version = excluded.draft_version,
                configuration = excluded.configuration, updated_at_utc = excluded.updated_at_utc, updated_by = excluded.updated_by;
            """, new
        {
            row.MethodId, row.DraftVersion, row.UpdatedAtUtc, row.UpdatedBy,
            Configuration = JsonSerializer.Serialize(WithProcessing(Deserialize<MethodConfiguration>(row.DraftConfigurationJson)), JsonOptions),
        }, transaction, cancellationToken: ct));

    private static MethodConfiguration WithProcessing(MethodConfiguration configuration) =>
        configuration with { Processing = configuration.Processing ?? new([], []) };

    public async Task<MethodValidationResult?> ValidateMethodDraftAsync(
        Guid methodId,
        ValidateMethodDraftRequest? request = null,
        CancellationToken ct = default,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None, bool allowPeakThresholdPair = false)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await ReadMethodRowAsync(connection, methodId, ct);

        if (row is null)
        {
            return null;
        }

        var saved = Deserialize<MethodConfiguration>(row.DraftConfigurationJson);
        if (!allowPeakThresholdPair && MethodPeakThresholdPair.HasAny(saved.Processing))
            return new(false, null, null, [PeakThresholdPairClientIssue]);
        if (saved.SampleTemplate is { RequiresPreparationClient: true } savedTemplate)
        {
            if (MethodSamplePreparationRules.ClientIssue(savedTemplate, preparationSupport) is { } unsupported)
                return new(false, null, null, [unsupported]);
            if (request is not null && request.Configuration?.SampleTemplate?.PreparationMode is null)
                return new(false, null, null, [MethodSamplePreparationRules.MissingMarker]);
        }
        if (request is null)
            return MethodConfigurationRules.Validate(row.Name, row.Description, saved);
        if (request.Configuration?.Type != saved.Type || request.Configuration.InstrumentModel != saved.InstrumentModel)
            return new(false, null, null, [new("configuration", "MethodConfigurationIdentityMismatch", "已保存方法的仪器型号和方法类型不能更改。")]);
        return ValidateDraft(request, preparationSupport, allowPeakThresholdPair);
    }

    public async Task<PublishWavelengthScanMethodResult> PublishAsync(
        Guid methodId,
        PublishWavelengthScanMethodRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodVerifiedPrincipal? principal = null, Func<string, bool>? validateEquation = null)
    {
        if (request.RequestId == Guid.Empty || request.ExpectedDraftVersion <= 0)
            return new(Issues: [new("requestId", "InvalidPublishRequest", "发布需要有效的请求标识和草稿版本。")]);

        var actorKey = principal is not null ? VerifiedActorKey : AnonymousActorKey;
        var requestDigest = principal is null ? null : CommandDigest(JsonSerializer.SerializeToElement(
            new { methodId, request.ExpectedDraftVersion, request.ExpectedLibraryVersion }, JsonOptions));
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        // A retry may arrive after the current draft advanced. Reconcile the original command first.
        await connection.ExecuteAsync(new CommandDefinition("""
            SELECT pg_advisory_xact_lock(hashtextextended('methods.publish:' || CAST(@RequestId AS text), 0));
            """, new { request.RequestId }, transaction, cancellationToken: ct));
        var receipt = await ReadPublicationReceiptAsync(connection, transaction, request.RequestId, actorKey, principal, ct);
        if (receipt is not null)
        {
            if (receipt.ExpectedLibraryVersion != request.ExpectedLibraryVersion || receipt.MethodId != methodId || receipt.DraftVersion != request.ExpectedDraftVersion ||
                requestDigest is not null && !requestDigest.AsSpan().SequenceEqual(receipt.Digest))
                return new(RequestConflict: true);

            var original = await ReadReceiptRevisionAsync(connection, transaction, receipt.RevisionId, ct);
            await transaction.CommitAsync(ct);
            return new(Revision: original);
        }

        if (await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM method_publish_receipts
                WHERE request_id = @RequestId AND (
                    (issuer IS NULL) <> @Legacy OR (issuer IS NULL AND actor_key <> @AnonymousKey)
                ));
            """, new { request.RequestId, Legacy = principal is null, AnonymousKey = AnonymousActorKey }, transaction, cancellationToken: ct)))
            return new(RequestConflict: true);

        var lockedId = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT method_id FROM methods WHERE method_id = @MethodId FOR UPDATE;
            """, new { MethodId = methodId }, transaction: transaction, cancellationToken: ct));
        if (lockedId is null)
        {
            return new PublishWavelengthScanMethodResult(NotFound: true);
        }
        var methodRow = await ReadMethodRowAsync(connection, methodId, ct, transaction);

        if (methodRow is null)
        {
            return new PublishWavelengthScanMethodResult(NotFound: true);
        }

        if (methodRow.ArchivedAtUtc is not null) return new(Archived: true);

        if (request.ExpectedLibraryVersion is { } expected && methodRow.LibraryVersion != expected ||
            !methodRow.HasDraft || methodRow.DraftVersion != request.ExpectedDraftVersion)
        {
            var revisions = await ListMethodRevisionSummariesAsync(connection, transaction, methodId, ct);
            var currentMethod = ToDetail(methodRow, revisions);
            await transaction.CommitAsync(ct);
            return new PublishWavelengthScanMethodResult(CurrentMethod: currentMethod);
        }

        var configuration = Deserialize<MethodConfiguration>(methodRow.DraftConfigurationJson);
        var validation = MethodConfigurationRules.Validate(methodRow.Name, methodRow.Description, configuration);
        if (!validation.IsValid)
            return new(Issues: validation.Issues);

        if (configuration.Processing is { } processing &&
            processing.PreProcessChain.Concat(processing.PostProcessChain).Any(step =>
                step is { Enabled: true, Type: "Equation" } &&
                (step.Equation is null || validateEquation?.Invoke(step.Equation.Text) != true)))
            return new(Issues: [new("configuration.processing", "InvalidEquationDefinition", "请检查已启用的公式。")]);

        var revisionId = Guid.NewGuid();
        var hasUnsupportedActiveProcessing = configuration.Processing is { } activeProcessing &&
            activeProcessing.PreProcessChain.Concat(activeProcessing.PostProcessChain)
                .Any(step => step.Enabled && step.Type != "Equation");
        var executable = MethodConfigurationRules.IsExecutableScan(configuration)
            && !hasUnsupportedActiveProcessing
            && !MethodPeakThresholdPair.HasAny(configuration.Processing);
        var draftParams = executable ? ((ScanMethodConfiguration)configuration).Acquisition : null;
        var effectiveSwitch = draftParams is null ? null : MpWavelengthScanMethodRules.ResolveEffectiveLampSwitchWavelengthNm(draftParams);
        var semanticDigest = draftParams is null
            ? Convert.ToHexStringLower(CommandDigest(JsonSerializer.SerializeToElement(configuration, JsonOptions)))
            : MpWavelengthScanMethodRules.ComputeSemanticDigest(draftParams, effectiveSwitch);
        var publication = draftParams is null ? null : new ScanRevisionPublication(
            configuration,
            MpWavelengthScanMethodRules.ResolveSpeedNmPerMin(draftParams.ScanSpeedCode),
            MpWavelengthScanMethodRules.ResolveResultUnit(draftParams.MeasurementMode),
            MpWavelengthScanMethodRules.CapabilityVersion,
            MpWavelengthScanMethodRules.ValidationVersion,
            ProcessingAlgorithmVersion: null,
            ResourceReferences: [],
            PublishedBy: updatedBy,
            SlitPositionIndex: MpWavelengthScanMethodRules.ResolveSlitPositionIndex(draftParams.SlitBandwidthNm));

        var inserted = await connection.QuerySingleAsync<RevisionRow>(new CommandDefinition($"""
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
            RETURNING {RevisionFullColumns};
            """, new
        {
            RevisionId = revisionId,
            MethodId = methodRow.MethodId,
            configuration.InstrumentModel, UpdatedBy = updatedBy,
            MethodName = methodRow.Name,
            MethodDescription = methodRow.Description,
            AcquisitionType = executable ? WavelengthScanMethodConstants.MpAcquisitionType : null,
            methodRow.MethodType,
            DraftVersion = methodRow.DraftVersion,
            ParametersJson = draftParams is null ? null : JsonSerializer.Serialize(draftParams, JsonOptions),
            EffectiveSwitchNm = effectiveSwitch,
            validation.ExpectedPointCount,
            SemanticDigest = semanticDigest,
            PublicationJson = publication is null ? null : JsonSerializer.Serialize(publication, JsonOptions),
        }, transaction: transaction, cancellationToken: ct));

        var removed = await connection.ExecuteAsync(new CommandDefinition("""
            DELETE FROM method_drafts WHERE method_id = @MethodId AND draft_version = @ExpectedDraftVersion;
            """, new { methodId, request.ExpectedDraftVersion }, transaction, cancellationToken: ct));
        if (removed != 1)
            throw new InvalidOperationException("The published draft changed during publication.");
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE methods SET library_version = library_version + 1, updated_at_utc = now(), updated_by = @UpdatedBy
            WHERE method_id = @MethodId;
            """, new { methodId, updatedBy }, transaction, cancellationToken: ct));

        await RecordPublishReceiptAsync(connection, transaction, actorKey, request.RequestId, request.ExpectedLibraryVersion, inserted, principal, requestDigest, ct);
        await transaction.CommitAsync(ct);
        return new PublishWavelengthScanMethodResult(Revision: ToRevision(inserted));
    }

    public async Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListPublishedRevisionsAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<RevisionSummaryRow>(new CommandDefinition($"""
            SELECT {RevisionSummaryColumns}
            FROM method_revisions
            ORDER BY published_at_utc DESC, revision_number DESC;
            """, cancellationToken: ct));
        return rows.Select(ToRevisionSummary).ToArray();
    }

    public async Task<WavelengthScanMethodRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition($"""
            SELECT {RevisionFullColumns}
            FROM method_revisions
            WHERE revision_id = @RevisionId;
            """, new { RevisionId = revisionId }, cancellationToken: ct));
        return row is null ? null : ToRevision(row);
    }

    public async Task<MethodProcessingRevision?> GetProcessingRevisionAsync(
        Guid methodId, string revision, CancellationToken ct = default)
    {
        // Preview fingerprints can resolve only the current draft, never an earlier save.
        if (!Guid.TryParse(revision, out var id))
        {
            var current = await GetMethodAsync(methodId, ct);
            return current is { HasUnpublishedChanges: true, Configuration.Processing: { } processing }
                && current.ProcessingRevision == revision
                ? new(methodId, revision, current.DraftVersion, current.UpdatedAtUtc, processing) : null;
        }
        var published = await GetRevisionAsync(id, ct);
        return published?.MethodId != methodId || published.Configuration?.Processing is not { } chain ? null :
            new(methodId, revision, published.DraftVersion, published.PublishedAtUtc, chain);
    }

    private static async Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListMethodRevisionSummariesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        Guid methodId,
        CancellationToken ct)
    {
        var rows = await connection.QueryAsync<RevisionSummaryRow>(new CommandDefinition($"""
            SELECT {RevisionSummaryColumns}
            FROM method_revisions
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
            HasUnpublishedChanges: row.HasDraft,
            UpdatedAtUtc: ToUtcOffset(row.UpdatedAtUtc),
            MethodType: row.MethodType,
            FolderId: row.FolderId,
            UpdatedBy: row.UpdatedBy,
            LibraryVersion: row.LibraryVersion,
            LifecycleStatus: row.LifecycleStatus,
            MethodVersion: row.MethodVersion);

    private static WavelengthScanMethodDetail ToDetail(
        MethodRow row,
        IReadOnlyList<WavelengthScanMethodRevisionSummary> revisions,
        bool projectDecimalText = true)
    {
        var configuration = Deserialize<MethodConfiguration>(row.DraftConfigurationJson);
        var latestSummary = revisions.FirstOrDefault();
        var detail = new WavelengthScanMethodDetail(
            MethodId: row.MethodId,
            MethodCode: row.MethodCode,
            Name: row.Name,
            Description: row.Description,
            AcquisitionType: row.AcquisitionType,
            DraftVersion: row.DraftVersion,
            Configuration: configuration,
            EffectiveLampSwitchWavelengthNm: configuration switch
            {
                ScanMethodConfiguration { Acquisition: { } scan } => MpWavelengthScanMethodRules.ResolveEffectiveLampSwitchWavelengthNm(scan),
                ScanMethodConfiguration { ReferenceAcquisition: { } scan } => ReferenceScanRules.EffectiveLampSwitch(scan),
                ScanningQuantMethodConfiguration quant => MethodOpticsRules.EffectiveLampSwitch(quant.Optics),
                WavelengthProgramMethodConfiguration program => MethodOpticsRules.EffectiveLampSwitch(program.Optics),
                WavelengthQuantMethodConfiguration quant => MethodOpticsRules.EffectiveLampSwitch(quant.Optics),
                TimeDriveMethodConfiguration time => MethodOpticsRules.EffectiveLampSwitch(time.Optics),
                ThermalDenaturationMethodConfiguration thermal => MethodOpticsRules.EffectiveLampSwitch(thermal.Optics),
                _ => null,
            },
            HasUnpublishedChanges: row.HasDraft,
            LatestPublishedRevision: latestSummary,
            Revisions: revisions,
            CreatedAtUtc: ToUtcOffset(row.CreatedAtUtc),
            UpdatedAtUtc: ToUtcOffset(row.UpdatedAtUtc),
            MethodType: row.MethodType,
            FolderId: row.FolderId,
            UpdatedBy: row.UpdatedBy,
            ProcessingRevision: row.HasDraft ? MethodProcessingRules.Revision(configuration.Processing) : row.LatestPublishedRevisionId?.ToString(),
            Origin: row.CopyOperation is { } operation && row.CopiedFromMethodId is { } sourceId && row.CopiedFromDraftVersion is { } sourceVersion
                ? new MethodDraftOrigin(operation, sourceId, sourceVersion)
                : null,
            ArchivedAtUtc: row.ArchivedAtUtc is { } archived ? ToUtcOffset(archived) : null,
            LibraryVersion: row.LibraryVersion,
            LifecycleStatus: row.LifecycleStatus,
            MethodVersion: row.MethodVersion);
        return projectDecimalText ? ProjectDecimalWire(detail) : detail;
    }

    private static WavelengthScanMethodRevisionSummary ToRevisionSummary(RevisionSummaryRow row)
    {
        var parameters = row.ParametersJson is null ? null : Deserialize<MpWavelengthScanParameters>(row.ParametersJson);
        var publication = row.PublicationJson is { } json ? Deserialize<ScanRevisionPublication>(json) : null;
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
            ScanSpeedNmPerMin: publication?.ScanSpeedNmPerMin,
            ResultUnit: publication?.ResultUnit,
            PublishedAtUtc: ToUtcOffset(row.PublishedAtUtc),
            MethodType: row.MethodType,
            IsArchived: row.IsArchived, BaseRevisionId: row.BaseRevisionId);
    }

    private static WavelengthScanMethodRevision ToRevision(RevisionRow row)
    {
        var parameters = row.ParametersJson is null ? null : Deserialize<MpWavelengthScanParameters>(row.ParametersJson);
        var publication = row.PublicationJson is { } json ? Deserialize<ScanRevisionPublication>(json) : null;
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
            ScanSpeedNmPerMin: publication?.ScanSpeedNmPerMin,
            ResultUnit: publication?.ResultUnit,
            SemanticDigest: row.SemanticDigest,
            PublishedAtUtc: ToUtcOffset(row.PublishedAtUtc),
            MethodType: row.MethodType,
            Publication: publication, Configuration: Deserialize<MethodConfiguration>(row.ConfigurationJson), BaseRevisionId: row.BaseRevisionId);
    }

    private static DateTimeOffset ToUtcOffset(DateTime dt) =>
        new(DateTime.SpecifyKind(dt, DateTimeKind.Utc));

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, JsonOptions) ?? throw new InvalidDataException($"Missing stored {typeof(T).Name}.");

    private sealed class MethodRow
    {
        public string LifecycleStatus { get; init; } = "draft";
        public int MethodVersion { get; init; } = 1;
        public Guid MethodId { get; init; }
        public string MethodCode { get; init; } = "";
        public string Name { get; init; } = "";
        public string? Description { get; init; }
        public string? AcquisitionType { get; init; }
        public string MethodType { get; init; } = "";
        public long DraftVersion { get; init; }
        public long LibraryVersion { get; init; }
        public bool HasDraft { get; set; }
        public string DraftConfigurationJson { get; set; } = "";
        public Guid? LatestPublishedRevisionId { get; init; }
        public int? LatestPublishedRevisionNumber { get; init; }
        public long? LatestPublishedDraftVersion { get; init; }
        public DateTime? LatestPublishedAtUtc { get; init; }
        public DateTime? ArchivedAtUtc { get; init; }
        public DateTime CreatedAtUtc { get; init; }
        public DateTime UpdatedAtUtc { get; init; }
        public Guid? FolderId { get; init; }
        public string? UpdatedBy { get; init; }
        public Guid? CopiedFromMethodId { get; init; }
        public long? CopiedFromDraftVersion { get; init; }
        public string? CopyOperation { get; init; }
        public bool IsFavorite { get; init; }
        public string? InstrumentModel { get; init; }
    }

    private sealed class RevisionSummaryRow
    {
        public Guid RevisionId { get; init; }
        public Guid MethodId { get; init; }
        public string MethodCode { get; init; } = "";
        public string MethodName { get; init; } = "";
        public string? AcquisitionType { get; init; }
        public string MethodType { get; init; } = "";
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public string? ParametersJson { get; init; }
        public string ConfigurationJson { get; init; } = "";
        public Guid? BaseRevisionId { get; init; }
        public int? EffectiveLampSwitchWavelengthNm { get; init; }
        public string? PublicationJson { get; init; }
        public int? ExpectedPointCount { get; init; }
        public DateTime PublishedAtUtc { get; init; }
        public bool IsArchived { get; init; }
    }

    private sealed class RevisionRow
    {
        public Guid RevisionId { get; init; }
        public Guid MethodId { get; init; }
        public string MethodCode { get; init; } = "";
        public string MethodName { get; init; } = "";
        public string? MethodDescription { get; init; }
        public string? AcquisitionType { get; init; }
        public string MethodType { get; init; } = "";
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public string? ParametersJson { get; init; }
        public string ConfigurationJson { get; init; } = "";
        public Guid? BaseRevisionId { get; init; }
        public int? EffectiveLampSwitchWavelengthNm { get; init; }
        public string? PublicationJson { get; init; }
        public int? ExpectedPointCount { get; init; }
        public string SemanticDigest { get; init; } = "";
        public DateTime PublishedAtUtc { get; init; }
    }
}
