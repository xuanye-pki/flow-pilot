using System.Text.Json.Serialization;
using FlowPilot.Modules.Methods.Contracts;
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
        [FromServices] IRecordedSpectrumPreview preview,
        [FromServices] IRecordedSpectrumPreviewSource source,
        CancellationToken ct)
    {
        var steps = request.Steps is null
            ? null!
            : request.Steps.Select(step => step is null
                ? null!
                : new SpectralPreviewStep(step.Id, step.Type, step.Enabled, step.DependsOn, step.Parameters)).ToArray();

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
