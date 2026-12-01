namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public sealed record ColourIntensityInput(
    Guid CalculationId, Guid AcquisitionId, Guid ArtifactId, Guid OperationId, string ContentSha256, int PointCount,
    double PathLengthMm, int[] WavelengthsNm, string AlgorithmVersion);

public sealed record ColourIntensityCalculation(ColourIntensityInput Input, double Value);

public interface IColourIntensityCalculations
{
    Task<ColourIntensityCalculation?> FindAsync(Guid calculationId, CancellationToken ct);
    Task ExecuteAsync(ColourIntensityInput input, IReadOnlyDictionary<double, double> absorbanceByWavelength, CancellationToken ct);
}

internal static class WineColourIntensity
{
    public const string AlgorithmVersion = "wine-colour-intensity/v1";

    public static double CalculateV1(
        IReadOnlyDictionary<double, double> absorbanceByWavelength,
        double pathLengthMm,
        IReadOnlyList<int> wavelengthsNm)
    {
        if (!double.IsFinite(pathLengthMm) || pathLengthMm <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pathLengthMm));
        }

        double intensity = 0;
        foreach (var wavelength in wavelengthsNm)
        {
            if (!absorbanceByWavelength.TryGetValue(wavelength, out var absorbance) || !double.IsFinite(absorbance))
            {
                throw new InvalidDataException($"The stored spectrum has no finite absorbance at {wavelength} nm.");
            }
            intensity += absorbance * (10 / pathLengthMm);
        }

        return intensity;
    }
}
