namespace FlowPilot.Modules.ScientificProcessing.Contracts;

public interface ICalculationEvidenceVerifier
{
    bool MatchesVersionBasis(CalculationExecution execution, CalculationProvenance provenance);
}

public static class CalculationEvidence
{
    public static bool MatchesSampleInput(CalculationSampleInput? actual, CalculationSampleInput? confirmed) =>
        actual is null ? confirmed is null :
        confirmed is not null && actual.AnalysisScopeId == confirmed.AnalysisScopeId &&
        actual.RowId == confirmed.RowId && actual.InputRevisionId == confirmed.InputRevisionId &&
        actual.Fields is not null && actual.Fields.SequenceEqual(confirmed.Fields);
}
