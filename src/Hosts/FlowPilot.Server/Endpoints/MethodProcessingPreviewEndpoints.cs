using System.Text.Json.Serialization;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using Microsoft.AspNetCore.Mvc;
using ApiErrorResponse = FlowPilot.Server.Endpoints.AcquisitionEndpoints.ApiErrorResponse;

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
        HttpContext context, IServiceProvider services, [FromServices] ISpectralFilterPreview spectralFilterPreview, CancellationToken ct)
    {
        var hasPeakThresholdPair = request.Steps?.Any(step => step?.Parameters is { } parameters &&
            (parameters.ContainsKey(MethodPeakThresholdPair.AbsorbanceKey) ||
             parameters.ContainsKey(MethodPeakThresholdPair.TransmittanceKey))) == true;
        var acceptsPeakThresholdPair = peakThresholdVersion == MethodPeakThresholdPair.VersionToken;
        if (hasPeakThresholdPair && !acceptsPeakThresholdPair)
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.BadRequest(new ApiErrorResponse(MethodPeakThresholdPair.ClientUnsupportedCode,
                MethodPeakThresholdPair.ClientUnsupportedMessage));
        }
        if (request.AcquisitionId == Guid.Empty || request.Steps is null || request.Steps.Count is 0 or > 64 ||
            request.Steps.Any(step => step?.Type is null || step.Type.Length is 0 or > 32 ||
                step.DependsOn is null || step.DependsOn.Count > 64 || step.Parameters is null || step.Parameters.Count >
                    (hasPeakThresholdPair && step.Type == "PeakTable" ? 15 : ISpectralFilterPreview.MaxParameters(step.Type)) ||
                step.Parameters.Any(pair => pair.Key.Length > 32 || pair.Value is null || pair.Value.Length > 100)))
            return Results.BadRequest(new ApiErrorResponse("PreviewRequestInvalid", "Select a recorded spectrum and a valid processing chain."));

        // Reuse the recorded spectrum read boundary of GET /api/acquisitions/{id}/spectrum.
        var measurement = services.GetRequiredService<IMeasurementAcquisitionService>();
        var recorded = await measurement.GetAcquisitionAsync(request.AcquisitionId, ct);
        if (recorded is null)
            return Results.NotFound(new ApiErrorResponse("PreviewSpectrumNotFound", "The recorded spectrum was not found."));
        if (recorded.State != AcquisitionState.Completed || recorded.CoverageState != SpectrumCoverageState.Full ||
            recorded.ArtifactId is not { } artifact || recorded.ReceivedPointCount is 0 or > ISpectralFilterPreview.MaxInputPoints)
            return IncompleteSpectrum();

        var steps = request.Steps.Select(step => new SpectralPreviewStep(step.Id, step.Type, step.Enabled,
            step.DependsOn, step.Parameters)).ToArray();
        bool usesTransforms = false;
        if (request.ThroughStepId is null || steps.Any(step => step.Id == request.ThroughStepId))
            foreach (var step in steps)
            {
                if (step.Enabled && ISpectralFilterPreview.IsTransformStep(step.Type)) usesTransforms = true;
                if (step.Id == request.ThroughStepId) break;
            }

        IReadOnlyList<SpectralPreviewPoint> raw;
        string xUnit, yUnit;
        if (usesTransforms)
        {
            // Unlike the legacy chart reader, the owned reader insists on a named Spectrum,
            // sealed bytes, exact acquisition evidence, and the native wavelength/A/%T pair.
            var storage = services.GetService<IManagedSpectrumStorage>();
            var primary = storage is null ? null : await storage.GetArtifactAsync(artifact, ct);
            var codec = services.GetService<ISpSpectrumCodec>();
            if (primary is null || codec is null)
                return TransformSourceUnavailable();
            var pin = new MethodSpectrumReference(request.AcquisitionId, artifact, primary.FormatId, primary.ContentSha256);
            var verified = await ReadReferenceAsync(pin, measurement, storage, codec, ct, requireOwnedPrimary: true);
            if (verified.Spectrum is not { } strict)
                return TransformSourceUnavailable();
            // The verified binary format can carry non-finite values. Never hand them to the
            // JSON response, even as raw input on a refused transform.
            if (strict.Points.Any(point => !double.IsFinite(point.X) ||
                point.Y is not { } value || !double.IsFinite(value)))
                return IncompleteSpectrum();
            (raw, xUnit, yUnit) = (strict.Points, strict.XUnit, strict.YUnit);
        }
        else
        {
            // Retain the existing recorded-spectrum behavior for F4/F5 clients.
            var spectrum = await measurement.GetSpectrumAsync(request.AcquisitionId, ct);
            if (spectrum is null || spectrum.IsPartial || spectrum.ArtifactId != artifact ||
                spectrum.PointCount != recorded.ReceivedPointCount || spectrum.PointCount != spectrum.Points.Count ||
                spectrum.Points.Any(point => !double.IsFinite(point.WavelengthNm)))
                return IncompleteSpectrum();
            raw = spectrum.Points.Select(point => new SpectralPreviewPoint(point.WavelengthNm,
                double.IsFinite(point.SignalValue) ? point.SignalValue : null)).ToArray();
            (xUnit, yUnit) = (spectrum.XUnit, spectrum.YUnit);
        }
        var references = new Dictionary<Guid, SpectralPreviewReferenceInput>();
        var pins = new Dictionary<Guid, MethodSpectrumReference>();
        var cache = new Dictionary<MethodSpectrumReference, SpectralPreviewReferenceInput>();
        // Only read the requested prefix and reuse the same verified artifact within a preview.
        if (request.ThroughStepId is null || steps.Any(step => step.Id == request.ThroughStepId))
        {
            foreach (var step in steps)
            {
                if (step.Enabled && MethodSpectrumReference.RequiresReference(step.Type, step.Parameters))
                {
                    var pin = MethodSpectrumReference.Read(step.Parameters);
                    if (pin is null)
                    {
                        references[step.Id] = step.Parameters.Keys.Any(MethodSpectrumReference.IsPinField)
                            ? ReferenceIssue("PreviewReferencePinInvalid", "The reference pin is incomplete or invalid. Select it again.")
                            : ReferenceIssue("PreviewReferenceRequired", "Choose a sealed reference spectrum for this step.");
                    }
                    else
                    {
                        pins[step.Id] = pin;
                        if (!cache.TryGetValue(pin, out var input))
                        {
                            input = cache.Count < 8
                                ? await ReadReferenceAsync(pin, measurement, services.GetService<IManagedSpectrumStorage>(),
                                    services.GetService<ISpSpectrumCodec>(), ct)
                                : ReferenceIssue("PreviewReferenceLimit", "A preview can use up to eight distinct reference artifacts.");
                            if (cache.Count < 8) cache.Add(pin, input);
                        }
                        references[step.Id] = input;
                    }
                }
                if (step.Id == request.ThroughStepId) break;
            }
        }
        var verifiedDatasetName = usesTransforms ? SpDSetNames.Spectrum : null;
        var result = hasPeakThresholdPair
            ? spectralFilterPreview.CalculateWithPeakThresholdPair(raw, steps, request.ThroughStepId, ct,
                xUnit, yUnit, references, verifiedDatasetName)
            : spectralFilterPreview.Calculate(raw, steps, request.ThroughStepId, ct, xUnit, yUnit, references, verifiedDatasetName);
        if (hasPeakThresholdPair)
        {
            context.Response.Headers[MethodPeakThresholdPair.HeaderName] = MethodPeakThresholdPair.VersionToken;
            context.Response.Headers.CacheControl = "no-store";
        }
        var used = result.ReferenceUses?.Select(use =>
        {
            var pin = pins[use.StepId];
            return new MethodProcessingReferenceEvidence(use.StepId, pin.AcquisitionId, pin.ArtifactId, pin.FormatId,
                pin.ContentSha256, use.DifferenceFactor);
        }).ToArray();

        return Results.Ok(new MethodProcessingPreviewResponse(request.AcquisitionId, artifact,
            xUnit, yUnit, raw, result.Output, result.RawOverlayCompatible, result.Issue, used, result.TransformOutput, result.PeakTable));
    }

    private static async Task<SpectralPreviewReferenceInput> ReadReferenceAsync(MethodSpectrumReference pin,
        IMeasurementAcquisitionService measurement, IManagedSpectrumStorage? storage, ISpSpectrumCodec? codec, CancellationToken ct,
        bool requireOwnedPrimary = false)
    {
        if (storage is null || codec is null)
            return ReferenceIssue("PreviewReferenceUnavailable", "Managed reference storage is unavailable.");
        var recorded = await measurement.GetAcquisitionAsync(pin.AcquisitionId, ct);
        if (recorded is null)
            return ReferenceIssue("PreviewReferenceUnavailable", "The pinned reference acquisition is unavailable.");
        if (recorded.ArtifactId != pin.ArtifactId)
            return ReferenceIssue("PreviewReferenceChanged", "The pinned acquisition no longer identifies this artifact.");
        if (recorded.State != AcquisitionState.Completed || recorded.CoverageState != SpectrumCoverageState.Full ||
            recorded.OperationId is null || recorded.ReceivedPointCount is < 2 or > ISpectralFilterPreview.MaxInputPoints)
            return ReferenceIssue("PreviewReferenceIncomplete", "The reference must be a complete saved spectrum of 2–20,000 points.");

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
                requireOwnedPrimary && (recorded.MethodSnapshot.ActionType != "PassiveScan" || unit != recorded.ResultUnit))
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

    private static SpectralPreviewReferenceInput ReferenceIssue(string code, string message) => new(null, new(code, message));

    private static IResult IncompleteSpectrum() =>
        Results.UnprocessableEntity(new ApiErrorResponse("PreviewSpectrumIncomplete",
            "Preview requires a complete, finite saved spectrum with no more than 20,000 points."));

    private static IResult TransformSourceUnavailable() =>
        Results.UnprocessableEntity(new ApiErrorResponse("PreviewTransformSourceUnavailable",
            "Choose a sealed native wavelength Spectrum from a completed scan in Absorbance or %T."));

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
