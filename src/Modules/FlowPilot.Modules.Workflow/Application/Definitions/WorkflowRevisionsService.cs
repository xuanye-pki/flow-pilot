using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Definitions;

internal sealed class WorkflowRevisionsService(IWorkflowReadQueries readQueries) : IWorkflowRevisions
{
    public Task<WorkflowMethodReferences> FindMethodReferencesAsync(
        Guid methodId,
        Guid[] methodRevisionIds,
        CancellationToken ct = default) =>
        readQueries.FindMethodReferencesAsync(methodId, methodRevisionIds, ct);

    public Task<WorkflowRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default) =>
        readQueries.GetRevisionAsync(ChiantiWorkflow.DefinitionId, revisionId, ct);

    public Task<WorkflowRevision?> GetLatestRevisionAsync(CancellationToken ct = default) =>
        readQueries.GetLatestRevisionAsync(ChiantiWorkflow.DefinitionId, ct);

    public Task<IReadOnlyList<WorkflowRevisionSummary>> ListRevisionsAsync(CancellationToken ct = default) =>
        readQueries.ListRevisionsAsync(ChiantiWorkflow.DefinitionId, ct);
}
