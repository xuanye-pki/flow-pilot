using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Ports;

internal interface IMethodReadQueries
{
    Task<IReadOnlyList<WavelengthScanMethodSummary>> ListAsync(string? query = null, CancellationToken ct = default);
    Task<MethodLibraryPage> BrowseLibraryAsync(MethodLibraryQuery query, MethodVerifiedPrincipal? owner, CancellationToken ct = default);
    Task<WavelengthScanMethodDetail?> GetMethodAsync(Guid methodId, CancellationToken ct = default);
    Task<MethodHeadState?> GetMethodHeadAsync(Guid methodId, CancellationToken ct = default);
    Task<IReadOnlyList<MethodFolderSummary>> ListFoldersAsync(CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderDeleteImpact>> GetFolderDeleteImpactAsync(Guid folderId, CancellationToken ct = default);
    Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListPublishedRevisionsAsync(CancellationToken ct = default);
    Task<WavelengthScanMethodRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default);
    Task<MethodProcessingRevision?> GetProcessingRevisionAsync(Guid methodId, string revision, CancellationToken ct = default);
    Task<IReadOnlyList<MethodLifecycleEvent>?> ListLifecycleEventsAsync(Guid methodId, CancellationToken ct = default);
    Task<WavelengthScanMethodDetail?> ReadCreateReceiptAsync(Guid requestId, MethodVerifiedPrincipal principal, CancellationToken ct = default);
    Task<WavelengthScanMethodRevision?> ReadPublishReceiptAsync(Guid requestId, MethodVerifiedPrincipal principal, CancellationToken ct = default);
    Task<bool> IsMethodArchivedAsync(Guid methodId, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodArchiveSource>> GetArchiveSourceAsync(Guid methodId, CancellationToken ct = default);
}
