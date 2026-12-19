using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class SipperDecimalWire
{
    private const string Path = "configuration.accessories.sipper";

    public static WavelengthScanMethodDetail Project(WavelengthScanMethodDetail detail) =>
        detail.Configuration.Accessories?.Sipper is { } sipper && HasDecimal(sipper)
            ? detail with { SipperDecimalText = new(MethodAccessoryDecimal.FormatOptional(sipper.FillSeconds), MethodAccessoryDecimal.FormatOptional(sipper.PurgeSeconds),
                MethodAccessoryDecimal.FormatOptional(sipper.DelaySeconds), MethodAccessoryDecimal.FormatOptional(sipper.PumpSpeedRpm)) }
            : detail;

    public static (MethodConfiguration Configuration, MethodValidationIssue? Issue) Read(
        MethodConfiguration configuration, SipperDecimalText? text)
    {
        if (text is null) return (configuration, null); // Existing numeric API callers remain supported.
        if (configuration.Accessories is not { Sipper: { } sipper } accessories || !HasDecimal(sipper))
            return Invalid(Path);
        if (!MethodAccessoryDecimal.ReadProjectedValue(text.FillSeconds, sipper.FillSeconds, out var fill)) return Invalid(Path + ".fillSeconds");
        if (!MethodAccessoryDecimal.ReadProjectedValue(text.PurgeSeconds, sipper.PurgeSeconds, out var purge)) return Invalid(Path + ".purgeSeconds");
        if (!MethodAccessoryDecimal.ReadProjectedValue(text.DelaySeconds, sipper.DelaySeconds, out var delay)) return Invalid(Path + ".delaySeconds");
        if (!MethodAccessoryDecimal.ReadProjectedValue(text.PumpSpeedRpm, sipper.PumpSpeedRpm, out var pump)) return Invalid(Path + ".pumpSpeedRpm");
        return (configuration with
        {
            Accessories = accessories with
            {
                Sipper = sipper with { FillSeconds = fill, PurgeSeconds = purge, DelaySeconds = delay, PumpSpeedRpm = pump }
            }
        }, null);

        (MethodConfiguration, MethodValidationIssue) Invalid(string path) =>
            (configuration, new(path, "InvalidSipperDecimalText", "Sipper 的精确数值无效、缺失或与提交值不符。"));
    }

    private static bool HasDecimal(MethodSipperSettings sipper) => sipper.FillSeconds is not null ||
        sipper.PurgeSeconds is not null || sipper.DelaySeconds is not null || sipper.PumpSpeedRpm is not null;
}
