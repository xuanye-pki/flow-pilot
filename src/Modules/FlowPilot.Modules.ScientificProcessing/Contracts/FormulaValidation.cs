using FlowPilot.Modules.ScientificProcessing.Infrastructure;

namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public sealed record FormulaSpectrum(double StartNm, double EndNm, double IntervalNm, string Unit)
{
    internal bool ContainsSample(double x)
    {
        if (!double.IsFinite(x) || x < Math.Min(StartNm, EndNm) || x > Math.Max(StartNm, EndNm) ||
            IntervalNm <= 0) return false;
        var index = Math.Round((x - StartNm) / IntervalNm);
        // Reconstruct the method's decimal grid before comparing its binary64 representation.
        return x == (double)((decimal)StartNm + (decimal)index * (decimal)IntervalNm);
    }
}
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
