using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Library;

internal sealed class MoveMethodsHandler(IMethodsUnitOfWork unitOfWork)
{
    public async Task<MethodLibraryResult<WavelengthScanMethodSummary>> MoveMethodAsync(
        Guid methodId,
        MoveMethodRequest request,
        CancellationToken ct = default,
        string? updatedBy = null)
    {
        if (request.ExpectedLibraryVersion <= 0)
        {
            return new(Error: MethodLibraryError.InvalidLibraryVersion);
        }

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        await tx.Folders.LockAssignmentsSharedAsync(ct).ConfigureAwait(false);

        var existing = await tx.Methods.LockForNoKeyUpdateAndGetHeadAsync(methodId, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return new(Error: MethodLibraryError.MethodNotFound);
        }

        if (existing.ArchivedAtUtc is not null)
        {
            return new(Error: MethodLibraryError.MethodArchived);
        }

        if (existing.LibraryVersion != request.ExpectedLibraryVersion)
        {
            return new(Current: existing.ToSummary());
        }

        if (existing.FolderId == request.FolderId)
        {
            return new(Error: MethodLibraryError.FolderUnchanged);
        }

        if (!await tx.Folders.ExistsAsync(request.FolderId, ct).ConfigureAwait(false))
        {
            return new(Error: MethodLibraryError.DestinationFolderNotFound);
        }

        var updated = await tx.Methods.UpdateFolderAsync(methodId, request.FolderId, updatedBy, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new(Value: updated.ToSummary());
    }

    public async Task<bool> MoveManyAsync(
        MoveMethodsRequest request,
        string? actor,
        CancellationToken ct = default)
    {
        if (request.Targets is not { Count: > 0 } ||
            request.Targets.Any(t => t is null) ||
            request.Targets.DistinctBy(t => t.MethodId).Count() != request.Targets.Count)
        {
            return false;
        }

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        await tx.Folders.LockAssignmentsSharedAsync(ct).ConfigureAwait(false);
        if (!await tx.Folders.ExistsAsync(request.FolderId, ct).ConfigureAwait(false))
        {
            return false;
        }

        foreach (var target in request.Targets.OrderBy(t => t.MethodId))
        {
            if (!await tx.Methods
                    .TryMoveWithVersionAsync(target.MethodId, target.ExpectedLibraryVersion, request.FolderId, actor, ct)
                    .ConfigureAwait(false))
            {
                return false;
            }
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }
}
