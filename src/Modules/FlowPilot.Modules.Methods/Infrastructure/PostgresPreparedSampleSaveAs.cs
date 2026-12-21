using System.Text.Json;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods
{
    private static CreationDestination PrepareDerivedSaveAs(MethodDraftOrigin origin, MethodOriginSnapshot snapshot,
        MethodRow? current, MethodConfiguration saved, MethodConfiguration submitted, MethodPreparationSupport clientSupport,
        bool hasExactOptics, IReadOnlyList<MethodPreparedCalibrationEdit>? calibrationEdits, MethodPreparedQuantEdits? quantEdits,
        MethodPreparedCalibrationModelEdits? modelEdits, MethodPreparedWorkingCopySettingsEdits? settingsEdits,
        IReadOnlyList<MethodPreparedCalibrationEdit>? calibrationAppends, int copyVersion, bool allowSampleTextEdits, bool allowSampleDisplayEdits)
    {
        if (current is null || current.ArchivedAtUtc is not null || current.LatestPublishedRevisionId is not null)
            return new(null, new(Conflict: new("MethodPreparedSaveAsSourceUnavailable",
                "仅可另存当前未发布、未归档的样品制备草稿。")));
        if (current.DraftVersion != origin.SourceDraftVersion || current.DraftConfigurationJson != snapshot.DraftConfigurationJson)
            return new(null, new(Conflict: new("MethodPreparedSaveAsSourceChanged",
                "来源草稿已变化。未保存的编辑仍在原方法中，请核对当前版本后再另存。")));

        var mode = ClonePreparation(saved);
        if (mode == MethodPreparationSupport.None || clientSupport < mode || ClonePreparation(submitted) != mode ||
            saved.SampleTemplate is not { } template || submitted.SampleTemplate is not { } working ||
            HasRowAccessories(template) || HasRowAccessories(working))
            return InvalidDestination("origin", "MethodPreparedCopyUnavailable",
                "仅支持另存 Lambda 365+ 已启用制备的 mg/mL 定量草稿，不支持附件、处理链或更改制备模式。");
        if (!hasExactOptics)
            return InvalidDestination("configuration", "MethodPreparedSaveAsPrecisionUnavailable",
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
                return InvalidDestination("preparedQuantEdits", "MethodPreparedQuantEditsCombinationUnavailable",
                    "暂不支持在同一次另存中同时提交定量和普通样品制备修改。");
            if (edited.DissolvedSolid is not { } preparation || string.IsNullOrWhiteSpace(preparation.WeightMg) ||
                string.IsNullOrWhiteSpace(preparation.PreparationVolumeMl) ||
                (mode == MethodPreparationSupport.DissolvedAndDilution &&
                 (string.IsNullOrWhiteSpace(preparation.Dilution?.AliquotVolumeMl) ||
                  string.IsNullOrWhiteSpace(preparation.Dilution?.FinalVolumeMl))))
                return InvalidDestination($"configuration.sampleTemplate.rows[{i}].dissolvedSolid",
                    "MethodPreparedSaveAsIncompleteSample", "请补全已编辑的普通样品制备输入后再另存。");
            rows[i] = row with { DissolvedSolid = preparation };
            if (isStandardControl) changedStandardControl = true;
            else changedSample = true;
        }

        if (allowSampleTextEdits && !ApplyPreparedSampleText(rows, working.Rows))
            return InvalidDestination("preparedSampleTextEditsVersion", "MethodPreparedSampleTextChangeRequired",
                "请至少修改一个现有普通样品的名称、说明或备注。");

        // Reconstruct only the explicitly supported edits. Whole-config equality
        // rejects all other authored changes; storing the reconstruction preserves
        // original decimal scales, response order and explicit nulls.
        if (allowSampleDisplayEdits && !SampleDisplayChanged(template, working))
            return InvalidDestination("preparedSampleDisplayEditsVersion", "MethodPreparedSampleDisplayChangeRequired",
                "请先应用一项实际改动的样品表显示设置。");
        var resultTable = template with { Rows = rows, Display = allowSampleDisplayEdits ? working.Display : template.Display };
        var exact = saved with { SampleTemplate = resultTable };
        if (copyVersion == 5 && !changedStandardControl)
            return InvalidDestination("configuration.sampleTemplate", "MethodPreparedStandardControlChangeRequired",
                "至少修改一个现有标准或质控样品的当前制备输入后才能使用此另存。");
        if (copyVersion == 4 && !changedSample && calibrationEdits is null)
            return InvalidDestination("configuration", "MethodPreparedCompositionRequired",
                "合并另存至少需要一项定量修改和一项普通样品制备或已有标准响应/排除状态的修改。");
        if (copyVersion == 6 && !changedSample && !changedStandardControl && !allowSampleTextEdits && !allowSampleDisplayEdits &&
            calibrationEdits is null && quantEdits is null && modelEdits is null && settingsEdits is null && calibrationAppends is null)
            return InvalidDestination("configuration", "MethodPreparedWorkingCopyChangeRequired",
                "请至少提交一项实际修改，或直接另存已保存的配置。");
        if (calibrationEdits is not null)
        {
            var withCalibration = ApplyPreparedCalibrationEdits(exact, calibrationEdits);
            if (withCalibration is null)
                return InvalidDestination("preparedCalibrationEdits", "MethodPreparedCalibrationEditsInvalid",
                    "校准修改必须明确引用不同的已有标准响应，并至少改变响应或排除状态。");
            exact = withCalibration;
        }
        if (calibrationAppends is not null)
        {
            var withAppends = AppendPreparedCalibrationEntries(exact, calibrationAppends);
            if (withAppends is null)
                return InvalidDestination("preparedCalibrationAppends", "MethodPreparedCalibrationAppendsInvalid",
                    "每项新增响应必须引用不同的现有标准样品，且不能引用已有响应条目。请输入响应值或明确排除此行。");
            exact = withAppends;
        }
        if (settingsEdits is not null)
        {
            var withSettings = ApplyPreparedWorkingCopySettings(exact, submitted, settingsEdits);
            if (withSettings is null)
                return InvalidDestination("preparedWorkingCopySettingsEdits", "MethodPreparedWorkingCopySettingsEditsInvalid",
                    "请选择确有更改且适用于当前配置的设置；信号起点必须与精确定量波长一致。");
            exact = withSettings;
        }
        if (quantEdits is not null)
        {
            var withQuant = ApplyPreparedQuantEdits(exact, submitted, quantEdits);
            if (withQuant is null)
                return InvalidDestination("preparedQuantEdits", "MethodPreparedQuantEditsInvalid",
                    "定量修改必须明确选择已更改的分析物名称、扫描端点或已有离散波长。");
            exact = withQuant;
        }
        if (modelEdits is not null)
        {
            var withModel = ApplyPreparedCalibrationModel(exact, submitted, modelEdits);
            if (withModel is null)
                return InvalidDestination("preparedCalibrationModelEdits", "MethodPreparedCalibrationModelEditsInvalid",
                    "请选择适用于当前校准类型且确实更改的校准字段。");
            exact = withModel;
        }
        if ((modelEdits?.EditStandardLevel == true ||
             (settingsEdits?.Calibration?.EditType == true && CalibrationOf(exact)?.Type == "SingleStandard")) &&
            !HasEffectivePreparedStandardLevel(exact))
            return InvalidDestination("configuration.calibration.standardLevel", "MethodPreparedStandardLevelUnavailable",
                "请选择修改后仍参与单标准校准的有效正浓度水平。");
        if (JsonElement.DeepEquals(JsonSerializer.SerializeToElement(exact, JsonOptions),
            JsonSerializer.SerializeToElement(submitted, JsonOptions)))
            return new(null, ExactSource: exact);
        if (copyVersion == 6)
            return InvalidDestination("configuration", "MethodPreparedWorkingCopyMismatch",
                "工作副本只能包含已确认的样品制备、标准响应、校准模型或定量字段修改。");
        if (copyVersion == 5)
            return InvalidDestination("configuration", "MethodPreparedStandardControlMismatch",
                "另存只接受现有标准、质控和普通样品的当前制备输入，不能更改其他设置。");
        if (copyVersion == 4)
            return InvalidDestination("configuration", "MethodPreparedCompositionMismatch",
                "合并另存配置必须与来源及提交的普通样品、标准响应或定量修改一致。");
        if (quantEdits is not null)
            return InvalidDestination("configuration", "MethodPreparedQuantEditsMismatch",
                "另存配置必须与来源及明确提交的定量修改一致。");
        return calibrationEdits is null ? SampleOnlyChangeRequired()
            : InvalidDestination("configuration", "MethodPreparedCalibrationEditsMismatch",
                "另存配置必须与来源及明确提交的标准响应修改一致。");
    }

    private static MethodConfiguration? ApplyPreparedQuantEdits(MethodConfiguration saved,
        MethodConfiguration submitted, MethodPreparedQuantEdits edits)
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
        return discrete with { Wavelengths = exact,
            Quant = edits.EditComponentName ? discreteQuant with { ComponentName = editedQuant.ComponentName } : discreteQuant };
    }

    private static MethodConfiguration? ApplyPreparedCalibrationEdits(MethodConfiguration exact,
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

    private static MethodConfiguration? AppendPreparedCalibrationEntries(MethodConfiguration exact,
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

    private static MethodConfiguration? ApplyPreparedCalibrationModel(MethodConfiguration exact, MethodConfiguration submitted,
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

    private static bool HasRowAccessories(MethodSampleTemplate template) => template.Rows is null || template.Rows.Any(row =>
        row is null || row.Cell is not null || row.TargetTemperatureCOverride is not null || row.AutoSampler is not null || row.Sipper is not null);

    private static CreationDestination SampleOnlyChangeRequired() =>
        InvalidDestination("configuration", "MethodPreparedSaveAsSampleInputsOnly",
            "当前仅支持另存普通样品的制备输入，不能带入其他未保存的配置更改。");
}
