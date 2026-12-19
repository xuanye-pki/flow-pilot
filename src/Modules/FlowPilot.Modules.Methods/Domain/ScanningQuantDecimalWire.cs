using System.Globalization;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class ScanningQuantDecimalWire
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static WavelengthScanMethodDetail Project(WavelengthScanMethodDetail detail) =>
        detail.Configuration is ScanningQuantMethodConfiguration { Acquisition: { } a } quant
            ? detail with { ScanningQuantDecimalText = new(Format(a.StartWavelengthNm), Format(a.EndWavelengthNm),
                Format(a.IntervalNm), Format(a.SpeedNmPerMin), Format(quant.AnalyticalWavelengthNm)) }
            : detail;

    public static (MethodConfiguration Configuration, MethodValidationIssue? Issue) Read(
        MethodConfiguration configuration, ScanningQuantDecimalText? text)
    {
        if (text is null) return (configuration, null);
        if (configuration is not ScanningQuantMethodConfiguration { Acquisition: { } a } quant)
            return Invalid("configuration", "仅扫描定量方法可提供扫描定量精度文本。");

        if (!ReadValue(text.StartWavelengthNm, a.StartWavelengthNm, out var start)) return Invalid("configuration.acquisition.startWavelengthNm");
        if (!ReadValue(text.EndWavelengthNm, a.EndWavelengthNm, out var end)) return Invalid("configuration.acquisition.endWavelengthNm");
        if (!ReadValue(text.IntervalNm, a.IntervalNm, out var interval)) return Invalid("configuration.acquisition.intervalNm");
        if (!ReadValue(text.SpeedNmPerMin, a.SpeedNmPerMin, out var speed)) return Invalid("configuration.acquisition.speedNmPerMin");
        if (!ReadValue(text.AnalyticalWavelengthNm, quant.AnalyticalWavelengthNm, out var analytical))
            return Invalid(quant.Quant is null ? "configuration.analyticalWavelengthNm" : "configuration.quant.signalStartNm");
        return (quant with { Acquisition = new(start, end, interval, speed), AnalyticalWavelengthNm = analytical }, null);

        (MethodConfiguration, MethodValidationIssue) Invalid(string path, string? message = null) =>
            (configuration, new(path, "InvalidScanningQuantDecimalText", message ?? "精确数值无效或与提交的数值不一致。"));
    }

    public static bool TryDecimal(string? text, out decimal exact)
    {
        exact = 0;
        if (text is not { Length: > 0 and <= 31 } ||
            !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, Invariant, out exact)) return false;
        var normalized = text.TrimStart('0');
        if (normalized.StartsWith('.')) normalized = "0" + normalized;
        if (normalized.Contains('.')) normalized = normalized.TrimEnd('0').TrimEnd('.');
        return (normalized.Length == 0 ? "0" : normalized) == Format(exact);
    }

    // Compare the double spelling as parsed by a JSON client. A direct CLR decimal cast
    // can round a large coefficient differently than the decimal text sent on the wire.
    public static bool AgreesWith(string text, decimal alias) => double.Parse(text, Invariant) == double.Parse(Format(alias), Invariant);

    private static bool ReadValue(string? text, decimal alias, out decimal exact) =>
        TryDecimal(text, out exact) && Format(exact) == text && AgreesWith(text!, alias);

    private static string Format(decimal value) => value.ToString("0.############################", Invariant);
}
