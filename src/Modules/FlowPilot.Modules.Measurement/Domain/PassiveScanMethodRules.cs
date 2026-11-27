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
            semanticDigest);
    }
}
