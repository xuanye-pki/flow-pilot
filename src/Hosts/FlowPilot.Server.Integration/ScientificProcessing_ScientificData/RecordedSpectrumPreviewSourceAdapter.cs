using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Server.Integration;

internal sealed class RecordedSpectrumPreviewSourceAdapter(
    IMeasurementAcquisitionService measurement,
    IManagedSpectrumStorage? storage,
    ISpSpectrumCodec? codec) : IRecordedSpectrumPreviewSource
{
    public string PrimaryDatasetName => SpDSetNames.Spectrum;

    public async Task<RecordedSpectrumAcquisition?> GetAcquisitionAsync(Guid acquisitionId, CancellationToken ct)
    {
        var recorded = await measurement.GetAcquisitionAsync(acquisitionId, ct);
        return recorded is null
            ? null
            : new RecordedSpectrumAcquisition(
                recorded.AcquisitionId,
                recorded.ArtifactId,
                recorded.OperationId,
                recorded.InstrumentId,
                recorded.MethodSnapshot.ActionType,
                recorded.ResultUnit,
                recorded.State == AcquisitionState.Completed,
                recorded.CoverageState == SpectrumCoverageState.Full,
                recorded.ReceivedPointCount);
    }

    public async Task<RecordedSpectrumPin?> FindPrimaryPinAsync(Guid acquisitionId, Guid artifactId, CancellationToken ct)
    {
        if (storage is null || codec is null)
        {
            return null;
        }

        var primary = await storage.GetArtifactAsync(artifactId, ct);
        return primary is null
            ? null
            : new RecordedSpectrumPin(acquisitionId, artifactId, primary.FormatId, primary.ContentSha256);
    }

    public async Task<RecordedLegacySpectrum?> ReadLegacySpectrumAsync(Guid acquisitionId, CancellationToken ct)
    {
        var spectrum = await measurement.GetSpectrumAsync(acquisitionId, ct);
        return spectrum is null
            ? null
            : new RecordedLegacySpectrum(
                spectrum.ArtifactId,
                spectrum.IsPartial,
                spectrum.PointCount,
                spectrum.XUnit,
                spectrum.YUnit,
                spectrum.Points.Select(point => new SpectralPreviewPoint(point.WavelengthNm, point.SignalValue)).ToArray());
    }

    public async Task<SpectralPreviewReferenceInput> ReadVerifiedArtifactAsync(
        RecordedSpectrumPin pin,
        RecordedSpectrumAcquisition recorded,
        bool requireOwnedPrimary,
        CancellationToken ct)
    {
        if (storage is null || codec is null)
            return ReferenceIssue("PreviewReferenceUnavailable", "Managed reference storage is unavailable.");

        var artifact = await storage.GetArtifactAsync(pin.ArtifactId, ct);
        if (artifact is null)
            return ReferenceIssue("PreviewReferenceUnavailable", "The pinned reference artifact is unavailable.");
        if (!string.Equals(artifact.ContentSha256, pin.ContentSha256, StringComparison.OrdinalIgnoreCase) ||
            artifact.FormatId != pin.FormatId)
            return ReferenceIssue("PreviewReferenceChanged", "The reference format or content digest no longer matches the saved pin.");
        if (artifact.IsPartial || artifact.FormatId != ManagedStorageOptions.DefaultArtifactFormatId ||
            artifact.PointCount != recorded.ReceivedPointCount || artifact.ByteLength is <= 0 or > 4 * 1024 * 1024)
            return ReferenceIssue("PreviewReferenceIncomplete", "The pinned reference is incomplete or exceeds the supported preview size.");

        try
        {
            // Owner checks bytes against its stored digest. Never process staged fallback data or another spectrum.
            if (await storage.ReadArtifactBytesAsync(pin.ArtifactId, ct) is not { } source)
                return ReferenceIssue("PreviewReferenceUnavailable", "The pinned reference file is unavailable.");
            if (source.Artifact.FormatId != pin.FormatId || source.Artifact.PointCount != artifact.PointCount ||
                source.Artifact.ByteLength != artifact.ByteLength || source.Content.Length != artifact.ByteLength ||
                !string.Equals(source.Artifact.ContentSha256, pin.ContentSha256, StringComparison.OrdinalIgnoreCase))
                return ReferenceIssue("PreviewReferenceChanged", "The reference no longer matches the saved pin.");
            var doc = codec.Decode(source.Content);
            var metadata = doc.AcquisitionMetadata;
            if (metadata is null || metadata.IsPartial || metadata.ReceivedPointCount != artifact.PointCount ||
                requireOwnedPrimary && metadata.InstrumentId != recorded.InstrumentId ||
                !Guid.TryParse(metadata.AcquisitionId, out var acquisition) || acquisition != pin.AcquisitionId ||
                !Guid.TryParse(metadata.OperationId, out var operation) || operation != recorded.OperationId ||
                !doc.DSets.TryGetValue(SpDSetNames.Spectrum, out var data) ||
                data.X.Values.Length != artifact.PointCount || data.Y.Values.Length != artifact.PointCount)
                return ReferenceIssue("PreviewReferenceIntegrity", "The pinned spectrum does not match its immutable acquisition provenance.");
            var unit = data.Y.UnitType switch
            {
                SpUnitType.Absorbance => "A",
                SpUnitType.PercentTransmittance => "%T",
                _ => null,
            };
            if (data.X.UnitType != SpUnitType.Nanometer || unit is null ||
                requireOwnedPrimary && (recorded.ActionType != "PassiveScan" || unit != recorded.ResultUnit))
                return ReferenceIssue("PreviewReferenceUnitMismatch", "Only saved wavelength spectra in Absorbance or %T can be used as references.");
            return new(new("nm", unit, data.X.Values.Zip(data.Y.Values,
                (x, y) => new SpectralPreviewPoint(x, y)).ToArray()));
        }
        catch (FileNotFoundException)
        {
            return ReferenceIssue("PreviewReferenceUnavailable", "The pinned reference file is unavailable.");
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or FormatException)
        {
            return ReferenceIssue("PreviewReferenceIntegrity", "The pinned reference cannot be verified or decoded.");
        }
    }

    private static SpectralPreviewReferenceInput ReferenceIssue(string code, string message) =>
        new(null, new(code, message));
}
