using FlowPilot.Modules.Methods.Contracts;
using static FlowPilot.Modules.Methods.Domain.MethodAccessoryDecimal;

namespace FlowPilot.Modules.Methods.Domain;

internal static class AutoSamplerDecimalWire
{
    private const string Path = "configuration.accessories.legacyAutoSampler";

    public static WavelengthScanMethodDetail Project(WavelengthScanMethodDetail detail) =>
        detail.Configuration.Accessories?.LegacyAutoSampler is { } sampler && HasDecimal(sampler)
            ? detail with { AutoSamplerDecimalText = new(FormatOptional(sampler.ProbeDepthMm), FormatOptional(sampler.FillSeconds),
                FormatOptional(sampler.PurgeSeconds), FormatOptional(sampler.DelaySeconds)) }
            : detail;

    public static (MethodConfiguration Configuration, MethodValidationIssue? Issue) Read(
        MethodConfiguration configuration, AutoSamplerDecimalText? text)
    {
        if (text is null) return (configuration, null); // Existing numeric clients still work.
        if (configuration.Accessories is not { LegacyAutoSampler: { } sampler } accessories || !HasDecimal(sampler))
            return Invalid(Path);
        if (!ReadProjectedValue(text.ProbeDepthMm, sampler.ProbeDepthMm, out var probe)) return Invalid(Path + ".probeDepthMm");
        if (!ReadProjectedValue(text.FillSeconds, sampler.FillSeconds, out var fill)) return Invalid(Path + ".fillSeconds");
        if (!ReadProjectedValue(text.PurgeSeconds, sampler.PurgeSeconds, out var purge)) return Invalid(Path + ".purgeSeconds");
        if (!ReadProjectedValue(text.DelaySeconds, sampler.DelaySeconds, out var delay)) return Invalid(Path + ".delaySeconds");
        return (configuration with
        {
            Accessories = accessories with
            {
                LegacyAutoSampler = sampler with { ProbeDepthMm = probe, FillSeconds = fill, PurgeSeconds = purge, DelaySeconds = delay }
            }
        }, null);

        (MethodConfiguration, MethodValidationIssue) Invalid(string path) =>
            (configuration, new(path, "InvalidAutoSamplerDecimalText", "自动进样器的精确数值无效、缺失或与提交值不符。"));
    }

    private static bool HasDecimal(LegacyAutoSamplerSettings sampler) => sampler.ProbeDepthMm is not null ||
        sampler.FillSeconds is not null || sampler.PurgeSeconds is not null || sampler.DelaySeconds is not null;
}
