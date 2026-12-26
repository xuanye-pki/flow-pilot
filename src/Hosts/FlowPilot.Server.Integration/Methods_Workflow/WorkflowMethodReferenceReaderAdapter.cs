using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server.Integration;

internal sealed class WorkflowMethodReferenceReaderAdapter(IWorkflowRevisions workflows)
    : IWorkflowMethodReferenceReader
{
    public async Task<MethodWorkflowReferences> FindMethodReferencesAsync(
        Guid methodId,
        Guid[] publishedMethodRevisionIds,
        CancellationToken ct = default)
    {
        var references = await workflows
            .FindMethodReferencesAsync(methodId, publishedMethodRevisionIds, ct)
            .ConfigureAwait(false);

        return new MethodWorkflowReferences(
            references.PublishedWorkflowRevisionIds,
            references.Drafts
                .Select(draft => new MethodWorkflowDraftReference(draft.DefinitionId, draft.Version))
                .ToArray());
    }
}
