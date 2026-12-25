using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Archive;

internal sealed class MethodArchiveService(
    PreviewMethodArchiveHandler previewArchive,
    ArchiveMethodHandler archiveMethod,
    RestoreMethodHandler restoreMethod,
    DeleteUnpublishedMethodHandler deleteUnpublished) : IMethodArchive
{
    public Task<MethodLibraryResult<MethodArchivePreviewResult>> PreviewArchiveAsync(Guid methodId, CancellationToken ct = default) =>
        previewArchive.HandleAsync(methodId, ct);

    public Task<MethodLibraryResult<MethodArchiveReceipt>> ArchiveMethodAsync(
        Guid methodId,
        MethodArchiveVersion expectedVersion,
        MethodWorkflowReferences reviewedReferences,
        string actor,
        CancellationToken ct = default) =>
        archiveMethod.HandleAsync(methodId, expectedVersion, reviewedReferences, actor, ct);

    public Task<bool> RestoreAsync(Guid id, RestoreMethodRequest request, string actor, CancellationToken ct) =>
        restoreMethod.HandleAsync(id, request, actor, ct);

    public Task<bool> DeleteUnpublishedAsync(Guid id, long expectedLibraryVersion, CancellationToken ct) =>
        deleteUnpublished.HandleAsync(id, expectedLibraryVersion, ct);
}
