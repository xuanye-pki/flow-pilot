using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using Microsoft.AspNetCore.Mvc;

namespace FlowPilot.Server.Endpoints;

public static class AcquisitionEndpoints
{
    public static void MapAcquisitionApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapPost("/acquisitions", async (
            [FromBody] StartAcquisitionHttpRequest body,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetService<IMeasurementAcquisitionService>();
            if (service is null)
            {
                return Results.Problem(
                    title: "Persistence not configured",
                    detail: "PostgreSQL persistence is not configured for FlowPilot.Server.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var result = await service.StartAcquisitionAsync(
                new StartAcquisitionRequest(
                    IdempotencyKey: body.IdempotencyKey ?? Guid.NewGuid().ToString("N"),
                    InstrumentId: body.InstrumentId,
                    StartWavelengthNm: body.StartWavelengthNm,
                    EndWavelengthNm: body.EndWavelengthNm,
                    IntervalNm: body.IntervalNm,
                    ScanSpeedCode: body.ScanSpeedCode ?? 7u,
                    SampleLabel: body.SampleLabel),
                ct).ConfigureAwait(false);

            return result.Status switch
            {
                StartAcquisitionStatus.Accepted or StartAcquisitionStatus.IdempotentReplay =>
                    Results.Accepted($"/api/acquisitions/{result.Acquisition!.AcquisitionId:D}", result.Acquisition),
                StartAcquisitionStatus.InvalidParameters =>
                    Results.BadRequest(new ApiErrorResponse(result.Status.ToString(), result.ErrorMessage ?? "Invalid scan parameters.")),
                _ =>
                    Results.Conflict(new ApiErrorResponse(result.Status.ToString(), result.ErrorMessage ?? "Acquisition rejected.")),
            };
        });

        api.MapPost("/acquisitions/{id:guid}/stop", async (
            Guid id,
            [FromBody] StopAcquisitionHttpRequest? body,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetService<IMeasurementAcquisitionService>();
            if (service is null)
            {
                return Results.Problem(
                    title: "Persistence not configured",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var result = await service.StopAcquisitionAsync(id, body?.Reason, ct).ConfigureAwait(false);
            return result.Status switch
            {
                StopAcquisitionStatus.StopRequested => Results.Ok(new
                {
                    status = result.Status.ToString(),
                    detail = result.Detail,
                    acquisition = result.Acquisition,
                }),
                StopAcquisitionStatus.NotFound => Results.NotFound(new ApiErrorResponse("NotFound", result.Detail ?? "Acquisition not found.")),
                _ => Results.Conflict(new ApiErrorResponse(result.Status.ToString(), result.Detail ?? "Unable to stop acquisition.")),
            };
        });

        api.MapGet("/acquisitions", async (
            int? limit,
            int? offset,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetService<IMeasurementAcquisitionService>();
            if (service is null)
            {
                return Results.Problem(
                    title: "Persistence not configured",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var list = await service.ListAcquisitionsAsync(limit ?? 50, offset ?? 0, ct).ConfigureAwait(false);
            return Results.Ok(list);
        });

        api.MapGet("/acquisitions/{id:guid}", async (
            Guid id,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetService<IMeasurementAcquisitionService>();
            if (service is null)
            {
                return Results.Problem(
                    title: "Persistence not configured",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var acq = await service.GetAcquisitionAsync(id, ct).ConfigureAwait(false);
            return acq is null
                ? Results.NotFound(new ApiErrorResponse("NotFound", $"Acquisition '{id:D}' not found."))
                : Results.Ok(acq);
        });

        api.MapGet("/acquisitions/{id:guid}/spectrum", async (
            Guid id,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetService<IMeasurementAcquisitionService>();
            if (service is null)
            {
                return Results.Problem(
                    title: "Persistence not configured",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var spectrum = await service.GetSpectrumAsync(id, ct).ConfigureAwait(false);
            return spectrum is null
                ? Results.NotFound(new ApiErrorResponse("NotFound", $"Acquisition '{id:D}' not found."))
                : Results.Ok(spectrum);
        });

        async Task<IResult> DownloadArtifactAsync(Guid id, HttpContext httpContext, IServiceProvider sp, CancellationToken ct)
        {
            var service = sp.GetService<IMeasurementAcquisitionService>();
            if (service is null)
            {
                return Results.Problem(
                    title: "Persistence not configured",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var download = await service.GetArtifactDownloadAsync(id, ct).ConfigureAwait(false);
            if (download is null)
            {
                return Results.NotFound(new ApiErrorResponse("NotFound", $"Artifact for acquisition '{id:D}' is not available."));
            }

            httpContext.Response.Headers["X-Content-Sha256"] = download.ContentSha256;
            return Results.File(download.Content, "application/octet-stream", download.FileName);
        }

        api.MapGet("/acquisitions/{id:guid}/artifact", DownloadArtifactAsync);
        api.MapGet("/acquisitions/{id:guid}/sp", DownloadArtifactAsync);

        api.MapGet("/acquisitions/{id:guid}/artifact-info", async (
            Guid id,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetService<IMeasurementAcquisitionService>();
            var storage = sp.GetService<IManagedSpectrumStorage>();
            if (service is null || storage is null)
            {
                return Results.Problem(
                    title: "Persistence not configured",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var acq = await service.GetAcquisitionAsync(id, ct).ConfigureAwait(false);
            if (acq?.ArtifactId is null)
            {
                return Results.NotFound(new ApiErrorResponse("NotFound", $"Artifact for acquisition '{id:D}' is not available."));
            }

            var artifact = await storage.GetArtifactAsync(acq.ArtifactId.Value, ct).ConfigureAwait(false);
            if (artifact is null)
            {
                return Results.NotFound(new ApiErrorResponse("NotFound", $"Artifact '{acq.ArtifactId.Value:D}' not found."));
            }

            return Results.Ok(new ArtifactInfoHttpResponse(
                ArtifactId: artifact.ArtifactId,
                FormatId: artifact.FormatId,
                ContentSha256: artifact.ContentSha256,
                ByteLength: artifact.ByteLength,
                IsPartial: artifact.IsPartial,
                PointCount: artifact.PointCount,
                FileName: $"{artifact.ArtifactId:D}.sp",
                DownloadUrl: $"/api/acquisitions/{id:D}/sp",
                CreatedAtUtc: artifact.CreatedAtUtc));
        });

        api.MapGet("/system/status", async (
            string? instrumentId,
            RuntimeGateState processGate,
            IDeviceHostGateway deviceHostGateway,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var runtimeService = sp.GetService<IInstrumentRuntimeService>();
            var options = sp.GetService<InstrumentsPersistenceOptions>();
            var targetInstrumentId = string.IsNullOrWhiteSpace(instrumentId)
                ? options?.DefaultInstrumentId ?? "inst-phoenix-1"
                : instrumentId.Trim();

            var runtime = runtimeService is not null
                ? await runtimeService.GetRuntimeAsync(targetInstrumentId, ct).ConfigureAwait(false)
                : null;
            var hostSession = deviceHostGateway.GetSessionSnapshot();
            var procGate = processGate.GetSnapshot();

            var canAccept = procGate.CanAcceptNewWork &&
                            hostSession.CanAcceptNewOrdinaryWork &&
                            (runtime?.CanAcceptNewWork ?? false);

            return Results.Ok(new SystemStatusHttpResponse(
                InstrumentId: targetInstrumentId,
                CanAcceptNewWork: canAccept,
                ProcessGate: procGate,
                DeviceHostSession: hostSession,
                InstrumentRuntime: runtime));
        });

        api.MapPost("/system/confirm-recovery", async (
            [FromBody] ConfirmRecoveryHttpRequest body,
            RuntimeGateState processGate,
            IDeviceHostGateway deviceHostGateway,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.OperatorName) ||
                string.IsNullOrWhiteSpace(body.Reason) ||
                body.ExpectedRuntimeVersion < 1)
            {
                return Results.BadRequest(new ApiErrorResponse(
                    "InvalidConfirmation",
                    "OperatorName, Reason, and ExpectedRuntimeVersion (>= 1) are required."));
            }

            var runtimeService = sp.GetService<IInstrumentRuntimeService>();
            var options = sp.GetService<InstrumentsPersistenceOptions>();
            if (runtimeService is null)
            {
                return Results.Problem(
                    title: "Persistence not configured",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var targetInstrumentId = string.IsNullOrWhiteSpace(body.InstrumentId)
                ? options?.DefaultInstrumentId ?? "inst-phoenix-1"
                : body.InstrumentId.Trim();

            var result = await runtimeService.TryApplyTechnicalConfirmationAsync(
                new TechnicalConfirmationRequest(
                    targetInstrumentId,
                    body.OperatorName.Trim(),
                    body.Reason.Trim(),
                    body.ExpectedRuntimeVersion),
                ct).ConfigureAwait(false);

            if (result.Status != TechnicalConfirmationStatus.Confirmed)
            {
                return Results.Conflict(new ApiErrorResponse(
                    result.Status.ToString(),
                    result.DiagnosticMessage ?? "Technical confirmation rejected."));
            }

            processGate.ApplyOperatorConfirmation(body.OperatorName.Trim(), body.Reason.Trim());
            deviceHostGateway.MarkReconciliationCompleted();
            deviceHostGateway.ConfirmRecoveryAndReopenAcceptance(body.OperatorName.Trim(), body.Reason.Trim());

            var publisher = sp.GetService<IAcquisitionEventPublisher>();
            if (publisher is not null && result.Runtime is not null)
            {
                await publisher.PublishSystemStatusChangedAsync(
                    result.Runtime.InstrumentId,
                    result.Runtime.GateState,
                    result.Runtime.GateReason,
                    ct).ConfigureAwait(false);
            }

            return Results.Ok(new
            {
                confirmationId = result.ConfirmationId,
                status = result.Status.ToString(),
                runtime = result.Runtime,
            });
        });
    }

    internal sealed record StartAcquisitionHttpRequest(
        string? IdempotencyKey,
        string? InstrumentId,
        double StartWavelengthNm,
        double EndWavelengthNm,
        double IntervalNm,
        uint? ScanSpeedCode,
        string? SampleLabel);

    internal sealed record StopAcquisitionHttpRequest(string? Reason);

    internal sealed record ConfirmRecoveryHttpRequest(
        string? InstrumentId,
        string OperatorName,
        string Reason,
        long ExpectedRuntimeVersion);

    internal sealed record ApiErrorResponse(string Code, string Message);

    internal sealed record SystemStatusHttpResponse(
        string InstrumentId,
        bool CanAcceptNewWork,
        RuntimeGateSnapshot ProcessGate,
        DeviceHostSessionSnapshot DeviceHostSession,
        InstrumentRuntimeSnapshot? InstrumentRuntime);

    internal sealed record ArtifactInfoHttpResponse(
        Guid ArtifactId,
        string FormatId,
        string ContentSha256,
        long ByteLength,
        bool IsPartial,
        int PointCount,
        string FileName,
        string DownloadUrl,
        DateTimeOffset CreatedAtUtc);
}
