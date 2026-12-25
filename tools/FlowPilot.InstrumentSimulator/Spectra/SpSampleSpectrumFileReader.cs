using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;

namespace FlowPilot.InstrumentSimulator.Spectra;

/// <summary>
/// Reads Flow Pilot .sp files through the ScientificData public codec and uses the "Spectrum" DSet.
/// </summary>
public sealed class SpSampleSpectrumFileReader : ISampleSpectrumFileReader
{
    private const double NanometersPerReciprocalCentimeter = 1e7;

    private readonly ISpSpectrumCodec _codec = ScientificDataModule.CreateSpSpectrumCodec();

    public IReadOnlyCollection<string> FileExtensions { get; } = [".sp"];

    public SourceSpectrum Read(string filePath, string sampleName)
    {
        using var stream = File.OpenRead(filePath);
        var document = _codec.Decode(stream);
        if (!document.DSets.TryGetValue(SpDSetNames.Spectrum, out var dset))
        {
            throw new InvalidDataException($"'{filePath}' does not contain a '{SpDSetNames.Spectrum}' DSet.");
        }

        var axis = dset.X.UnitType switch
        {
            SpUnitType.Nanometer => dset.X.Values.ToArray(),
            SpUnitType.Wavenumber => dset.X.Values.Select(ToNanometers).ToArray(),
            _ => throw new NotSupportedException($"Unsupported .sp X unit '{dset.X.UnitType}'. Expected Nanometer or Wavenumber."),
        };

        var quantity = dset.Y.UnitType switch
        {
            SpUnitType.Absorbance => SpectrumQuantityKind.Absorbance,
            SpUnitType.PercentTransmittance => SpectrumQuantityKind.PercentTransmittance,
            _ => throw new NotSupportedException($"Unsupported .sp Y unit '{dset.Y.UnitType}'. Expected Absorbance or PercentTransmittance."),
        };

        return new SourceSpectrum(
            sampleName,
            SpectrumAxisKind.WavelengthNm,
            quantity,
            axis,
            dset.Y.Values.ToArray(),
            outOfRangeMode: SpectrumOutOfRangeMode.ExtrapolateTrendWithNoise);
    }

    private static double ToNanometers(double wavenumber) =>
        wavenumber > 0
            ? NanometersPerReciprocalCentimeter / wavenumber
            : throw new InvalidDataException("Wavenumber axis values must be positive.");
}
