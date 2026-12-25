using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class FormulaValidationService : IFormulaValidationService
{
    public void RequireSupportedSnapshot(ProcessingConfigSnapshot snapshot)
    {
        try
        {
            _ = SequentialPipeline.Current.Prepare(Guid.Empty, snapshot);
        }
        catch (ExpressionEvaluationException ex)
        {
            throw new CalculationRequestException("InvalidWorkflowFormula", ex.Message);
        }
    }

    public IReadOnlyList<FormulaDiagnostic> Validate(
        string spectrumName, IReadOnlyList<string> numericNames, IReadOnlyList<FormulaStep> steps, FormulaSpectrum? spectrum) =>
        Analyze(spectrumName, numericNames, steps, spectrum).Issues;

    public FormulaAnalysis Analyze(
        string spectrumName, IReadOnlyList<string> numericNames, IReadOnlyList<FormulaStep> steps, FormulaSpectrum? spectrum)
    {
        var validator = new FormulaValidator(spectrumName, spectrum);
        var issues = validator.Validate(numericNames, steps);
        return new(issues, SequentialPipeline.NumericPolicy,
            new(ExpressionProcessor.Id, ExpressionProcessor.Version, ExpressionEngine.ParserVersion,
                ExpressionEngine.SemanticsVersion, validator.UsedFunctions));
    }
}
