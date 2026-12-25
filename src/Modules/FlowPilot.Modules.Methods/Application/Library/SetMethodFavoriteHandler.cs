using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Application.Library;

internal sealed class SetMethodFavoriteHandler(IMethodsUnitOfWork unitOfWork)
{
    public async Task<bool> HandleAsync(
        Guid methodId,
        MethodVerifiedPrincipal owner,
        bool isFavorite,
        CancellationToken ct = default)
    {
        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        if (!await tx.Methods.LockActiveForShareAsync(methodId, ct).ConfigureAwait(false))
        {
            return false;
        }

        await tx.Methods.SetFavoriteAsync(methodId, owner, isFavorite, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }
}
