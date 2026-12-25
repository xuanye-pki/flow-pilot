using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Runs;

internal sealed class WorkflowFormulaTraceService(GetRunFormulaTraceQuery query) : IWorkflowFormulaTraceQueries
{
    public Task<WorkflowFormulaTraceResult> GetRevisionTraceAsync(
        Guid revisionId,
        string nodeId,
        CancellationToken ct = default) =>
        query.GetRevisionTraceAsync(ChiantiWorkflow.DefinitionId, revisionId, nodeId, ct);

    public Task<WorkflowFormulaTraceResult> GetRunTraceAsync(
        Guid runId,
        string nodeId,
        IWorkflowCalculationEvidenceReader calculationEvidence,
        CancellationToken ct = default) =>
        query.GetRunTraceAsync(ChiantiWorkflow.DefinitionId, runId, nodeId, calculationEvidence, ct);

    public Task<WorkflowFormulaTraceResult> GetRegisteredResultTraceAsync(
        Guid runId,
        Guid calculationId,
        int stepNumber,
        IWorkflowCalculationEvidenceReader calculationEvidence,
        CancellationToken ct = default) =>
        query.GetRegisteredResultTraceAsync(ChiantiWorkflow.DefinitionId, runId, calculationId, stepNumber, calculationEvidence, ct);
}
