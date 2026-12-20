using System.Text.Json.Serialization;
using FlowPilot.Modules.ScientificProcessing.Domain;

namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public sealed record SpectralPreviewPoint(double X, double? Y);

public sealed record SpectralPreviewStep(
    Guid Id, string Type, bool Enabled, IReadOnlyList<Guid> DependsOn, IReadOnlyDictionary<string, string> Parameters);

public sealed record SpectralPreviewIssue(string Code, string Message, Guid? StepId = null);

public sealed record SpectralPreviewReference(string XUnit, string YUnit, IReadOnlyList<SpectralPreviewPoint> Points);

public sealed record SpectralPreviewReferenceInput(SpectralPreviewReference? Spectrum, SpectralPreviewIssue? Issue = null);

public sealed record SpectralPreviewReferenceUse(Guid StepId, double? DifferenceFactor);

public sealed record SpectralPreviewResult(
    IReadOnlyList<SpectralPreviewPoint>? Output, bool RawOverlayCompatible, SpectralPreviewIssue? Issue = null,
    IReadOnlyList<SpectralPreviewReferenceUse>? ReferenceUses = null,
    SpectralPreviewOutputInfo? TransformOutput = null, SpectralPreviewPeakTable? PeakTable = null);

public sealed record SpectralPreviewOutputInfo(string XUnit, string YUnit, bool DerivedGrid, bool DerivedSignal);
public sealed record SpectralPreviewPeakRow(double X, double Y, string Kind, string Position);
public sealed record SpectralPreviewPeakTable(Guid StepId, SpectralPreviewOutputInfo Basis,
    IReadOnlyList<SpectralPreviewPeakRow> Rows, bool CanHighlight, int XDecimals, int YDecimals,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? XSignificantFigures = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? YSignificantFigures = null);

/// <summary>Non-persisting method-editor preview, not a formal calculation or an acquisition.</summary>
public static class SpectralFilterPreview
{
    public const int MaxInputPoints = 20_000;

    public static bool IsTransformStep(string type) => type is "ConvertX" or "ConvertY" or "Interpolate" or "PeakTable";
    public static int MaxParameters(string type) => type == "PeakTable" ? 13 : 8;
    public static SpectralPreviewResult Calculate(IReadOnlyList<SpectralPreviewPoint> input,
        IReadOnlyList<SpectralPreviewStep> steps, Guid? throughStepId = null, CancellationToken ct = default,
        string? xUnit = null, string? yUnit = null,
        IReadOnlyDictionary<Guid, SpectralPreviewReferenceInput>? references = null, string? verifiedDatasetName = null) =>
        SpectralFilters.Preview(input, steps, throughStepId, ct, xUnit, yUnit, references, verifiedDatasetName);

    /// <summary>Version 1 opt-in for a recorded-spectrum editor preview only.</summary>
    public static SpectralPreviewResult CalculateWithPeakThresholdPair(IReadOnlyList<SpectralPreviewPoint> input,
        IReadOnlyList<SpectralPreviewStep> steps, Guid? throughStepId, CancellationToken ct,
        string xUnit, string yUnit, IReadOnlyDictionary<Guid, SpectralPreviewReferenceInput> references,
        string? verifiedDatasetName) =>
        SpectralFilters.Preview(input, steps, throughStepId, ct, xUnit, yUnit, references, verifiedDatasetName,
            allowPeakThresholdPair: true);
}
