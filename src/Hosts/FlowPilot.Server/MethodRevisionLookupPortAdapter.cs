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
        if (revision is { MethodType: WavelengthScanMethodConstants.DefaultMethodType, AcquisitionType: WavelengthScanMethodConstants.MpAcquisitionType })
        {
            var slitIndex = methods.TryResolveSlitPositionIndex(revision.Parameters.SlitBandwidthNm, out var resolvedSlitIndex)
                ? resolvedSlitIndex
                : -1;

            return new MethodRevisionLookupOutcome(
                Status: MethodRevisionLookupStatus.Published,
                RevisionId: revision.RevisionId,
                MethodId: revision.MethodId,
                MethodCode: revision.MethodCode,
                MethodName: revision.MethodName,
                RevisionNumber: revision.RevisionNumber,
                StartWavelengthNm: revision.Parameters.StartWavelengthNm,
                EndWavelengthNm: revision.Parameters.EndWavelengthNm,
                IntervalNm: revision.Parameters.IntervalNm,
                ScanSpeedCode: checked((uint)revision.Parameters.ScanSpeedCode),
                ScanSpeedNmPerMin: revision.ScanSpeedNmPerMin,
                MeasurementMode: revision.Parameters.MeasurementMode,
                ResultUnit: revision.ResultUnit,
                SlitBandwidthNm: revision.Parameters.SlitBandwidthNm,
                SlitPositionIndex: slitIndex,
                UvLampEnabled: revision.Parameters.UvLampEnabled,
                VisibleLampEnabled: revision.Parameters.VisibleLampEnabled,
                LampSwitchWavelengthNm: revision.Parameters.LampSwitchWavelengthNm,
                EffectiveLampSwitchWavelengthNm: revision.EffectiveLampSwitchWavelengthNm,
                ExpectedPointCount: revision.ExpectedPointCount);
        }

        var draftMethod = await methods.GetMethodAsync(revisionId, cancellationToken).ConfigureAwait(false);
        return draftMethod is not null
            ? new MethodRevisionLookupOutcome(MethodRevisionLookupStatus.DraftOnly, MethodId: draftMethod.MethodId)
            : new MethodRevisionLookupOutcome(MethodRevisionLookupStatus.NotFound);
    }
}
