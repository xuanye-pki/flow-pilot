using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class ScanCycleRules
{
    private const string Immediate = "Immediate";
    private const string Timed = "Timed";
    private const string Path = "configuration.cycles";

    public static bool Validate(ScanCycleSettings? settings, List<MethodValidationIssue> issues)
    {
        if (settings is null) return true; // Existing configurations are single-scan.
        var before = issues.Count;
        if (settings.Count is < 1 or > 999)
            issues.Add(new($"{Path}.count", "InvalidCycleCount", "扫描次数必须是 1–999 的整数。"));
        if (settings.Mode is not (Immediate or Timed))
            issues.Add(new($"{Path}.mode", "InvalidCycleMode", "请选择连续扫描或定时扫描。"));

        var active = settings is { Count: > 1, Mode: Timed };
        if ((active || settings.Unit is not null) && settings.Unit is not ("s" or "min"))
            issues.Add(new($"{Path}.unit", "InvalidCycleUnit", "周期间隔的单位必须为秒或分钟。"));
        if ((active || settings.Interval is not null) &&
            (settings.Interval is not { } period || !double.IsFinite(period) || period < 1 ||
                (active && !double.IsFinite(period * (settings.Unit == "min" ? 60 : 1) * (settings.Count - 1)))))
            issues.Add(new($"{Path}.interval", "InvalidCycleInterval", "周期间隔必须为不小于 1 且可用于时间预估的有效数值。"));
        return before == issues.Count;
    }

    public static MethodScanPreview? Estimate(ScanMethodConfiguration configuration, MethodValidationResult validation, bool cyclesValid)
    {
        if (validation.ExpectedPointCount is not { } points || validation.Issues.Any(issue =>
            issue.Field is "startWavelengthNm" or "endWavelengthNm" or "intervalNm" or "scanSpeedCode" or "speedNmPerMin"))
            return null;

        double start, end, speed;
        if (configuration.ReferenceAcquisition is { } reference)
        {
            (start, end, speed) = ((double)reference.StartWavelengthNm, (double)reference.EndWavelengthNm, (double)reference.SpeedNmPerMin);
        }
        else if (configuration.Acquisition is { } native)
        {
            // The native Lambda 35 Peak can scan descending. Resolve the actual protocol speed, never the code itself.
            (start, end, speed) = (native.StartWavelengthNm, native.EndWavelengthNm,
                MpWavelengthScanMethodRules.ResolveSpeedNmPerMin(native.ScanSpeedCode));
        }
        else return null;

        var scan = Math.Abs(end - start) / speed * 60;
        if (!double.IsFinite(scan) || scan <= 0) return null;

        var total = cyclesValid ? scan : (double?)null;
        var lowerBound = false;
        if (cyclesValid && configuration.Cycles is { Count: > 1 } cycles)
        {
            var period = cycles.Mode == Timed ? cycles.Interval!.Value * (cycles.Unit == "min" ? 60 : 1) : scan;
            var estimate = (cycles.Count - 1) * Math.Max(period, scan) + scan;
            if (double.IsFinite(estimate))
            {
                total = estimate;
                lowerBound = cycles.Mode == Timed && period <= scan;
            }
            else total = null;
        }

        var lampSwitch = validation.Issues.Any(issue => issue.Field == "lampSwitchWavelengthNm")
            ? null : validation.EffectiveLampSwitchWavelengthNm;
        return new(start, end, scan, total, lowerBound, points, lampSwitch);
    }

    public static MethodScanPreview? EstimateScanningQuant(
        ScanningQuantMethodConfiguration configuration,
        bool cyclesValid,
        List<MethodValidationIssue> issues)
    {
        if (configuration.Acquisition is not { } a) return null;
        if (issues.Any(issue => issue.Field.StartsWith("configuration.acquisition.", StringComparison.Ordinal)))
            return null;

        var rawPoints = decimal.Floor(Math.Abs(a.EndWavelengthNm - a.StartWavelengthNm) / a.IntervalNm) + 1;
        if (rawPoints < 1 || rawPoints > int.MaxValue) return null;

        var start = (double)a.StartWavelengthNm;
        var end = (double)a.EndWavelengthNm;
        var speed = (double)a.SpeedNmPerMin;
        var scan = Math.Abs(end - start) / speed * 60;
        if (!double.IsFinite(scan) || scan <= 0) return null;

        var total = cyclesValid ? scan : (double?)null;
        var lowerBound = false;
        if (cyclesValid && configuration.Cycles is { Count: > 1 } cycles)
        {
            var period = cycles.Mode == Timed ? cycles.Interval!.Value * (cycles.Unit == "min" ? 60 : 1) : scan;
            var estimate = (cycles.Count - 1) * Math.Max(period, scan) + scan;
            if (double.IsFinite(estimate))
            {
                total = estimate;
                lowerBound = cycles.Mode == Timed && period <= scan;
            }
            else total = null;
        }

        var lampSwitch = issues.Any(issue => issue.Field == "configuration.optics.lampSwitchWavelengthNm")
            ? null : MethodOpticsRules.EffectiveLampSwitch(configuration.Optics);
        return new(start, end, scan, total, lowerBound, (int)rawPoints, lampSwitch);
    }
}
