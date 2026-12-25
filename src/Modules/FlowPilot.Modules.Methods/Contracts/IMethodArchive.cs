namespace FlowPilot.Modules.Methods.Contracts;

public interface IMethodArchive
{
    Task<MethodLibraryResult<MethodArchivePreviewResult>> PreviewArchiveAsync(Guid methodId, CancellationToken ct = default);

    Task<MethodLibraryResult<MethodArchiveReceipt>> ArchiveMethodAsync(
        Guid methodId,
        MethodArchiveVersion expectedVersion,
        MethodWorkflowReferences reviewedReferences,
        string actor,
        CancellationToken ct = default);

    Task<bool> RestoreAsync(Guid id, RestoreMethodRequest request, string actor, CancellationToken ct);
    Task<bool> DeleteUnpublishedAsync(Guid id, long expectedLibraryVersion, CancellationToken ct);
}
