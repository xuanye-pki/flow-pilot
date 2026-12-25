using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Application.Ports;

internal interface IWorkflowDefinitionRepository
{
    Task EnsureDraftExistsAsync(WorkflowDraft initialDraft, int formatVersion, CancellationToken ct = default);
    Task<WorkflowStoredDraft?> GetDraftAsync(string workflowId, bool forUpdate = false, CancellationToken ct = default);
    Task<long?> TryUpdateDraftAsync(
        string workflowId,
        long expectedVersion,
        int formatVersion,
        WorkflowDefinition definition,
        IReadOnlyDictionary<string, WorkflowPosition> positions,
        CancellationToken ct = default);
    Task<WorkflowRevision?> GetRevisionByDraftVersionAsync(
        string workflowId,
        long draftVersion,
        CancellationToken ct = default);
    Task<WorkflowRevisionSummary?> GetLatestRevisionSummaryAsync(string workflowId, CancellationToken ct = default);
    Task<WorkflowRevision> InsertRevisionAsync(
        Guid revisionId,
        string workflowId,
        long draftVersion,
        WorkflowExecutionPlan plan,
        string? publishedBy,
        CancellationToken ct = default);
}
