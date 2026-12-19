using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class ScanningQuantRules
{
    private static bool ValidNm(decimal nm) => nm is >= 190 and <= 1100;

    public static void Validate(ScanningQuantMethodConfiguration configuration, List<MethodValidationIssue> issues)
    {
        var a = configuration.Acquisition;
        var startValid = a is not null && ValidNm(a.StartWavelengthNm);
        var endValid = a is not null && ValidNm(a.EndWavelengthNm);
        var rangeValid = startValid && endValid && a!.StartWavelengthNm != a.EndWavelengthNm;
        Reject(startValid, "acquisition.startWavelengthNm", "起始波长必须在 190–1100 nm 内。");
        Reject(endValid && (!startValid || rangeValid), "acquisition.endWavelengthNm", "结束波长必须在 190–1100 nm 内，且与起始波长不同。");
        Reject(a is { IntervalNm: > 0 }, "acquisition.intervalNm", "采点间隔必须大于 0 nm。");
        Reject(a is { SpeedNmPerMin: > 0 }, "acquisition.speedNmPerMin", "扫描速度必须大于 0 nm/min。");
        var min = rangeValid ? Math.Min(a!.StartWavelengthNm, a.EndWavelengthNm) : 190;
        var max = rangeValid ? Math.Max(a!.StartWavelengthNm, a.EndWavelengthNm) : 1100;
        if (configuration.Quant is not { } q)
        {
            Reject(configuration.AnalyticalWavelengthNm >= min && configuration.AnalyticalWavelengthNm <= max,
                "analyticalWavelengthNm", "定量波长必须在采集范围内。");
            return;
        }

        if (q.ComponentName?.Contains('\0') == true)
            Reject(false, "quant.componentName", "分析物名称不能包含空字符。");
        else
            Reject(!string.IsNullOrWhiteSpace(q.ComponentName) && q.ComponentName.Length <= 200,
                "quant.componentName", "请输入 1–200 字的分析物名称。");
        Reject(q.ConcentrationUnit is "ng/µL" or "mg/mL" or "µg/mL" or "mg/L" or "mol/L" or "ppm" or "%",
            "quant.concentrationUnit", "请选择浓度单位。");
        Reject(q.OrdinateMode is "Wavelength" or "PeakHeight" or "PeakArea", "quant.ordinateMode", "请选择有效信号类型。");
        Reject(q.BaselineMode is "None" or "OnePoint" or "TwoPoint", "quant.baselineMode", "请选择有效基线模式。");
        var peak = q.OrdinateMode is "PeakHeight" or "PeakArea";
        var start = Wavelength(q.SignalStartNm, "signalStartNm", "信号起始波长", true);
        if (start.HasValue)
            Reject(ScanningQuantDecimalWire.AgreesWith(q.SignalStartNm, configuration.AnalyticalWavelengthNm),
                "quant.signalStartNm", "信号起点与旧版定量波长不一致。");
        var end = Wavelength(q.SignalEndNm, "signalEndNm", "信号结束波长", peak);
        if (peak && start is { } lo && end is { } hi)
            Reject(lo < hi, "quant.signalEndNm", "峰信号的结束波长必须大于起始波长。");
        Wavelength(q.BasePoint1Nm, "basePoint1Nm", "基线点 1", q.BaselineMode is "OnePoint" or "TwoPoint");
        Wavelength(q.BasePoint2Nm, "basePoint2Nm", "基线点 2", q.BaselineMode is "TwoPoint");

        decimal? Wavelength(string? text, string field, string label, bool active)
        {
            if (!active && text is null) return null;
            if (!ScanningQuantDecimalWire.TryDecimal(text, out var nm) || !ValidNm(nm))
            {
                Reject(false, $"quant.{field}", $"{label}必须为 190–1100 nm 内的有效波长。");
                return null;
            }
            if (active)
                Reject(nm >= min && nm <= max, $"quant.{field}",
                    FormattableString.Invariant($"{label}不在采集范围 {min:G29}–{max:G29} nm 内。"));
            return nm;
        }

        void Reject(bool valid, string field, string message)
        {
            if (!valid) issues.Add(new("configuration." + field, "InvalidScanningQuantField", message));
        }
    }
}
