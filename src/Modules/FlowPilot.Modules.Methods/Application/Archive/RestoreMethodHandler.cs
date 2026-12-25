using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application.Archive;

internal sealed class RestoreMethodHandler(IMethodsUnitOfWork unitOfWork)
{
    public async Task<bool> HandleAsync(
        Guid id,
        RestoreMethodRequest request,
        string actor,
        CancellationToken ct = default)
    {
        if (!MethodArchiveRules.IsValidRestoreName(request.Name))
        {
            return false;
        }

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        await tx.Folders.LockAssignmentsSharedAsync(ct).ConfigureAwait(false);
        if (!await tx.Folders.ExistsAsync(request.FolderId, ct).ConfigureAwait(false))
        {
            return false;
        }

        if (!await tx.Methods
                .TryRestoreAsync(id, request.ExpectedLibraryVersion, request.Name.Trim(), request.FolderId, actor, ct)
                .ConfigureAwait(false))
        {
            return false;
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }
}
