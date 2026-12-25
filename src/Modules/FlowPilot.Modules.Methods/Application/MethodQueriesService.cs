using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application;

internal sealed class MethodQueriesService(IMethodReadQueries readQueries) : IMethodQueries
{
    public Task<IReadOnlyList<WavelengthScanMethodSummary>> ListAsync(string? query = null, CancellationToken ct = default) =>
        readQueries.ListAsync(query, ct);

    public Task<MethodLibraryPage> BrowseLibraryAsync(MethodLibraryQuery query, MethodVerifiedPrincipal? owner, CancellationToken ct = default) =>
        readQueries.BrowseLibraryAsync(query, owner, ct);

    public Task<WavelengthScanMethodDetail?> GetMethodAsync(Guid methodId, CancellationToken ct = default) =>
        readQueries.GetMethodAsync(methodId, ct);

    public Task<IReadOnlyList<MethodFolderSummary>> ListFoldersAsync(CancellationToken ct = default) =>
        readQueries.ListFoldersAsync(ct);

    public Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListPublishedRevisionsAsync(CancellationToken ct = default) =>
        readQueries.ListPublishedRevisionsAsync(ct);

    public Task<WavelengthScanMethodRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default) =>
        readQueries.GetRevisionAsync(revisionId, ct);

    public Task<MethodProcessingRevision?> GetProcessingRevisionAsync(Guid methodId, string revision, CancellationToken ct = default) =>
        readQueries.GetProcessingRevisionAsync(methodId, revision, ct);

    public Task<IReadOnlyList<MethodLifecycleEvent>?> ListLifecycleEventsAsync(Guid methodId, CancellationToken ct = default) =>
        readQueries.ListLifecycleEventsAsync(methodId, ct);

    public Task<WavelengthScanMethodDetail?> ReadCreateReceiptAsync(Guid requestId, MethodVerifiedPrincipal principal, CancellationToken ct = default) =>
        readQueries.ReadCreateReceiptAsync(requestId, principal, ct);

    public Task<WavelengthScanMethodRevision?> ReadPublishReceiptAsync(Guid requestId, MethodVerifiedPrincipal principal, CancellationToken ct = default) =>
        readQueries.ReadPublishReceiptAsync(requestId, principal, ct);

    public Task<bool> IsMethodArchivedAsync(Guid methodId, CancellationToken ct = default) =>
        readQueries.IsMethodArchivedAsync(methodId, ct);
}
