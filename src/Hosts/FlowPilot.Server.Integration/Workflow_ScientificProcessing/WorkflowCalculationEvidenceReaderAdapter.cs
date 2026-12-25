using System.Text.Json;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server.Integration;

internal sealed class WorkflowCalculationEvidenceReaderAdapter(
    IScientificCalculations calculations,
    ICalculationEvidenceVerifier evidenceVerifier) : IWorkflowCalculationEvidenceReader
{
    public async Task<WorkflowCalculationEvidence?> FindWorkflowCalculationAsync(
        Guid runId,
        string nodeId,
        WorkflowProcessingConfigSnapshot expectedSnapshot,
        CancellationToken ct = default)
    {
        var calculation = await calculations.FindWorkflowCalculationAsync(runId, nodeId, ct);
        if (calculation is null)
        {
            return null;
        }

        var expectedConfig = WorkflowFormulaAdapter.MapSnapshot(expectedSnapshot);
        var configMatches = JsonSerializer.Serialize(calculation.Config) == JsonSerializer.Serialize(expectedConfig);
        var sampleInput = calculation.Input.SampleInput is { } input
            ? new WorkflowCalculationSampleInputEvidence(
                input.AnalysisScopeId,
                input.RowId,
                input.InputRevisionId,
                input.Fields is null
                    ? null!
                    : input.Fields.Select(f => f is null ? null! : new WorkflowCalculationSampleFieldValue(f.Name, f.Unit, f.Value)).ToArray())
            : null;
        var provenance = calculation.Provenance;
        var executedVersions = provenance?.Steps.Select(step => new WorkflowFormulaTraceVersion(
            step.ProcessorId,
            step.ProcessorVersion,
            step.ParserVersion,
            step.ExpressionSemanticsVersion,
            step.Functions.Select(f => new WorkflowFormulaTraceFunction(f.Name, f.Arity, f.Version)).ToArray())).ToArray();

        return new WorkflowCalculationEvidence(
            calculation.CalculationId,
            calculation.Workflow?.RunId,
            calculation.Workflow?.CalculationNodeId,
            calculation.Status,
            configMatches,
            sampleInput,
            provenance is not null,
            provenance is not null && evidenceVerifier.MatchesVersionBasis(calculation, provenance),
            executedVersions);
    }
}
