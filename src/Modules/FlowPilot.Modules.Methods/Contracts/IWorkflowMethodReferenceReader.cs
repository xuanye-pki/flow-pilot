namespace FlowPilot.Modules.Methods.Contracts;

public sealed record MethodWorkflowDraftReference(string DefinitionId, long Version);

public sealed record MethodWorkflowReferences(
    Guid[] PublishedWorkflowRevisionIds,
    MethodWorkflowDraftReference[] Drafts);

public interface IWorkflowMethodReferenceReader
{
    Task<MethodWorkflowReferences> FindMethodReferencesAsync(
        Guid methodId,
        Guid[] publishedMethodRevisionIds,
        CancellationToken ct = default);
}
