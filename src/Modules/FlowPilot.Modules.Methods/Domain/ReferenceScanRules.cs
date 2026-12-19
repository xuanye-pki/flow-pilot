using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

// Optical editor profiles from Spectrum UV 95cca4f. Physical settings here do not have MP protocol codes.
internal static class ReferenceScanRules
{
    private static readonly ReferenceScanSpeed[] DiscreteSpeeds =
    [
        Discrete(120, 0.1m, 0.2m, 0.5m, 1),
        Discrete(240, 0.2m, 0.5m, 1, 2),
        Discrete(480, 0.5m, 1, 2, 5),
        Discrete(960, 1, 2, 5),
        Discrete(1920, 2, 5),
    ];

    private static readonly ReferenceScanSpeed[] RangeSpeeds =
    [
        new(120, 0.1m, 10), new(240, 0.2m, 10), new(480, 0.5m, 10), new(960, 1, 10),
    ];

    private static readonly decimal[] VariableSlits = [0.5m, 1, 2, 5, 20];
    private static readonly decimal[] FixedSlit = [2];

    private static ReferenceScanSpeed Discrete(decimal speed, params decimal[] intervals) =>
        new(speed, intervals[0], intervals[^1], intervals);

    public static ReferenceScanProfile? GetProfile(string instrumentModel)
    {
        if (instrumentModel is not ("Lambda 365+" or "Lambda 365" or "Lambda 45"))
            return null;

        var fixedSlit = instrumentModel == "Lambda 45";
        return new(instrumentModel,
            new(200, 400, 1, 480, WavelengthScanMethodConstants.AbsorbanceMode, fixedSlit ? 2 : 1, true, true, 319.2m),
            fixedSlit ? RangeSpeeds : DiscreteSpeeds,
            fixedSlit ? FixedSlit : VariableSlits,
            290, 370);
    }

    public static bool IsReferenceMode(string? mode) =>
        mode is WavelengthScanMethodConstants.PercentReflectanceMode or "E1" or "E2";

    public static decimal? EffectiveLampSwitch(ReferenceScanAcquisition scan) =>
        scan is { UvLampEnabled: true, VisibleLampEnabled: true } ? scan.LampSwitchWavelengthNm : null;

    public static MethodValidationResult Validate(ReferenceScanAcquisition scan, ReferenceScanProfile profile)
    {
        var issues = new List<MethodValidationIssue>();
        void Check(bool valid, string field, string code, string message)
        {
            if (!valid) issues.Add(new(field, code, message));
        }

        var startValid = scan.StartWavelengthNm is >= 190 and <= 1100;
        var endValid = scan.EndWavelengthNm is >= 190 and <= 1100;
        var ascending = scan.StartWavelengthNm < scan.EndWavelengthNm;
        Check(startValid, "startWavelengthNm", "InvalidWavelength", "起始波长须为 190–1100 nm。");
        Check(endValid, "endWavelengthNm", "InvalidWavelength", "结束波长须为 190–1100 nm。");
        if (startValid && endValid)
            Check(ascending, "endWavelengthNm", "InvalidWavelengthOrder", "结束波长必须大于起始波长。");

        var speed = profile.Speeds.FirstOrDefault(item => item.SpeedNmPerMin == scan.SpeedNmPerMin);
        Check(speed is not null, "speedNmPerMin", "InvalidScanSpeed", "该仪器型号不支持所选扫描速度。");
        var intervalValid = speed is not null &&
            (speed.IntervalsNm?.Contains(scan.IntervalNm) ??
                (scan.IntervalNm >= speed.MinIntervalNm && scan.IntervalNm <= speed.MaxIntervalNm));
        if (speed is not null)
            Check(intervalValid, "intervalNm", "InvalidInterval", "采点间隔与当前型号及扫描速度不匹配。");

        Check(profile.Slits.Contains(scan.SlitBandwidthNm), "slitBandwidthNm", "InvalidSlitBandwidth", "该仪器型号不支持所选狭缝带宽。");
        Check(IsReferenceMode(scan.MeasurementMode) || scan.MeasurementMode is
            WavelengthScanMethodConstants.AbsorbanceMode or WavelengthScanMethodConstants.PercentTransmittanceMode,
            "measurementMode", "UnsupportedMeasurementMode", "该仪器型号不支持所选测量模式。");

        Check(scan.UvLampEnabled || scan.VisibleLampEnabled, "uvLampEnabled", "NoLampEnabled", "至少需启用一盏灯。");
        var switchNm = EffectiveLampSwitch(scan);
        if (scan.UvLampEnabled && scan.VisibleLampEnabled)
            Check(switchNm is { } nm && nm >= profile.MinLampSwitchWavelengthNm &&
                nm <= profile.MaxLampSwitchWavelengthNm && decimal.Round(nm, 1) == nm,
                "lampSwitchWavelengthNm", "InvalidLampSwitchWavelength", "双灯模式的切换波长须为 290–370 nm，最多一位小数。");

        var points = startValid && endValid && ascending && intervalValid
            ? (int?)(decimal.Floor((scan.EndWavelengthNm - scan.StartWavelengthNm) / scan.IntervalNm) + 1)
            : null;
        return new(issues.Count == 0, points, switchNm, issues);
    }
}
