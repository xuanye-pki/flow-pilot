using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Archive;

internal sealed class PreviewMethodArchiveHandler(
    IMethodReadQueries readQueries,
    IWorkflowMethodReferenceReader workflowReferences)
{
    public async Task<MethodLibraryResult<MethodArchivePreviewResult>> HandleAsync(
        Guid methodId,
        CancellationToken ct = default)
    {
        var source = await readQueries.GetArchiveSourceAsync(methodId, ct).ConfigureAwait(false);
        if (source.Value is not { } current)
        {
            return new(Error: source.Error!.Value);
        }

        var references = await workflowReferences
            .FindMethodReferencesAsync(methodId, current.PublishedMethodRevisionIds, ct)
            .ConfigureAwait(false);

        return new(Value: new(current.MethodId, current.Name, current.Version, references));
    }
}
