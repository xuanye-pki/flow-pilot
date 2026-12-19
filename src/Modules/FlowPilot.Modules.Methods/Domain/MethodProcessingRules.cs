using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodProcessingRules
{
    private const int MaxSteps = 64;

    // Spectrum UV 95cca4f, src/utils/processingChain.ts.
    private static readonly string[] AllTypes =
        ["Smooth", "Derivative", "Normalize", "Arithmetic", "Difference", "ConvertX", "ConvertY",
            "Interpolate", "PeakTable", "Equation"];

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
                if (string.IsNullOrWhiteSpace(step.Name) || step.Name.Length > 100 || step.Name.Contains('\0'))
                    Add("name", "InvalidProcessingStepName", "请输入 1 到 100 个字符的步骤名称。");

                if (step.DependsOn is null || step.DependsOn.Count > MaxSteps ||
                    step.DependsOn.Distinct().Count() != step.DependsOn.Count ||
                    step.DependsOn.Any(id => !previous.TryGetValue(id, out var enabled) || step.Enabled && !enabled))
                    Add("dependsOn", "InvalidProcessingDependency", "引用必须指向此前的步骤；启用步骤不能依赖停用步骤。");
                if (step.Id == Guid.Empty || !previous.TryAdd(step.Id, step.Enabled))
                    Add("id", "InvalidProcessingStepId", "每个处理步骤必须具有唯一的稳定标识。");

                if (step.Parameters is null || step.Parameters.Count > 8)
                {
                    Add("parameters", "InvalidProcessingParameters", "处理步骤参数无效。");
                    continue;
                }
                foreach (var (key, value) in step.Parameters)
                    if (!ValidParameter(step.Type, key, value))
                        Add("parameters", "InvalidProcessingParameters", "步骤参数不适用于此类型，或超出允许范围。");
            }
        }
    }

    public static bool HasActiveSteps(MethodProcessingConfiguration? value) => value is not null &&
        (value.PreProcessChain.Any(step => step.Enabled) || value.PostProcessChain.Any(step => step.Enabled));

    public static string? Revision(MethodProcessingConfiguration? value)
    {
        if (value is null) return null;
        // Canonicalize only the unordered parts; chain order and IDs remain significant.
        static object[] Canonical(IReadOnlyList<MethodProcessingStep> steps) => steps.Select(step => new
        {
            step.Id, step.Type, step.Name, step.Enabled,
            DependsOn = step.DependsOn.Order().ToArray(),
            Parameters = step.Parameters.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray(),
        }).ToArray<object>();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new[] { Canonical(value.PreProcessChain), Canonical(value.PostProcessChain) });
        return $"p1-{Convert.ToHexStringLower(SHA256.HashData(bytes))}";
    }

    private static bool ValidParameter(string? type, string key, string? value)
    {
        if (value is null || value.Length is 0 or > 100 || value.Contains('\0')) return false;

        bool Number(out decimal number) => decimal.TryParse(value, NumberStyles.AllowLeadingSign |
            NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out number);
        bool Positive() => Number(out var number) && number > 0m;
        bool OddWidth() => Number(out var number) && number is >= 3 and <= 999 && number % 2m == 1m;
        return (type, key) switch
        {
            ("Smooth" or "Derivative", "width") => OddWidth(),
            ("Derivative", "order") => value is "1" or "2" or "3" or "4",
            ("Normalize" or "Arithmetic", "value") or ("Difference", "factor") => Number(out _),
            ("Arithmetic", "operator") => value is "+" or "-" or "*" or "/",
            ("ConvertX", "unit") => value is "nm" or "cm-1" or "um" or "A" or "s" or "min" or "h",
            ("ConvertY", "unit") => value is "A" or "%T" or "%R" or "log(1/R)",
            ("ConvertX" or "Interpolate", "delta") or ("PeakTable", "threshold") => Positive(),
            ("Equation", "variableName") => ValidVariableName(value),
            _ => false,
        };
    }

    private static bool ValidVariableName(string value) => (char.IsAsciiLetter(value[0]) || value[0] == '_') &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
