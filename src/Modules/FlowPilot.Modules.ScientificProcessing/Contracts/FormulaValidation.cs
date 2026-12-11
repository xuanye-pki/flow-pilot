using FlowPilot.Modules.ScientificProcessing.Infrastructure;

namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public sealed record FormulaSpectrum(double StartNm, double EndNm, double IntervalNm, string Unit);
public sealed record FormulaStep(string Name, string Expression, string? Unit, bool RegisterResult);

public sealed record FormulaDiagnostic(
    string Code, string Message, string Field,
    int? StepNumber = null, int? VariableRow = null, int? Start = null, int? Length = null);

public sealed record FormulaAnalysis(IReadOnlyList<FormulaDiagnostic> Issues, string NumericPolicy, ExecutedStepVersion Version);

public static class FormulaValidation
{
    public static void RequireSupportedSnapshot(ProcessingConfigSnapshot snapshot)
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

    public static IReadOnlyList<FormulaDiagnostic> Validate(
        string spectrumName, IReadOnlyList<string> numericNames, IReadOnlyList<FormulaStep> steps, FormulaSpectrum? spectrum) =>
        Analyze(spectrumName, numericNames, steps, spectrum).Issues;

    public static FormulaAnalysis Analyze(
        string spectrumName, IReadOnlyList<string> numericNames, IReadOnlyList<FormulaStep> steps, FormulaSpectrum? spectrum)
    {
        var validator = new FormulaValidator(spectrumName, spectrum);
        var issues = validator.Validate(numericNames, steps);
        return new(issues, SequentialPipeline.NumericPolicy,
            new(ExpressionProcessor.Id, ExpressionProcessor.Version, ExpressionEngine.ParserVersion,
                ExpressionEngine.SemanticsVersion, validator.UsedFunctions));
    }
}
