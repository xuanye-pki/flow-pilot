using System.Globalization;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodSamplePreparationRules
{
    internal const string DissolvedSolid = "DissolvedSolid";
    private const string Path = "configuration.sampleTemplate";
    private const decimal MaxVolumeMl = 999999.99m;

    internal static readonly MethodValidationIssue UpgradeRequired = new(
        Path + ".preparationMode", "MethodPreparationClientUnsupported", "此方法使用样品制备数据。请使用支持溶解固体制备的 Flow Pilot 版本。");
    internal static readonly MethodValidationIssue MissingMarker = new(
        Path + ".preparationMode", "MissingSamplePreparationMode", "不能移除样品制备配置。需要停用时请选择手工浓度。");

    internal static Dictionary<Guid, decimal>? EffectiveConcentrations(
        MethodConfiguration configuration, List<MethodValidationIssue> issues)
    {
        if (configuration.SampleTemplate is not { RequiresPreparationClient: true } template) return null;
        var unit = configuration switch
        {
            ScanningQuantMethodConfiguration scan => scan.Quant?.ConcentrationUnit,
            WavelengthQuantMethodConfiguration discrete => discrete.Quant?.ConcentrationUnit,
            _ => null,
        };
        if (configuration is not (ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration))
        {
            issues.Add(new(Path + ".preparationMode", "MethodPreparationUnavailable", "样品制备仅支持扫描定量和波长定量。"));
            return null;
        }
        if (template.PreparationMode is not ("Concentration" or DissolvedSolid))
        {
            issues.Add(new(Path + ".preparationMode", "InvalidSamplePreparationMode", "请选择手工浓度或溶解固体；不支持其他制备方式。"));
            return null;
        }

        var active = template.PreparationMode == DissolvedSolid;
        var supportedUnit = unit == "mg/mL";
        if (active && !supportedUnit)
            issues.Add(new("configuration.quant.concentrationUnit", "SamplePreparationUnitUnavailable", "溶解固体制备仅支持 mg/mL；重量以 mg、制备体积以 mL 输入，不进行自动单位换算。"));

        Dictionary<Guid, decimal>? effective = active && supportedUnit ? [] : null;
        var rows = template.Rows ?? [];
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not { } row) continue;
            var field = $"{Path}.rows[{i}].dissolvedSolid";
            var raw = row.DissolvedSolid;
            var required = row.Type is "Standard" or "Control";
            var weight = Read(raw?.WeightMg, field + ".weightMg", active, required, null, issues);
            var volume = Read(raw?.PreparationVolumeMl, field + ".preparationVolumeMl", active, required, MaxVolumeMl, issues);
            if (effective is null) continue;

            decimal? concentration = null;
            if (weight is { } mass && volume is { } volumeMl)
            {
                try
                {
                    var ratio = mass / volumeMl;
                    if (ratio > 0) concentration = ratio;
                }
                catch (OverflowException)
                {
                    // The ratio can be outside decimal's positive finite range even with valid inputs.
                }
                if (concentration is null)
                    issues.Add(new(field + ".preparationVolumeMl", "SamplePreparationConcentrationOutOfRange",
                        "重量与制备体积的比值超出可表示的正浓度范围。"));
            }
            if (concentration is { } value) effective.TryAdd(row.Id, value);
        }
        return effective;
    }

    private static decimal? Read(string? raw, string field, bool active, bool required, decimal? max,
        List<MethodValidationIssue> issues)
    {
        // A dormant value is retained as text, not interpreted or cleared.
        if (raw is { } supplied && (supplied.Length > 64 || supplied.Contains('\0')))
        {
            issues.Add(new(field, "InvalidSamplePreparationText", "制备输入不可包含空字符，且最多 64 字符。"));
            return null;
        }
        if (!active) return null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (required)
                issues.Add(new(field, "MissingSamplePreparationInput", "定量标准和质控样品需输入重量及制备体积。"));
            return null;
        }
        if (!MethodCalibrationRules.ReadDecimal(raw.Trim(), out var parsed) || parsed <= 0 || max is { } limit && parsed > limit)
        {
            issues.Add(new(field, "InvalidSamplePreparationInput", max is not null
                ? "制备体积必须是大于 0 且不超过 999999.99 mL 的有效数值。"
                : "重量必须是大于 0 mg 的有效数值。"));
            return null;
        }
        return parsed;
    }

    internal static IReadOnlyDictionary<Guid, string>? Project(Dictionary<Guid, decimal>? concentrations) =>
        concentrations?.ToDictionary(entry => entry.Key, entry =>
            entry.Value.ToString("0.############################", CultureInfo.InvariantCulture));
}
