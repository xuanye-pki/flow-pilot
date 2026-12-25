using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class CalculationEvidenceVerifier : ICalculationEvidenceVerifier
{
    public bool MatchesVersionBasis(CalculationExecution execution, CalculationProvenance provenance)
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
