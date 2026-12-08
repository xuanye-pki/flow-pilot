namespace FlowPilot.InstrumentSimulator.Spectra;

public enum SpectrumAxisKind
{
    WavelengthNm = 0,
    TimeMs = 1,
    Microstep = 2,
}

public enum SpectrumQuantityKind
{
    Absorbance = 0,
    PercentTransmittance = 1,
    RawAdc = 2,
}

/// <summary>
/// How the synthesizer evaluates a spectrum outside its source axis range.
/// </summary>
public enum SpectrumOutOfRangeMode
{
    /// <summary>Repeat the nearest edge value.</summary>
    ClampToEdge = 0,

    /// <summary>Continue the linear trend fitted at the nearest edge and add bounded random variation.</summary>
    ExtrapolateTrendWithNoise = 1,
}

/// <summary>Least-squares line fitted at one spectrum edge, with the noise amplitude used beyond that edge.</summary>
public sealed record EdgeTrend(double EdgeX, double EdgeY, double Slope, double NoiseAmplitude);

public sealed class SourceSpectrum
{
    private const int EdgeTrendWindowPoints = 10;
    private const double ExtrapolationNoiseRatio = 0.002;
    private const double MinimumExtrapolationNoise = 1e-4;

    public string Name { get; }
    public SpectrumAxisKind AxisKind { get; }
    public SpectrumQuantityKind QuantityKind { get; }
    public double[] AxisAscending { get; }
    public double[] PrimaryValues { get; }
    public double[]? ReferenceValues { get; }
    public SpectrumOutOfRangeMode OutOfRangeMode { get; }

    /// <summary>Trend below the first axis point; null unless <see cref="OutOfRangeMode"/> extrapolates.</summary>
    public EdgeTrend? LowEdge { get; }

    /// <summary>Trend above the last axis point; null unless <see cref="OutOfRangeMode"/> extrapolates.</summary>
    public EdgeTrend? HighEdge { get; }

    public double? ValueMin { get; }
    public double? ValueMax { get; }

    public SourceSpectrum(
        string name,
        SpectrumAxisKind axisKind,
        SpectrumQuantityKind quantityKind,
        IReadOnlyList<double> axis,
        IReadOnlyList<double> primaryValues,
        IReadOnlyList<double>? referenceValues = null,
        SpectrumOutOfRangeMode outOfRangeMode = SpectrumOutOfRangeMode.ClampToEdge)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(axis);
        ArgumentNullException.ThrowIfNull(primaryValues);

        if (axis.Count == 0 || axis.Count != primaryValues.Count)
        {
            throw new ArgumentException("Spectrum axis and values must be non-empty and equal in length.");
        }

        if (referenceValues is not null && referenceValues.Count != axis.Count)
        {
            throw new ArgumentException("Reference values length must match axis length.", nameof(referenceValues));
        }

        if (quantityKind == SpectrumQuantityKind.RawAdc && referenceValues is null)
        {
            throw new ArgumentException("RawAdc spectra require explicit reference ADC values.", nameof(referenceValues));
        }

        var indices = Enumerable.Range(0, axis.Count).OrderBy(i => axis[i]).ToArray();
        Name = name;
        AxisKind = axisKind;
        QuantityKind = quantityKind;
        OutOfRangeMode = outOfRangeMode;
        AxisAscending = new double[indices.Length];
        PrimaryValues = new double[indices.Length];
        ReferenceValues = referenceValues is not null ? new double[indices.Length] : null;

        for (var i = 0; i < indices.Length; i++)
        {
            var src = indices[i];
            AxisAscending[i] = axis[src];
            PrimaryValues[i] = primaryValues[src];
            if (ReferenceValues is not null && referenceValues is not null)
            {
                ReferenceValues[i] = referenceValues[src];
            }
        }

        if (outOfRangeMode == SpectrumOutOfRangeMode.ExtrapolateTrendWithNoise)
        {
            var min = PrimaryValues.Min();
            var max = PrimaryValues.Max();
            ValueMin = min;
            ValueMax = max;
            LowEdge = FitEdge(AxisAscending, PrimaryValues, lowSide: true, max - min);
            HighEdge = FitEdge(AxisAscending, PrimaryValues, lowSide: false, max - min);
        }
    }

    /// <summary>
    /// Fits a least-squares line to the edge window and sizes the extrapolation noise from its residuals.
    /// </summary>
    private static EdgeTrend FitEdge(double[] axis, double[] values, bool lowSide, double span)
    {
        var count = Math.Min(EdgeTrendWindowPoints, axis.Length);
        var first = lowSide ? 0 : axis.Length - count;

        double meanX = 0, meanY = 0;
        for (var i = first; i < first + count; i++)
        {
            meanX += axis[i];
            meanY += values[i];
        }

        meanX /= count;
        meanY /= count;

        double covariance = 0, varianceX = 0;
        for (var i = first; i < first + count; i++)
        {
            covariance += (axis[i] - meanX) * (values[i] - meanY);
            varianceX += (axis[i] - meanX) * (axis[i] - meanX);
        }

        var slope = varianceX > 0 ? covariance / varianceX : 0.0;
        var intercept = meanY - (slope * meanX);

        double residualSquares = 0;
        for (var i = first; i < first + count; i++)
        {
            var residual = values[i] - (intercept + (slope * axis[i]));
            residualSquares += residual * residual;
        }

        var residualStd = Math.Sqrt(residualSquares / count);
        var edgeX = lowSide ? axis[0] : axis[^1];
        var edgeY = lowSide ? values[0] : values[^1];
        var noiseAmplitude = Math.Max(
            Math.Max(residualStd, ExtrapolationNoiseRatio * Math.Max(span, Math.Abs(edgeY))),
            MinimumExtrapolationNoise);
        return new EdgeTrend(edgeX, edgeY, slope, noiseAmplitude);
    }

    public static SpectrumQuantityKind ParseQuantityKind(string unitLabel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unitLabel);

        return unitLabel.Trim().ToLowerInvariant() switch
        {
            "a" or "abs" or "absorbance" or "au" => SpectrumQuantityKind.Absorbance,
            "%t" or "t%" or "t" or "transmittance" or "percentt" => SpectrumQuantityKind.PercentTransmittance,
            "egy" or "energy" or "adc" or "rawadc" => SpectrumQuantityKind.RawAdc,
            _ => throw new NotSupportedException($"Unsupported spectrum ordinate unit '{unitLabel}'."),
        };
    }
}
