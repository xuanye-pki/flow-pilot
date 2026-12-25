using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Application.Definitions;

internal sealed class WorkflowDefinitionsService(
    GetWorkflowDraftHandler getDraft,
    SaveWorkflowDraftHandler saveDraft,
    ValidateWorkflowDefinitionHandler validate,
    PublishWorkflowHandler publish) : IWorkflowDefinitions
{
    public async Task<WorkflowDraft> GetDraftAsync(CancellationToken ct = default) =>
        await getDraft.HandleAsync(ChiantiWorkflow.DefinitionId, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException($"Missing workflow draft for '{ChiantiWorkflow.DefinitionId}'.");

    public Task<WorkflowDraftResult> SaveDraftAsync(SaveWorkflowDraft request, CancellationToken ct = default) =>
        saveDraft.HandleAsync(ChiantiWorkflow.DefinitionId, request, ct);

    public Task<IReadOnlyList<WorkflowIssue>> ValidateAsync(WorkflowDefinition definition, CancellationToken ct = default) =>
        validate.HandleAsync(ChiantiWorkflow.DefinitionId, definition, ct);

    public Task<WorkflowPublicationResult> PublishAsync(
        long expectedVersion,
        CancellationToken ct = default,
        string? publishedBy = null) =>
        publish.HandleAsync(ChiantiWorkflow.DefinitionId, expectedVersion, ct, publishedBy);
}
