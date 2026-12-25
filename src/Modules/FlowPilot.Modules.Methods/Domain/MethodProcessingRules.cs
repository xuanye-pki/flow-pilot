using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodProcessingRules
{
    private const int MaxSteps = 64;

    // Spectrum UV 95cca4f, src/utils/processingChain.ts.
    private static readonly string[] AllTypes =
        ["Smooth", "Derivative", "Normalize", "Arithmetic", "Difference", "ConvertX", "ConvertY",
            "Interpolate", "PeakTable", "Equation"];

    internal static IEnumerable<MethodCapability> Capabilities(IMethodInstrumentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.GetProducts()
            .SelectMany(product => Capabilities(product.Model, product.Tier, catalog));
    }

    internal static IEnumerable<MethodCapability> Capabilities(
        string model,
        string tier,
        IMethodInstrumentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.GetProducts().Any(product =>
            string.Equals(product.Model, model, StringComparison.Ordinal) &&
            string.Equals(product.Tier, tier, StringComparison.Ordinal))
            ? Capabilities(model, tier)
            : [];
    }

    internal static IEnumerable<MethodCapability> Capabilities(string model, string tier)
    {
        foreach (var type in new[] { "Scan", "ScanningQuant", "WavelengthProgram", "WavelengthQuant", "TimeDrive", "ThermalDenaturation" })
        {
            if (type == "ThermalDenaturation" && !MethodThermalRampRules.SupportsOfflineConfiguration(model)) continue;
            yield return new(model, tier, type, AllTypes.Where(t => Allows(type, false, t)).ToArray(),
                AllTypes.Where(t => Allows(type, true, t)).ToArray(), MaxSteps);
        }
    }

    private static bool Allows(string methodType, bool post, string type)
    {
        if (post)
            return type == "Equation" && methodType is "ScanningQuant" or "WavelengthQuant" or "TimeDrive";

        return methodType switch
        {
            "Scan" => AllTypes.Contains(type),
            "ScanningQuant" => type is "Equation" or "Arithmetic" or "ConvertY" or "Derivative" or "Difference" or "Normalize" or "Smooth",
            "WavelengthProgram" => type == "Equation",
            "TimeDrive" => type != "Difference" && AllTypes.Contains(type),
            "ThermalDenaturation" => type != "ConvertX" && AllTypes.Contains(type),
            _ => false,
        };
    }

    public static void Validate(MethodConfiguration configuration, List<MethodValidationIssue> issues)
    {
        if (configuration.Processing is not { } processing) return;
        var previous = new Dictionary<Guid, bool>();
        CheckChain(processing.PreProcessChain, "preProcessChain", post: false);
        CheckChain(processing.PostProcessChain, "postProcessChain", post: true);
        return;

        void CheckChain(IReadOnlyList<MethodProcessingStep>? steps, string chain, bool post)
        {
            var chainPath = $"configuration.processing.{chain}";
            if (steps is null || steps.Count > MaxSteps)
            {
                issues.Add(new(chainPath, "InvalidProcessingChain", $"处理链必须包含 0 到 {MaxSteps} 个步骤。"));
                return;
            }

            var hasPeakTable = false;
            var bounds = BaseAxisBounds(configuration);
            for (var i = 0; i < steps.Count; i++)
            {
                var path = $"{chainPath}[{i}]";
                void Add(string key, string code, string message) => issues.Add(new(
                    key.Length == 0 ? path : $"{path}.{key}", code, message));
                if (steps[i] is not { } step)
                {
                    Add("", "InvalidProcessingStep", "处理步骤不能为空。");
                    continue;
                }

                if (step.Type is null || !Allows(configuration.Type, post, step.Type))
                    Add("type", "UnsupportedProcessingStep", "当前方法的处理链不支持此步骤。");
                if (step.Type == "PeakTable")
                {
                    if (hasPeakTable)
                        Add("type", "DuplicatePeakTable", "每条处理链最多包含一个峰表步骤。");
                    hasPeakTable = true;
                }
                if (step.Type == "Equation" && (string.IsNullOrWhiteSpace(step.Name) || step.Name.Length > 100 || step.Name.Contains('\0')))
                    Add("name", "InvalidProcessingStepName", "请输入 1 到 100 个字符的公式名称。");

                if (step.DependsOn is null || step.DependsOn.Count > MaxSteps ||
                    step.DependsOn.Distinct().Count() != step.DependsOn.Count ||
                    step.DependsOn.Any(id => !previous.TryGetValue(id, out var enabled) || step.Enabled && !enabled))
                    Add("dependsOn", "InvalidProcessingDependency", "引用必须指向此前的步骤；启用步骤不能依赖停用步骤。");
                if (step.Id == Guid.Empty || !previous.TryAdd(step.Id, step.Enabled))
                    Add("id", "InvalidProcessingStepId", "每个处理步骤必须具有唯一的稳定标识。");

                var paired = step.Type == "PeakTable" && step.Parameters is { } peakParameters &&
                    (peakParameters.ContainsKey(MethodPeakThresholdPair.AbsorbanceKey) || peakParameters.ContainsKey(MethodPeakThresholdPair.TransmittanceKey));
                if (step.Parameters is null || step.Parameters.Count > (paired ? 15 : step.Type == "PeakTable" ? 13 : 8))
                {
                    Add("parameters", "InvalidProcessingParameters", "处理步骤参数无效。");
                    continue;
                }
                if (paired)
                {
                    if (configuration.Type != "Scan" || post)
                        Add("parameters", "UnsupportedPeakThresholdPair", "独立的吸光度和透射率峰阈值仅支持扫描方法草稿。");
                    foreach (var key in new[] { MethodPeakThresholdPair.AbsorbanceKey, MethodPeakThresholdPair.TransmittanceKey })
                        if (!step.Parameters.ContainsKey(key))
                            Add($"parameters.{key}", "InvalidProcessingParameters", "请分别填写吸光度和透射率峰阈值。");
                }
                foreach (var (key, value) in step.Parameters)
                    if (!ValidParameter(step.Type, key, value, paired))
                    {
                        var field = key is "start" or "end" or "delta" or "threshold" or "topCount" or "xDecimals" or "yDecimals"
                            or "xPrecisionMode" or "yPrecisionMode" or "xSignificantFigures" or "ySignificantFigures"
                            or MethodPeakThresholdPair.AbsorbanceKey or MethodPeakThresholdPair.TransmittanceKey
                            ? $"parameters.{key}" : "parameters";
                        Add(field, "InvalidProcessingParameters", "步骤参数不适用于此类型，或超出允许范围。");
                    }

                if (step.Type is "Arithmetic" or "Difference" &&
                    step.Parameters.Keys.Any(MethodSpectrumReference.IsPinField) && MethodSpectrumReference.Read(step.Parameters) is null)
                    Add("parameters.referenceAcquisitionId", "InvalidProcessingReference", "请重新选择完整的参考谱版本。");
                if (step.Equation is { } equation && (step.Type != "Equation" || !equation.IsWellFormed()))
                    Add("equation", "InvalidEquationDefinition", "公式或其输入声明超出草稿支持的范围。");

                if (!step.Enabled) continue;
                if (step.Type == "Equation" && step.Equation?.Condition is { } cond &&
                    !string.IsNullOrWhiteSpace(cond.TargetVariable))
                {
                    if (string.IsNullOrWhiteSpace(cond.Value1))
                        Add("equation.condition.value1", "InvalidEquationCondition", "条件格式启用后必须填写比较值。");
                    if (cond.Operator is "Between" or "NotBetween" && string.IsNullOrWhiteSpace(cond.Value2))
                        Add("equation.condition.value2", "InvalidEquationCondition", "区间条件格式必须填写第二个比较值。");
                }
                if (step.Type == "Smooth" && step.Parameters.GetValueOrDefault("overRange") == "true")
                {
                    CheckPosition("start");
                    CheckPosition("end");
                    if (ParseNumber(step.Parameters.GetValueOrDefault("start"), out var start) &&
                        ParseNumber(step.Parameters.GetValueOrDefault("end"), out var end) && start == end)
                        Add("parameters.start", "InvalidProcessingRange", "平滑范围的起点和终点不能相同。");
                }
                if (step.Type == "Normalize")
                {
                    if (step.Parameters.GetValueOrDefault("flag") == "AbscissaPoint")
                        CheckPosition("abscissaPoint");
                    else
                    {
                        CheckPosition("start");
                        CheckPosition("end");
                    }
                    if (step.Parameters.GetValueOrDefault("zeroPoint") == "Manualzero") CheckPosition("manualVal");
                }
                if (step.Type is "Interpolate" or "PeakTable")
                {
                    var hasStart = ParseNumber(step.Parameters.GetValueOrDefault("start"), out var start);
                    var hasEnd = ParseNumber(step.Parameters.GetValueOrDefault("end"), out var end);
                    // Older drafts had neither bound. Keep them readable and saveable unchanged.
                    // A partially configured new pair is not an executable preview.
                    if (hasStart != hasEnd)
                        Add(hasStart ? "parameters.end" : "parameters.start", "InvalidProcessingRange", "请同时填写起点和终点。");
                    CheckPosition("start");
                    CheckPosition("end");
                    if (step.Type == "Interpolate" && hasStart && hasEnd &&
                        ParseNumber(step.Parameters.GetValueOrDefault("delta"), out var delta))
                    {
                        if (start is >= -1_000_000_000m and <= 1_000_000_000m &&
                            end is >= -1_000_000_000m and <= 1_000_000_000m && delta > Math.Abs(end - start))
                            Add("parameters.delta", "InvalidProcessingRange", "重采样间隔不能超过起点和终点的跨度。");
                        if (start == end)
                            Add("parameters.end", "InvalidProcessingRange", "重采样起点和终点不能相同。");
                        bounds = (Math.Min(start, end), Math.Max(start, end));
                    }
                    if (step.Type == "PeakTable" && step.Parameters.GetValueOrDefault("peaks") == "false"
                        && step.Parameters.GetValueOrDefault("bases") != "true")
                        Add("parameters.peaks", "InvalidPeakTableFeatures", "请选择峰或谷。");
                }
                // A conversion changes the axis; the preview will use the current stored spectrum's bounds.
                if (step.Type == "ConvertX") bounds = null;

                void CheckPosition(string key)
                {
                    if (bounds is { } range && ParseNumber(step.Parameters.GetValueOrDefault(key), out var x) &&
                        (x < range.Min - 0.000001m || x > range.Max + 0.000001m))
                        Add($"parameters.{key}", "InvalidProcessingRange", "位置必须在采集轴范围内。");
                }
            }
        }
    }

    public static bool HasActiveSteps(MethodProcessingConfiguration? value) => value is not null &&
        (value.PreProcessChain.Any(step => step.Enabled) || value.PostProcessChain.Any(step => step.Enabled));

    public static string? Revision(MethodProcessingConfiguration? value)
    {
        if (value is null) return null;
        // Canonicalize only the unordered parts; chain order and IDs remain significant.
        static CanonicalStep[] Canonical(IReadOnlyList<MethodProcessingStep> steps) => steps.Select(step =>
            new CanonicalStep(step.Id, step.Type, step.Name, step.Enabled, step.DependsOn.Order().ToArray(),
                step.Parameters.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray(), step.Equation)).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new[] { Canonical(value.PreProcessChain), Canonical(value.PostProcessChain) });
        return $"p1-{Convert.ToHexStringLower(SHA256.HashData(bytes))}";
    }

    private sealed record CanonicalStep(Guid Id, string Type,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name, bool Enabled, Guid[] DependsOn,
        KeyValuePair<string, string>[] Parameters,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodEquationDefinition? Equation);

    private static bool ValidParameter(string? type, string key, string? value, bool paired)
    {
        // Paired mode retains the legacy literal for an exact round-trip, but detection never uses it.
        if (paired && key == "threshold")
            return value is { Length: <= 100 } && !value.Any(char.IsControl);
        if (value is null || value.Length is 0 or > 100 || value.Contains('\0')) return false;

        bool Number(out decimal number) => ParseNumber(value, out number);
        bool Whole(decimal min, decimal max) => Number(out var n) && n >= min && n <= max && n == decimal.Truncate(n);
        return (type, key) switch
        {
            // Older drafts allowed a larger set of odd widths. Keep them editable; the
            // frozen-source preview reports non-preset widths instead of rounding or rewriting them.
            ("Smooth" or "Derivative", "width") => Number(out var width) && width is >= 3 and <= 999 && width % 2m == 1m,
            ("Derivative", "order") => value is "1" or "2" or "3" or "4",
            ("Smooth", "smoothType") => value is "SavitzkyGolay" or "Triangular" or "BlockAverage",
            ("Smooth", "overRange") => value is "true" or "false",
            ("Smooth" or "Normalize", "start" or "end") or ("Normalize", "abscissaPoint" or "manualVal") => Number(out _),
            ("Normalize", "value") => Number(out var target) && target is >= 0.001m and <= 100m,
            ("Normalize", "flag") => value is "MaximumOrdinate" or "AbscissaPoint",
            ("Normalize", "zeroPoint") => value is "Off" or "Autozero" or "Manualzero",
            ("Arithmetic", "value") or ("Difference", "factor") => Number(out _),
            ("Arithmetic", "operator") => value is "+" or "-" or "*" or "/" or "log" or "ln" or "sqr" or "sqrt",
            ("Arithmetic", "operand") => value is "Constant" or "Reference",
            ("Difference", "autoFactor") => value is "true" or "false",
            ("Arithmetic" or "Difference", _) when MethodSpectrumReference.IsPinField(key) => true,
            ("ConvertX", "unit") => value is "nm" or "cm-1" or "um" or "A" or "s" or "min" or "h",
            ("ConvertY", "unit") => value is "A" or "%T" or "%R" or "log(1/R)" or "K-M",
            ("ConvertX", "delta") => Number(out var xDelta) && xDelta is >= 0.0001m and <= 10_000m,
            ("Interpolate", "delta") => Number(out var interval) && interval is >= 0.01m and <= 1000m,
            ("Interpolate" or "PeakTable", "start" or "end") => Number(out var bound) && bound is >= -1_000_000_000m and <= 1_000_000_000m,
            ("PeakTable", "threshold") => Number(out var threshold) && threshold is >= 0.00001m and <= 100m,
            ("PeakTable", MethodPeakThresholdPair.AbsorbanceKey) => IsExactPeakThreshold(value, 10),
            ("PeakTable", MethodPeakThresholdPair.TransmittanceKey) => IsExactPeakThreshold(value, 100),
            ("PeakTable", "peaks" or "bases" or "refinePosition") => value is "true" or "false",
            ("PeakTable", "topCount") => Whole(1, 199),
            ("PeakTable", "xDecimals" or "yDecimals") => TryPeakTableDecimalPlaces(value, out _),
            ("PeakTable", "xPrecisionMode" or "yPrecisionMode") => value is "DecimalPlace" or "SignificantFigure",
            ("PeakTable", "xSignificantFigures" or "ySignificantFigures") =>
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var figures) && figures is >= 1 and <= 15,
            ("Equation", "variableName") => ValidVariableName(value),
            _ => false,
        };
    }

    private static (decimal Min, decimal Max)? BaseAxisBounds(MethodConfiguration configuration)
    {
        static (decimal, decimal) Ordered(decimal a, decimal b) => (Math.Min(a, b), Math.Max(a, b));
        return configuration switch
        {
            ScanMethodConfiguration { Acquisition: { } a } when
                a.StartWavelengthNm is >= 0 and <= 2000 && a.EndWavelengthNm is >= 0 and <= 2000 =>
                Ordered((decimal)a.StartWavelengthNm, (decimal)a.EndWavelengthNm),
            ScanMethodConfiguration { ReferenceAcquisition: { } a } => Ordered(a.StartWavelengthNm, a.EndWavelengthNm),
            ScanningQuantMethodConfiguration { Acquisition: { } a } => Ordered(a.StartWavelengthNm, a.EndWavelengthNm),
            TimeDriveMethodConfiguration a => Ordered(0, a.DurationSeconds),
            _ => null,
        };
    }


    // Matches the guarded ScientificProcessing preview's decimal lexeme limits, without coupling the modules.
    private static bool IsExactPeakThreshold(string text, int max)
    {
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (!double.TryParse(text, styles, CultureInfo.InvariantCulture, out var approximate) || !double.IsFinite(approximate))
            return false;

        var exponent = 0;
        var exponentAt = text.AsSpan().IndexOfAny('e', 'E');
        if (exponentAt >= 0)
        {
            if (!int.TryParse(text.AsSpan(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent) ||
                exponent is < -100 or > 100) return false;
            text = text[..exponentAt];
        }

        var point = text.IndexOf('.');
        var places = point < 0 ? 0 : text.Length - point - 1;
        var digits = point < 0 ? text : text.Remove(point, 1);
        if (!BigInteger.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var coefficient))
            return false;
        var power = exponent - places + 5;
        var numerator = coefficient * BigInteger.Pow(10, Math.Max(0, power));
        var denominator = BigInteger.Pow(10, Math.Max(0, -power));
        return numerator >= denominator && numerator <= max * 100_000 * denominator;
    }

    // Preserve exact integral legacy aliases without letting CLR decimal round away fractions.
    private static bool TryPeakTableDecimalPlaces(string text, out int number)
    {
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        number = default;
        if (text.Length is < 1 or > 100 || text.Contains('\0')) return false;
        var exponentAt = text.AsSpan().IndexOfAny('e', 'E');
        if (exponentAt >= 0 &&
            (!int.TryParse(text.AsSpan(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var exponent)
                || exponent is < -100 or > 100)) return false;
        if (!BigInteger.TryParse(text, styles, CultureInfo.InvariantCulture, out var exact) || exact < 0 || exact > 15)
            return false;
        number = (int)exact;
        return true;
    }

    private static bool ParseNumber(string? value, out decimal number) =>
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint |
            NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out number);

    private static bool ValidVariableName(string value) => (char.IsAsciiLetter(value[0]) || value[0] == '_') &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
