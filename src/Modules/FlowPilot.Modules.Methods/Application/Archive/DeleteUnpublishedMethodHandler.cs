using FlowPilot.Modules.Methods.Application.Ports;

namespace FlowPilot.Modules.Methods.Application.Archive;

internal sealed class DeleteUnpublishedMethodHandler(IMethodsUnitOfWork unitOfWork)
{
    public async Task<bool> HandleAsync(
        Guid id,
        long expectedLibraryVersion,
        CancellationToken ct = default)
    {
        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);
        if (!await tx.Methods.TryDeleteUnpublishedAsync(id, expectedLibraryVersion, ct).ConfigureAwait(false))
        {
            return false;
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }
}
