using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.S0Probe.Runner.Windows;

internal readonly record struct WavelengthGridSpec(
    int StartCenti,
    int EndCenti,
    short IntervalCenti,
    int ExpectedCount)
{
    public static WavelengthGridSpec FromRange(float startNm, float endNm, float intervalNm)
    {
        var startCenti = (int)MathF.Round(startNm * PhoenixPayloadCodec.WavelengthScaleFactor);
        var endCenti = (int)MathF.Round(endNm * PhoenixPayloadCodec.WavelengthScaleFactor);
        var intervalCenti = (short)MathF.Round(intervalNm * PhoenixPayloadCodec.WavelengthScaleFactor);
        var expectedCount = (Math.Abs(startCenti - endCenti) / intervalCenti) + 1;
        return new WavelengthGridSpec(startCenti, endCenti, intervalCenti, expectedCount);
    }

    public double ExpectedWavelengthAt(uint index)
        => (StartCenti - ((long)index * IntervalCenti)) / (double)PhoenixPayloadCodec.WavelengthScaleFactor;
}

internal readonly record struct WavelengthGridEvaluation(
    int ObservedCount,
    bool IsContiguousFromZero,
    bool IsDescendingMonotonic,
    bool AllValuesFinite,
    float? ObservedStartWavelengthNm,
    float? ObservedEndWavelengthNm,
    double? MinStepDeltaNm,
    double? MaxStepDeltaNm,
    double MaxWavelengthResidualNm,
    double RmsWavelengthResidualNm,
    int? MinSampleAdc,
    int? MaxSampleAdc,
    int? MinReferenceAdc,
    int? MaxReferenceAdc);

internal static class WavelengthGridValidator
{
    public const double SimulatorResidualToleranceNm = 1e-3;
    public const double RealHardwareResidualToleranceNm = 0.05;
    public const double ResidualToleranceNm = SimulatorResidualToleranceNm;

    public static double GetResidualToleranceNm(S0ProbeOptions options)
        => options.WavelengthResidualToleranceNm
            ?? (options.TargetType == ProbeTargetType.RealHardware
                ? RealHardwareResidualToleranceNm
                : SimulatorResidualToleranceNm);

    public static bool IsContiguousFromZero(
        int expectedCount,
        IReadOnlyDictionary<uint, WavelengthPoint> pointsByIndex,
        bool duplicateIndexDetected = false)
    {
        if (duplicateIndexDetected || expectedCount <= 0 || pointsByIndex.Count != expectedCount)
        {
            return false;
        }

        for (uint i = 0; i < (uint)expectedCount; i++)
        {
            if (!pointsByIndex.ContainsKey(i))
            {
                return false;
            }
        }

        return true;
    }

    public static WavelengthGridEvaluation Evaluate(
        WavelengthGridSpec grid,
        IReadOnlyDictionary<uint, WavelengthPoint> pointsByIndex,
        bool duplicateIndexDetected = false)
    {
        var observedCount = pointsByIndex.Count;
        var isContiguous = IsContiguousFromZero(grid.ExpectedCount, pointsByIndex, duplicateIndexDetected);

        var ordered = pointsByIndex.OrderBy(kv => kv.Key).ToList();
        var allFinite = true;
        var isDescending = ordered.Count > 0;
        double? minStep = null;
        double? maxStep = null;
        double maxResidual = 0;
        double sumSquaredResidual = 0;
        int? minSample = null;
        int? maxSample = null;
        int? minRef = null;
        int? maxRef = null;

        for (var i = 0; i < ordered.Count; i++)
        {
            var (idx, pt) = ordered[i];
            if (!float.IsFinite(pt.WavelengthNm))
            {
                allFinite = false;
            }

            var residual = Math.Abs(pt.WavelengthNm - grid.ExpectedWavelengthAt(idx));
            if (residual > maxResidual)
            {
                maxResidual = residual;
            }

            sumSquaredResidual += residual * residual;

            minSample = minSample.HasValue ? Math.Min(minSample.Value, pt.SampleAdc) : pt.SampleAdc;
            maxSample = maxSample.HasValue ? Math.Max(maxSample.Value, pt.SampleAdc) : pt.SampleAdc;
            minRef = minRef.HasValue ? Math.Min(minRef.Value, pt.ReferenceAdc) : pt.ReferenceAdc;
            maxRef = maxRef.HasValue ? Math.Max(maxRef.Value, pt.ReferenceAdc) : pt.ReferenceAdc;

            if (i > 0)
            {
                var prev = ordered[i - 1].Value;
                var delta = prev.WavelengthNm - pt.WavelengthNm;
                if (!(pt.WavelengthNm < prev.WavelengthNm))
                {
                    isDescending = false;
                }

                minStep = minStep.HasValue ? Math.Min(minStep.Value, delta) : delta;
                maxStep = maxStep.HasValue ? Math.Max(maxStep.Value, delta) : delta;
            }
        }

        var rmsResidual = ordered.Count > 0 ? Math.Sqrt(sumSquaredResidual / ordered.Count) : 0;

        return new WavelengthGridEvaluation(
            ObservedCount: observedCount,
            IsContiguousFromZero: isContiguous,
            IsDescendingMonotonic: isDescending,
            AllValuesFinite: allFinite,
            ObservedStartWavelengthNm: ordered.Count > 0 ? ordered[0].Value.WavelengthNm : null,
            ObservedEndWavelengthNm: ordered.Count > 0 ? ordered[^1].Value.WavelengthNm : null,
            MinStepDeltaNm: minStep,
            MaxStepDeltaNm: maxStep,
            MaxWavelengthResidualNm: maxResidual,
            RmsWavelengthResidualNm: rmsResidual,
            MinSampleAdc: minSample,
            MaxSampleAdc: maxSample,
            MinReferenceAdc: minRef,
            MaxReferenceAdc: maxRef);
    }

