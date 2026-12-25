namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public sealed record EquationPreviewInput(string Name, string Scope, string? Unit, bool IsResult, bool HasValues,
    double? Scalar, IReadOnlyList<EquationPreviewRow>? Rows);
public sealed record EquationPreviewRow(string SampleId, double? Value, EquationPreviewDiagnostic? Diagnostic = null);
public sealed record EquationPreviewDiagnostic(string Code, string Message, int Start, int Length);
public sealed record EquationPreviewResult(
    string State, string Target, string? Shape = null, string? Scope = null, string? Unit = null,
    double? Scalar = null, IReadOnlyList<EquationPreviewRow>? Rows = null, EquationPreviewDiagnostic? Diagnostic = null);
public sealed record EquationFunctionCapability(
    string Name, string Category, int SpectrumUvMinArguments, int SpectrumUvMaxArguments, int? PreviewMaxArguments,
    string? PreviewSignature = null)
{
    public bool SupportsOfflinePreview => PreviewMaxArguments.HasValue;
}

/// <summary>Versioned offline numeric method preview; never a Workflow V1 or runtime result.</summary>
public interface IMethodEquationPreview
{
    const string Version = "equation-numeric-preview/4";
    const int MaxRowsPerOperand = 128;

    IReadOnlyList<EquationFunctionCapability> Functions { get; }

    bool IsValidSyntax(string formula);

    EquationPreviewResult Evaluate(string formula, IReadOnlyList<EquationPreviewInput> inputs);

    /// <summary>Calculates from one caller-supplied test spectrum. No acquisition or persistence.</summary>
    EquationPreviewResult EvaluateSpectrum(string formula, string operandName, string yUnit,
        IReadOnlyList<SpectralPreviewPoint> points, bool preferDiscreteWavelengths = false);
}
