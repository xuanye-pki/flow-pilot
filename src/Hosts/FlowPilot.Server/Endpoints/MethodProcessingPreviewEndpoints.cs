using System.Text.Json.Serialization;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificProcessing.Contracts;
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
        MethodProcessingPreviewRequest request, IServiceProvider services, CancellationToken ct)
    {
        if (request.AcquisitionId == Guid.Empty || request.Steps is null || request.Steps.Count is 0 or > 64 ||
            request.Steps.Any(step => step?.Type is null || step.Type.Length is 0 or > 32 ||
                step.DependsOn is null || step.DependsOn.Count > 64 || step.Parameters is null || step.Parameters.Count > 8 ||
                step.Parameters.Any(pair => pair.Key.Length > 32 || pair.Value is null || pair.Value.Length > 100)))
            return Results.BadRequest(new ApiErrorResponse("PreviewRequestInvalid", "Select a recorded spectrum and a valid processing chain."));

        // Reuse the recorded spectrum read boundary of GET /api/acquisitions/{id}/spectrum.
        var measurement = services.GetRequiredService<IMeasurementAcquisitionService>();
        var recorded = await measurement.GetAcquisitionAsync(request.AcquisitionId, ct);
        if (recorded is null)
            return Results.NotFound(new ApiErrorResponse("PreviewSpectrumNotFound", "The recorded spectrum was not found."));
        if (recorded.State != AcquisitionState.Completed || recorded.CoverageState != SpectrumCoverageState.Full ||
            recorded.ArtifactId is not { } artifact || recorded.ReceivedPointCount is 0 or > SpectralFilterPreview.MaxInputPoints)
            return IncompleteSpectrum();

        // Check the persisted metadata before decoding potentially large spectrum bytes. The
        // spectrum reader verifies artifact integrity; this second bound covers inconsistent metadata.
        var spectrum = await measurement.GetSpectrumAsync(request.AcquisitionId, ct);
        if (spectrum is null || spectrum.IsPartial || spectrum.ArtifactId != artifact ||
            spectrum.PointCount != recorded.ReceivedPointCount || spectrum.PointCount != spectrum.Points.Count ||
            spectrum.Points.Any(point => !double.IsFinite(point.WavelengthNm)))
            return IncompleteSpectrum();

        var raw = spectrum.Points.Select(point => new SpectralPreviewPoint(point.WavelengthNm,
            double.IsFinite(point.SignalValue) ? point.SignalValue : null)).ToArray();
        var steps = request.Steps.Select(step => new SpectralPreviewStep(step.Id, step.Type, step.Enabled,
            step.DependsOn, step.Parameters)).ToArray();
        var result = SpectralFilterPreview.Calculate(raw, steps, request.ThroughStepId, ct);

        return Results.Ok(new MethodProcessingPreviewResponse(request.AcquisitionId, artifact,
            spectrum.XUnit, spectrum.YUnit, raw, result.Output, result.RawOverlayCompatible, result.Issue));
    }

    private static IResult IncompleteSpectrum() =>
        Results.UnprocessableEntity(new ApiErrorResponse("PreviewSpectrumIncomplete",
            "Preview requires a complete, finite saved spectrum with no more than 20,000 points."));

    internal sealed record MethodProcessingPreviewRequest(
        [property: JsonRequired] Guid AcquisitionId,
        [property: JsonRequired] IReadOnlyList<MethodProcessingStep> Steps,
        Guid? ThroughStepId = null);

    internal sealed record MethodProcessingPreviewResponse(
        Guid AcquisitionId, Guid ArtifactId, string XUnit, string YUnit,
        IReadOnlyList<SpectralPreviewPoint> Raw, IReadOnlyList<SpectralPreviewPoint>? Output,
        bool RawOverlayCompatible, SpectralPreviewIssue? Issue);
}
