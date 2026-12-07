using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Server;

internal sealed class MethodRevisionLookupPortAdapter(IWavelengthScanMethods methods) : IMethodRevisionLookupPort
{
    public async Task<MethodRevisionLookupOutcome> LookupRevisionAsync(
        Guid revisionId,
        CancellationToken cancellationToken = default)
    {
        if (revisionId == Guid.Empty)
        {
            return new MethodRevisionLookupOutcome(MethodRevisionLookupStatus.NotFound);
        }

        var revision = await methods.GetRevisionAsync(revisionId, cancellationToken).ConfigureAwait(false);
        if (revision is not null)
        {
            return new MethodRevisionLookupOutcome(
                MethodRevisionLookupStatus.Published,
                revision.RevisionId,
                revision.MethodId,
                revision.MethodCode,
                revision.MethodName,
                revision.RevisionNumber);
        }

        var draftMethod = await methods.GetMethodAsync(revisionId, cancellationToken).ConfigureAwait(false);
        return draftMethod is not null
            ? new MethodRevisionLookupOutcome(MethodRevisionLookupStatus.DraftOnly, MethodId: draftMethod.MethodId)
            : new MethodRevisionLookupOutcome(MethodRevisionLookupStatus.NotFound);
    }
}
