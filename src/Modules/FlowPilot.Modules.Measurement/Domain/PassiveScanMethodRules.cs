using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FlowPilot.Modules.Measurement.Contracts;

namespace FlowPilot.Modules.Measurement.Domain;

/// <summary>
/// Pure domain validation, point-count calculation, and canonical semantic digest rules
/// for PassiveScan acquisition methods (independent of SQL/transport infrastructure).
/// </summary>
internal static class PassiveScanMethodRules
{
    public const string PassiveScanActionType = "PassiveScan";
    public const int PassiveScanActionVersion = 1;
    public const double MinIntervalNm = 0.01;
    public const int MaxExpectedPointCount = 100_000;

    public static string? ValidateParameters(StartAcquisitionRequest request)
    {
        if (double.IsNaN(request.StartWavelengthNm) || double.IsInfinity(request.StartWavelengthNm) ||
            request.StartWavelengthNm < 190.0 || request.StartWavelengthNm > 1100.0)
        {
            return "StartWavelengthNm must be between 190 and 1100 nm.";
        }

        if (double.IsNaN(request.EndWavelengthNm) || double.IsInfinity(request.EndWavelengthNm) ||
            request.EndWavelengthNm < 190.0 || request.EndWavelengthNm > 1100.0)
        {
            return "EndWavelengthNm must be between 190 and 1100 nm.";
        }

        if (Math.Abs(request.StartWavelengthNm - request.EndWavelengthNm) < 1e-6)
        {
            return "StartWavelengthNm and EndWavelengthNm must be distinct.";
        }

        if (double.IsNaN(request.IntervalNm) || double.IsInfinity(request.IntervalNm) ||
            request.IntervalNm < MinIntervalNm || request.IntervalNm > 100.0)
        {
            return $"IntervalNm must be between {MinIntervalNm} and 100 nm.";
        }

        if (request.ScanSpeedCode > 10)
        {
            return "ScanSpeedCode must be between 0 and 10.";
        }

        var expectedPointsDouble = Math.Floor((Math.Abs(request.EndWavelengthNm - request.StartWavelengthNm) + request.IntervalNm * 1e-6) / request.IntervalNm) + 1.0;
        if (!double.IsFinite(expectedPointsDouble) || expectedPointsDouble < 1.0 || expectedPointsDouble > MaxExpectedPointCount)
        {
            return $"Computed point count must be between 1 and {MaxExpectedPointCount}.";
        }

        return null;
    }

    public static int ComputeExpectedPointCount(double startNm, double endNm, double intervalNm)
    {
        if (double.IsNaN(intervalNm) || double.IsInfinity(intervalNm) || intervalNm < MinIntervalNm)
        {
            throw new ArgumentOutOfRangeException(nameof(intervalNm), $"IntervalNm must be at least {MinIntervalNm} nm.");
        }

        var span = Math.Abs(endNm - startNm);
        var tolerance = intervalNm * 1e-6;
        var stepCountDouble = Math.Floor((span + tolerance) / intervalNm) + 1.0;
        if (!double.IsFinite(stepCountDouble) || stepCountDouble < 1.0 || stepCountDouble > MaxExpectedPointCount)
        {
            throw new ArgumentOutOfRangeException(nameof(intervalNm), $"Computed point count exceeds maximum allowed ({MaxExpectedPointCount}).");
        }

        return (int)stepCountDouble;
    }

