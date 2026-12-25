using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Domain;

namespace FlowPilot.Modules.ScientificProcessing.Application;

internal sealed class MethodEquationPreviewService : IMethodEquationPreview
{
    public IReadOnlyList<EquationFunctionCapability> Functions => NumericEquationCatalog.Functions;

    public bool IsValidSyntax(string formula) => NumericMethodEquation.IsValidSyntax(formula);

    public EquationPreviewResult Evaluate(string formula, IReadOnlyList<EquationPreviewInput> inputs) =>
        NumericMethodEquation.Evaluate(formula, inputs);

    public EquationPreviewResult EvaluateSpectrum(string formula, string operandName, string yUnit,
        IReadOnlyList<SpectralPreviewPoint> points, bool preferDiscreteWavelengths = false) =>
        NumericMethodEquation.EvaluateGeometry(formula, operandName, "Spectrum", new("nm", yUnit, points), preferDiscreteWavelengths);
}
