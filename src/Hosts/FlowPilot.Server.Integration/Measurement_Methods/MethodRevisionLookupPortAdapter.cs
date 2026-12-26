using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Server.Integration;

internal sealed class MethodRevisionLookupPortAdapter(
    IMethodQueries queries,
    IMethodCapabilities capabilities) : IMethodRevisionLookupPort
{
    public async Task<MethodRevisionLookupOutcome> LookupRevisionAsync(
        Guid revisionId,
        CancellationToken cancellationToken = default)
    {
        if (revisionId == Guid.Empty)
        {
            return new MethodRevisionLookupOutcome(MethodRevisionLookupStatus.NotFound);
        }

        var revision = await queries.GetRevisionAsync(revisionId, cancellationToken).ConfigureAwait(false);
        if (revision is { Parameters: not null, ExpectedPointCount: { } points, ResultUnit: not null, ScanSpeedNmPerMin: not null, MethodType: WavelengthScanMethodConstants.DefaultMethodType, AcquisitionType: WavelengthScanMethodConstants.MpAcquisitionType })
        {
            var publication = revision.Publication;
            // Revisions published before slit position was stored retain the legacy lookup behavior.
            var slitIndex = publication?.SlitPositionIndex
                ?? (capabilities.TryResolveSlitPositionIndex(revision.Parameters.SlitBandwidthNm, out var resolvedSlitIndex)
                    ? resolvedSlitIndex
                    : -1);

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
                ScanSpeedNmPerMin: revision.ScanSpeedNmPerMin.Value,
                MeasurementMode: revision.Parameters.MeasurementMode,
                ResultUnit: revision.ResultUnit,
                SlitBandwidthNm: revision.Parameters.SlitBandwidthNm,
                SlitPositionIndex: slitIndex,
                UvLampEnabled: revision.Parameters.UvLampEnabled,
                VisibleLampEnabled: revision.Parameters.VisibleLampEnabled,
                LampSwitchWavelengthNm: revision.Parameters.LampSwitchWavelengthNm,
                EffectiveLampSwitchWavelengthNm: revision.EffectiveLampSwitchWavelengthNm,
                ExpectedPointCount: points,
                MethodPublication: new MethodPublicationSnapshot(
                    revision.DraftVersion,
                    revision.PublishedAtUtc,
                    revision.SemanticDigest,
                    revision.MethodDescription,
                    revision.AcquisitionType,
                    publication?.Configuration.SchemaVersion,
                    publication?.Configuration.InstrumentModel,
                    publication?.CapabilityVersion,
                    publication?.ValidationVersion,
                    publication?.PublishedBy,
                    publication?.SlitPositionIndex));
        }

        var draftMethod = await queries.GetMethodAsync(revisionId, cancellationToken).ConfigureAwait(false);
        return draftMethod is not null
            ? new MethodRevisionLookupOutcome(MethodRevisionLookupStatus.DraftOnly, MethodId: draftMethod.MethodId)
            : new MethodRevisionLookupOutcome(MethodRevisionLookupStatus.NotFound);
    }
}
