using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Library;

internal sealed class MethodLibraryService(
    ManageMethodFoldersHandler folders,
    MoveMethodsHandler moves,
    SetMethodFavoriteHandler favorites) : IMethodLibrary
{
    public Task<MethodLibraryResult<MethodFolderSummary>> CreateFolderAsync(CreateMethodFolderRequest request, CancellationToken ct = default) =>
        folders.CreateFolderAsync(request, ct);

    public Task<MethodLibraryResult<MethodFolderSummary>> RenameFolderAsync(Guid folderId, RenameMethodFolderRequest request, CancellationToken ct = default) =>
        folders.RenameFolderAsync(folderId, request, ct);

    public Task<MethodLibraryResult<MethodFolderSummary>> MoveFolderAsync(Guid folderId, MoveMethodFolderRequest request, CancellationToken ct = default) =>
        folders.MoveFolderAsync(folderId, request, ct);

    public Task<MethodLibraryResult<MethodFolderDeleteImpact>> GetFolderDeleteImpactAsync(Guid folderId, CancellationToken ct = default) =>
        folders.GetFolderDeleteImpactAsync(folderId, ct);

    public Task<MethodLibraryResult<MethodFolderDeleteImpact>> DeleteFolderAsync(Guid folderId, DeleteMethodFolderRequest request, CancellationToken ct = default, string? updatedBy = null) =>
        folders.DeleteFolderAsync(folderId, request, ct, updatedBy);

    public Task<MethodLibraryResult<WavelengthScanMethodSummary>> MoveMethodAsync(Guid methodId, MoveMethodRequest request, CancellationToken ct = default, string? updatedBy = null) =>
        moves.MoveMethodAsync(methodId, request, ct, updatedBy);

    public Task<bool> MoveManyAsync(MoveMethodsRequest request, string? actor, CancellationToken ct) =>
        moves.MoveManyAsync(request, actor, ct);

    public Task<bool> SetFavoriteAsync(Guid methodId, MethodVerifiedPrincipal owner, bool isFavorite, CancellationToken ct = default) =>
        favorites.HandleAsync(methodId, owner, isFavorite, ct);
}
