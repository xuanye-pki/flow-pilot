using System.Text.Json;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal sealed record MethodOriginHeadSnapshot(
    long DraftVersion,
    bool IsArchived,
    bool IsPublished,
    string DraftConfigurationJson);

internal sealed record MethodOriginCopyOutcome(
    CreateWavelengthScanMethodResult? Error = null,
    MethodConfiguration? ExactSource = null);

internal sealed record MethodCopyRequestOptions(
    bool AllowSampleTextEdits,
    bool AllowSampleDisplayEdits,
    bool AllowWaveDormantBaselineEdits,
    bool AllowWaveDormantAnalyticalEdits);

internal static class MethodCopyRules
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowOutOfOrderMetadataProperties = true,
    };

    public static MethodPreparationSupport ClonePreparation(MethodConfiguration configuration)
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

    public static bool IsManualConcentrationCopy(MethodConfiguration configuration) =>
        configuration is ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration &&
        configuration.InstrumentModel == "Lambda 365+" && configuration.Accessories is null &&
        configuration.Processing is (null or { PreProcessChain.Count: 0, PostProcessChain.Count: 0 }) &&
        configuration.SampleTemplate is { PreparationMode: "Concentration" } template && !HasRowAccessories(template);

    public static bool IsCleanManualConcentrationCopy(MethodConfiguration configuration) =>
        IsManualConcentrationCopy(configuration) && configuration.SampleTemplate!.Rows.All(row => row.DissolvedSolid is null);

    public static bool IsManualDormantCopy(MethodConfiguration configuration) =>
        IsManualConcentrationCopy(configuration) && configuration.SampleTemplate!.Rows.Any(row => row.DissolvedSolid is not null);

    public static bool HasRowAccessories(MethodSampleTemplate template) => template.Rows is null || template.Rows.Any(row =>
        row is null || row.Cell is not null || row.TargetTemperatureCOverride is not null || row.AutoSampler is not null || row.Sipper is not null);

    public static (MethodCopyRequestOptions? Options, CreateWavelengthScanMethodResult? Error) ValidateCopyRequestOptions(
        CreateMethodDraftRequest request,
        MethodConfiguration? configuration,
        int preparedCopyVersion,
        bool manualDormantCopy)
    {
        var origin = request.Origin;
        var quantEdits = request.PreparedQuantEdits;
        var modelEdits = request.PreparedCalibrationModelEdits;
        var settingsEdits = request.PreparedWorkingCopySettingsEdits;
        var calibrationAppends = request.PreparedCalibrationAppends;

        if (manualDormantCopy && (origin?.Operation is not ("Clone" or "SaveAs") || configuration is null ||
            !IsManualDormantCopy(configuration) || preparedCopyVersion != 0 || request.PreparedCalibrationEdits is not null ||
            quantEdits is not null || modelEdits is not null || settingsEdits is not null || calibrationAppends is not null))
            return (null, new(Issues: [new("origin", "MethodManualDormantCopyUnavailable",
                "仅可使用独立的手工浓度复制请求保留已保存的停用制备数据。")]));

        bool EligiblePreparedCopy() => origin?.Operation == "SaveAs" && configuration is not null &&
            ClonePreparation(configuration) != MethodPreparationSupport.None;

        var allowSampleTextEdits = request.PreparedSampleTextEditsVersion == 1;
        if (request.PreparedSampleTextEditsVersion is not null &&
            (!allowSampleTextEdits || origin?.Operation != "SaveAs" ||
             !(manualDormantCopy || (preparedCopyVersion == 6 && EligiblePreparedCopy()))))
            return (null, new(Issues: [new("preparedSampleTextEditsVersion", "MethodPreparedSampleTextEditsUnavailable",
                "当前请求不支持另存现有普通样品的文本修改。")]));

        var allowWaveDormantBaselineEdits = request.PreparedWaveDormantBaselineEditsVersion == 1;
        if (request.PreparedWaveDormantBaselineEditsVersion is not null &&
            (!allowWaveDormantBaselineEdits || !manualDormantCopy || origin?.Operation != "SaveAs" ||
             configuration is not WavelengthQuantMethodConfiguration))
            return (null, new(Issues: [new("preparedWaveDormantBaselineEditsVersion", "MethodPreparedWaveDormantBaselineEditsUnavailable",
                "仅可在保留停用制备数据的离散波长定量工作副本另存中修改基线点引用。")]));

        var allowWaveDormantAnalyticalEdits = request.PreparedWaveDormantAnalyticalEditsVersion == 1;
        if (request.PreparedWaveDormantAnalyticalEditsVersion is not null &&
            (!allowWaveDormantAnalyticalEdits || !manualDormantCopy || origin?.Operation != "SaveAs" ||
             configuration is not WavelengthQuantMethodConfiguration))
            return (null, new(Issues: [new("preparedWaveDormantAnalyticalEditsVersion", "MethodPreparedWaveDormantAnalyticalEditsUnavailable",
                "仅可在保留停用制备数据的离散波长定量工作副本另存中修改分析波长引用。")]));

        var allowSampleDisplayEdits = request.PreparedSampleDisplayEditsVersion == 1;
        if (request.PreparedSampleDisplayEditsVersion is not null &&
            (!allowSampleDisplayEdits || origin?.Operation != "SaveAs" ||
             !(manualDormantCopy || (preparedCopyVersion == 6 && EligiblePreparedCopy()))))
            return (null, new(Issues: [new("preparedSampleDisplayEditsVersion", "MethodPreparedSampleDisplayEditsUnavailable",
                "仅可在兼容的定量工作副本另存中保留已应用的样品表显示设置。")]));

        if ((preparedCopyVersion == 6 || modelEdits is not null || settingsEdits is not null || calibrationAppends is not null) &&
            (preparedCopyVersion != 6 || !EligiblePreparedCopy()))
            return (null, new(Issues: [new("configuration", "MethodPreparedWorkingCopyUnavailable",
                "仅支持通过兼容客户端另存当前已启用制备的定量工作副本。")]));

        if (preparedCopyVersion == 5 &&
            (!EligiblePreparedCopy() || quantEdits is not null || request.PreparedCalibrationEdits is not null))
            return (null, new(Issues: [new("configuration", "MethodPreparedStandardControlCopyUnavailable",
                "此另存仅带入样品制备输入，不能同时更改校准设置、响应或定量字段。")]));

        if ((preparedCopyVersion != 6 && (preparedCopyVersion is 3 or 4) != (quantEdits is not null)) ||
            (quantEdits is not null && !EligiblePreparedCopy()))
            return (null, new(Issues: [new("preparedQuantEdits", "MethodPreparedQuantCopyUnavailable",
                "仅支持通过兼容客户端另存已启用制备的指定定量编辑，且必须明确提交修改范围。")]));

        if (preparedCopyVersion is not (4 or 6) && quantEdits is not null && request.PreparedCalibrationEdits is not null)
            return (null, new(Issues: [new("preparedQuantEdits", "MethodPreparedQuantEditsCombinationUnavailable",
                "暂不支持在同一次另存中同时提交定量和校准修改。")]));

        if (request.PreparedCalibrationEdits is not null &&
            (preparedCopyVersion is not (2 or 4 or 6) || !EligiblePreparedCopy()))
            return (null, new(Issues: [new("preparedCalibrationEdits", "MethodPreparedCalibrationCopyUnavailable",
                "仅支持通过当前客户端另存已有的样品制备校准响应。")]));

        return (new(allowSampleTextEdits, allowSampleDisplayEdits, allowWaveDormantBaselineEdits, allowWaveDormantAnalyticalEdits), null);
    }

    public static MethodOriginCopyOutcome ResolveOriginCopyConfiguration(
        MethodDraftOrigin origin,
        MethodOriginHeadSnapshot? source,
        MethodConfiguration configuration,
        MethodPreparationSupport preparationSupport,
        bool allowPeakThresholdPair,
        int preparedCopyVersion,
        bool preparedCopyPrecision,
        IReadOnlyList<MethodPreparedCalibrationEdit>? preparedCalibrationEdits,
        MethodPreparedQuantEdits? preparedQuantEdits,
        MethodPreparedCalibrationModelEdits? preparedCalibrationModelEdits,
        MethodPreparedWorkingCopySettingsEdits? preparedSettingsEdits,
        IReadOnlyList<MethodPreparedCalibrationEdit>? preparedCalibrationAppends,
        bool manualDormantCopy,
        bool allowSampleTextEdits,
        bool allowSampleDisplayEdits,
        bool allowWaveDormantBaselineEdits,
        bool allowWaveDormantAnalyticalEdits)
    {
        if (source is null)
            return InvalidOrigin("origin", "MethodOriginNotFound", "找不到来源方法。");
        if (origin.Operation == "Clone" && source.IsArchived)
            return new(Error: new(Conflict: new("MethodCloneSourceArchived", "来源方法已归档。请选择其他方法后再克隆。")));
        if (origin.Operation == "Clone" && source.DraftVersion != origin.SourceDraftVersion)
            return new(Error: new(Conflict: new("MethodCloneSourceChanged", $"来源方法已更新到草稿 r{source.DraftVersion}。请重新选择来源后再克隆。")));

        if (source.DraftVersion != origin.SourceDraftVersion)
            return new(Error: new(Conflict: new(manualDormantCopy ? "MethodManualDormantCopySourceUnavailable" :
                configuration.SampleTemplate?.PreparationMode == "Concentration" ? "MethodManualConcentrationCopySourceChanged" :
                "MethodPreparedSaveAsSourceChanged", "来源草稿已更新，请重新打开来源。")));

        var saved = DeserializeConfiguration(source.DraftConfigurationJson);
        var sameIdentity = saved.Type == configuration.Type && saved.InstrumentModel == configuration.InstrumentModel;
        if (!sameIdentity && origin.Operation != "SaveAs")
            return InvalidOrigin("origin", "InvalidMethodOriginSnapshot", "找不到对应来源草稿，或复制的方法类型和型号与来源不一致。");

        if (!sameIdentity)
        {
            if (!allowPeakThresholdPair && MethodPeakThresholdPair.HasAny(saved.Processing))
                return InvalidOrigin("origin", MethodPeakThresholdPair.ClientUnsupportedCode, MethodPeakThresholdPair.ClientUnsupportedMessage);
            if (saved.SampleTemplate is { RequiresPreparationClient: true } sourceTemplate &&
                preparationSupport < sourceTemplate.RequiredPreparationSupport)
                return InvalidOrigin("origin", "MethodPreparedCopyUnavailable", "此客户端暂不支持另存包含样品制备的定量方法。");
        }
        else if (configuration is ScanMethodConfiguration &&
            MethodPeakThresholdPair.HasAny(saved.Processing))
        {
            if (!allowPeakThresholdPair)
                return InvalidOrigin("origin", MethodPeakThresholdPair.ClientUnsupportedCode, MethodPeakThresholdPair.ClientUnsupportedMessage);
            if (!MethodPeakThresholdPair.HasAny(configuration.Processing))
                return InvalidOrigin("origin", "MethodPeakThresholdsCopyUnavailable",
                    "复制来源包含独立峰阈值。请先保留阈值完成复制，再在副本中删除峰表。");
        }

        if (sameIdentity && configuration is ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration)
        {
            if (manualDormantCopy)
            {
                if (source.IsArchived || source.IsPublished || source.DraftVersion != origin.SourceDraftVersion)
                    return new(Error: new(Conflict: new("MethodManualDormantCopySourceUnavailable",
                        "只能复制当前未发布、未归档的手工浓度草稿。请重新打开来源。")));
                if (!IsManualDormantCopy(saved) || preparationSupport < saved.SampleTemplate!.RequiredPreparationSupport)
                    return InvalidOrigin("origin", "MethodManualDormantCopyUnavailable",
                        "当前来源或客户端不支持保留停用的制备数据。");
                if (!preparedCopyPrecision)
                    return InvalidOrigin("configuration", "MethodManualConcentrationCopyPrecisionUnavailable",
                        "复制手工浓度草稿需要完整且一致的精确波长和采集数值。");
                var exactSource = RebuildManualDormantCopy(saved, configuration, origin.Operation == "SaveAs",
                    allowSampleTextEdits, allowSampleDisplayEdits, allowWaveDormantBaselineEdits, allowWaveDormantAnalyticalEdits);
                if (exactSource is null)
                    return InvalidOrigin("configuration", "MethodManualDormantCopySnapshotMismatch",
                        saved is WavelengthQuantMethodConfiguration
                            ? "复制须保留已保存的停用制备和配置；离散波长定量另存可修改启用的系数、分析物名称、普通样品手工浓度、已有波长数值，或在兼容客户端中重新选择已有分析波长及当前基线模式启用的已有波长点。"
                            : "复制须保留已保存的停用制备和配置；扫描定量另存只允许修改普通样品的手工浓度及当前校准类型启用的系数。");
                return new(ExactSource: exactSource);
            }

            if (configuration.SampleTemplate?.PreparationMode == "Concentration" ||
                saved.SampleTemplate?.PreparationMode == "Concentration")
            {
                if (preparationSupport < MethodPreparationSupport.DissolvedSolid ||
                    !IsCleanManualConcentrationCopy(saved) || !IsCleanManualConcentrationCopy(configuration))
                    return InvalidOrigin("origin", "MethodPreparedCopyUnavailable",
                        "仅支持复制未归档的 Lambda 365+ 手工浓度定量草稿，且不得更改制备模式或携带制备数据、附件和处理链。");
                if (source.IsArchived || source.DraftVersion != origin.SourceDraftVersion)
                    return new(Error: new(Conflict: new("MethodManualConcentrationCopySourceChanged",
                        "手工浓度来源草稿已更新或归档。请重新打开来源后再复制。")));
                if (!preparedCopyPrecision)
                    return InvalidOrigin("configuration", "MethodManualConcentrationCopyPrecisionUnavailable",
                        "复制手工浓度草稿需要完整且一致的精确波长和采集数值。");
                // The marker is preserved, but intentional ordinary edits use the normalized
                // and validated candidate rather than replacing it with the source snapshot.
                return new();
            }

            if (origin.Operation == "Clone")
            {
                if (configuration.SampleTemplate?.RequiresPreparationClient == true ||
                    saved.SampleTemplate?.RequiresPreparationClient == true)
                {
                    var required = ClonePreparation(saved);
                    if (required == MethodPreparationSupport.None || preparationSupport < required ||
                        ClonePreparation(configuration) != required)
                        return InvalidOrigin("origin", "MethodPreparedCopyUnavailable",
                            "仅支持克隆已保存的 Lambda 365+ 溶解固体或溶解固体加稀释定量草稿，不支持停用的制备配置、附件或处理链。");
                    if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(saved, JsonOptions),
                        JsonSerializer.SerializeToElement(configuration, JsonOptions)))
                        return InvalidOrigin("origin", "MethodPreparedCloneSnapshotMismatch",
                            "复制的配置与来源草稿不一致。请重新选择来源，完成首存后再修改参数。");
                    // Equal scientific values can have different decimal scales on the wire.
                    // Persist the verified, locked source rather than the request projection.
                    return new(ExactSource: saved);
                }
            }
            else
            {
                if (configuration.SampleTemplate?.RequiresPreparationClient == true || saved.SampleTemplate?.RequiresPreparationClient == true)
                {
                    if (preparedCopyVersion is < 1 or > 6)
                        return InvalidOrigin("origin", "MethodPreparedCopyUnavailable", "此客户端暂不支持另存包含样品制备的定量方法。");
                    return PrepareDerivedSaveAs(
                        origin,
                        source.DraftConfigurationJson,
                        source,
                        saved,
                        configuration,
                        preparationSupport,
                        preparedCopyPrecision,
                        preparedCalibrationEdits,
                        preparedQuantEdits,
                        preparedCalibrationModelEdits,
                        preparedSettingsEdits,
                        preparedCalibrationAppends,
                        preparedCopyVersion,
                        allowSampleTextEdits,
                        allowSampleDisplayEdits);
                }
            }
        }

        return new();
    }

    public static MethodConfiguration? RebuildManualDormantCopy(
        MethodConfiguration saved,
        MethodConfiguration submitted,
        bool saveAs,
        bool allowSampleTextEdits,
        bool allowSampleDisplayEdits,
        bool allowWaveDormantBaselineEdits,
        bool allowWaveDormantAnalyticalEdits)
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

    public static MethodOriginCopyOutcome PrepareDerivedSaveAs(
        MethodDraftOrigin origin,
        string snapshotConfigurationJson,
        MethodOriginHeadSnapshot? current,
        MethodConfiguration saved,
        MethodConfiguration submitted,
        MethodPreparationSupport clientSupport,
        bool hasExactOptics,
        IReadOnlyList<MethodPreparedCalibrationEdit>? calibrationEdits,
        MethodPreparedQuantEdits? quantEdits,
        MethodPreparedCalibrationModelEdits? modelEdits,
        MethodPreparedWorkingCopySettingsEdits? settingsEdits,
        IReadOnlyList<MethodPreparedCalibrationEdit>? calibrationAppends,
        int copyVersion,
        bool allowSampleTextEdits,
        bool allowSampleDisplayEdits)
    {
        if (current is null || current.IsArchived || current.IsPublished)
            return new(Error: new(Conflict: new("MethodPreparedSaveAsSourceUnavailable",
                "仅可另存当前未发布、未归档的样品制备草稿。")));
        if (current.DraftVersion != origin.SourceDraftVersion || current.DraftConfigurationJson != snapshotConfigurationJson)
            return new(Error: new(Conflict: new("MethodPreparedSaveAsSourceChanged",
                "来源草稿已变化。未保存的编辑仍在原方法中，请核对当前版本后再另存。")));

        var mode = ClonePreparation(saved);
        if (mode == MethodPreparationSupport.None || clientSupport < mode || ClonePreparation(submitted) != mode ||
            saved.SampleTemplate is not { } template || submitted.SampleTemplate is not { } working ||
            HasRowAccessories(template) || HasRowAccessories(working))
            return InvalidOrigin("origin", "MethodPreparedCopyUnavailable",
                "仅支持另存 Lambda 365+ 已启用制备的 mg/mL 定量草稿，不支持附件、处理链或更改制备模式。");
        if (!hasExactOptics)
            return InvalidOrigin("configuration", "MethodPreparedSaveAsPrecisionUnavailable",
                "另存样品制备草稿需要完整的精确波长和采集数值。请重新打开来源后重试。");
        if (working.Rows.Count != template.Rows.Count)
            return SampleOnlyChangeRequired();

        var allowStandardControl = copyVersion is 5 or 6;
        var rows = template.Rows.ToArray();
        var changedSample = false;
        var changedStandardControl = false;
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var edited = working.Rows[i];
            if (row.Id != edited.Id || (allowStandardControl && row.Type != edited.Type) ||
                Equals(row.DissolvedSolid, edited.DissolvedSolid)) continue;
            var isStandardControl = row.Type is "Standard" or "Control";
            if (row.Type != "Sample" && !(allowStandardControl && isStandardControl)) continue;
            if (quantEdits is not null && copyVersion is not (4 or 6))
                return InvalidOrigin("preparedQuantEdits", "MethodPreparedQuantEditsCombinationUnavailable",
                    "暂不支持在同一次另存中同时提交定量和普通样品制备修改。");
            if (edited.DissolvedSolid is not { } preparation || string.IsNullOrWhiteSpace(preparation.WeightMg) ||
                string.IsNullOrWhiteSpace(preparation.PreparationVolumeMl) ||
                (mode == MethodPreparationSupport.DissolvedAndDilution &&
                 (string.IsNullOrWhiteSpace(preparation.Dilution?.AliquotVolumeMl) ||
                  string.IsNullOrWhiteSpace(preparation.Dilution?.FinalVolumeMl))))
                return InvalidOrigin($"configuration.sampleTemplate.rows[{i}].dissolvedSolid",
                    "MethodPreparedSaveAsIncompleteSample", "请补全已编辑的普通样品制备输入后再另存。");
            rows[i] = row with { DissolvedSolid = preparation };
            if (isStandardControl) changedStandardControl = true;
            else changedSample = true;
        }

        if (allowSampleTextEdits && !ApplyPreparedSampleText(rows, working.Rows))
            return InvalidOrigin("preparedSampleTextEditsVersion", "MethodPreparedSampleTextChangeRequired",
                "请至少修改一个现有普通样品的名称、说明或备注。");

        // Reconstruct only the explicitly supported edits. Whole-config equality
        // rejects all other authored changes; storing the reconstruction preserves
        // original decimal scales, response order and explicit nulls.
        if (allowSampleDisplayEdits && !SampleDisplayChanged(template, working))
            return InvalidOrigin("preparedSampleDisplayEditsVersion", "MethodPreparedSampleDisplayChangeRequired",
                "请先应用一项实际改动的样品表显示设置。");
        var resultTable = template with { Rows = rows, Display = allowSampleDisplayEdits ? working.Display : template.Display };
        var exact = saved with { SampleTemplate = resultTable };
        if (copyVersion == 5 && !changedStandardControl)
            return InvalidOrigin("configuration.sampleTemplate", "MethodPreparedStandardControlChangeRequired",
                "至少修改一个现有标准或质控样品的当前制备输入后才能使用此另存。");
        if (copyVersion == 4 && !changedSample && calibrationEdits is null)
            return InvalidOrigin("configuration", "MethodPreparedCompositionRequired",
                "合并另存至少需要一项定量修改和一项普通样品制备或已有标准响应/排除状态的修改。");
        if (copyVersion == 6 && !changedSample && !changedStandardControl && !allowSampleTextEdits && !allowSampleDisplayEdits &&
            calibrationEdits is null && quantEdits is null && modelEdits is null && settingsEdits is null && calibrationAppends is null)
            return InvalidOrigin("configuration", "MethodPreparedWorkingCopyChangeRequired",
                "请至少提交一项实际修改，或直接另存已保存的配置。");
        if (calibrationEdits is not null)
        {
            var withCalibration = ApplyPreparedCalibrationEdits(exact, calibrationEdits);
            if (withCalibration is null)
                return InvalidOrigin("preparedCalibrationEdits", "MethodPreparedCalibrationEditsInvalid",
                    "校准修改必须明确引用不同的已有标准响应，并至少改变响应或排除状态。");
            exact = withCalibration;
        }
        if (calibrationAppends is not null)
        {
            var withAppends = AppendPreparedCalibrationEntries(exact, calibrationAppends);
            if (withAppends is null)
                return InvalidOrigin("preparedCalibrationAppends", "MethodPreparedCalibrationAppendsInvalid",
                    "每项新增响应必须引用不同的现有标准样品，且不能引用已有响应条目。请输入响应值或明确排除此行。");
            exact = withAppends;
        }
        if (settingsEdits is not null)
        {
            var withSettings = ApplyPreparedWorkingCopySettings(exact, submitted, settingsEdits);
            if (withSettings is null)
                return InvalidOrigin("preparedWorkingCopySettingsEdits", "MethodPreparedWorkingCopySettingsEditsInvalid",
                    "请选择确有更改且适用于当前配置的设置；信号起点必须与精确定量波长一致。");
            exact = withSettings;
        }
        if (quantEdits is not null)
        {
            var withQuant = ApplyPreparedQuantEdits(exact, submitted, quantEdits);
            if (withQuant is null)
                return InvalidOrigin("preparedQuantEdits", "MethodPreparedQuantEditsInvalid",
                    "定量修改必须明确选择已更改的分析物名称、扫描端点或已有离散波长。");
            exact = withQuant;
        }
        if (modelEdits is not null)
        {
            var withModel = ApplyPreparedCalibrationModel(exact, submitted, modelEdits);
            if (withModel is null)
                return InvalidOrigin("preparedCalibrationModelEdits", "MethodPreparedCalibrationModelEditsInvalid",
                    "请选择适用于当前校准类型且确实更改的校准字段。");
            exact = withModel;
        }
        if ((modelEdits?.EditStandardLevel == true ||
             (settingsEdits?.Calibration?.EditType == true && CalibrationOf(exact)?.Type == "SingleStandard")) &&
            !HasEffectivePreparedStandardLevel(exact))
            return InvalidOrigin("configuration.calibration.standardLevel", "MethodPreparedStandardLevelUnavailable",
                "请选择修改后仍参与单标准校准的有效正浓度水平。");
        if (JsonElement.DeepEquals(JsonSerializer.SerializeToElement(exact, JsonOptions),
            JsonSerializer.SerializeToElement(submitted, JsonOptions)))
            return new(ExactSource: exact);
        if (copyVersion == 6)
            return InvalidOrigin("configuration", "MethodPreparedWorkingCopyMismatch",
                "工作副本只能包含已确认的样品制备、标准响应、校准模型或定量字段修改。");
        if (copyVersion == 5)
            return InvalidOrigin("configuration", "MethodPreparedStandardControlMismatch",
                "另存只接受现有标准、质控和普通样品的当前制备输入，不能更改其他设置。");
        if (copyVersion == 4)
            return InvalidOrigin("configuration", "MethodPreparedCompositionMismatch",
                "合并另存配置必须与来源及提交的普通样品、标准响应或定量修改一致。");
        if (quantEdits is not null)
            return InvalidOrigin("configuration", "MethodPreparedQuantEditsMismatch",
                "另存配置必须与来源及明确提交的定量修改一致。");
        return calibrationEdits is null ? SampleOnlyChangeRequired()
            : InvalidOrigin("configuration", "MethodPreparedCalibrationEditsMismatch",
                "另存配置必须与来源及明确提交的标准响应修改一致。");
    }

    private static MethodOriginCopyOutcome InvalidOrigin(string field, string code, string message) =>
        new(Error: new(Issues: [new(field, code, message)]));

    private static MethodOriginCopyOutcome SampleOnlyChangeRequired() =>
        InvalidOrigin("configuration", "MethodPreparedSaveAsSampleInputsOnly",
            "当前仅支持另存普通样品的制备输入，不能带入其他未保存的配置更改。");

    private static MethodConfiguration DeserializeConfiguration(string json) =>
        JsonSerializer.Deserialize<MethodConfiguration>(json, JsonOptions)
        ?? throw new InvalidDataException($"Missing stored {nameof(MethodConfiguration)}.");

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

    private static MethodConfiguration? ApplyPreparedQuantEdits(
        MethodConfiguration saved,
        MethodConfiguration submitted,
        MethodPreparedQuantEdits edits)
    {
        if (edits.WavelengthIds is not { } ids ||
            (!edits.EditComponentName && !edits.EditScanStart && !edits.EditScanEnd && ids.Count == 0))
            return null;
        if (saved is ScanningQuantMethodConfiguration scan && submitted is ScanningQuantMethodConfiguration editedScan)
        {
            if (ids.Count != 0 || scan.Acquisition is not { } acquisition || editedScan.Acquisition is not { } working ||
                scan.Quant is not { } quant || editedScan.Quant is not { } workingQuant ||
                (edits.EditComponentName && quant.ComponentName == workingQuant.ComponentName) ||
                (edits.EditScanStart && acquisition.StartWavelengthNm == working.StartWavelengthNm) ||
                (edits.EditScanEnd && acquisition.EndWavelengthNm == working.EndWavelengthNm))
                return null;
            return scan with
            {
                Acquisition = acquisition with
                {
                    StartWavelengthNm = edits.EditScanStart ? working.StartWavelengthNm : acquisition.StartWavelengthNm,
                    EndWavelengthNm = edits.EditScanEnd ? working.EndWavelengthNm : acquisition.EndWavelengthNm,
                },
                Quant = edits.EditComponentName ? quant with { ComponentName = workingQuant.ComponentName } : quant,
            };
        }
        if (saved is not WavelengthQuantMethodConfiguration discrete || submitted is not WavelengthQuantMethodConfiguration editedDiscrete ||
            edits.EditScanStart || edits.EditScanEnd || discrete.Quant is not { } discreteQuant || editedDiscrete.Quant is not { } editedQuant ||
            discrete.Wavelengths is not { } waves || editedDiscrete.Wavelengths is not { } workingWaves ||
            workingWaves.Count != waves.Count || ids.Count > waves.Count ||
            (edits.EditComponentName && discreteQuant.ComponentName == editedQuant.ComponentName))
            return null;
        var pending = ids.ToHashSet();
        if (pending.Count != ids.Count || pending.Contains(Guid.Empty)) return null;
        var exact = waves.ToArray();
        for (var i = 0; i < exact.Length; i++)
        {
            var row = exact[i];
            var editedRow = workingWaves[i];
            if (row is null || editedRow is null || row.Id != editedRow.Id) return null;
            if (!pending.Remove(row.Id)) continue;
            if (row.WavelengthNm == editedRow.WavelengthNm) return null;
            exact[i] = row with { WavelengthNm = editedRow.WavelengthNm };
        }
        if (pending.Count != 0) return null;
        return discrete with
        {
            Wavelengths = exact,
            Quant = edits.EditComponentName ? discreteQuant with { ComponentName = editedQuant.ComponentName } : discreteQuant,
        };
    }

    private static MethodConfiguration? ApplyPreparedCalibrationEdits(
        MethodConfiguration exact,
        IReadOnlyList<MethodPreparedCalibrationEdit> edits)
    {
        var settings = CalibrationOf(exact);
        if (settings is not { Standards: { } saved } || edits.Count == 0 || edits.Count > saved.Count)
            return null;

        var byId = new Dictionary<Guid, MethodPreparedCalibrationEdit>();
        foreach (var edit in edits)
            if (edit is null || !byId.TryAdd(edit.RowId, edit))
                return null;

        var exactStandards = saved.ToArray();
        for (var i = 0; i < saved.Count; i++)
        {
            var row = saved[i];
            if (row is null) return null;
            if (!byId.Remove(row.RowId, out var change)) continue;
            if (row.Response == change.Response && row.Excluded == change.Excluded) return null;
            exactStandards[i] = row with { Response = change.Response, Excluded = change.Excluded };
        }
        if (byId.Count != 0) return null;

        return WithCalibration(exact, settings with { Standards = exactStandards });
    }

    private static MethodConfiguration? AppendPreparedCalibrationEntries(
        MethodConfiguration exact,
        IReadOnlyList<MethodPreparedCalibrationEdit> additions)
    {
        if (CalibrationOf(exact) is not { Standards: { } saved } settings || exact.SampleTemplate is not { Rows: { } rows } ||
            additions.Count == 0 || additions.Count > rows.Count)
            return null;

        var available = rows.Where(row => row.Type == "Standard").Select(row => row.Id).ToHashSet();
        available.ExceptWith(saved.Select(entry => entry.RowId));
        var appended = new List<MethodCalibrationStandard>(additions.Count);
        foreach (var entry in additions)
        {
            if (entry is null || !available.Remove(entry.RowId) ||
                (entry.Response is null ? !entry.Excluded : !MethodCalibrationRules.ReadDecimal(entry.Response, out _)))
                return null;
            appended.Add(new(entry.RowId, entry.Response, entry.Excluded));
        }
        return WithCalibration(exact, settings with { Standards = [.. saved, .. appended] });
    }

    private static MethodConfiguration? ApplyPreparedCalibrationModel(
        MethodConfiguration exact,
        MethodConfiguration submitted,
        MethodPreparedCalibrationModelEdits edits)
    {
        if (CalibrationOf(exact) is not { } baseline || CalibrationOf(submitted) is not { } working ||
            baseline.Type != working.Type ||
            (!edits.EditCurveType && !edits.EditForceZero && !edits.EditStandardLevel &&
             !edits.EditFactor && !edits.EditSlope && !edits.EditIntercept))
            return null;
        if ((edits.EditCurveType && (baseline.Type != "MultiStandard" || baseline.CurveType == working.CurveType)) ||
            (edits.EditForceZero && (baseline.Type != "MultiStandard" || baseline.ForceZero == working.ForceZero)) ||
            (edits.EditFactor && (baseline.Type != "Factor" || baseline.Factor == working.Factor)) ||
            (edits.EditSlope && (baseline.Type != "SlopeIntercept" || baseline.Slope == working.Slope)) ||
            (edits.EditIntercept && (baseline.Type != "SlopeIntercept" || baseline.Intercept == working.Intercept)) ||
            (edits.EditStandardLevel && (baseline.Type != "SingleStandard" ||
             !MethodCalibrationRules.ReadDecimal(working.StandardLevel, out var level) || level <= 0 ||
             (MethodCalibrationRules.ReadDecimal(baseline.StandardLevel, out var prior) && prior == level))))
            return null;
        return WithCalibration(exact, baseline with
        {
            CurveType = edits.EditCurveType ? working.CurveType : baseline.CurveType,
            ForceZero = edits.EditForceZero ? working.ForceZero : baseline.ForceZero,
            StandardLevel = edits.EditStandardLevel ? working.StandardLevel : baseline.StandardLevel,
            Factor = edits.EditFactor ? working.Factor : baseline.Factor,
            Slope = edits.EditSlope ? working.Slope : baseline.Slope,
            Intercept = edits.EditIntercept ? working.Intercept : baseline.Intercept,
        });
    }

    private static MethodConfiguration? ApplyPreparedWorkingCopySettings(
        MethodConfiguration exact,
        MethodConfiguration submitted,
        MethodPreparedWorkingCopySettingsEdits edits)
    {
        if (edits is { Calibration: null, Scan: null, Wavelength: null })
            return null;
        if (edits.Calibration is { } options)
        {
            if (CalibrationOf(exact) is not { } baseline || CalibrationOf(submitted) is not { } working ||
                (!options.EditType && !options.EditR2Limit && !options.EditStandardTolerance && !options.EditControlTolerance) ||
                (options.EditType && baseline.Type == working.Type) ||
                (options.EditR2Limit && (!baseline.CheckR2 || baseline.R2Limit == working.R2Limit)) ||
                (options.EditStandardTolerance && (!baseline.CheckStandardTolerance || baseline.StandardTolerance == working.StandardTolerance)) ||
                (options.EditControlTolerance && (!baseline.CheckControlTolerance || baseline.ControlTolerance == working.ControlTolerance)))
                return null;
            var withCalibration = WithCalibration(exact, baseline with
            {
                Type = options.EditType ? working.Type : baseline.Type,
                R2Limit = options.EditR2Limit ? working.R2Limit : baseline.R2Limit,
                StandardTolerance = options.EditStandardTolerance ? working.StandardTolerance : baseline.StandardTolerance,
                ControlTolerance = options.EditControlTolerance ? working.ControlTolerance : baseline.ControlTolerance,
            });
            if (withCalibration is null) return null;
            exact = withCalibration;
        }
        if (edits.Scan is { } scan)
        {
            if (exact is not ScanningQuantMethodConfiguration { Acquisition: { } a, Quant: { } q } baseline ||
                submitted is not ScanningQuantMethodConfiguration { Acquisition: { } b, Quant: { } p } working)
                return null;
            if (!scan.EditInterval && !scan.EditSpeed && !scan.EditOrdinateMode && !scan.EditSignalStart && !scan.EditSignalEnd &&
                !scan.EditBaselineMode && !scan.EditBasePoint1 && !scan.EditBasePoint2)
                return null;
            var ordinate = scan.EditOrdinateMode ? p.OrdinateMode : q.OrdinateMode;
            var baselineMode = scan.EditBaselineMode ? p.BaselineMode : q.BaselineMode;
            if ((scan.EditInterval && a.IntervalNm == b.IntervalNm) || (scan.EditSpeed && a.SpeedNmPerMin == b.SpeedNmPerMin) ||
                (scan.EditOrdinateMode && q.OrdinateMode == p.OrdinateMode) ||
                (scan.EditBaselineMode && q.BaselineMode == p.BaselineMode) ||
                (scan.EditSignalStart && (baseline.AnalyticalWavelengthNm == working.AnalyticalWavelengthNm ||
                 !ScanningQuantDecimalWire.TryDecimal(p.SignalStartNm, out var signal) || signal != working.AnalyticalWavelengthNm)) ||
                (scan.EditSignalEnd && (!QuantAnalysisRules.IsPeak(ordinate) || q.SignalEndNm == p.SignalEndNm)) ||
                (scan.EditBasePoint1 && (!QuantAnalysisRules.UsesFirstBaseline(baselineMode) || q.BasePoint1Nm == p.BasePoint1Nm)) ||
                (scan.EditBasePoint2 && (baselineMode != "TwoPoint" || q.BasePoint2Nm == p.BasePoint2Nm)))
                return null;
            exact = baseline with
            {
                Acquisition = a with
                {
                    IntervalNm = scan.EditInterval ? b.IntervalNm : a.IntervalNm,
                    SpeedNmPerMin = scan.EditSpeed ? b.SpeedNmPerMin : a.SpeedNmPerMin,
                },
                AnalyticalWavelengthNm = scan.EditSignalStart ? working.AnalyticalWavelengthNm : baseline.AnalyticalWavelengthNm,
                Quant = q with
                {
                    OrdinateMode = ordinate,
                    BaselineMode = baselineMode,
                    SignalStartNm = scan.EditSignalStart ? p.SignalStartNm : q.SignalStartNm,
                    SignalEndNm = scan.EditSignalEnd ? p.SignalEndNm : q.SignalEndNm,
                    BasePoint1Nm = scan.EditBasePoint1 ? p.BasePoint1Nm : q.BasePoint1Nm,
                    BasePoint2Nm = scan.EditBasePoint2 ? p.BasePoint2Nm : q.BasePoint2Nm,
                },
            };
        }
        if (edits.Wavelength is { } wave)
        {
            if (exact is not WavelengthQuantMethodConfiguration baseline || submitted is not WavelengthQuantMethodConfiguration working ||
                (!wave.EditAnalyticalWavelengthId && wave.Analysis is null) ||
                (wave.EditAnalyticalWavelengthId && (baseline.AnalyticalWavelengthId == working.AnalyticalWavelengthId ||
                 !baseline.Wavelengths.Any(row => row.Id == working.AnalyticalWavelengthId))))
                return null;
            if (wave.EditAnalyticalWavelengthId)
                baseline = baseline with { AnalyticalWavelengthId = working.AnalyticalWavelengthId };
            var withAnalysis = wave.Analysis is { } analysis ? ApplyPreparedWaveAnalysis(baseline, working, analysis) : baseline;
            if (withAnalysis is null) return null;
            exact = withAnalysis;
        }
        return exact;
    }

    private static WavelengthQuantMethodConfiguration? ApplyPreparedWaveAnalysis(
        WavelengthQuantMethodConfiguration baseline,
        WavelengthQuantMethodConfiguration working,
        MethodPreparedWaveAnalysisEdits edits)
    {
        if (baseline.Quant is not { } q || working.Quant is not { } p ||
            (!edits.EditBaselineMode && !edits.EditBasePoint1 && !edits.EditBasePoint2 && !edits.EditOrdinateMode && !edits.EditSignalEnd))
            return null;
        var mode = edits.EditBaselineMode ? p.BaselineMode : q.BaselineMode;
        var ordinate = edits.EditOrdinateMode ? p.OrdinateMode : q.OrdinateMode;
        bool Existing(Guid? id) => id is not null && baseline.Wavelengths.Any(row => row.Id == id);
        if ((edits.EditBaselineMode && (mode is not ("None" or "OnePoint" or "TwoPoint") || mode == q.BaselineMode)) ||
            (edits.EditBasePoint1 && (!QuantAnalysisRules.UsesFirstBaseline(mode) || !Existing(p.BasePoint1WavelengthId) || p.BasePoint1WavelengthId == q.BasePoint1WavelengthId)) ||
            (edits.EditBasePoint2 && (mode != "TwoPoint" || !Existing(p.BasePoint2WavelengthId) || p.BasePoint2WavelengthId == q.BasePoint2WavelengthId)) ||
            (edits.EditOrdinateMode && (ordinate is not ("Wavelength" or "PeakHeight" or "PeakArea") || ordinate == q.OrdinateMode)) ||
            (edits.EditSignalEnd && (!QuantAnalysisRules.IsPeak(ordinate) || !Existing(p.SignalEndWavelengthId) || p.SignalEndWavelengthId == q.SignalEndWavelengthId)))
            return null;
        return baseline with
        {
            Quant = q with
            {
                BaselineMode = mode,
                BasePoint1WavelengthId = edits.EditBasePoint1 ? p.BasePoint1WavelengthId : q.BasePoint1WavelengthId,
                BasePoint2WavelengthId = edits.EditBasePoint2 ? p.BasePoint2WavelengthId : q.BasePoint2WavelengthId,
                OrdinateMode = ordinate,
                SignalEndWavelengthId = edits.EditSignalEnd ? p.SignalEndWavelengthId : q.SignalEndWavelengthId,
            },
        };
    }

    private static bool HasEffectivePreparedStandardLevel(MethodConfiguration exact)
    {
        if (CalibrationOf(exact) is not { } calibration ||
            !MethodCalibrationRules.ReadDecimal(calibration.StandardLevel, out var wanted) || wanted <= 0 ||
            exact.SampleTemplate is not { Rows: { } rows })
            return false;
        // Use the same exact concentration evaluation as ordinary validation, on the
        // verified resulting rows and response exclusions, never the preview's fallback selection.
        var issues = new List<MethodValidationIssue>();
        var levels = MethodSamplePreparationRules.EffectiveConcentrations(exact, issues);
        if (levels is null || issues.Count != 0)
            return false;
        var excluded = calibration.Standards.Where(entry => entry.Excluded).Select(entry => entry.RowId).ToHashSet();
        return rows.Any(row => row.Type == "Standard" && !excluded.Contains(row.Id) &&
            levels.TryGetValue(row.Id, out var concentration) && concentration == wanted);
    }

    private static MethodCalibrationSettings? CalibrationOf(MethodConfiguration configuration) => configuration switch
    {
        ScanningQuantMethodConfiguration scan => scan.Calibration,
        WavelengthQuantMethodConfiguration discrete => discrete.Calibration,
        _ => null,
    };

    private static MethodConfiguration? WithCalibration(MethodConfiguration configuration, MethodCalibrationSettings calibration) =>
        configuration switch
        {
            ScanningQuantMethodConfiguration scan => scan with { Calibration = calibration },
            WavelengthQuantMethodConfiguration discrete => discrete with { Calibration = calibration },
            _ => null,
        };
}
