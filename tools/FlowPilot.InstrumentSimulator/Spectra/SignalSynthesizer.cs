using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;

namespace FlowPilot.InstrumentSimulator.Spectra;

public sealed class SignalSynthesizer
{
    public const int ReferenceAdcValue = 100_000_000;
    public const int AutoZeroLargeValue = 99_999;
    public const int AutoZeroSmallValue = 0;

    private const double RelativeJitterRatio = 0.005;
    private const int AbsoluteJitterAmplitude = 5;
    private const double AxisTolerance = 1e-3;

    private readonly SignalJitterMode _jitterMode;
    private readonly int _randomSeed;
    private readonly Random _random;
    private readonly Lock _randomLock = new();

    public SignalSynthesizer(SignalJitterMode jitterMode, int randomSeed)
    {
        _jitterMode = jitterMode;
        _randomSeed = randomSeed;
        _random = new Random(randomSeed);
    }

    public (int SampleAdc, int ReferenceAdc) SampleAtWavelength(
        SourceSpectrum spectrum,
        double wavelengthNm,
        bool darkSignalEnabled,
        int sampleDarkOffset,
        int referenceDarkOffset,
        PhoenixAutoZeroMode autoZeroMode)
    {
        if (spectrum.AxisKind != SpectrumAxisKind.WavelengthNm)
        {
            throw new InvalidOperationException($"Expected WavelengthNm spectrum, got {spectrum.AxisKind}.");
        }

        var (sample, reference) = EvaluateAdcAt(spectrum, wavelengthNm);
        return ApplyPostProcessing(sample, reference, darkSignalEnabled, sampleDarkOffset, referenceDarkOffset, autoZeroMode);
    }

    public List<WavelengthPoint> GenerateWavelengthScan(
        SourceSpectrum spectrum,
        float startWavelengthNm,
        float endWavelengthNm,
        float intervalNm,
        bool darkSignalEnabled,
        int sampleDarkOffset,
        int referenceDarkOffset,
        PhoenixAutoZeroMode autoZeroMode)
    {
        if (intervalNm <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(intervalNm), "Wavelength interval must be positive.");
        }

