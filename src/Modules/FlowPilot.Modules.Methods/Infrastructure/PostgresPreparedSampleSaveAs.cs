using System.Text.Json;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods
{
    private static CreationDestination PrepareSampleOnlySaveAs(MethodDraftOrigin origin, MethodOriginSnapshot snapshot,
        MethodRow? current, MethodConfiguration saved, MethodConfiguration submitted, MethodPreparationSupport clientSupport,
        bool hasExactOptics, IReadOnlyList<MethodPreparedCalibrationEdit>? calibrationEdits)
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
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var edited = working.Rows[i];
            if (row.Type != "Sample" || row.Id != edited.Id || Equals(row.DissolvedSolid, edited.DissolvedSolid)) continue;
            if (edited.DissolvedSolid is not { } preparation || string.IsNullOrWhiteSpace(preparation.WeightMg) ||
                string.IsNullOrWhiteSpace(preparation.PreparationVolumeMl) ||
                (mode == MethodPreparationSupport.DissolvedAndDilution &&
                 (string.IsNullOrWhiteSpace(preparation.Dilution?.AliquotVolumeMl) ||
                  string.IsNullOrWhiteSpace(preparation.Dilution?.FinalVolumeMl))))
                return InvalidDestination($"configuration.sampleTemplate.rows[{i}].dissolvedSolid",
                    "MethodPreparedSaveAsIncompleteSample", "请补全已编辑的普通样品制备输入后再另存。");
            rows[i] = row with { DissolvedSolid = preparation };
        }

        // Reconstruct only the explicitly supported edits. Whole-config equality
        // rejects all other authored changes; storing the reconstruction preserves
        // original decimal scales, response order and explicit nulls.
        var exact = saved with { SampleTemplate = template with { Rows = rows } };
        if (calibrationEdits is not null)
        {
            var withCalibration = ApplyPreparedCalibrationEdits(exact, calibrationEdits);
            if (withCalibration is null)
                return InvalidDestination("preparedCalibrationEdits", "MethodPreparedCalibrationEditsInvalid",
                    "校准修改必须明确引用不同的已有标准响应，并至少改变响应或排除状态。");
            exact = withCalibration;
        }
        return JsonElement.DeepEquals(JsonSerializer.SerializeToElement(exact, JsonOptions),
                JsonSerializer.SerializeToElement(submitted, JsonOptions))
            ? new(null, ExactSource: exact) : calibrationEdits is null ? SampleOnlyChangeRequired()
            : InvalidDestination("configuration", "MethodPreparedCalibrationEditsMismatch",
                "另存配置必须与来源及明确提交的标准响应修改一致。");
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