    public static bool IsFullSpectrumComplete(
        WavelengthGridSpec grid,
        IReadOnlyDictionary<uint, WavelengthPoint> pointsByIndex,
        double residualToleranceNm = ResidualToleranceNm)
    {
        if (pointsByIndex.Count != grid.ExpectedCount || grid.ExpectedCount <= 0)
        {
            return false;
        }

        float? previousWl = null;
        for (uint i = 0; i < (uint)grid.ExpectedCount; i++)
        {
            if (!pointsByIndex.TryGetValue(i, out var pt))
            {
                return false;
            }

            if (!float.IsFinite(pt.WavelengthNm))
            {
                return false;
            }

            if (Math.Abs(pt.WavelengthNm - grid.ExpectedWavelengthAt(i)) > residualToleranceNm)
            {
                return false;
            }

            if (previousWl.HasValue && !(pt.WavelengthNm < previousWl.Value))
            {
                return false;
            }

            previousWl = pt.WavelengthNm;
        }

        return true;
    }

    public static bool TryValidateBatch(
        PassiveScanReadPayload decoded,
        uint expectedStartIndex,
        WavelengthGridSpec grid,
        IReadOnlyDictionary<uint, WavelengthPoint> preservedPoints,
        out string? error,
        double residualToleranceNm = ResidualToleranceNm)
    {
        if (decoded.StartIndex != expectedStartIndex)
        {
            error = $"ScanPassiveRead StartIndex mismatch: observed {decoded.StartIndex}, expected {expectedStartIndex}.";
            return false;
        }

        for (var i = 0; i < decoded.Points.Count; i++)
        {
            var idx = decoded.StartIndex + (uint)i;
            if (idx >= (uint)grid.ExpectedCount)
            {
                error = $"Resumed point index {idx} exceeds frozen expected point count {grid.ExpectedCount}.";
                return false;
            }

            var pt = decoded.Points[i];
            if (!float.IsFinite(pt.WavelengthNm))
            {
                error = $"Non-finite wavelength value at index {idx}.";
                return false;
            }

            var expectedWl = grid.ExpectedWavelengthAt(idx);
            var residual = Math.Abs(pt.WavelengthNm - expectedWl);
            if (residual > residualToleranceNm)
            {
                error = FormattableString.Invariant(
                    $"Wavelength grid mismatch at index {idx}: observed {pt.WavelengthNm:F4} nm, expected {expectedWl:F4} nm (residual {residual:E3} nm > tolerance {residualToleranceNm:E3} nm).");
                return false;
            }

            if (idx > 0 && i == 0 && preservedPoints.TryGetValue(idx - 1, out var prevPreserved) && !(pt.WavelengthNm < prevPreserved.WavelengthNm))
            {
                error = FormattableString.Invariant(
                    $"Resumed wavelength at index {idx} ({pt.WavelengthNm:F4} nm) is not strictly descending from previous confirmed point ({prevPreserved.WavelengthNm:F4} nm).");
                return false;
            }

            if (i > 0 && !(pt.WavelengthNm < decoded.Points[i - 1].WavelengthNm))
            {
                error = FormattableString.Invariant(
                    $"Resumed wavelength at index {idx} ({pt.WavelengthNm:F4} nm) is not strictly descending from index {idx - 1} ({decoded.Points[i - 1].WavelengthNm:F4} nm).");
                return false;
            }
        }

        error = null;
        return true;
    }
}
