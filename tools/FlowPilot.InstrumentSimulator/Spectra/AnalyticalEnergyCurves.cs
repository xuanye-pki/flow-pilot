using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.InstrumentSimulator.Spectra;

/// <summary>
/// Built-in deterministic analytical optical energy peaks for power-on self-check and calibration
/// (zero-order offset peak, D2 656.1 nm / 486.0 nm emission peaks, Hg lines, and dark filter reading).
/// Replaces opaque megabyte-scale text dumps while allowing external ISpectrumSource overrides.
/// </summary>
public static class AnalyticalEnergyCurves
{
    public const int MicrostepsPerStep = 2;
    public const int DarkFilterPositionIndex = 8;

    private const double ZeroOrderPeakIntensity = 850_000.0;
    private const double D2Peak656Intensity = 650_000.0;
    private const double D2Peak486Intensity = 280_000.0;
    private const double HgPeakIntensity = 420_000.0;
    private const double BackgroundIntensity = 2_500.0;
    private const double DarkFilterSampleAdc = 1_200.0;
    private const double DarkFilterRefAdc = 1_100.0;

    public static List<StepPoint> GenerateStepEnergyScan(
        int startSteps,
        int endSteps,
        short microstepInterval,
        short gratingOffsetMicrosteps,
        IReadOnlyList<CalibrationSegment> calibrationSegments)
    {
        if (microstepInterval == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(microstepInterval), "Microstep interval cannot be zero.");
        }

        var startMicrosteps = startSteps * MicrostepsPerStep;
        var endMicrosteps = endSteps * MicrostepsPerStep;
        var step = Math.Abs((int)microstepInterval);
        var descending = startMicrosteps > endMicrosteps;

        // Calculate exact microstep locations of key emission lines from current calibration.
        var factor656 = LookupFactor(calibrationSegments, 656.1);
        var factor486 = LookupFactor(calibrationSegments, 486.0);
        var factor546 = LookupFactor(calibrationSegments, 546.07);

        var zeroOrderMicrostep = (double)gratingOffsetMicrosteps;
        var d2_656Microstep = gratingOffsetMicrosteps + (656.1 / factor656 * MicrostepsPerStep);
        var d2_486Microstep = gratingOffsetMicrosteps + (486.0 / factor486 * MicrostepsPerStep);
        var hg_546Microstep = gratingOffsetMicrosteps + (546.07 / factor546 * MicrostepsPerStep);

        var points = new List<StepPoint>();
        for (var ms = startMicrosteps;
             descending ? ms >= endMicrosteps : ms <= endMicrosteps;
             ms += descending ? -step : step)
        {
            var intensity = BackgroundIntensity
                + Gaussian(ms, zeroOrderMicrostep, 12.0, ZeroOrderPeakIntensity)
                + Gaussian(ms, d2_656Microstep, 10.0, D2Peak656Intensity)
                + Gaussian(ms, d2_486Microstep, 10.0, D2Peak486Intensity)
                + Gaussian(ms, hg_546Microstep, 10.0, HgPeakIntensity);

            var sampleAdc = (int)Math.Round(intensity);
            var refAdc = (int)Math.Round(intensity * 0.98);
            points.Add(new StepPoint(ms, sampleAdc, refAdc));
        }

        return points;
    }

    public static (int SampleAdc, int ReferenceAdc) GetDarkShutterPoint()
        => ((int)DarkFilterSampleAdc, (int)DarkFilterRefAdc);

    private static double Gaussian(double x, double center, double sigma, double amplitude)
    {
        var z = (x - center) / sigma;
        return amplitude * Math.Exp(-0.5 * z * z);
    }

    private static double LookupFactor(IReadOnlyList<CalibrationSegment> segments, double wavelengthNm)
    {
        var centiNm = wavelengthNm * 100.0;
        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            if (centiNm >= seg.StartWavelengthCentiNm && centiNm <= seg.EndWavelengthCentiNm && seg.FactorNmPerStep > 0)
            {
                return seg.FactorNmPerStep;
            }
        }

        return segments.Count > 0 && segments[0].FactorNmPerStep > 0
            ? segments[0].FactorNmPerStep
            : 0.047132;
    }
}
