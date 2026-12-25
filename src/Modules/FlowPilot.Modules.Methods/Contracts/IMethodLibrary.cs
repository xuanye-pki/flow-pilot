namespace FlowPilot.Modules.Methods.Contracts;

public interface IMethodLibrary
{
    Task<MethodLibraryResult<MethodFolderSummary>> CreateFolderAsync(CreateMethodFolderRequest request, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderSummary>> RenameFolderAsync(Guid folderId, RenameMethodFolderRequest request, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderSummary>> MoveFolderAsync(Guid folderId, MoveMethodFolderRequest request, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderDeleteImpact>> GetFolderDeleteImpactAsync(Guid folderId, CancellationToken ct = default);
    Task<MethodLibraryResult<MethodFolderDeleteImpact>> DeleteFolderAsync(Guid folderId, DeleteMethodFolderRequest request, CancellationToken ct = default, string? updatedBy = null);
    Task<MethodLibraryResult<WavelengthScanMethodSummary>> MoveMethodAsync(Guid methodId, MoveMethodRequest request, CancellationToken ct = default, string? updatedBy = null);
    Task<bool> MoveManyAsync(MoveMethodsRequest request, string? actor, CancellationToken ct);
    Task<bool> SetFavoriteAsync(Guid methodId, MethodVerifiedPrincipal owner, bool isFavorite, CancellationToken ct = default);
}