        return GenerateWavelengthScan(
            spectrum,
            (decimal)startWavelengthNm,
            (decimal)endWavelengthNm,
            (decimal)intervalNm,
            darkSignalEnabled,
            sampleDarkOffset,
            referenceDarkOffset,
            autoZeroMode);
    }

    public List<WavelengthPoint> GenerateWavelengthScan(
        SourceSpectrum spectrum,
        decimal startWavelengthNm,
        decimal endWavelengthNm,
        decimal intervalNm,
        bool darkSignalEnabled,
        int sampleDarkOffset,
        int referenceDarkOffset,
        PhoenixAutoZeroMode autoZeroMode)
    {
        if (intervalNm <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(intervalNm), "Wavelength interval must be positive.");
        }

        if (spectrum.AxisKind != SpectrumAxisKind.WavelengthNm)
        {
            throw new InvalidOperationException($"Expected WavelengthNm spectrum, got {spectrum.AxisKind}.");
        }

        var descending = startWavelengthNm > endWavelengthNm;
        var signedStep = descending ? -intervalNm : intervalNm;
        var span = Math.Abs(endWavelengthNm - startWavelengthNm);
        var tolerance = intervalNm * 1e-6m;
        var stepCount = (int)Math.Floor((span + tolerance) / intervalNm);
        var pointCount = stepCount + 1;
        var points = new List<WavelengthPoint>(pointCount);

        for (var i = 0; i < pointCount; i++)
        {
            var wlDecimal = startWavelengthNm + (i * signedStep);
            var (sample, reference) = EvaluateAdcAt(spectrum, (double)wlDecimal);
            (sample, reference) = ApplyPostProcessing(
                sample,
                reference,
                darkSignalEnabled,
                sampleDarkOffset,
                referenceDarkOffset,
                autoZeroMode);
            points.Add(new WavelengthPoint((float)wlDecimal, sample, reference));
        }

        return points;
    }

    public List<TimePoint> GenerateTimeScanPoints(
        SourceSpectrum spectrum,
        uint intervalMs,
        double currentWavelengthNm)
    {
        if (spectrum.AxisKind == SpectrumAxisKind.TimeMs)
        {
            var minT = spectrum.AxisAscending[0];
            var maxT = spectrum.AxisAscending[^1];
            var step = (double)intervalMs;
            var span = Math.Max(0.0, maxT - minT);
            var count = (int)Math.Floor((span + AxisTolerance) / step) + 1;
            var points = new List<TimePoint>(count);
            for (var i = 0; i < count; i++)
            {
                var t = minT + (i * step);
                var (sample, reference) = EvaluateAdcAt(spectrum, t);
                points.Add(new TimePoint(sample, reference));
            }

            return points;
        }

        // Wavelength spectrum fallback for time-drive mode: emit current wavelength point repeatedly.
        var (wlSample, wlRef) = EvaluateAdcAt(spectrum, currentWavelengthNm);
        return [new TimePoint(wlSample, wlRef)];
    }

    public (int SampleAdc, int ReferenceAdc) ApplyPostProcessing(
        int sampleAdc,
        int referenceAdc,
        bool darkSignalEnabled,
        int sampleDarkOffset,
        int referenceDarkOffset,
        PhoenixAutoZeroMode autoZeroMode)
    {
        var sample = ApplyJitter(sampleAdc);
        var reference = ApplyJitter(referenceAdc);

        if (darkSignalEnabled)
        {
            sample -= sampleDarkOffset;
            reference -= referenceDarkOffset;
        }

        return autoZeroMode switch
        {
            PhoenixAutoZeroMode.Percent100 => (AutoZeroLargeValue, AutoZeroLargeValue),
            PhoenixAutoZeroMode.Percent0 => (AutoZeroSmallValue, AutoZeroLargeValue),
            _ => (sample, reference),
        };
    }

    private (int SampleAdc, int ReferenceAdc) EvaluateAdcAt(SourceSpectrum spectrum, double targetX)
    {
        var (yPrimary, yRef) = Evaluate(spectrum, targetX);
        return spectrum.QuantityKind switch
        {
            SpectrumQuantityKind.Absorbance => (
                (int)Math.Round(ReferenceAdcValue * Math.Pow(10.0, -yPrimary)),
                ReferenceAdcValue),
            SpectrumQuantityKind.PercentTransmittance => (
                (int)Math.Round(ReferenceAdcValue * (yPrimary / 100.0)),
                ReferenceAdcValue),
            SpectrumQuantityKind.RawAdc => (
                (int)Math.Round(yPrimary),
                (int)Math.Round(yRef ?? yPrimary)),
            _ => throw new NotSupportedException($"Unsupported quantity kind: {spectrum.QuantityKind}"),
        };
    }

    private (double Primary, double? Reference) Evaluate(SourceSpectrum spectrum, double targetX)
    {
        var axis = spectrum.AxisAscending;
        var outsideRange = targetX < axis[0] - AxisTolerance || targetX > axis[^1] + AxisTolerance;
        if (!outsideRange
            || spectrum.OutOfRangeMode != SpectrumOutOfRangeMode.ExtrapolateTrendWithNoise
            || spectrum.AxisKind != SpectrumAxisKind.WavelengthNm)
        {
            return Interpolate(spectrum, targetX);
        }

        var refs = spectrum.ReferenceValues;
        double? edgeReference = refs is null ? null : (targetX < axis[0] ? refs[0] : refs[^1]);
        return (ExtrapolateTrend(spectrum, targetX), edgeReference);
    }

    /// <summary>
    /// Continues the edge trend precomputed by <see cref="SourceSpectrum"/>, adds reproducible noise, and bounds
    /// the result so long extrapolations cannot run away.
    /// </summary>
    private double ExtrapolateTrend(SourceSpectrum spectrum, double targetX)
    {
        var trend = (targetX < spectrum.AxisAscending[0] ? spectrum.LowEdge : spectrum.HighEdge)
            ?? throw new InvalidOperationException($"Spectrum '{spectrum.Name}' has no extrapolation trend.");
        var minValue = spectrum.ValueMin!.Value;
        var maxValue = spectrum.ValueMax!.Value;

        var signed = DeterministicUnitNoise(spectrum.Name, targetX);
        var value = trend.EdgeY + (trend.Slope * (targetX - trend.EdgeX)) + (signed * trend.NoiseAmplitude);
        var margin = Math.Max(maxValue - minValue, trend.NoiseAmplitude * 10.0);
        value = Math.Clamp(value, minValue - margin, maxValue + margin);
        return spectrum.QuantityKind switch
        {
            // Measured %T may slightly exceed 100 from noise; never cap below the file's own maximum.
            SpectrumQuantityKind.PercentTransmittance => Math.Clamp(value, 0.0, Math.Max(100.0, maxValue)),
            SpectrumQuantityKind.RawAdc => Math.Max(0.0, value),
            _ => value,
        };
    }

    /// <summary>
    /// Returns pseudo-random noise in [-1, 1) derived only from the seed, spectrum name and wavelength, so repeated
    /// scans reproduce the same extrapolated values and the shared jitter random sequence is never consumed.
    /// </summary>
    private double DeterministicUnitNoise(string spectrumName, double wavelengthNm)
    {
        var hash = 14695981039346656037UL;
        foreach (var ch in spectrumName.ToUpperInvariant())
        {
            hash = (hash ^ ch) * 1099511628211UL;
        }

        var wavelengthKey = (ulong)(long)Math.Round(wavelengthNm * 1000.0);
        var mixed = SplitMix64(hash ^ SplitMix64((ulong)(uint)_randomSeed ^ SplitMix64(wavelengthKey)));
        return ((mixed >> 11) * (1.0 / (1UL << 53)) * 2.0) - 1.0;
    }

    private static ulong SplitMix64(ulong value)
    {
        value += 0x9E3779B97F4A7C15UL;
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }

    private static (double Primary, double? Reference) Interpolate(SourceSpectrum spectrum, double targetX)
    {
        var axis = spectrum.AxisAscending;
        var values = spectrum.PrimaryValues;
        var refs = spectrum.ReferenceValues;

        if (targetX <= axis[0])
        {
            return (values[0], refs?[0]);
        }

        if (targetX >= axis[^1])
        {
            return (values[^1], refs?[^1]);
        }

        var idx = Array.BinarySearch(axis, targetX);
        if (idx >= 0)
        {
            return (values[idx], refs?[idx]);
        }

        var upper = ~idx;
        var lower = upper - 1;

        if (Math.Abs(axis[upper] - targetX) < AxisTolerance)
        {
            return (values[upper], refs?[upper]);
        }

        if (Math.Abs(axis[lower] - targetX) < AxisTolerance)
        {
            return (values[lower], refs?[lower]);
        }

        var ratio = (targetX - axis[lower]) / (axis[upper] - axis[lower]);
        var interpolatedPrimary = values[lower] + ((values[upper] - values[lower]) * ratio);
        double? interpolatedRef = refs is not null
            ? refs[lower] + ((refs[upper] - refs[lower]) * ratio)
            : null;
        return (interpolatedPrimary, interpolatedRef);
    }

    private int ApplyJitter(int value)
    {
        if (_jitterMode == SignalJitterMode.None)
        {
            return value;
        }

        lock (_randomLock)
        {
            if (_jitterMode == SignalJitterMode.Absolute)
            {
                var delta = _random.Next(-AbsoluteJitterAmplitude, AbsoluteJitterAmplitude + 1);
                return (int)Math.Clamp((long)value + delta, int.MinValue, int.MaxValue);
            }

            if (value == 0)
            {
                var delta = _random.Next(-AbsoluteJitterAmplitude, AbsoluteJitterAmplitude + 1);
                return (int)Math.Clamp((long)value + delta, int.MinValue, int.MaxValue);
            }

            var signed = (_random.NextDouble() * 2.0) - 1.0;
            var relDelta = (int)Math.Round(value * RelativeJitterRatio * signed);
            return (int)Math.Clamp((long)value + relDelta, int.MinValue, int.MaxValue);
        }
    }
}
