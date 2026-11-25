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

public sealed class SourceSpectrum
{
    public string Name { get; }
    public SpectrumAxisKind AxisKind { get; }
    public SpectrumQuantityKind QuantityKind { get; }
    public double[] AxisAscending { get; }
    public double[] PrimaryValues { get; }
    public double[]? ReferenceValues { get; }

    public SourceSpectrum(
        string name,
        SpectrumAxisKind axisKind,
        SpectrumQuantityKind quantityKind,
        IReadOnlyList<double> axis,
        IReadOnlyList<double> primaryValues,
        IReadOnlyList<double>? referenceValues = null)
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
