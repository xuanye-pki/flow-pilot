using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Drafts;

internal sealed class DiscardMethodDraftHandler(IMethodsUnitOfWork unitOfWork)
{
    public async Task<bool> HandleAsync(
        Guid id,
        DiscardDraftRequest request,
        string? actor,
        CancellationToken ct = default)
    {
        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        if (!await tx.Methods
                .TryReplaceDraftAsync(id, request.ExpectedLibraryVersion, request.ExpectedDraftVersion, null, actor, ct)
                .ConfigureAwait(false))
        {
            return false;
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }
}
