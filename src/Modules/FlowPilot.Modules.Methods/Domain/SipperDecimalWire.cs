using System.Globalization;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class SipperDecimalWire
{
    private const string Path = "configuration.accessories.sipper";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static WavelengthScanMethodDetail Project(WavelengthScanMethodDetail detail) =>
        detail.Configuration.Accessories?.Sipper is { } sipper && HasDecimal(sipper)
            ? detail with { SipperDecimalText = new(FormatOptional(sipper.FillSeconds), FormatOptional(sipper.PurgeSeconds),
                FormatOptional(sipper.DelaySeconds), FormatOptional(sipper.PumpSpeedRpm)) }
            : detail;

    public static (MethodConfiguration Configuration, MethodValidationIssue? Issue) Read(
        MethodConfiguration configuration, SipperDecimalText? text)
    {
        if (text is null) return (configuration, null); // Existing numeric API callers remain supported.
        if (configuration.Accessories is not { Sipper: { } sipper } accessories || !HasDecimal(sipper))
            return Invalid(Path);
        if (!ReadValue(text.FillSeconds, sipper.FillSeconds, out var fill)) return Invalid(Path + ".fillSeconds");
        if (!ReadValue(text.PurgeSeconds, sipper.PurgeSeconds, out var purge)) return Invalid(Path + ".purgeSeconds");
        if (!ReadValue(text.DelaySeconds, sipper.DelaySeconds, out var delay)) return Invalid(Path + ".delaySeconds");
        if (!ReadValue(text.PumpSpeedRpm, sipper.PumpSpeedRpm, out var pump)) return Invalid(Path + ".pumpSpeedRpm");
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

    private static bool ReadValue(string? text, decimal? alias, out decimal? exact)
    {
        exact = null;
        if (alias is null) return text is null;
        if (text is not { Length: > 0 and <= 31 } ||
            !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Invariant, out var value) ||
            Format(value) != text || !ScanningQuantDecimalWire.AgreesWith(text, alias.Value))
            return false;
        exact = value;
        return true;
    }

    private static string Format(decimal value) => value.ToString("0.############################", Invariant);
    private static string? FormatOptional(decimal? value) => value is { } present ? Format(present) : null;
}
