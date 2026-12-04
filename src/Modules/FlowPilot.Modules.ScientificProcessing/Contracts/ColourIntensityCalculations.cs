namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public sealed record ColourIntensityInput(
    Guid RunId,
    string CalculationNodeId,
    Guid AcquisitionId,
    Guid ArtifactId,
    Guid OperationId,
    string ContentSha256,
    int PointCount,
    double PathLengthMm);

public sealed record ColourIntensityReading(int WavelengthNm, double Absorbance, double NormalizedAbsorbance);

public sealed record ColourIntensityCalculation(
    Guid CalculationId,
    ColourIntensityInput Input,
    string AlgorithmVersion,
    double ReferencePathLengthMm,
    IReadOnlyList<ColourIntensityReading> Readings,
    double Value);

public interface IColourIntensityCalculations
{
    Task<ColourIntensityCalculation?> GetAsync(Guid calculationId, CancellationToken ct = default);
    Task<ColourIntensityCalculation?> FindAsync(Guid runId, string calculationNodeId, CancellationToken ct = default);
    Task<ColourIntensityCalculation> CalculateAsync(ColourIntensityInput input, IReadOnlyList<double> wavelengthsNm,
        IReadOnlyList<double> absorbance, CancellationToken ct = default);
}
