using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Methods.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods
{
    private sealed record CreationDestination(Guid? FolderId, CreateWavelengthScanMethodResult? Error = null, MethodConfiguration? ExactSource = null);

    private sealed record MethodSourceDraft(long DraftVersion, bool IsArchived, bool IsPublished);

    private sealed record MethodOriginSnapshot(string MethodType, string InstrumentModel, string DraftConfigurationJson);

    internal static bool IsValidFolderName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 200 &&
        name is not ("." or "..") && !name.Contains('/') && !name.Contains((char)92) && !name.Any(char.IsControl);

    private static CreationDestination InvalidDestination(string field, string code, string message) =>
        new(null, new(Issues: [new(field, code, message)]));

    private static MethodPreparationSupport ClonePreparation(MethodConfiguration configuration)
    {
        if (configuration.InstrumentModel != "Lambda 365+" || configuration.Accessories is not null ||
            configuration.Processing is not (null or { PreProcessChain.Count: 0, PostProcessChain.Count: 0 }) ||
            configuration is not (ScanningQuantMethodConfiguration { Quant.ConcentrationUnit: "mg/mL" } or
                WavelengthQuantMethodConfiguration { Quant.ConcentrationUnit: "mg/mL" }))
            return MethodPreparationSupport.None;

        // The authored mode must match the support needed by its raw inputs. Do
        // not promote a Solid or manual draft just because it has dormant dilution.
        return configuration.SampleTemplate switch
        {
            { PreparationMode: "DissolvedSolid", RequiredPreparationSupport: MethodPreparationSupport.DissolvedSolid }
                => MethodPreparationSupport.DissolvedSolid,
            { PreparationMode: "DissolvedAndDilution", RequiredPreparationSupport: MethodPreparationSupport.DissolvedAndDilution }
                => MethodPreparationSupport.DissolvedAndDilution,
            _ => MethodPreparationSupport.None,
        };
    }

    private static bool IsManualConcentrationCopy(MethodConfiguration configuration) =>
        configuration is ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration &&
        configuration.InstrumentModel == "Lambda 365+" && configuration.Accessories is null &&
        configuration.Processing is (null or { PreProcessChain.Count: 0, PostProcessChain.Count: 0 }) &&
        configuration.SampleTemplate is { PreparationMode: "Concentration" } template && !HasRowAccessories(template);

    private static bool IsCleanManualConcentrationCopy(MethodConfiguration configuration) =>
        IsManualConcentrationCopy(configuration) && configuration.SampleTemplate!.Rows.All(row => row.DissolvedSolid is null);

    private static bool IsManualDormantCopy(MethodConfiguration configuration) =>
        IsManualConcentrationCopy(configuration) && configuration.SampleTemplate!.Rows.Any(row => row.DissolvedSolid is not null);

    private static MethodConfiguration? RebuildManualDormantCopy(MethodConfiguration saved, MethodConfiguration submitted, bool saveAs, bool allowSampleTextEdits, bool allowSampleDisplayEdits, bool allowWaveDormantBaselineEdits, bool allowWaveDormantAnalyticalEdits)
    {
        var rebuilt = saved;
        // Ordinary draft validation checked these working-copy fields, before this locked comparison.
        if (saveAs && CalibrationOf(saved) is { } original && CalibrationOf(submitted) is { } edited && original.Type == edited.Type)
        {
            var calibration = original.Type switch
            {
                "Factor" => original with { Factor = edited.Factor },
                "SlopeIntercept" => original with { Slope = edited.Slope, Intercept = edited.Intercept },
                _ => original,
            };
            rebuilt = WithCalibration(saved, calibration)!;
        }
        if (saveAs && rebuilt is WavelengthQuantMethodConfiguration { Quant: { } quant, SampleTemplate: { } template } wave &&
            submitted is WavelengthQuantMethodConfiguration { Quant: { } editedQuant, SampleTemplate: { } editedTemplate } workingWave)
        {
            if (template.Rows.Count != editedTemplate.Rows.Count || wave.Wavelengths.Count != workingWave.Wavelengths.Count)
                return null;
            rebuilt = wave with
            {
                Quant = quant with { ComponentName = editedQuant.ComponentName },
                SampleTemplate = ManualDormantSampleConcentrations(template, editedTemplate),
                // The companion is canonical; an equal value must keep the saved decimal scale.
                Wavelengths = wave.Wavelengths.Zip(workingWave.Wavelengths, (savedRow, editedRow) =>
                    savedRow.Id == editedRow.Id && savedRow.WavelengthNm != editedRow.WavelengthNm
                    ? savedRow with { WavelengthNm = editedRow.WavelengthNm } : savedRow).ToArray(),
            };
        }

        if (saveAs && rebuilt is ScanningQuantMethodConfiguration { SampleTemplate: { } scanTemplate } scan &&
            submitted is ScanningQuantMethodConfiguration { SampleTemplate: { } editedScanTemplate })
        {
            if (scanTemplate.Rows.Count != editedScanTemplate.Rows.Count)
                return null;
            rebuilt = scan with { SampleTemplate = ManualDormantSampleConcentrations(scanTemplate, editedScanTemplate) };
        }

        if (allowWaveDormantAnalyticalEdits)
        {
            if (rebuilt is not WavelengthQuantMethodConfiguration waveCopy ||
                submitted is not WavelengthQuantMethodConfiguration editedWave ||
                waveCopy.AnalyticalWavelengthId == editedWave.AnalyticalWavelengthId ||
                !waveCopy.Wavelengths.Any(row => row.Id == editedWave.AnalyticalWavelengthId))
                return null;

            rebuilt = waveCopy with { AnalyticalWavelengthId = editedWave.AnalyticalWavelengthId };
        }

        if (allowWaveDormantBaselineEdits)
        {
            if (rebuilt is not WavelengthQuantMethodConfiguration { Quant: { } baseline } waveCopy ||
                submitted is not WavelengthQuantMethodConfiguration { Quant: { } editedBaseline } ||
                baseline.BaselineMode != editedBaseline.BaselineMode ||
                baseline.BaselineMode is not ("OnePoint" or "TwoPoint") ||
                !waveCopy.Wavelengths.Any(row => row.Id == editedBaseline.BasePoint1WavelengthId))
                return null;

            var point2 = baseline.BasePoint2WavelengthId;
            if (baseline.BaselineMode == "TwoPoint")
            {
                point2 = editedBaseline.BasePoint2WavelengthId;
                if (!waveCopy.Wavelengths.Any(row => row.Id == point2))
                    return null;
            }
            if (baseline.BasePoint1WavelengthId == editedBaseline.BasePoint1WavelengthId &&
                baseline.BasePoint2WavelengthId == point2)
                return null;

            rebuilt = waveCopy with
            {
                Quant = baseline with
                {
                    BasePoint1WavelengthId = editedBaseline.BasePoint1WavelengthId,
                    BasePoint2WavelengthId = point2,
                },
            };
        }

        if (allowSampleTextEdits)
        {
            if (rebuilt.SampleTemplate is not { } copy || submitted.SampleTemplate is not { } working ||
                copy.Rows.Count != working.Rows.Count)
                return null;
            var rows = copy.Rows.ToArray();
            if (!ApplyPreparedSampleText(rows, working.Rows))
                return null;
            rebuilt = rebuilt with { SampleTemplate = copy with { Rows = rows } };
        }

        if (allowSampleDisplayEdits)
        {
            if (rebuilt.SampleTemplate is not { } savedTable || submitted.SampleTemplate is not { } workingTable ||
                !SampleDisplayChanged(savedTable, workingTable))
                return null;
            rebuilt = rebuilt with { SampleTemplate = savedTable with { Display = workingTable.Display } };
        }

        return JsonElement.DeepEquals(JsonSerializer.SerializeToElement(rebuilt, JsonOptions),
            JsonSerializer.SerializeToElement(submitted, JsonOptions)) ? rebuilt : null;
    }

    private static bool SampleDisplayChanged(MethodSampleTemplate saved, MethodSampleTemplate working) =>
        !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(saved.Display, JsonOptions),
            JsonSerializer.SerializeToElement(working.Display, JsonOptions));

    private static bool ApplyPreparedSampleText(MethodSampleTemplateRow[] rows, IReadOnlyList<MethodSampleTemplateRow> working)
    {
        var changed = false;
        for (var i = 0; i < rows.Length; i++)
        {
            var original = rows[i];
            var edited = working[i];
            if (original.Type != "Sample" || edited.Type != "Sample" || original.Id != edited.Id ||
                (original.SampleId == edited.SampleId && original.Description == edited.Description && original.Comments == edited.Comments))
                continue;
            rows[i] = original with { SampleId = edited.SampleId, Description = edited.Description, Comments = edited.Comments };
            changed = true;
        }
        return changed;
    }

    private static MethodSampleTemplate ManualDormantSampleConcentrations(MethodSampleTemplate saved, MethodSampleTemplate submitted) =>
        saved with
        {
            Rows = saved.Rows.Zip(submitted.Rows, (original, edited) =>
                original.Type == "Sample" && edited.Type == "Sample" && original.Id == edited.Id
                    ? original with { Concentration = edited.Concentration } : original).ToArray(),
        };

    private static async Task<CreationDestination> PrepareCreationAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid? folderId, CreateMethodFolderRequest? newFolder,
        MethodDraftOrigin? origin, MethodConfiguration configuration, MethodPreparationSupport preparationSupport,
        bool allowPeakThresholdPair, int preparedCopyVersion, bool preparedCopyPrecision,
        IReadOnlyList<MethodPreparedCalibrationEdit>? preparedCalibrationEdits, MethodPreparedQuantEdits? preparedQuantEdits,
        MethodPreparedCalibrationModelEdits? preparedCalibrationModelEdits, MethodPreparedWorkingCopySettingsEdits? preparedSettingsEdits,
        IReadOnlyList<MethodPreparedCalibrationEdit>? preparedCalibrationAppends, bool manualDormantCopy, bool allowSampleTextEdits, bool allowSampleDisplayEdits, bool allowWaveDormantBaselineEdits, bool allowWaveDormantAnalyticalEdits, CancellationToken ct)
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

        MethodConfiguration? exactSource = null;
        if (origin is not null)
        {
            if (origin.Operation is not ("Clone" or "SaveAs") || origin.SourceMethodId == Guid.Empty || origin.SourceDraftVersion <= 0)
                return InvalidDestination("origin", "InvalidMethodOrigin", "复制来源或来源草稿版本无效。");
            var lockedSource = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
                SELECT method_id FROM methods WHERE method_id = @SourceMethodId FOR SHARE;
                """, origin, transaction, cancellationToken: ct));
            var source = lockedSource is null ? null : await connection.QuerySingleOrDefaultAsync<MethodSourceDraft>(new CommandDefinition("""
                SELECT draft_version AS DraftVersion, archived_at_utc IS NOT NULL AS IsArchived,
                       latest_published_revision_id IS NOT NULL AS IsPublished
                FROM method_heads WHERE method_id = @SourceMethodId;
                """, origin, transaction, cancellationToken: ct));
            if (source is null)
                return InvalidDestination("origin", "MethodOriginNotFound", "找不到来源方法。");
            if (origin.Operation == "Clone" && source.IsArchived)
                return new(null, new(Conflict: new("MethodCloneSourceArchived", "来源方法已归档。请选择其他方法后再克隆。")));
            if (origin.Operation == "Clone" && source.DraftVersion != origin.SourceDraftVersion)
                return new(null, new(Conflict: new("MethodCloneSourceChanged", $"来源方法已更新到草稿 r{source.DraftVersion}。请重新选择来源后再克隆。")));

            if (source.DraftVersion != origin.SourceDraftVersion)
                return new(null, new(Conflict: new(manualDormantCopy ? "MethodManualDormantCopySourceUnavailable" :
                    configuration.SampleTemplate?.PreparationMode == "Concentration" ? "MethodManualConcentrationCopySourceChanged" :
                    "MethodPreparedSaveAsSourceChanged", "来源草稿已更新，请重新打开来源。")));

            var snapshot = await connection.QuerySingleOrDefaultAsync<MethodOriginSnapshot>(new CommandDefinition("""
                SELECT draft_configuration->>'methodType' AS MethodType, instrument_model AS InstrumentModel,
                       draft_configuration::text AS DraftConfigurationJson
                FROM method_heads
                WHERE method_id = @SourceMethodId AND draft_version = @SourceDraftVersion;
                """, origin, transaction, cancellationToken: ct));
            if (snapshot is null)
                return InvalidDestination("origin", "InvalidMethodOriginSnapshot", "找不到对应来源草稿。");
            var sameIdentity = snapshot.MethodType == configuration.Type && snapshot.InstrumentModel == configuration.InstrumentModel;
            if (!sameIdentity && origin.Operation != "SaveAs")
                return InvalidDestination("origin", "InvalidMethodOriginSnapshot", "找不到对应来源草稿，或复制的方法类型和型号与来源不一致。");

            var saved = Deserialize<MethodConfiguration>(snapshot.DraftConfigurationJson);
            if (!sameIdentity)
            {
                if (!allowPeakThresholdPair && MethodPeakThresholdPair.HasAny(saved.Processing))
                    return InvalidDestination("origin", MethodPeakThresholdPair.ClientUnsupportedCode, MethodPeakThresholdPair.ClientUnsupportedMessage);
                if (saved.SampleTemplate is { RequiresPreparationClient: true } sourceTemplate &&
                    preparationSupport < sourceTemplate.RequiredPreparationSupport)
                    return InvalidDestination("origin", "MethodPreparedCopyUnavailable", "此客户端暂不支持另存包含样品制备的定量方法。");
            }
            else if (configuration is ScanMethodConfiguration &&
                MethodPeakThresholdPair.HasAny(saved.Processing))
            {
                if (!allowPeakThresholdPair)
                    return InvalidDestination("origin", MethodPeakThresholdPair.ClientUnsupportedCode, MethodPeakThresholdPair.ClientUnsupportedMessage);
                if (!MethodPeakThresholdPair.HasAny(configuration.Processing))
                    return InvalidDestination("origin", "MethodPeakThresholdsCopyUnavailable",
                        "复制来源包含独立峰阈值。请先保留阈值完成复制，再在副本中删除峰表。");
            }

            if (sameIdentity && configuration is ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration)
            {
                if (manualDormantCopy)
                {
                    if (source.IsArchived || source.IsPublished || source.DraftVersion != origin.SourceDraftVersion)
                        return new(null, new(Conflict: new("MethodManualDormantCopySourceUnavailable",
                            "只能复制当前未发布、未归档的手工浓度草稿。请重新打开来源。")));
                    if (!IsManualDormantCopy(saved) || preparationSupport < saved.SampleTemplate!.RequiredPreparationSupport)
                        return InvalidDestination("origin", "MethodManualDormantCopyUnavailable",
                            "当前来源或客户端不支持保留停用的制备数据。");
                    if (!preparedCopyPrecision)
                        return InvalidDestination("configuration", "MethodManualConcentrationCopyPrecisionUnavailable",
                            "复制手工浓度草稿需要完整且一致的精确波长和采集数值。");
                    exactSource = RebuildManualDormantCopy(saved, configuration, origin.Operation == "SaveAs", allowSampleTextEdits, allowSampleDisplayEdits, allowWaveDormantBaselineEdits, allowWaveDormantAnalyticalEdits);
                    if (exactSource is null)
                        return InvalidDestination("configuration", "MethodManualDormantCopySnapshotMismatch",
                            saved is WavelengthQuantMethodConfiguration
                                ? "复制须保留已保存的停用制备和配置；离散波长定量另存可修改启用的系数、分析物名称、普通样品手工浓度、已有波长数值，或在兼容客户端中重新选择已有分析波长及当前基线模式启用的已有波长点。"
                                : "复制须保留已保存的停用制备和配置；扫描定量另存只允许修改普通样品的手工浓度及当前校准类型启用的系数。");
                }
                else if (configuration.SampleTemplate?.PreparationMode == "Concentration" ||
                    saved.SampleTemplate?.PreparationMode == "Concentration")
                {
                    if (preparationSupport < MethodPreparationSupport.DissolvedSolid ||
                        !IsCleanManualConcentrationCopy(saved) || !IsCleanManualConcentrationCopy(configuration))
                        return InvalidDestination("origin", "MethodPreparedCopyUnavailable",
                            "仅支持复制未归档的 Lambda 365+ 手工浓度定量草稿，且不得更改制备模式或携带制备数据、附件和处理链。");
                    if (source.IsArchived || source.DraftVersion != origin.SourceDraftVersion)
                        return new(null, new(Conflict: new("MethodManualConcentrationCopySourceChanged",
                            "手工浓度来源草稿已更新或归档。请重新打开来源后再复制。")));
                    if (!preparedCopyPrecision)
                        return InvalidDestination("configuration", "MethodManualConcentrationCopyPrecisionUnavailable",
                            "复制手工浓度草稿需要完整且一致的精确波长和采集数值。");
                    // The marker is preserved, but intentional ordinary edits use the normalized
                    // and validated candidate rather than replacing it with the source snapshot.
                }
                else if (origin.Operation == "Clone")
                {
                    if (configuration.SampleTemplate?.RequiresPreparationClient == true ||
                        saved.SampleTemplate?.RequiresPreparationClient == true)
                    {
                        var required = ClonePreparation(saved);
                        if (required == MethodPreparationSupport.None || preparationSupport < required ||
                            ClonePreparation(configuration) != required)
                            return InvalidDestination("origin", "MethodPreparedCopyUnavailable",
                                "仅支持克隆已保存的 Lambda 365+ 溶解固体或溶解固体加稀释定量草稿，不支持停用的制备配置、附件或处理链。");
                        if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(saved, JsonOptions),
                            JsonSerializer.SerializeToElement(configuration, JsonOptions)))
                            return InvalidDestination("origin", "MethodPreparedCloneSnapshotMismatch",
                                "复制的配置与来源草稿不一致。请重新选择来源，完成首存后再修改参数。");
                        // Equal scientific values can have different decimal scales on the wire.
                        // Persist the verified, locked source rather than the request projection.
                        exactSource = saved;
                    }
                }
                else
                {
                    var current = await ReadMethodRowAsync(connection, origin.SourceMethodId, ct, transaction);
                    if (configuration.SampleTemplate?.RequiresPreparationClient == true || saved.SampleTemplate?.RequiresPreparationClient == true ||
                        current is not null && Deserialize<MethodConfiguration>(current.DraftConfigurationJson).SampleTemplate?.RequiresPreparationClient == true)
                    {
                        if (preparedCopyVersion is < 1 or > 6)
                            return InvalidDestination("origin", "MethodPreparedCopyUnavailable", "此客户端暂不支持另存包含样品制备的定量方法。");
                        var prepared = PrepareDerivedSaveAs(origin, snapshot, current, saved, configuration, preparationSupport,
                            preparedCopyPrecision, preparedCalibrationEdits, preparedQuantEdits, preparedCalibrationModelEdits,
                            preparedSettingsEdits, preparedCalibrationAppends, preparedCopyVersion, allowSampleTextEdits, allowSampleDisplayEdits);
                        if (prepared.Error is not null) return prepared;
                        exactSource = prepared.ExactSource;
                    }
                }
            }
        }

        if (newFolder is null) return new(folderId, ExactSource: exactSource);

        var createdFolder = Guid.NewGuid();
        try
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO method_folders (folder_id, parent_folder_id, name)
                VALUES (@FolderId, @ParentFolderId, @Name);
                """, new { FolderId = createdFolder, newFolder.Name, newFolder.ParentFolderId }, transaction, cancellationToken: ct));
            return new(createdFolder, ExactSource: exactSource);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation &&
            ex.ConstraintName == "uq_folder_sibling_name")
        {
            return new(null, new(Conflict: new("MethodDestinationFolderConflict", "此目录下已有同名文件夹。请选择现有目录或更改新目录名称。")));
        }
    }
}
