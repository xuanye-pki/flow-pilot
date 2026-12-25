using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Domain;

namespace FlowPilot.Modules.ScientificProcessing.Application;

internal sealed class SpectralFilterPreviewService : ISpectralFilterPreview
{
    public SpectralPreviewResult Calculate(IReadOnlyList<SpectralPreviewPoint> input,
        IReadOnlyList<SpectralPreviewStep> steps, Guid? throughStepId = null, CancellationToken ct = default,
        string? xUnit = null, string? yUnit = null,
        IReadOnlyDictionary<Guid, SpectralPreviewReferenceInput>? references = null, string? verifiedDatasetName = null) =>
        SpectralFilters.Preview(input, steps, throughStepId, ct, xUnit, yUnit, references, verifiedDatasetName);

    public SpectralPreviewResult CalculateWithPeakThresholdPair(IReadOnlyList<SpectralPreviewPoint> input,
        IReadOnlyList<SpectralPreviewStep> steps, Guid? throughStepId, CancellationToken ct,
        string xUnit, string yUnit, IReadOnlyDictionary<Guid, SpectralPreviewReferenceInput> references,
        string? verifiedDatasetName) =>
        SpectralFilters.Preview(input, steps, throughStepId, ct, xUnit, yUnit, references, verifiedDatasetName,
            allowPeakThresholdPair: true);
}
