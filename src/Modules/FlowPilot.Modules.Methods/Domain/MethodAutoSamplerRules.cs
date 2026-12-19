using System.Globalization;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodAutoSamplerRules
{
    private const string Path = "configuration.accessories.legacyAutoSampler";
    private const string InvalidSetting = "InvalidLegacyAutoSampler";
    private static readonly ReferenceAutoSamplerCapability Reference =
        new([new("S23", [21, 60, 90, 96]), new("S25", [21, 60, 90])], 0, 152, 0, 9999);

    // Frozen reference editor capability, independent of SDK/connection state.
    public static ReferenceAutoSamplerCapability? GetCapability(string model) => model switch
    {
        "Lambda 365+" or "Lambda 365" or MethodConfigurationRules.ScanModel or "Lambda 45" => Reference,
        _ => null,
    };

    public static bool IsActive(MethodConfiguration configuration) => configuration.Accessories?.LegacyAutoSampler?.Enabled == true;

    public static void Validate(MethodConfiguration configuration, List<MethodValidationIssue> issues)
    {
        var settings = configuration.Accessories?.LegacyAutoSampler;
        var capability = GetCapability(configuration.InstrumentModel);
        void Check(bool valid, string field, string message, string code = InvalidSetting)
        {
            if (!valid) issues.Add(new($"{Path}.{field}", code, message));
        }

        if (settings is not null)
        {
            Check(SafeText(settings.Model, 32), "model", "自动进样器型号不可含空字符且最多 32 字符。");
            Check(SafeText(settings.Description, 1000), "description", "自动进样器说明不可含空字符且最多 1000 字符。");
        }

        var active = settings?.Enabled == true;
        bool SampleSlot(int position) => position >= 1 && position <= settings?.TrayPositions && position != settings?.AutozeroPosition;
        var model = capability?.Models.FirstOrDefault(candidate => candidate.Model == settings?.Model);
        var traySupported = model is not null && settings?.TrayPositions is { } count && model.TrayPositions.Contains(count);
        var layoutValid = traySupported && settings?.AutozeroPosition is { } zero && zero >= 1 && zero <= settings.TrayPositions;
        if (active)
        {
            if (configuration.Accessories?.Peltier is { Enabled: true, Kind: "PTCK" })
                Check(false, "enabled", "AutoSampler 与需要线性池架的 PTCK 不能同时启用。", "ExclusiveSampleAccessories");
            if (capability is null || string.IsNullOrWhiteSpace(settings!.Model))
                Check(false, "enabled", "未提供已验证的自动进样器离线配置能力。", "LegacyAutoSamplerConfigurationUnavailable");
            else if (model is null)
                Check(false, "model", "仅支持已知参考型号 S23 和 S25。", "UnsupportedLegacyAutoSampler");
            else
            {
                Check(traySupported, "trayPositions", "此自动进样器型号不支持所选托盘。", "UnsupportedAutoSamplerTray");
                if (traySupported)
                    Check(layoutValid, "autozeroPosition", "Autozero 位置必须属于所选托盘。");
                Check(Range(settings.ProbeDepthMm, Reference.MinProbeDepthMm, Reference.MaxProbeDepthMm),
                    "probeDepthMm", "进样针深度必须为 0 至 152 mm。");
                Check(settings.Flush is not null, "flush", "请选择冲洗或归位。");
                Check(Duration(settings.FillSeconds), "fillSeconds", "吸样时间必须为 0 至 9999 s。");
                Check(Duration(settings.PurgeSeconds), "purgeSeconds", "冲洗／归位时间必须为 0 至 9999 s。");
                Check(Duration(settings.DelaySeconds), "delaySeconds", "延迟时间必须为 0 至 9999 s。");
            }
        }

        var rows = configuration.SampleTemplate?.Rows;
        for (var i = 0; i < (rows?.Count ?? 0); i++)
        {
            if (rows![i] is not { } row) continue;
            var sampler = row.AutoSampler;
            var rowPath = $"configuration.sampleTemplate.rows[{i}].autoSampler";
            void RowIssue(string field, string message, string code = "InvalidAutoSamplerSampleSetting") =>
                issues.Add(new($"{rowPath}.{field}", code, message));
            void Override(string? raw, string field, decimal min, decimal max, string message)
            {
                if (!SafeText(raw, 64))
                    RowIssue(field, "自定义值不可含空字符且最多 64 字符。");
                else if (active && raw is not null && !OverrideInRange(raw, min, max))
                    RowIssue(field, message);
            }

            if (active && layoutValid && (sampler?.Position is not { } position || !SampleSlot(position)))
                RowIssue("position", "请选择托盘上非 Autozero 的有效样品位置。", "InvalidAutoSamplerSamplePosition");
            if (sampler is null) continue;
            if (!SafeText(sampler.ReturnPosition, 32))
                RowIssue("returnPosition", "归位不可含空字符且最多 32 字符。");
            else if (active && layoutValid && settings?.Flush is { } flush && sampler.ReturnPosition is { } target)
            {
                var valid = flush ? target == "Rinse Port" : target == "Original" ||
                    (int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out var cell)
                     && cell.ToString(CultureInfo.InvariantCulture) == target && SampleSlot(cell));
                if (!valid) RowIssue("returnPosition", "归位位置必须与托盘、Autozero 位置及冲洗设置一致。");
            }

            Override(sampler.ProbeDepthMmOverride, "probeDepthMmOverride", Reference.MinProbeDepthMm, Reference.MaxProbeDepthMm,
                "样品进样针深度须使用默认值，或 0 至 152 mm。");
            Override(sampler.FillSecondsOverride, "fillSecondsOverride", Reference.MinDurationSeconds, Reference.MaxDurationSeconds,
                "样品吸样时间须使用默认值，或 0 至 9999 s。");
            Override(sampler.PurgeSecondsOverride, "purgeSecondsOverride", Reference.MinDurationSeconds, Reference.MaxDurationSeconds,
                "样品冲洗／归位时间须使用默认值，或 0 至 9999 s。");
            Override(sampler.DelaySecondsOverride, "delaySecondsOverride", Reference.MinDurationSeconds, Reference.MaxDurationSeconds,
                "样品延迟时间须使用默认值，或 0 至 9999 s。");
        }
    }

    private static bool OverrideInRange(string raw, decimal min, decimal max)
    {
        if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !Range(number, min, max))
            return false;
        if (number != 0 && number != max) return true;

        // The persisted string can carry more digits than decimal.TryParse. At the fixed
        // integral bounds, rule out a negative underflow or a positive excess rounded away.
        var mantissa = raw.AsSpan().Trim();
        var exponentAt = mantissa.IndexOfAny('e', 'E');
        var exponent = 0;
        if (exponentAt >= 0)
        {
            if (!int.TryParse(mantissa[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                return false;
            mantissa = mantissa[..exponentAt];
        }
        var negative = mantissa[0] == '-';
        if (mantissa[0] is '-' or '+') mantissa = mantissa[1..];
        var pointAt = mantissa.IndexOf('.');
        var digits = mantissa.ToString().Replace(".", "", StringComparison.Ordinal);
        var significant = digits.TrimStart('0');
        if (number == 0) return !negative || significant.Length == 0;
        var point = (long)(pointAt < 0 ? mantissa.Length : pointAt) + exponent - (digits.Length - significant.Length);
        var ceiling = max.ToString("0", CultureInfo.InvariantCulture);
        if (point != ceiling.Length) return point < ceiling.Length;
        var width = Math.Max(significant.Length, ceiling.Length);
        return string.CompareOrdinal(significant.PadRight(width, '0'), ceiling.PadRight(width, '0')) <= 0;
    }

    private static bool SafeText(string? text, int max) => text is null || (text.Length <= max && !text.Contains('\0'));
    private static bool Range(decimal? value, decimal min, decimal max) => value is { } number && number >= min && number <= max;
    private static bool Duration(decimal? value) => Range(value, Reference.MinDurationSeconds, Reference.MaxDurationSeconds);
}
