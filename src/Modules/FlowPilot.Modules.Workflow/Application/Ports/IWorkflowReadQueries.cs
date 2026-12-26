using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Application.Ports;

internal interface IWorkflowReadQueries
{
    Task<WorkflowDraft?> GetDraftAsync(string workflowId, CancellationToken ct = default);
    Task<WorkflowRevision?> GetRevisionAsync(string workflowId, Guid revisionId, CancellationToken ct = default);
    Task<WorkflowRevision?> GetLatestRevisionAsync(string workflowId, CancellationToken ct = default);
    Task<WorkflowRevisionSummary?> GetLatestRevisionSummaryAsync(string workflowId, CancellationToken ct = default);
    Task<IReadOnlyList<WorkflowRevisionSummary>> ListRevisionsAsync(string workflowId, CancellationToken ct = default);
    Task<WorkflowMethodReferences> FindMethodReferencesAsync(
        Guid methodId, Guid[] methodRevisionIds, CancellationToken ct = default);
    Task<WorkflowStoredRun?> GetRunAsync(string workflowId, Guid runId, CancellationToken ct = default);
    Task<IReadOnlyList<WorkflowRunSummary>> ListRunsAsync(string workflowId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ListUnsettledScanRunIdsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ListPendingResultRunIdsAsync(CancellationToken ct = default);
}
