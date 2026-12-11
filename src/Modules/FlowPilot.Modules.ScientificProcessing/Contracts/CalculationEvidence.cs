using FlowPilot.Modules.ScientificProcessing.Infrastructure;

namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public static class CalculationEvidence
{
    public static bool MatchesSampleInput(CalculationSampleInput? actual, CalculationSampleInput? confirmed) =>
        actual is null ? confirmed is null :
        confirmed is not null && actual.AnalysisScopeId == confirmed.AnalysisScopeId &&
        actual.RowId == confirmed.RowId && actual.InputRevisionId == confirmed.InputRevisionId &&
        actual.Fields is not null && actual.Fields.SequenceEqual(confirmed.Fields);

    public static bool MatchesVersionBasis(CalculationExecution execution, CalculationProvenance provenance)
    {
        var config = execution.Config;
        if (provenance.CalculationId != execution.CalculationId || provenance.AttemptId == Guid.Empty ||
            provenance.NumericPolicy != config.NumericPolicy || provenance.Steps is not { } steps ||
            steps.Count != config.Steps.Count)
            return false;

        try
        {
            return steps.Zip(config.Steps).All(pair => MatchesStep(pair.First, pair.Second, config.Spectrum is not null)) &&
                (config.Spectrum is null || steps.SelectMany(step => step.Functions).ToHashSet()
                    .SetEquals(config.Steps.SelectMany(step => step.Functions)));
        }
        catch (Exception ex) when (ex is CalculationRequestException or ExpressionEvaluationException)
        {
            return false;
        }
    }

    private static bool MatchesStep(ExecutedStepVersion? actual, ExpressionStepSnapshot frozen, bool formula) =>
        actual is { Functions: { } used } && actual.ProcessorId == frozen.ProcessorId &&
        actual.ProcessorVersion == frozen.ProcessorVersion && actual.ParserVersion == frozen.ParserVersion &&
        actual.ExpressionSemanticsVersion == frozen.ExpressionSemanticsVersion &&
        (formula ? frozen.RegisterResult is not null && frozen.ParserVersion == ExpressionEngine.ParserVersion &&
            used.SequenceEqual(ExpressionProcessor.UsedFunctions(frozen, ExpressionEngine.Parse(frozen.Formula))) :
            used.SequenceEqual(frozen.Functions));
}
