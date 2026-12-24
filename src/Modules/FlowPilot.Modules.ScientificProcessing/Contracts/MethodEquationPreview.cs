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
public static class MethodEquationPreview
{
    public const string Version = "equation-numeric-preview/4";
    public const int MaxRowsPerOperand = 128;

    public static IReadOnlyList<EquationFunctionCapability> Functions => Domain.NumericEquationCatalog.Functions;

    public static bool IsValidSyntax(string formula) => Domain.NumericMethodEquation.IsValidSyntax(formula);

    public static EquationPreviewResult Evaluate(string formula, IReadOnlyList<EquationPreviewInput> inputs) =>
        Domain.NumericMethodEquation.Evaluate(formula, inputs);

    /// <summary>Calculates from one caller-supplied test spectrum. No acquisition or persistence.</summary>
    public static EquationPreviewResult EvaluateSpectrum(string formula, string operandName, string yUnit,
        IReadOnlyList<SpectralPreviewPoint> points, bool preferDiscreteWavelengths = false) =>
        Domain.NumericMethodEquation.EvaluateGeometry(formula, operandName, "Spectrum", new("nm", yUnit, points), preferDiscreteWavelengths);
}
