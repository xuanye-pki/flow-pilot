using FlowPilot.Modules.Methods.Contracts;
using static FlowPilot.Modules.Methods.Domain.MethodAccessoryDecimal;

namespace FlowPilot.Modules.Methods.Domain;

internal static class PeltierDecimalWire
{
    private const string Path = "configuration.accessories.peltier";
    private const string PtckPath = Path + ".ptck";
    private const string CorrectionPath = PtckPath + ".correction";

    public static WavelengthScanMethodDetail Project(WavelengthScanMethodDetail detail)
    {
        var settings = detail.Configuration.Accessories?.Peltier;
        if (settings is null || !HasPeltierValue(settings)) return detail;
        var ptck = settings.Ptck;
        var correction = ptck?.Correction;
        var exactCorrection = correction is not null && HasCorrectionValue(correction)
            ? new PtckCorrectionDecimalText(FormatOptional(correction.StartC), FormatOptional(correction.EndC),
                FormatOptional(correction.IntervalC), FormatOptional(correction.ErrorRangeC), FormatOptional(correction.RateCPerMin),
                FormatOptional(correction.HoldMinutes), FormatOptional(correction.WaitMinutes))
            : null;
        var exactPtck = ptck?.ErrorRangeC is not null || exactCorrection is not null
            ? new PtckDecimalText(FormatOptional(ptck?.ErrorRangeC), exactCorrection) : null;
        return detail with { PeltierDecimalText = new(FormatOptional(settings.TargetTemperatureC), exactPtck) };
    }

    public static (MethodConfiguration Configuration, MethodValidationIssue? Issue) Read(
        MethodConfiguration configuration, PeltierDecimalText? text)
    {
        if (text is null) return (configuration, null); // Existing numeric clients remain valid.
        if (configuration.Accessories is not { Peltier: { } settings } accessories || !HasPeltierValue(settings))
            return Invalid(Path);
        if (!ReadProjectedValue(text.TargetTemperatureC, settings.TargetTemperatureC, out var target))
            return Invalid(Path + ".targetTemperatureC");

        var ptck = settings.Ptck;
        var correction = ptck?.Correction;
        var hasCorrection = HasCorrectionValue(correction);
        var hasPtck = ptck?.ErrorRangeC is not null || hasCorrection;
        if ((text.Ptck is not null) != hasPtck) return Invalid(PtckPath);
        var preciseCorrection = text.Ptck?.Correction;
        if ((preciseCorrection is not null) != hasCorrection) return Invalid(CorrectionPath);
        if (!ReadProjectedValue(text.Ptck?.ErrorRangeC, ptck?.ErrorRangeC, out var error)) return Invalid(PtckPath + ".errorRangeC");

        if (!ReadProjectedValue(preciseCorrection?.StartC, correction?.StartC, out var start)) return Invalid(CorrectionPath + ".startC");
        if (!ReadProjectedValue(preciseCorrection?.EndC, correction?.EndC, out var end)) return Invalid(CorrectionPath + ".endC");
        if (!ReadProjectedValue(preciseCorrection?.IntervalC, correction?.IntervalC, out var interval)) return Invalid(CorrectionPath + ".intervalC");
        if (!ReadProjectedValue(preciseCorrection?.ErrorRangeC, correction?.ErrorRangeC, out var correctionError)) return Invalid(CorrectionPath + ".errorRangeC");
        if (!ReadProjectedValue(preciseCorrection?.RateCPerMin, correction?.RateCPerMin, out var rate)) return Invalid(CorrectionPath + ".rateCPerMin");
        if (!ReadProjectedValue(preciseCorrection?.HoldMinutes, correction?.HoldMinutes, out var hold)) return Invalid(CorrectionPath + ".holdMinutes");
        if (!ReadProjectedValue(preciseCorrection?.WaitMinutes, correction?.WaitMinutes, out var wait)) return Invalid(CorrectionPath + ".waitMinutes");
        var normalizedCorrection = correction is null ? null : correction with
        {
            StartC = start, EndC = end, IntervalC = interval, ErrorRangeC = correctionError,
            RateCPerMin = rate, HoldMinutes = hold, WaitMinutes = wait
        };
        var normalizedPtck = ptck is null ? null : ptck with { ErrorRangeC = error, Correction = normalizedCorrection };
        return (configuration with
        {
            Accessories = accessories with { Peltier = settings with { TargetTemperatureC = target, Ptck = normalizedPtck } }
        }, null);

        (MethodConfiguration, MethodValidationIssue) Invalid(string path) =>
            (configuration, new(path, "InvalidPeltierDecimalText", "温控的精确数值无效、缺失或与提交值不符。"));
    }

    private static bool HasPeltierValue(MethodPeltierSettings settings) => settings.TargetTemperatureC is not null ||
        settings.Ptck?.ErrorRangeC is not null || HasCorrectionValue(settings.Ptck?.Correction);

    private static bool HasCorrectionValue(PtckTemperatureCorrection? correction) => correction is not null &&
        (correction.StartC is not null || correction.EndC is not null || correction.IntervalC is not null ||
         correction.ErrorRangeC is not null || correction.RateCPerMin is not null || correction.HoldMinutes is not null || correction.WaitMinutes is not null);
}
