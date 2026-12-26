using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Runs;

internal sealed class WorkflowRunsService(
    IWorkflowReadQueries readQueries,
    StartWorkflowRunHandler startRun,
    GetWorkflowRunHandler getRun,
    ConfirmWorkflowPreparationHandler confirmPreparation,
    WorkflowScanHandlers scanHandlers,
    WorkflowResultHandlers resultHandlers) : IWorkflowRuns
{
    public Task<WorkflowRun?> StartRunAsync(WorkflowSampleSnapshot sample, Guid revisionId, CancellationToken ct = default) =>
        startRun.HandleAsync(ChiantiWorkflow.DefinitionId, sample, revisionId, ct);

    public Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken ct = default) =>
        getRun.HandleAsync(ChiantiWorkflow.DefinitionId, runId, ct);

    public Task<IReadOnlyList<WorkflowRunSummary>> ListRunsAsync(CancellationToken ct = default) =>
        readQueries.ListRunsAsync(ChiantiWorkflow.DefinitionId, ct);

    public Task<WorkflowPreparationResult> ConfirmPreparationAsync(
        Guid runId,
        Guid waitId,
        Guid responseKey,
        string operatorName,
        CancellationToken ct = default,
        WorkflowScanTarget? target = null,
        WorkflowSampleInputSubmission? sampleInput = null) =>
        confirmPreparation.HandleAsync(ChiantiWorkflow.DefinitionId, runId, waitId, responseKey, operatorName, ct, target, sampleInput);

    public Task<WorkflowScanExecution?> TryClaimScanAsync(Guid runId, WorkflowScanTarget target, CancellationToken ct = default) =>
        scanHandlers.TryClaimScanAsync(ChiantiWorkflow.DefinitionId, runId, target, ct);

    public Task RejectScanSubmissionAsync(
        Guid runId,
        string idempotencyKey,
        string failureCode,
        string reason,
        CancellationToken ct = default) =>
        scanHandlers.RejectScanSubmissionAsync(ChiantiWorkflow.DefinitionId, runId, idempotencyKey, failureCode, reason, ct);

    public Task<IReadOnlyList<Guid>> ListUnsettledScanRunIdsAsync(CancellationToken ct = default) =>
        readQueries.ListUnsettledScanRunIdsAsync(ct);

    public Task SaveScanProgressAsync(
        Guid runId,
        WorkflowScanExecution previous,
        WorkflowScanExecution current,
        CancellationToken ct = default) =>
        scanHandlers.SaveScanProgressAsync(ChiantiWorkflow.DefinitionId, runId, previous, current, ct);

    public Task<IReadOnlyList<Guid>> ListPendingResultRunIdsAsync(CancellationToken ct = default) =>
        readQueries.ListPendingResultRunIdsAsync(ct);

    public async Task<WorkflowResultWork?> GetPendingResultWorkAsync(Guid runId, CancellationToken ct = default)
    {
        var row = await readQueries.GetRunAsync(ChiantiWorkflow.DefinitionId, runId, ct).ConfigureAwait(false);
        return row is null ? null : WorkflowRunProjector.ToPendingResultWork(row);
    }

    public Task SaveCalculationOutcomeAsync(
        WorkflowResultWork work,
        string calculationNodeId,
        WorkflowResultExecution result,
        CancellationToken ct = default) =>
        resultHandlers.SaveCalculationOutcomeAsync(ChiantiWorkflow.DefinitionId, work, calculationNodeId, result, ct);

    public Task RegisterResultAsync(
        WorkflowResultWork work,
        IReadOnlyList<Guid> calculationIds,
        IReadOnlyList<WorkflowRegisteredStep>? steps,
        CancellationToken ct = default) =>
        resultHandlers.RegisterResultAsync(ChiantiWorkflow.DefinitionId, work, calculationIds, steps, ct);
}
