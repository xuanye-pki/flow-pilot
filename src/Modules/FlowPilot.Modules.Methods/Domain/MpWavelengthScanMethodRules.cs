using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MpWavelengthScanMethodRules
{
    public const double MinWavelengthNm = 190.0;
    public const double MaxWavelengthNm = 1100.0;
    public const int MaxDecimalPlaces = 2;
    public const double MinIntervalNm = 0.05;
    public const double MaxIntervalNm = 10.0;
    public const int MaxExpectedPointCount = 100_000;
    public const int MinLampSwitchWavelengthNm = 280;
    public const int MaxLampSwitchWavelengthNm = 450;
    public const int DefaultLampSwitchWavelengthNm = 340;
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 1000;

    private static readonly Lambda35PeakSpeedCapability[] SpeedTable =
    [
        new(0, 7.5, 0.05, 10.0, "0 · 7.5 nm/min"),
        new(1, 15.0, 0.05, 10.0, "1 · 15 nm/min"),
        new(2, 30.0, 0.05, 10.0, "2 · 30 nm/min"),
        new(3, 60.0, 0.05, 10.0, "3 · 60 nm/min"),
        new(4, 120.0, 0.05, 10.0, "4 · 120 nm/min"),
        new(5, 240.0, 0.05, 10.0, "5 · 240 nm/min"),
        new(6, 300.0, 0.1, 10.0, "6 · 300 nm/min"),
        new(7, 480.0, 0.2, 10.0, "7 · 480 nm/min"),
        new(8, 960.0, 0.4, 10.0, "8 · 960 nm/min"),
        new(9, 1920.0, 0.8, 10.0, "9 · 1920 nm/min"),
        new(10, 2880.0, 1.2, 10.0, "10 · 2880 nm/min"),
    ];

    private static readonly Lambda35PeakSlitCapability[] SlitTable =
    [
        new(0.5, 0, "0.5 nm"),
        new(1.0, 1, "1.0 nm"),
        new(2.0, 2, "2.0 nm"),
        new(4.0, 3, "4.0 nm"),
    ];

    private static readonly Lambda35PeakMeasurementModeCapability[] ModeTable =
    [
        new(WavelengthScanMethodConstants.AbsorbanceMode, "吸光度 (A)", "A", true),
        new(WavelengthScanMethodConstants.PercentTransmittanceMode, "透射率 (%T)", "%T", true),
    ];

    public static Lambda35PeakCapabilities Capabilities { get; } = new(
        TargetModel: "Lambda 35 Peak",
        AcquisitionType: WavelengthScanMethodConstants.MpAcquisitionType,
        MinWavelengthNm: MinWavelengthNm,
        MaxWavelengthNm: MaxWavelengthNm,
        WavelengthMaxDecimals: MaxDecimalPlaces,
        MinIntervalNm: MinIntervalNm,
        MaxIntervalNm: MaxIntervalNm,
        IntervalMaxDecimals: MaxDecimalPlaces,
        MaxExpectedPointCount: MaxExpectedPointCount,
        MinLampSwitchWavelengthNm: MinLampSwitchWavelengthNm,
        MaxLampSwitchWavelengthNm: MaxLampSwitchWavelengthNm,
        DefaultLampSwitchWavelengthNm: DefaultLampSwitchWavelengthNm,
        Speeds: SpeedTable,
        Slits: SlitTable,
        MeasurementModes: ModeTable);

    public static MpWavelengthScanParameters DefaultParameters { get; } = new(
        StartWavelengthNm: 600.0,
        EndWavelengthNm: 400.0,
        IntervalNm: 1.0,
        ScanSpeedCode: 7,
        MeasurementMode: WavelengthScanMethodConstants.AbsorbanceMode,
        SlitBandwidthNm: 2.0,
        UvLampEnabled: true,
        VisibleLampEnabled: true,
        LampSwitchWavelengthNm: DefaultLampSwitchWavelengthNm);

    public static int? ResolveEffectiveLampSwitchWavelengthNm(MpWavelengthScanParameters parameters) =>
        parameters.UvLampEnabled && parameters.VisibleLampEnabled
            ? parameters.LampSwitchWavelengthNm
            : null;

    public static double ResolveSpeedNmPerMin(int scanSpeedCode) =>
        SpeedTable.FirstOrDefault(s => s.Code == scanSpeedCode)?.SpeedNmPerMin ?? 0.0;

    public static string ResolveResultUnit(string? measurementMode) =>
        ModeTable.FirstOrDefault(m => string.Equals(m.Value, measurementMode, StringComparison.Ordinal))?.Unit ?? string.Empty;

    public static bool TryResolveSlitPositionIndex(double slitBandwidthNm, out int positionIndex)
    {
        if (double.IsFinite(slitBandwidthNm))
        {
            foreach (var slit in SlitTable)
            {
                if (Math.Abs(slit.BandwidthNm - slitBandwidthNm) < 1e-9)
                {
                    positionIndex = slit.ProtocolPositionIndex;
                    return true;
                }
            }
        }

        positionIndex = -1;
        return false;
    }

    public static int ResolveSlitPositionIndex(double slitBandwidthNm)
    {
        if (TryResolveSlitPositionIndex(slitBandwidthNm, out var positionIndex))
        {
            return positionIndex;
        }

        throw new ArgumentOutOfRangeException(
            nameof(slitBandwidthNm),
            slitBandwidthNm,
            "Slit bandwidth must be one of 0.5, 1.0, 2.0, or 4.0 nm.");
    }

    public static IReadOnlyList<MethodValidationIssue> CheckDraft(
        string? name,
        string? description,
        MpWavelengthScanParameters parameters)
    {
        var issues = new List<MethodValidationIssue>();
        ValidateMetadata(name, description, issues);

        if (parameters is null)
        {
            issues.Add(new MethodValidationIssue("parameters", "MissingParameters", "必须提供方法参数。"));
            return issues;
        }

        if (parameters.MeasurementMode is not null && parameters.MeasurementMode.Contains('\0', StringComparison.Ordinal))
        {
            issues.Add(new MethodValidationIssue("measurementMode", "InvalidCharacters", "测量模式包含非法空字符。"));
        }

        CheckFiniteNumber(parameters.StartWavelengthNm, "startWavelengthNm", "起始波长", issues);
        CheckFiniteNumber(parameters.EndWavelengthNm, "endWavelengthNm", "结束波长", issues);
        CheckFiniteNumber(parameters.IntervalNm, "intervalNm", "采点间隔", issues);
        CheckFiniteNumber(parameters.SlitBandwidthNm, "slitBandwidthNm", "狭缝带宽", issues);

        return issues;
    }

    public static MethodValidationResult ValidateForPublish(
        string? name,
        string? description,
        MpWavelengthScanParameters parameters)
    {
        var issues = new List<MethodValidationIssue>();
        ValidateMetadata(name, description, issues);

        if (parameters is null)
        {
            issues.Add(new MethodValidationIssue("parameters", "MissingParameters", "必须提供方法参数。"));
            return new MethodValidationResult(false, null, null, issues);
        }

        var startValid = ValidateWavelength(parameters.StartWavelengthNm, "startWavelengthNm", "起始波长", issues);
        var endValid = ValidateWavelength(parameters.EndWavelengthNm, "endWavelengthNm", "结束波长", issues);

        if (startValid && endValid && Math.Abs(parameters.StartWavelengthNm - parameters.EndWavelengthNm) < 1e-6)
        {
            issues.Add(new MethodValidationIssue(
                "endWavelengthNm",
                "EqualWavelengths",
                "结束波长不能与起始波长相同。"));
        }

        var speedCapability = SpeedTable.FirstOrDefault(s => s.Code == parameters.ScanSpeedCode);
        if (speedCapability is null)
        {
            issues.Add(new MethodValidationIssue(
                "scanSpeedCode",
                "InvalidScanSpeed",
                "扫描速度码必须在 0 至 10 之间（7.5 至 2880 nm/min）。"));
        }

        var intervalValid = ValidateInterval(parameters.IntervalNm, speedCapability, issues);

        int? expectedPointCount = null;
        if (startValid && endValid && intervalValid && Math.Abs(parameters.StartWavelengthNm - parameters.EndWavelengthNm) >= 1e-6)
        {
            var span = Math.Abs(parameters.EndWavelengthNm - parameters.StartWavelengthNm);
            var tolerance = parameters.IntervalNm * 1e-6;
            var pointsDouble = Math.Floor((span + tolerance) / parameters.IntervalNm) + 1.0;
            if (!double.IsFinite(pointsDouble) || pointsDouble < 1.0 || pointsDouble > MaxExpectedPointCount)
            {
                issues.Add(new MethodValidationIssue(
                    "intervalNm",
                    "PointCountOutOfRange",
                    $"预计采点数必须在 1 至 {MaxExpectedPointCount} 之间。"));
            }
            else
            {
                expectedPointCount = (int)pointsDouble;
            }
        }

        if (parameters.MeasurementMode is not null && parameters.MeasurementMode.Contains('\0', StringComparison.Ordinal))
        {
            issues.Add(new MethodValidationIssue("measurementMode", "InvalidCharacters", "测量模式包含非法空字符。"));
        }
        else
        {
            var modeCapability = ModeTable.FirstOrDefault(m =>
                string.Equals(m.Value, parameters.MeasurementMode, StringComparison.Ordinal));
            if (modeCapability is null || !modeCapability.Enabled)
            {
                issues.Add(new MethodValidationIssue(
                    "measurementMode",
                    "UnsupportedMeasurementMode",
                    "测量模式必须为吸光度 (Absorbance) 或透射率 (PercentTransmittance)。"));
            }
        }

        if (!TryResolveSlitPositionIndex(parameters.SlitBandwidthNm, out _))
        {
            issues.Add(new MethodValidationIssue(
                "slitBandwidthNm",
                "InvalidSlitBandwidth",
                "Lambda 35 Peak 仅支持 0.5、1.0、2.0 或 4.0 nm 狭缝带宽。"));
        }

        if (!parameters.UvLampEnabled && !parameters.VisibleLampEnabled)
        {
            issues.Add(new MethodValidationIssue(
                "uvLampEnabled",
                "NoLampEnabled",
                "UV 灯与可见光灯至少需启用一个。"));
        }

        var dualLamp = parameters.UvLampEnabled && parameters.VisibleLampEnabled;
        if (dualLamp)
        {
            if (parameters.LampSwitchWavelengthNm is not { } switchNm ||
                switchNm < MinLampSwitchWavelengthNm ||
                switchNm > MaxLampSwitchWavelengthNm)
            {
                issues.Add(new MethodValidationIssue(
                    "lampSwitchWavelengthNm",
                    "InvalidLampSwitchWavelength",
                    $"双灯模式下，灯切换波长必须为 {MinLampSwitchWavelengthNm} 至 {MaxLampSwitchWavelengthNm} nm 之间的整数。"));
            }
        }

        var effectiveSwitch = ResolveEffectiveLampSwitchWavelengthNm(parameters);
        return new MethodValidationResult(
            IsValid: issues.Count == 0,
            ExpectedPointCount: expectedPointCount,
            EffectiveLampSwitchWavelengthNm: effectiveSwitch,
            Issues: issues);
    }

    public static string ComputeSemanticDigest(MpWavelengthScanParameters parameters, int? effectiveSwitchNm)
    {
        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"mp-v1|{FormatCanonicalDouble(parameters.StartWavelengthNm)}|{FormatCanonicalDouble(parameters.EndWavelengthNm)}|{FormatCanonicalDouble(parameters.IntervalNm)}|{parameters.ScanSpeedCode}|{parameters.MeasurementMode}|{FormatCanonicalDouble(parameters.SlitBandwidthNm)}|{(parameters.UvLampEnabled ? 1 : 0)}|{(parameters.VisibleLampEnabled ? 1 : 0)}|{(effectiveSwitchNm?.ToString(CultureInfo.InvariantCulture) ?? "none")}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string FormatCanonicalDouble(double value) =>
        (value == 0.0 ? 0.0 : value).ToString("G17", CultureInfo.InvariantCulture);

    internal static void ValidateMetadata(string? name, string? description, List<MethodValidationIssue> issues)
    {
        if (name is not null && name.Contains('\0', StringComparison.Ordinal))
        {
            issues.Add(new MethodValidationIssue("name", "InvalidCharacters", "方法名称包含非法空字符。"));
        }
        else
        {
            var trimmedName = name?.Trim() ?? string.Empty;
            if (trimmedName.Length == 0 || trimmedName.Length > MaxNameLength)
            {
                issues.Add(new MethodValidationIssue(
                    "name",
                    "InvalidMethodName",
                    $"方法名称需包含 1 至 {MaxNameLength} 个字符。"));
            }
        }

        if (description is not null)
        {
            if (description.Contains('\0', StringComparison.Ordinal))
            {
                issues.Add(new MethodValidationIssue("description", "InvalidCharacters", "方法说明包含非法空字符。"));
            }
            else if (description.Length > MaxDescriptionLength)
            {
                issues.Add(new MethodValidationIssue(
                    "description",
                    "InvalidMethodDescription",
                    $"方法说明不能超过 {MaxDescriptionLength} 个字符。"));
            }
        }
    }

    private static void CheckFiniteNumber(double value, string field, string label, List<MethodValidationIssue> issues)
    {
        if (!double.IsFinite(value))
        {
            issues.Add(new MethodValidationIssue(field, "InvalidNumber", $"{label}必须为有效数值。"));
        }
    }

    private static bool ValidateWavelength(double value, string field, string label, List<MethodValidationIssue> issues)
    {
        if (!double.IsFinite(value) || value < MinWavelengthNm || value > MaxWavelengthNm)
        {
            issues.Add(new MethodValidationIssue(
                field,
                "WavelengthOutOfRange",
                $"{label}必须在 {MinWavelengthNm:0} 至 {MaxWavelengthNm:0} nm 之间。"));
            return false;
        }

        if (!HasAtMostTwoDecimals(value))
        {
            issues.Add(new MethodValidationIssue(
                field,
                "WavelengthPrecisionExceeded",
                $"{label}最多支持两位小数（0.01 nm）。"));
            return false;
        }

        return true;
    }

    private static bool ValidateInterval(
        double intervalNm,
        Lambda35PeakSpeedCapability? speedCapability,
        List<MethodValidationIssue> issues)
    {
        if (!double.IsFinite(intervalNm) || intervalNm < MinIntervalNm || intervalNm > MaxIntervalNm)
        {
            issues.Add(new MethodValidationIssue(
                "intervalNm",
                "IntervalOutOfRange",
                $"采点间隔必须在 {MinIntervalNm:0.##} 至 {MaxIntervalNm:0.##} nm 之间。"));
            return false;
        }

        if (!HasAtMostTwoDecimals(intervalNm))
        {
            issues.Add(new MethodValidationIssue(
                "intervalNm",
                "IntervalPrecisionExceeded",
                "采点间隔最多支持两位小数（0.01 nm）。"));
            return false;
        }

        if (speedCapability is not null &&
            (intervalNm + 1e-9 < speedCapability.MinIntervalNm || intervalNm - 1e-9 > speedCapability.MaxIntervalNm))
        {
            issues.Add(new MethodValidationIssue(
                "intervalNm",
                "IntervalSpeedMismatch",
                $"在 {speedCapability.SpeedNmPerMin:0.#} nm/min 速度下，采点间隔必须为 {speedCapability.MinIntervalNm:0.##} 至 {speedCapability.MaxIntervalNm:0.##} nm。"));
            return false;
        }

        return true;
    }

    private static bool HasAtMostTwoDecimals(double value)
    {
        var scaled = value * 100.0;
        return Math.Abs(scaled - Math.Round(scaled)) < 1e-6;
    }
}
