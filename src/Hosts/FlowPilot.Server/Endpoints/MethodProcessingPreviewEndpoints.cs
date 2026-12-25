using System.Text.Json.Serialization;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace FlowPilot.Server.Endpoints;

internal static class MethodProcessingPreviewEndpoints
{
    public static void MapProcessingPreview(this RouteGroupBuilder group) =>
        group.MapPost("/processing-preview", CalculateAsync)
            .WithName("PreviewMethodProcessing")
            .WithMetadata(new RequestSizeLimitAttribute(128 * 1024))
            .Produces<MethodProcessingPreviewResponse>()
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<ApiErrorResponse>(StatusCodes.Status422UnprocessableEntity);

    private static async Task<IResult> CalculateAsync(
        MethodProcessingPreviewRequest request,
        [FromHeader(Name = MethodPeakThresholdPair.HeaderName)] string? peakThresholdVersion,
        HttpContext context,
        IServiceProvider services,
        [FromServices] IRecordedSpectrumPreview preview,
        CancellationToken ct)
    {
        var steps = request.Steps is null
            ? null!
            : request.Steps.Select(step => step is null
                ? null!
                : new SpectralPreviewStep(step.Id, step.Type, step.Enabled, step.DependsOn, step.Parameters)).ToArray();

        var source = new EndpointPreviewSource(
            services.GetRequiredService<IMeasurementAcquisitionService>(),
            services.GetService<IManagedSpectrumStorage>(),
            services.GetService<ISpSpectrumCodec>());

        var result = await preview.PreviewAsync(
            new RecordedSpectrumPreviewRequest(
                request.AcquisitionId,
                steps,
                request.ThroughStepId,
                peakThresholdVersion == MethodPeakThresholdPair.VersionToken),
            source,
            ct);

        if (result.NoStore)
        {
            context.Response.Headers.CacheControl = "no-store";
        }

        if (result.Status == RecordedSpectrumPreviewStatus.Ok && result.UsedPeakThresholdPair)
        {
            context.Response.Headers[MethodPeakThresholdPair.HeaderName] = MethodPeakThresholdPair.VersionToken;
        }

        return result.Status switch
        {
            RecordedSpectrumPreviewStatus.Ok => Results.Ok(ToHttpResponse(result.Payload!)),
            RecordedSpectrumPreviewStatus.PeakThresholdPairUnsupported =>
                Results.BadRequest(new ApiErrorResponse(
                    MethodPeakThresholdPair.ClientUnsupportedCode,
                    MethodPeakThresholdPair.ClientUnsupportedMessage)),
            RecordedSpectrumPreviewStatus.InvalidRequest =>
                Results.BadRequest(new ApiErrorResponse(
                    "PreviewRequestInvalid",
                    "Select a recorded spectrum and a valid processing chain.")),
            RecordedSpectrumPreviewStatus.SpectrumNotFound =>
                Results.NotFound(new ApiErrorResponse(
                    "PreviewSpectrumNotFound",
                    "The recorded spectrum was not found.")),
            RecordedSpectrumPreviewStatus.SpectrumIncomplete =>
                Results.UnprocessableEntity(new ApiErrorResponse(
                    "PreviewSpectrumIncomplete",
                    "Preview requires a complete, finite saved spectrum with no more than 20,000 points.")),
            RecordedSpectrumPreviewStatus.TransformSourceUnavailable =>
                Results.UnprocessableEntity(new ApiErrorResponse(
                    "PreviewTransformSourceUnavailable",
                    "Choose a sealed native wavelength Spectrum from a completed scan in Absorbance or %T.")),
            _ => throw new InvalidOperationException($"Unexpected preview status '{result.Status}'."),
        };
    }

    private static MethodProcessingPreviewResponse ToHttpResponse(RecordedSpectrumPreviewPayload payload) =>
        new(
            payload.AcquisitionId,
            payload.ArtifactId,
            payload.XUnit,
            payload.YUnit,
            payload.Raw,
            payload.Output,
            payload.RawOverlayCompatible,
            payload.Issue,
            payload.References?.Select(use => new MethodProcessingReferenceEvidence(
                use.StepId, use.AcquisitionId, use.ArtifactId, use.FormatId, use.ContentSha256, use.DifferenceFactor)).ToArray(),
            payload.TransformOutput,
            payload.PeakTable);

    private sealed class EndpointPreviewSource(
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

    internal sealed record MethodProcessingPreviewRequest(
        [property: JsonRequired] Guid AcquisitionId,
        [property: JsonRequired] IReadOnlyList<MethodProcessingStep> Steps,
        Guid? ThroughStepId = null);

    internal sealed record MethodProcessingPreviewResponse(
        Guid AcquisitionId, Guid ArtifactId, string XUnit, string YUnit,
        IReadOnlyList<SpectralPreviewPoint> Raw, IReadOnlyList<SpectralPreviewPoint>? Output,
        bool RawOverlayCompatible, SpectralPreviewIssue? Issue,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MethodProcessingReferenceEvidence>? References,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SpectralPreviewOutputInfo? TransformOutput,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SpectralPreviewPeakTable? PeakTable);

    internal sealed record MethodProcessingReferenceEvidence(Guid StepId, Guid AcquisitionId, Guid ArtifactId,
        string FormatId, string ContentSha256, double? DifferenceFactor);
}
