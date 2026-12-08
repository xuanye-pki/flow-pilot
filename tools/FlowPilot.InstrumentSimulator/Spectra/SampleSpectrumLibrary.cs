namespace FlowPilot.InstrumentSimulator.Spectra;

/// <summary>
/// Reads one sample spectrum file format. Register additional implementations to support more formats.
/// </summary>
public interface ISampleSpectrumFileReader
{
    /// <summary>File extensions handled by this reader, including the leading dot (for example ".csv").</summary>
    IReadOnlyCollection<string> FileExtensions { get; }

    SourceSpectrum Read(string filePath, string sampleName);
}

/// <summary>
/// Loads a directory of sample spectra keyed by file name without extension.
/// Sample spectra continue their edge trend with random variation outside the file's wavelength range.
/// </summary>
public static class SampleSpectrumLibrary
{
    public static IReadOnlyList<ISampleSpectrumFileReader> DefaultReaders { get; } =
    [
        new CsvSampleSpectrumFileReader(),
        new SpSampleSpectrumFileReader(),
    ];

    public static IReadOnlyDictionary<string, SourceSpectrum> LoadDirectory(
        string directory,
        IEnumerable<ISampleSpectrumFileReader>? readers = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Sample spectra directory '{directory}' does not exist.");
        }

        var readersByExtension = BuildReaderMap(readers ?? DefaultReaders);
        var files = Directory.EnumerateFiles(directory)
            .Where(path => readersByExtension.ContainsKey(Path.GetExtension(path)))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Any(path => string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path))))
        {
            throw new InvalidDataException($"Sample spectra directory '{directory}' contains a file without a sample name.");
        }

        var duplicates = files
            .GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => $"'{group.Key}' ({string.Join(", ", group.Select(Path.GetFileName))})")
            .ToList();
        if (duplicates.Count > 0)
        {
            throw new InvalidDataException(
                $"Sample spectrum file names must be unique without extension. Duplicates: {string.Join("; ", duplicates)}.");
        }

        var spectra = new Dictionary<string, SourceSpectrum>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var sampleName = Path.GetFileNameWithoutExtension(file);
            try
            {
                spectra[sampleName] = readersByExtension[Path.GetExtension(file)].Read(file, sampleName);
            }
            catch (Exception ex) when (ex is not InvalidDataException and not IOException and not UnauthorizedAccessException)
            {
                throw new InvalidDataException($"Sample spectrum file '{file}' could not be read: {ex.Message}", ex);
            }
        }

        return spectra;
    }

    private static Dictionary<string, ISampleSpectrumFileReader> BuildReaderMap(IEnumerable<ISampleSpectrumFileReader> readers)
    {
        var map = new Dictionary<string, ISampleSpectrumFileReader>(StringComparer.OrdinalIgnoreCase);
        foreach (var reader in readers)
        {
            foreach (var extension in reader.FileExtensions)
            {
                if (!extension.StartsWith('.') || !map.TryAdd(extension, reader))
                {
                    throw new ArgumentException($"Sample spectrum extension '{extension}' is invalid or registered more than once.", nameof(readers));
                }
            }
        }

        return map;
    }
}

public sealed class CsvSampleSpectrumFileReader : ISampleSpectrumFileReader
{
    public IReadOnlyCollection<string> FileExtensions { get; } = [".csv"];

    public SourceSpectrum Read(string filePath, string sampleName) =>
        InMemorySpectrumSource.LoadFromCsv(
            filePath,
            sampleName,
            outOfRangeMode: SpectrumOutOfRangeMode.ExtrapolateTrendWithNoise);
}
