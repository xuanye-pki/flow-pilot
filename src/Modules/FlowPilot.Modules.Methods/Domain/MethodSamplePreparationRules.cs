using System.Globalization;
using System.Numerics;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodSamplePreparationRules
{
    private const string DissolvedSolid = "DissolvedSolid";
    private const string DissolvedAndDilution = "DissolvedAndDilution";
    private const string Path = "configuration.sampleTemplate";
    private const decimal MaxVolumeMl = 999999.99m;

    private static readonly MethodValidationIssue UpgradeRequired = new(
        Path + ".preparationMode", "MethodPreparationClientUnsupported", "此方法使用样品制备数据。请使用支持溶解固体制备的 Flow Pilot 版本。");
    private static readonly MethodValidationIssue DilutionUpgradeRequired = new(
        Path + ".preparationMode", "MethodPreparationClientUnsupported", "此方法包含溶解固体加稀释数据。请使用支持此制备方式的 Flow Pilot 版本。");

    internal static MethodValidationIssue? ClientIssue(MethodSampleTemplate template, MethodPreparationSupport support)
    {
        var required = template.RequiredPreparationSupport;
        if (required <= support) return null;
        return required == MethodPreparationSupport.DissolvedAndDilution ? DilutionUpgradeRequired : UpgradeRequired;
    }

    internal static bool IsDerived(string? mode) => mode is DissolvedSolid or DissolvedAndDilution;

    internal static readonly MethodValidationIssue MissingMarker = new(
        Path + ".preparationMode", "MissingSamplePreparationMode", "不能移除样品制备配置。需要停用时请选择手工浓度。");

    internal static Dictionary<Guid, decimal>? EffectiveConcentrations(
        MethodConfiguration configuration, List<MethodValidationIssue> issues)
    {
        if (configuration.SampleTemplate is not { } template) return null;
        var rows = template.Rows ?? [];
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i]?.PreparationOverrides is not { } inputs) continue;
            var path = $"{Path}.rows[{i}].preparationOverrides";
            if (configuration is ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration || template.PreparationMode is null)
            {
                issues.Add(new(path, "MethodPreparationUnavailable", "仅非定量制备模式支持样品行覆盖值。"));
                continue;
            }
            void Check(string? value, string key, decimal? max = MaxVolumeMl)
            {
                if (value is null) return;
                if (value.Length > 64 || value.Contains('\0') || !MethodCalibrationRules.ReadDecimal(value.Trim(), out var number)
                    || number <= 0 || number > max)
                    issues.Add(new($"{path}.{key}", "InvalidSamplePreparationInput", max is null
                        ? "请输入大于 0 的有效数值。" : "体积必须大于 0 且不超过 999999.99 mL。"));
            }
            Check(inputs.WeightMg, "weightMg", null);
            Check(inputs.PreparationVolumeMl, "preparationVolumeMl");
            Check(inputs.AliquotVolumeMl, "aliquotVolumeMl");
            Check(inputs.FinalVolumeMl, "finalVolumeMl");
            Check(inputs.SubstrateConcentration, "substrateConcentration", null);
            Check(inputs.StartingVolumeMl, "startingVolumeMl");
            Check(inputs.AddedVolumeMl, "addedVolumeMl");
        }
        var hasRowPreparation = template.Rows?.Any(row => row?.DissolvedSolid is not null) == true;
        if (configuration is not (ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration))
        {
            if (hasRowPreparation)
                issues.Add(new(Path + ".preparationMode", "MethodPreparationUnavailable", "样品制备仅支持扫描定量和波长定量。"));
            return null;
        }
        if (template.PreparationMode is null && !hasRowPreparation) return null;
        var unit = configuration switch
        {
            ScanningQuantMethodConfiguration scan => scan.Quant?.ConcentrationUnit,
            WavelengthQuantMethodConfiguration discrete => discrete.Quant?.ConcentrationUnit,
            _ => null,
        };
        if (template.PreparationMode is not ("Concentration" or DissolvedSolid or DissolvedAndDilution))
        {
            issues.Add(new(Path + ".preparationMode", "InvalidSamplePreparationMode", "请选择手工浓度、溶解固体或溶解固体加稀释；不支持其他制备方式。"));
            return null;
        }

        var active = IsDerived(template.PreparationMode);
        var dilution = template.PreparationMode == DissolvedAndDilution;
        var supportedUnit = unit == "mg/mL";
        if (active && !supportedUnit)
            issues.Add(new("configuration.quant.concentrationUnit", "SamplePreparationUnitUnavailable", dilution
                ? "溶解固体加稀释仅支持 mg/mL；重量以 mg、体积以 mL 输入，不进行自动单位换算。"
                : "溶解固体制备仅支持 mg/mL；重量以 mg、制备体积以 mL 输入，不进行自动单位换算。"));

        Dictionary<Guid, decimal>? effective = active && supportedUnit ? [] : null;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not { } row) continue;
            var field = $"{Path}.rows[{i}].dissolvedSolid";
            var raw = row.DissolvedSolid;
            var required = row.Type is "Standard" or "Control";
            var weight = Read(raw?.WeightMg, field + ".weightMg", active, required, null, issues);
            var volume = Read(raw?.PreparationVolumeMl, field + ".preparationVolumeMl", active, required, MaxVolumeMl, issues);
            var aliquot = Read(raw?.Dilution?.AliquotVolumeMl, field + ".dilution.aliquotVolumeMl", dilution, required, MaxVolumeMl, issues, dilutionField: true);
            var final = Read(raw?.Dilution?.FinalVolumeMl, field + ".dilution.finalVolumeMl", dilution, required, MaxVolumeMl, issues, dilutionField: true);
            if (effective is null) continue;
            if (dilution)
            {
                if (weight is { } w && volume is { } preparationMl && aliquot is { } a && final is { } finalMl)
                {
                    if (DilutedConcentration(w, preparationMl, a, finalMl) is { } derived) effective.TryAdd(row.Id, derived);
                    else issues.Add(new(field + ".dilution.finalVolumeMl", "SamplePreparationConcentrationOutOfRange",
                        "重量、制备体积及稀释比例计算出的浓度超出可表示的正浓度范围。"));
                }
                continue;
            }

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

    private const string SolidRequired = "定量标准和质控样品需输入重量及制备体积。";
    private const string DilutionRequired = "定量标准和质控样品需输入取液体积及终体积。";

    private static decimal? Read(string? raw, string field, bool active, bool required, decimal? max,
        List<MethodValidationIssue> issues, bool dilutionField = false)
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
                issues.Add(new(field, "MissingSamplePreparationInput", dilutionField ? DilutionRequired : SolidRequired));
            return null;
        }
        if (!MethodCalibrationRules.ReadDecimal(raw.Trim(), out var parsed) || parsed <= 0 || max is { } limit && parsed > limit)
        {
            issues.Add(new(field, "InvalidSamplePreparationInput", max is not null
                ? dilutionField
                    ? "稀释体积必须是大于 0 且不超过 999999.99 mL 的有效数值。"
                    : "制备体积必须是大于 0 且不超过 999999.99 mL 的有效数值。"
                : "重量必须是大于 0 mg 的有效数值。"));
            return null;
        }
        return parsed;
    }

    private static decimal? DilutedConcentration(decimal weight, decimal preparation, decimal aliquot, decimal final)
    {
        // Inputs are already positive, exact CLR decimals. Calculate W*A/(P*F) as one
        // bounded rational; intermediate overflow/underflow must not discard a valid result.
        static (BigInteger Coefficient, int Scale) Parts(decimal value)
        {
            Span<int> bits = stackalloc int[4];
            decimal.GetBits(value, bits);
            return (((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0],
                (bits[3] >> 16) & 0xff);
        }
        var (w, sw) = Parts(weight);
        var (p, sp) = Parts(preparation);
        var (a, sa) = Parts(aliquot);
        var (f, sf) = Parts(final);
        var numerator = w * a;
        var denominator = p * f;
        var shift = sp + sf - sw - sa;
        if (shift > 0) numerator *= BigInteger.Pow(10, shift);
        if (shift < 0) denominator *= BigInteger.Pow(10, -shift);

        var coefficientMax = (BigInteger.One << 96) - 1;
        var tenToScale = BigInteger.Pow(10, 28);
        if (numerator > coefficientMax * denominator) return null;
        for (byte scale = 28; ; scale--, tenToScale /= 10)
        {
            var coefficient = BigInteger.DivRem(numerator * tenToScale, denominator, out var remainder);
            var twiceRemainder = remainder * 2;
            if (twiceRemainder > denominator || (twiceRemainder == denominator && !coefficient.IsEven)) coefficient++;
            if (coefficient.IsZero) return null;
            // Recompute from the exact ratio if a rounded coefficient carries past 96 bits.
            if (coefficient <= coefficientMax)
                return new decimal(unchecked((int)(uint)(coefficient & uint.MaxValue)),
                    unchecked((int)(uint)((coefficient >> 32) & uint.MaxValue)),
                    unchecked((int)(uint)(coefficient >> 64)), false, scale);
            if (scale == 0) return null;
        }
    }

    internal static IReadOnlyDictionary<Guid, string>? Project(Dictionary<Guid, decimal>? concentrations) =>
        concentrations?.ToDictionary(entry => entry.Key, entry =>
            entry.Value.ToString("0.############################", CultureInfo.InvariantCulture));
}
