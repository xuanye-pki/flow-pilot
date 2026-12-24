using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodDraftMetadataRules
{
    public const int MaxReportTemplateLength = 128;
    public const int MaxSopTitleLength = 200;
    public const int MaxSopContentLength = 20_000;

    public static void Validate(MethodConfiguration configuration, string? scanMeasurementMode, List<MethodValidationIssue> issues)
    {
        if (configuration is ScanMethodConfiguration { BaselineCorrection: { } baseline })
        {
            ValidateBaselineCorrection(baseline, scanMeasurementMode, issues);
        }

        if (configuration.OutputOptions is { } options)
        {
            ValidateOutputOptions(options, issues);
        }

        if (configuration.Sop is { } sop)
        {
            ValidateSop(sop, issues);
        }
    }

    private static void ValidateBaselineCorrection(
        MethodBaselineCorrectionSettings baseline,
        string? scanMeasurementMode,
        List<MethodValidationIssue> issues)
    {
        const string path = "configuration.baselineCorrection";

        if (baseline.CollectionType is not ("AlwaysTaskStart" or "AsRequiredTaskStart" or "Import"))
        {
            issues.Add(new($"{path}.collectionType", "InvalidBaselineCollectionType",
                "基线采集模式必须为 AlwaysTaskStart、AsRequiredTaskStart 或 Import。"));
        }

        if (baseline.ExpireUnit is not ("hours" or "days"))
        {
            issues.Add(new($"{path}.expireUnit", "InvalidBaselineExpireUnit",
                "基线有效期单位必须为 hours 或 days。"));
        }

        // Energy modes (E1/E2) do not apply baseline correction; still reject negative/zero explicit values.
        var isEnergyMode = scanMeasurementMode is "E1" or "E2";
        if (baseline.ExpireTime is { } expireTime && expireTime < 1)
        {
            issues.Add(new($"{path}.expireTime", "InvalidBaselineExpireTime",
                "基线有效期必须为正整数。"));
        }
        else if (!baseline.NeverExpire && !isEnergyMode && baseline.ExpireTime is null)
        {
            issues.Add(new($"{path}.expireTime", "MissingBaselineExpireTime",
                "未勾选永不过期时必须填写基线有效期。"));
        }
    }

    private static void ValidateOutputOptions(MethodOutputOptionsSettings options, List<MethodValidationIssue> issues)
    {
        const string path = "configuration.outputOptions";

        if (options.ReportTemplate is null)
        {
            issues.Add(new($"{path}.reportTemplate", "MissingReportTemplate", "必须提供报告模板名称。"));
        }
        else if (options.ReportTemplate.Length > MaxReportTemplateLength || ContainsControlChars(options.ReportTemplate, allowNewlines: false))
        {
            issues.Add(new($"{path}.reportTemplate", "InvalidReportTemplate",
                $"报告模板名称长度不能超过 {MaxReportTemplateLength} 个字符且不能包含控制字符。"));
        }

        if (options.PrintFreq is not ("OnDemand" or "AfterEachSample" or "WhenTaskCompleted"))
        {
            issues.Add(new($"{path}.printFreq", "InvalidPrintFreq",
                "打印频率必须为 OnDemand、AfterEachSample 或 WhenTaskCompleted。"));
        }

        if (options.PrecisionMode is not ("Decimal" or "SigFigs"))
        {
            issues.Add(new($"{path}.precisionMode", "InvalidPrecisionMode",
                "数值精度模式必须为 Decimal 或 SigFigs。"));
        }

        if (options.DecimalPlaces is < 0 or > 9)
        {
            issues.Add(new($"{path}.decimalPlaces", "InvalidDecimalPlaces",
                "小数位数必须为 0 到 9 的整数。"));
        }

        if (options.SigFigs is < 1 or > 9)
        {
            issues.Add(new($"{path}.sigFigs", "InvalidSigFigs",
                "有效数字位数必须为 1 到 9 的整数。"));
        }
    }

    private static void ValidateSop(MethodSopSettings sop, List<MethodValidationIssue> issues)
    {
        const string path = "configuration.sop";

        if (sop.Title is not null && (sop.Title.Length > MaxSopTitleLength || ContainsControlChars(sop.Title, allowNewlines: false)))
        {
            issues.Add(new($"{path}.title", "InvalidSopTitle",
                $"SOP 标题长度不能超过 {MaxSopTitleLength} 个字符且不能包含控制字符。"));
        }

        if (sop.Content is not null && (sop.Content.Length > MaxSopContentLength || sop.Content.Contains('\0')))
        {
            issues.Add(new($"{path}.content", "InvalidSopContent",
                $"SOP 正文长度不能超过 {MaxSopContentLength} 个字符且不能包含 NUL 字符。"));
        }
    }

    private static bool ContainsControlChars(string value, bool allowNewlines) =>
        value.Any(c => char.IsControl(c) && (!allowNewlines || c is not ('\r' or '\n' or '\t')));
}
