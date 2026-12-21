using System.Text.Json;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods
{
    private static CreationDestination PrepareSampleOnlySaveAs(MethodDraftOrigin origin, MethodOriginSnapshot snapshot,
        MethodRow? current, MethodConfiguration saved, MethodConfiguration submitted, MethodPreparationSupport clientSupport,
        bool hasExactOptics, IReadOnlyList<MethodPreparedCalibrationEdit>? calibrationEdits, MethodPreparedQuantEdits? quantEdits,
        bool allowComposition, bool allowStandardControl)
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
            if (quantEdits is not null && !allowComposition)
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

        // Reconstruct only the explicitly supported edits. Whole-config equality
        // rejects all other authored changes; storing the reconstruction preserves
        // original decimal scales, response order and explicit nulls.
        var exact = saved with { SampleTemplate = template with { Rows = rows } };
        if (allowStandardControl && !changedStandardControl)
            return InvalidDestination("configuration.sampleTemplate", "MethodPreparedStandardControlChangeRequired",
                "至少修改一个现有标准或质控样品的当前制备输入后才能使用此另存。");
        if (allowComposition && !changedSample && calibrationEdits is null)
            return InvalidDestination("configuration", "MethodPreparedCompositionRequired",
                "合并另存至少需要一项定量修改和一项普通样品制备或已有标准响应/排除状态的修改。");
        if (calibrationEdits is not null)
        {
            var withCalibration = ApplyPreparedCalibrationEdits(exact, calibrationEdits);
            if (withCalibration is null)
                return InvalidDestination("preparedCalibrationEdits", "MethodPreparedCalibrationEditsInvalid",
                    "校准修改必须明确引用不同的已有标准响应，并至少改变响应或排除状态。");
            exact = withCalibration;
        }
        if (quantEdits is not null)
        {
            var withQuant = ApplyPreparedQuantEdits(exact, submitted, quantEdits);
            if (withQuant is null)
                return InvalidDestination("preparedQuantEdits", "MethodPreparedQuantEditsInvalid",
                    "定量修改必须明确选择已更改的分析物名称、扫描端点或已有离散波长。");
            exact = withQuant;
        }
        if (JsonElement.DeepEquals(JsonSerializer.SerializeToElement(exact, JsonOptions),
            JsonSerializer.SerializeToElement(submitted, JsonOptions)))
            return new(null, ExactSource: exact);
        if (allowStandardControl)
            return InvalidDestination("configuration", "MethodPreparedStandardControlMismatch",
                "另存只接受现有标准、质控和普通样品的当前制备输入，不能更改其他设置。");
        if (allowComposition)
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
        var settings = exact switch
        {
            ScanningQuantMethodConfiguration scan => scan.Calibration,
            WavelengthQuantMethodConfiguration discrete => discrete.Calibration,
            _ => null,
        };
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

        var updated = settings with { Standards = exactStandards };
        return exact switch
        {
            ScanningQuantMethodConfiguration scan => scan with { Calibration = updated },
            WavelengthQuantMethodConfiguration discrete => discrete with { Calibration = updated },
            _ => null,
        };
    }

    private static bool HasRowAccessories(MethodSampleTemplate template) => template.Rows is null || template.Rows.Any(row =>
        row is null || row.Cell is not null || row.TargetTemperatureCOverride is not null || row.AutoSampler is not null || row.Sipper is not null);

    private static CreationDestination SampleOnlyChangeRequired() =>
        InvalidDestination("configuration", "MethodPreparedSaveAsSampleInputsOnly",
            "当前仅支持另存普通样品的制备输入，不能带入其他未保存的配置更改。");
}
