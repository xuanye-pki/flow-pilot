using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Drafts;

internal sealed class EditMethodRevisionHandler(IMethodsUnitOfWork unitOfWork)
{
    public async Task<bool> HandleAsync(
        Guid id,
        EditRevisionRequest request,
        string? actor,
        CancellationToken ct = default)
    {
        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        if (!await tx.Methods
                .TryReplaceDraftAsync(id, request.ExpectedLibraryVersion, request.ReplaceDraftVersion, request.RevisionId, actor, ct)
                .ConfigureAwait(false))
        {
            return false;
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }
}
