using System.Collections.Concurrent;
using System.Globalization;

namespace FlowPilot.InstrumentSimulator.Spectra;

public interface ISpectrumSource
{
    bool TryGetSpectrum(string sampleName, out SourceSpectrum spectrum);
    SourceSpectrum GetDefaultSpectrum();
}

public sealed class InMemorySpectrumSource : ISpectrumSource
{
    private readonly ConcurrentDictionary<string, SourceSpectrum> _spectra = new(StringComparer.OrdinalIgnoreCase);
    private SourceSpectrum _defaultSpectrum;

    public InMemorySpectrumSource(SourceSpectrum? defaultSpectrum = null)
    {
        _defaultSpectrum = defaultSpectrum ?? CreateFlatAbsorbance("default", 190.0, 1100.0, 1.0, 0.25);
    }

    public void Register(string sampleName, SourceSpectrum spectrum)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sampleName);
        ArgumentNullException.ThrowIfNull(spectrum);
        _spectra[sampleName] = spectrum;
    }

    public void SetDefault(SourceSpectrum spectrum)
    {
        ArgumentNullException.ThrowIfNull(spectrum);
        _defaultSpectrum = spectrum;
    }

    public bool TryGetSpectrum(string sampleName, out SourceSpectrum spectrum)
    {
        if (!string.IsNullOrWhiteSpace(sampleName) && _spectra.TryGetValue(sampleName, out var found))
        {
            spectrum = found;
            return true;
        }

        spectrum = default!;
        return false;
    }

    public SourceSpectrum GetDefaultSpectrum() => _defaultSpectrum;

    public static SourceSpectrum CreateFlatAbsorbance(
        string name,
        double startNm,
        double endNm,
        double intervalNm,
        double absorbance)
    {
        var count = (int)Math.Floor((endNm - startNm) / intervalNm) + 1;
        var axis = new double[count];
        var values = new double[count];
        for (var i = 0; i < count; i++)
        {
            axis[i] = startNm + (i * intervalNm);
            values[i] = absorbance;
        }

        return new SourceSpectrum(name, SpectrumAxisKind.WavelengthNm, SpectrumQuantityKind.Absorbance, axis, values);
    }

    /// <summary>
    /// Loads a CSV spectrum file. Supports both FlowPilot wine-analysis fixture CSVs
    /// (wavelength_nm, absorbance_reconstructed, ...) and generic 2-column CSVs.
    /// </summary>
    public static SourceSpectrum LoadFromCsv(
        string filePath,
        string? sampleName = null,
        SpectrumAxisKind axisKind = SpectrumAxisKind.WavelengthNm,
        SpectrumQuantityKind quantityKind = SpectrumQuantityKind.Absorbance,
        int xColumn = 0,
        int yColumn = 1,
        SpectrumOutOfRangeMode outOfRangeMode = SpectrumOutOfRangeMode.ClampToEdge)
    {
        var lines = File.ReadAllLines(filePath);
        var axis = new List<double>();
        var values = new List<double>();

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split(',');
            if (parts.Length <= Math.Max(xColumn, yColumn))
            {
                continue;
            }

            if (double.TryParse(parts[xColumn].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                && double.TryParse(parts[yColumn].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            {
                axis.Add(x);
                values.Add(y);
            }
        }

        var resolvedName = sampleName ?? Path.GetFileNameWithoutExtension(filePath);
        return new SourceSpectrum(resolvedName, axisKind, quantityKind, axis, values, outOfRangeMode: outOfRangeMode);
    }
}
