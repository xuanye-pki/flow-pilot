using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Tests.Host;

internal sealed class EmptyWorkflowMethodReferenceReader : IWorkflowMethodReferenceReader
{
    public Task<MethodWorkflowReferences> FindMethodReferencesAsync(
        Guid methodId,
        Guid[] publishedMethodRevisionIds,
        CancellationToken ct = default) =>
        Task.FromResult(new MethodWorkflowReferences([], []));
}
