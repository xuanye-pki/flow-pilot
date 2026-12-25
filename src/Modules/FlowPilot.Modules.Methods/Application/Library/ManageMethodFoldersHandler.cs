using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application.Library;

internal sealed class ManageMethodFoldersHandler(
    IMethodsUnitOfWork unitOfWork,
    IMethodReadQueries readQueries)
{
    public Task<MethodLibraryResult<MethodFolderSummary>> CreateFolderAsync(
        CreateMethodFolderRequest request,
        CancellationToken ct = default) =>
        WriteFolderAsync(null, request.Name, request.ParentFolderId, changeParent: true, expectedVersion: null, ct);

    public Task<MethodLibraryResult<MethodFolderSummary>> RenameFolderAsync(
        Guid folderId,
        RenameMethodFolderRequest request,
        CancellationToken ct = default) =>
        WriteFolderAsync(folderId, request.Name, null, changeParent: false, request.ExpectedLibraryVersion, ct);

    public Task<MethodLibraryResult<MethodFolderSummary>> MoveFolderAsync(
        Guid folderId,
        MoveMethodFolderRequest request,
        CancellationToken ct = default) =>
        WriteFolderAsync(folderId, null, request.ParentFolderId, changeParent: true, request.ExpectedLibraryVersion, ct);

    public Task<MethodLibraryResult<MethodFolderDeleteImpact>> GetFolderDeleteImpactAsync(
        Guid folderId,
        CancellationToken ct = default) =>
        readQueries.GetFolderDeleteImpactAsync(folderId, ct);

    public async Task<MethodLibraryResult<MethodFolderDeleteImpact>> DeleteFolderAsync(
        Guid folderId,
        DeleteMethodFolderRequest request,
        CancellationToken ct = default,
        string? updatedBy = null)
    {
        if (!MethodFolderRules.IsValidDeletePreview(folderId, request.ExpectedImpact))
        {
            return new(Error: MethodLibraryError.InvalidFolderDeletePreview);
        }

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        await tx.Folders.LockHierarchyExclusiveAsync(ct).ConfigureAwait(false);
        var impact = await tx.Folders.ReadDeleteImpactAsync(folderId, ct).ConfigureAwait(false);
        if (impact.FolderIds.Length == 0)
        {
            return new(Error: MethodLibraryError.FolderNotFound);
        }

        if (request.ReassignFolderId is { } destination && impact.FolderIds.Contains(destination))
        {
            return new(Error: MethodLibraryError.InvalidFolderMove);
        }

        if (!await tx.Folders.ExistsAsync(request.ReassignFolderId, ct).ConfigureAwait(false))
        {
            return new(Error: MethodLibraryError.DestinationFolderNotFound);
        }

        if (!MethodFolderRules.DoesDeleteImpactMatch(request.ExpectedImpact, impact) ||
            !MethodFolderRules.CanDeleteEmptySingleFolder(impact, request.ReassignFolderId))
        {
            return new(Error: MethodLibraryError.FolderDeleteImpactChanged);
        }

        await tx.Folders.DeleteByIdsAsync(impact.FolderIds, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new(Value: impact);
    }

    private async Task<MethodLibraryResult<MethodFolderSummary>> WriteFolderAsync(
        Guid? folderId,
        string? name,
        Guid? parentId,
        bool changeParent,
        long? expectedVersion,
        CancellationToken ct)
    {
        if (expectedVersion is <= 0)
        {
            return new(Error: MethodLibraryError.InvalidLibraryVersion);
        }

        var move = folderId.HasValue && changeParent;
        var normalizedName = name?.Trim();
        if (!move && !MethodFolderRules.IsValidFolderName(normalizedName))
        {
            return new(Error: MethodLibraryError.InvalidFolderName);
        }

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        // Serialize hierarchy writes: independent moves can otherwise form a cycle.
        await tx.Folders.LockHierarchyExclusiveAsync(ct).ConfigureAwait(false);

        MethodFolderSummary? existing = null;
        if (folderId is { } key)
        {
            existing = await tx.Folders.GetByIdAsync(key, ct).ConfigureAwait(false);
            if (existing is null)
            {
                return new(Error: MethodLibraryError.FolderNotFound);
            }

            if (existing.LibraryVersion != expectedVersion)
            {
                return new(Current: existing);
            }
        }

        if (changeParent && !await tx.Folders.ExistsAsync(parentId, ct).ConfigureAwait(false))
        {
            return new(Error: MethodLibraryError.DestinationFolderNotFound);
        }

        if (move && parentId == existing!.ParentFolderId)
        {
            return new(Error: MethodLibraryError.FolderUnchanged);
        }

        if (move && parentId is { } proposedParent &&
            await tx.Folders.IsDescendantAsync(folderId!.Value, proposedParent, ct).ConfigureAwait(false))
        {
            return new(Error: MethodLibraryError.InvalidFolderMove);
        }

        var outcome = existing is null
            ? await tx.Folders.InsertAsync(folderId ?? Guid.NewGuid(), parentId, normalizedName!, ct).ConfigureAwait(false)
            : move
                ? await tx.Folders.MoveAsync(folderId!.Value, parentId, ct).ConfigureAwait(false)
                : await tx.Folders.RenameAsync(folderId!.Value, normalizedName!, ct).ConfigureAwait(false);

        if (outcome.NameConflict)
        {
            return new(Error: MethodLibraryError.FolderNameConflict);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new(Value: outcome.Folder);
    }
}
