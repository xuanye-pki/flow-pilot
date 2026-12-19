using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodFluidicRules
{
    private const decimal MinSeconds = 0;
    private const decimal MaxSeconds = 9999;
    private static readonly ReferenceSipperPumpSpeed PumpSpeed = new(0.01m, 100m);

    // Spectrum UV frozen editor matrix only, not an SDK capability or an installed accessory.
    public static ReferenceFluidicsCapability? GetCapability(string model) => model switch
    {
        "Lambda 365+" => new(true, PumpSpeed, ["Stop", "Low", "Medium", "High"]),
        "Lambda 365" => new(true, PumpSpeed, []),
        "Lambda 45" => new(true, null, []),
        MethodConfigurationRules.ScanModel => new(false, null, []),
        _ => null,
    };

    public static bool HasActiveFluidics(MethodConfiguration configuration) =>
        configuration.Accessories?.Sipper?.Enabled == true || configuration.Accessories?.Stirrer?.Enabled == true;

    public static void Validate(MethodConfiguration configuration, List<MethodValidationIssue> issues)
    {
        var capability = GetCapability(configuration.InstrumentModel);
        var sipper = configuration.Accessories?.Sipper;
        var stirrer = configuration.Accessories?.Stirrer;
        var sipperActive = sipper?.Enabled == true && capability?.SipperAvailable == true;
        var stirrerActive = stirrer?.Enabled == true;
        void Check(bool valid, string field, string message, string code = "InvalidFluidicSetting")
        {
            if (!valid) issues.Add(new($"configuration.accessories.{field}", code, message));
        }

        if (sipper is not null)
            Check(SafeText(sipper.Description, 1000), "sipper.description", "Sipper 说明不可含空字符且最多 1000 字符。");
        if (stirrer is not null)
        {
            Check(SafeText(stirrer.Description, 1000), "stirrer.description", "搅拌器说明不可含空字符且最多 1000 字符。");
            Check(SafeText(stirrer.Speed, 32), "stirrer.speed", "搅拌档位不可含空字符且最多 32 字符。");
        }

        if (sipper?.Enabled == true && !sipperActive)
            Check(false, "sipper.enabled", "当前型号不提供已知的 Sipper 离线配置能力。", "UnsupportedSipper");
        if (sipperActive)
        {
            Check(sipper!.Flush is not null, "sipper.flush", "请选择冲洗或归位。");
            if (sipper.Flush == true)
                Check(sipper.PromptBeforeFlushing is not null, "sipper.promptBeforeFlushing", "请选择冲洗前是否提醒。");
            Check(InRange(sipper.FillSeconds, MinSeconds, MaxSeconds), "sipper.fillSeconds", "吸样时间必须为 0 至 9999 s。");
            Check(InRange(sipper.PurgeSeconds, MinSeconds, MaxSeconds), "sipper.purgeSeconds", "冲洗／归位时间必须为 0 至 9999 s。");
            Check(InRange(sipper.DelaySeconds, MinSeconds, MaxSeconds), "sipper.delaySeconds", "延迟时间必须为 0 至 9999 s。");
            if (capability?.SipperPumpSpeed is { } pump)
                Check(InRange(sipper.PumpSpeedRpm, pump.MinRpm, pump.MaxRpm),
                    "sipper.pumpSpeedRpm", "Sipper 泵速必须为 0.01 至 100 rpm。");
        }

        if (stirrerActive)
        {
            if (capability?.StirrerSpeeds is not { Count: > 0 } choices)
                Check(false, "stirrer.enabled", "当前型号不提供已知的磁力搅拌器离线配置能力。", "UnsupportedStirrer");
            else
                Check(stirrer!.Speed is { } speed && choices.Contains(speed), "stirrer.speed", "请选择已知搅拌档位。");
        }

        var rows = configuration.SampleTemplate?.Rows;
        for (var i = 0; i < (rows?.Count ?? 0); i++)
        {
            if (rows![i]?.Sipper is not { } sample) continue;
            void Override(string? raw, string field)
            {
                if (!SafeText(raw, 64))
                    issues.Add(new($"configuration.sampleTemplate.rows[{i}].sipper.{field}", "InvalidSipperSampleTiming",
                        "Sipper 样品时间不可含空字符且最多 64 字符。"));
                else if (sipperActive && raw is not null && !MethodAccessoryDecimal.OverrideInRange(raw, MinSeconds, MaxSeconds))
                    issues.Add(new($"configuration.sampleTemplate.rows[{i}].sipper.{field}", "InvalidSipperSampleTiming",
                        "Sipper 样品时间须使用方法默认值，或 0 至 9999 s。"));
            }

            Override(sample.FillSecondsOverride, "fillSecondsOverride");
            Override(sample.PurgeSecondsOverride, "purgeSecondsOverride");
            Override(sample.DelaySecondsOverride, "delaySecondsOverride");
        }
    }

    private static bool SafeText(string? text, int max) => text is null || (text.Length <= max && !text.Contains('\0'));
    private static bool InRange(decimal? number, decimal min, decimal max) => number is { } value && value >= min && value <= max;
}