    public static string ComputeSemanticDigest(
        string actionType,
        string actionVersion,
        double startWavelengthNm,
        double endWavelengthNm,
        double intervalNm,
        uint scanSpeedCode)
    {
        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"v1|{actionType.Trim()}|{actionVersion.Trim()}|{FormatCanonicalDouble(startWavelengthNm)}|{FormatCanonicalDouble(endWavelengthNm)}|{FormatCanonicalDouble(intervalNm)}|{scanSpeedCode}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string FormatCanonicalDouble(double value) =>
        (value == 0.0 ? 0.0 : value).ToString("G17", CultureInfo.InvariantCulture);

    private static readonly IReadOnlyDictionary<uint, (double SpeedNmPerMin, double MinIntervalNm, double MaxIntervalNm)> SpeedSpecs =
        new Dictionary<uint, (double, double, double)>
        {
            [0] = (7.5, 0.05, 10.0),
            [1] = (15.0, 0.05, 10.0),
            [2] = (30.0, 0.05, 10.0),
            [3] = (60.0, 0.05, 10.0),
            [4] = (120.0, 0.05, 10.0),
            [5] = (240.0, 0.05, 10.0),
            [6] = (300.0, 0.1, 10.0),
            [7] = (480.0, 0.2, 10.0),
            [8] = (960.0, 0.4, 10.0),
            [9] = (1920.0, 0.8, 10.0),
            [10] = (2880.0, 1.2, 10.0),
        };

    public static double ResolveSpeedNmPerMin(uint scanSpeedCode) =>
        SpeedSpecs.TryGetValue(scanSpeedCode, out var spec) ? spec.SpeedNmPerMin : 0.0;

    public static string ResolveResultUnit(string? measurementMode, string? sourceKind = null)
    {
        if (string.IsNullOrWhiteSpace(measurementMode))
        {
            if (string.Equals(sourceKind, "Manual", StringComparison.Ordinal))
            {
                return "A";
            }

            throw new ArgumentOutOfRangeException(
                nameof(measurementMode),
                measurementMode,
                "MeasurementMode is required to resolve result unit.");
        }

        return measurementMode switch
        {
            "Absorbance" => "A",
            "PercentTransmittance" => "%T",
            _ => throw new ArgumentOutOfRangeException(
                nameof(measurementMode),
                measurementMode,
                $"Unsupported measurement mode '{measurementMode}'."),
        };
    }

    public static string? ValidateMethodRevision(MethodRevisionLookupOutcome revision)
    {
        if (revision.RevisionId is null || revision.RevisionId == Guid.Empty)
        {
            return "未找到已发布的方法修订。";
        }

        if (revision.MeasurementMode is not ("Absorbance" or "PercentTransmittance"))
        {
            return $"当前版本仅支持吸光度 (Absorbance / A) 或透射率 (PercentTransmittance / %T) 测量模式，不支持 '{revision.MeasurementMode}'。";
        }

        if (revision.SlitPositionIndex is < 0 or > 3)
        {
            return $"不支持的狭缝位置索引：{revision.SlitPositionIndex}。";
        }

        if (!revision.UvLampEnabled && !revision.VisibleLampEnabled)
        {
            return "UV 灯与可见光灯至少需启用一个。";
        }

        if (revision.UvLampEnabled && revision.VisibleLampEnabled &&
            (revision.EffectiveLampSwitchWavelengthNm is not { } switchNm || switchNm < 280 || switchNm > 450))
        {
            return "双灯模式下，灯切换波长必须在 280 至 450 nm 之间。";
        }

        if (!SpeedSpecs.TryGetValue(revision.ScanSpeedCode, out var speedSpec))
        {
            return "ScanSpeedCode must be between 0 and 10.";
        }

        if (double.IsNaN(revision.IntervalNm) || double.IsInfinity(revision.IntervalNm) ||
            revision.IntervalNm + 1e-9 < speedSpec.MinIntervalNm || revision.IntervalNm - 1e-9 > speedSpec.MaxIntervalNm)
        {
            return $"IntervalNm ({revision.IntervalNm}) is outside [{speedSpec.MinIntervalNm}, {speedSpec.MaxIntervalNm}] for ScanSpeedCode {revision.ScanSpeedCode}.";
        }

        var parameterError = ValidateParameters(new StartAcquisitionRequest(
            IdempotencyKey: "validate",
            InstrumentId: null,
            StartWavelengthNm: revision.StartWavelengthNm,
            EndWavelengthNm: revision.EndWavelengthNm,
            IntervalNm: revision.IntervalNm,
            ScanSpeedCode: revision.ScanSpeedCode,
            MethodRevisionId: revision.RevisionId));
        if (parameterError is not null)
        {
            return parameterError;
        }

        return revision.ExpectedPointCount != ComputeExpectedPointCount(revision.StartWavelengthNm, revision.EndWavelengthNm, revision.IntervalNm)
            ? "已发布的方法修订中，预期点数与扫描范围不一致。"
            : null;
    }

    public static string ComputeMethodRevisionSemanticDigest(
        string actionType,
        string actionVersion,
        Guid methodRevisionId,
        double startWavelengthNm,
        double endWavelengthNm,
        double intervalNm,
        uint scanSpeedCode,
        string measurementMode,
        double slitBandwidthNm,
        bool uvLampEnabled,
        bool visibleLampEnabled,
        int? effectiveLampSwitchWavelengthNm)
    {
        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"v2|{actionType.Trim()}|{actionVersion.Trim()}|rev:{methodRevisionId:D}|{FormatCanonicalDouble(startWavelengthNm)}|{FormatCanonicalDouble(endWavelengthNm)}|{FormatCanonicalDouble(intervalNm)}|{scanSpeedCode}|{measurementMode}|{FormatCanonicalDouble(slitBandwidthNm)}|{(uvLampEnabled ? 1 : 0)}|{(visibleLampEnabled ? 1 : 0)}|{(effectiveLampSwitchWavelengthNm?.ToString(CultureInfo.InvariantCulture) ?? "none")}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public static PassiveScanMethodSnapshot CreateSnapshot(StartAcquisitionRequest request)
    {
        var expectedPoints = ComputeExpectedPointCount(request.StartWavelengthNm, request.EndWavelengthNm, request.IntervalNm);
        var semanticDigest = ComputeSemanticDigest(
            PassiveScanActionType,
            PassiveScanActionVersion.ToString(CultureInfo.InvariantCulture),
            request.StartWavelengthNm,
            request.EndWavelengthNm,
            request.IntervalNm,
            request.ScanSpeedCode);

        return new PassiveScanMethodSnapshot(
            request.StartWavelengthNm,
            request.EndWavelengthNm,
            request.IntervalNm,
            request.ScanSpeedCode,
            expectedPoints,
            PassiveScanActionType,
            PassiveScanActionVersion,
            semanticDigest,
            SourceKind: "Manual",
            ScanSpeedNmPerMin: ResolveSpeedNmPerMin(request.ScanSpeedCode),
            MeasurementMode: "Absorbance",
            ResultUnit: "A");
    }

    public static PassiveScanMethodSnapshot CreateSnapshotFromMethodRevision(MethodRevisionLookupOutcome revision)
    {
        var revisionId = revision.RevisionId ?? throw new InvalidOperationException("MethodRevisionId is required.");
        var semanticDigest = ComputeMethodRevisionSemanticDigest(
            PassiveScanActionType,
            PassiveScanActionVersion.ToString(CultureInfo.InvariantCulture),
            revisionId,
            revision.StartWavelengthNm,
            revision.EndWavelengthNm,
            revision.IntervalNm,
            revision.ScanSpeedCode,
            revision.MeasurementMode,
            revision.SlitBandwidthNm,
            revision.UvLampEnabled,
            revision.VisibleLampEnabled,
            revision.EffectiveLampSwitchWavelengthNm);

        return new PassiveScanMethodSnapshot(
            StartWavelengthNm: revision.StartWavelengthNm,
            EndWavelengthNm: revision.EndWavelengthNm,
            IntervalNm: revision.IntervalNm,
            ScanSpeedCode: revision.ScanSpeedCode,
            ExpectedPointCount: revision.ExpectedPointCount,
            ActionType: PassiveScanActionType,
            ActionVersion: PassiveScanActionVersion,
            SemanticDigest: semanticDigest,
            SourceKind: "PublishedMethod",
            MethodId: revision.MethodId,
            MethodCode: revision.MethodCode,
            MethodName: revision.MethodName,
            MethodRevisionId: revisionId,
            MethodRevisionNumber: revision.RevisionNumber,
            ScanSpeedNmPerMin: revision.ScanSpeedNmPerMin > 0 ? revision.ScanSpeedNmPerMin : ResolveSpeedNmPerMin(revision.ScanSpeedCode),
            MeasurementMode: revision.MeasurementMode,
            ResultUnit: string.IsNullOrWhiteSpace(revision.ResultUnit)
                ? ResolveResultUnit(revision.MeasurementMode, sourceKind: "PublishedMethod")
                : revision.ResultUnit,
            SlitBandwidthNm: revision.SlitBandwidthNm,
            SlitPositionIndex: revision.SlitPositionIndex,
            UvLampEnabled: revision.UvLampEnabled,
            VisibleLampEnabled: revision.VisibleLampEnabled,
            LampSwitchWavelengthNm: revision.LampSwitchWavelengthNm,
            EffectiveLampSwitchWavelengthNm: revision.EffectiveLampSwitchWavelengthNm,
            MethodPublication: revision.MethodPublication);
    }
}
