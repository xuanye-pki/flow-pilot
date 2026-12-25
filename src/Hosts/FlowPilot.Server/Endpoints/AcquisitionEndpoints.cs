using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Server.Hubs;
using Microsoft.AspNetCore.Mvc;

namespace FlowPilot.Server.Endpoints;

public static class AcquisitionEndpoints
{
    internal const string MultiSampleAcquisitionNotSupportedCode = "MultiSampleAcquisitionNotSupported";
    private const string RecoveryConfirmationRequiredMessage = "存在待人工核对确认的操作，请先前往「状态与恢复」完成确认。";
    private const string ServerGateClosedMessage = "服务端采集准入闸门未打开。";

    private static IResult PersistenceNotConfiguredResult() =>
        Results.Problem(
            title: "Persistence not configured",
            detail: "PostgreSQL persistence is not configured for FlowPilot.Server.",
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static ValueTask<object?> RequireServiceFilter<TService>(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
        where TService : class
    {
        if (context.HttpContext.RequestServices.GetService<TService>() is null)
        {
            return ValueTask.FromResult<object?>(PersistenceNotConfiguredResult());
        }

        return next(context);
    }

    public static void MapAcquisitionApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");
        var acquisitions = api.MapGroup("/acquisitions")
            .AddEndpointFilter(RequireServiceFilter<IMeasurementAcquisitionService>);

        acquisitions.MapPost(string.Empty, async (
            [FromBody] StartAcquisitionHttpRequest body,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            if (sp.GetService<IWorkstationInstrumentService>() is { } workstation)
            {
                return await workstation.WithSelectionAsync<IResult>(selection =>
                    selection.ActiveInstrumentId is null || selection.ActiveInstrumentId != body.InstrumentId
                        ? Task.FromResult<IResult>(Results.Conflict(TargetChanged()))
                        : StartAcquisitionAsync(body, sp, ct), ct);
            }

            return await StartAcquisitionAsync(body, sp, ct);
        })
        .WithName("StartAcquisition")
        .Produces<AcquisitionRecord>(StatusCodes.Status202Accepted)
        .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        static async Task<IResult> StartAcquisitionAsync(
            StartAcquisitionHttpRequest body, IServiceProvider sp, CancellationToken ct)
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var normalizedIdempotencyKey = string.IsNullOrWhiteSpace(body.IdempotencyKey)
                ? null
                : body.IdempotencyKey.Trim();

            var existingByKey = normalizedIdempotencyKey is not null
                ? await service.GetAcquisitionByIdempotencyKeyAsync(normalizedIdempotencyKey, ct).ConfigureAwait(false)
                : null;

            if (existingByKey is null &&
                body.MethodRevisionId is { } methodRevisionId &&
                methodRevisionId != Guid.Empty)
            {
                var methods = sp.GetService<IMethodQueries>();
                var capabilities = sp.GetService<IMethodCapabilities>();
                var validator = sp.GetService<IMethodValidation>();
                if (methods is not null && capabilities is not null && validator is not null)
                {
                    var revision = await methods.GetRevisionAsync(methodRevisionId, ct).ConfigureAwait(false);
                    if (revision is not null)
                    {
                        var check = await EvaluateMethodRevisionCheckAsync(
                            revision,
                            body.InstrumentId,
                            methods,
                            capabilities,
                            validator,
                            sp,
                            ct).ConfigureAwait(false);
                        if (!check.IsCompatible)
                        {
                            var multiSampleIssue = check.CompatibilityIssues.FirstOrDefault(
                                i => i.Code == MultiSampleAcquisitionNotSupportedCode);
                            var onlyMultiSample = multiSampleIssue is not null &&
                                check.CompatibilityIssues.All(i => i.Code == MultiSampleAcquisitionNotSupportedCode);
                            var errorCode = onlyMultiSample ? MultiSampleAcquisitionNotSupportedCode : "MethodIncompatible";
                            var reason = (onlyMultiSample
                                ? multiSampleIssue!.Message
                                : check.CompatibilityIssues.FirstOrDefault()?.Message)
                                ?? "所选方法修订与当前仪器或配置不兼容。";
                            return Results.BadRequest(new ApiErrorResponse(errorCode, reason));
                        }

                        // The process gate can close before the DeviceHost and persisted instrument checks reflect it.
                        if (sp.GetService<RuntimeGateState>()?.GetSnapshot() is { CanAcceptNewWork: false } processGate)
                        {
                            var reason = processGate.CommunicationGateReason ?? (processGate.RequiresOperatorConfirmation
                                ? RecoveryConfirmationRequiredMessage
                                : ServerGateClosedMessage);
                            return Results.Conflict(new ApiErrorResponse(nameof(StartAcquisitionStatus.GateClosed), reason));
                        }
                    }
                }
            }

            var result = await service.StartAcquisitionAsync(
                new StartAcquisitionRequest(
                    IdempotencyKey: normalizedIdempotencyKey ?? Guid.NewGuid().ToString("N"),
                    InstrumentId: body.InstrumentId,
                    StartWavelengthNm: body.StartWavelengthNm,
                    EndWavelengthNm: body.EndWavelengthNm,
                    IntervalNm: body.IntervalNm,
                    ScanSpeedCode: body.ScanSpeedCode ?? 7u,
                    SampleLabel: body.SampleLabel,
                    MethodRevisionId: body.MethodRevisionId),
                ct).ConfigureAwait(false);

            return result.Status switch
            {
                StartAcquisitionStatus.Accepted or StartAcquisitionStatus.IdempotentReplay =>
                    Results.Accepted($"/api/acquisitions/{result.Acquisition!.AcquisitionId:D}", result.Acquisition),
                StartAcquisitionStatus.InvalidParameters or StartAcquisitionStatus.MethodRevisionNotPublished =>
                    Results.BadRequest(new ApiErrorResponse(result.Status.ToString(), result.ErrorMessage ?? "Invalid scan parameters.")),
                StartAcquisitionStatus.MethodRevisionNotFound =>
                    Results.NotFound(new ApiErrorResponse(result.Status.ToString(), result.ErrorMessage ?? "Method revision not found.")),
                _ =>
                    Results.Conflict(new ApiErrorResponse(result.Status.ToString(), result.ErrorMessage ?? "Acquisition rejected.")),
            };
        }

        acquisitions.MapPost("/{id:guid}/stop", async (
            Guid id,
            [FromBody] StopAcquisitionHttpRequest? body,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var result = await service.StopAcquisitionAsync(id, body?.Reason, ct).ConfigureAwait(false);
            return result.Status switch
            {
                StopAcquisitionStatus.StopRequested => Results.Ok(new StopAcquisitionHttpResponse(
                    Status: result.Status.ToString(),
                    Detail: result.Detail,
                    Acquisition: result.Acquisition)),
                StopAcquisitionStatus.NotFound => Results.NotFound(new ApiErrorResponse("NotFound", result.Detail ?? "Acquisition not found.")),
                _ => Results.Conflict(new ApiErrorResponse(result.Status.ToString(), result.Detail ?? "Unable to stop acquisition.")),
            };
        })
        .WithName("StopAcquisition")
        .Produces<StopAcquisitionHttpResponse>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/method-check", async (
            [Required] Guid methodRevisionId,
            string? instrumentId,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var methods = sp.GetService<IMethodQueries>();
            var capabilities = sp.GetService<IMethodCapabilities>();
            var validator = sp.GetService<IMethodValidation>();
            if (methods is null || capabilities is null || validator is null)
            {
                return PersistenceNotConfiguredResult();
            }

            if (methodRevisionId == Guid.Empty)
            {
                return Results.NotFound(new ApiErrorResponse("MethodRevisionNotFound", "未找到已发布的方法修订。"));
            }

            var revision = await methods.GetRevisionAsync(methodRevisionId, ct).ConfigureAwait(false);
            if (revision is null)
            {
                var draft = await methods.GetMethodAsync(methodRevisionId, ct).ConfigureAwait(false);
                return draft is not null
                    ? Results.BadRequest(new ApiErrorResponse("MethodRevisionNotPublished", "指定标识对应尚未发布的方法草稿，仅已发布修订可用于独立测量核对。"))
                    : Results.NotFound(new ApiErrorResponse("MethodRevisionNotFound", "未找到已发布的方法修订。"));
            }

            var response = await EvaluateMethodRevisionCheckAsync(revision, instrumentId, methods, capabilities, validator, sp, ct).ConfigureAwait(false);
            return Results.Ok(response);
        })
        .WithName("CheckMethodRevisionForAcquisition")
        .Produces<AcquisitionMethodCheckHttpResponse>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet(string.Empty, async (
            int? limit,
            int? offset,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var list = await service.ListAcquisitionsAsync(limit ?? 50, offset ?? 0, ct).ConfigureAwait(false);
            return Results.Ok(list);
        })
        .WithName("ListAcquisitions")
        .Produces<AcquisitionListResult>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/by-idempotency-key", async (
            string? idempotencyKey,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(idempotencyKey))
            {
                return Results.BadRequest(new ApiErrorResponse(
                    "InvalidIdempotencyKey",
                    "IdempotencyKey query parameter is required."));
            }

            var normalizedKey = idempotencyKey.Trim();
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var acq = await service.GetAcquisitionByIdempotencyKeyAsync(normalizedKey, ct).ConfigureAwait(false);
            return acq is null
                ? Results.NotFound(new ApiErrorResponse("NotFound", $"No acquisition found for idempotency key '{normalizedKey}'."))
                : Results.Ok(acq);
        })
        .WithName("GetAcquisitionByIdempotencyKey")
        .Produces<AcquisitionRecord>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/{id:guid}", async (
            Guid id,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var acq = await service.GetAcquisitionAsync(id, ct).ConfigureAwait(false);
            return acq is null
                ? Results.NotFound(new ApiErrorResponse("NotFound", $"Acquisition '{id:D}' not found."))
                : Results.Ok(acq);
        })
        .WithName("GetAcquisition")
        .Produces<AcquisitionRecord>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/{id:guid}/spectrum", async (
            Guid id,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var spectrum = await service.GetSpectrumAsync(id, ct).ConfigureAwait(false);
            if (spectrum is null)
            {
                return Results.NotFound(new ApiErrorResponse("NotFound", $"Acquisition '{id:D}' not found."));
            }

            var jsonPoints = new SpectrumPointJsonDto[spectrum.Points.Count];
            for (var i = 0; i < spectrum.Points.Count; i++)
            {
                var pt = spectrum.Points[i];
                jsonPoints[i] = new SpectrumPointJsonDto(
                    pt.WavelengthNm,
                    double.IsFinite(pt.SignalValue) ? pt.SignalValue : null);
            }

            return Results.Ok(new AcquisitionSpectrumHttpResponse(
                spectrum.AcquisitionId,
                spectrum.ArtifactId,
                spectrum.IsPartial,
                spectrum.PointCount,
                spectrum.XUnit,
                spectrum.YUnit,
                jsonPoints));
        })
        .WithName("GetAcquisitionSpectrum")
        .Produces<AcquisitionSpectrumHttpResponse>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        async Task<IResult> DownloadArtifactAsync(Guid id, HttpContext httpContext, IServiceProvider sp, CancellationToken ct)
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var download = await service.GetArtifactDownloadAsync(id, ct).ConfigureAwait(false);
            if (download is null)
            {
                return Results.NotFound(new ApiErrorResponse("NotFound", $"Artifact for acquisition '{id:D}' is not available."));
            }

            httpContext.Response.Headers["X-Content-Sha256"] = download.ContentSha256;
            return Results.File(download.Content, "application/octet-stream", download.FileName);
        }

        acquisitions.MapGet("/{id:guid}/sp", DownloadArtifactAsync)
            .WithName("DownloadAcquisitionArtifact")
            .Produces<byte[]>(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        acquisitions.MapGet("/{id:guid}/artifact-info", async (
            Guid id,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var service = sp.GetRequiredService<IMeasurementAcquisitionService>();
            var storage = sp.GetService<IManagedSpectrumStorage>();
            if (storage is null)
            {
                return PersistenceNotConfiguredResult();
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
        })
        .WithName("GetAcquisitionArtifactInfo")
        .Produces<ArtifactInfoHttpResponse>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("/system/status", async (
            string? instrumentId,
            [FromServices] RuntimeGateState processGate,
            [FromServices] IDeviceHostGateway deviceHostGateway,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            var runtimeService = sp.GetService<IInstrumentRuntimeService>();
            var options = sp.GetService<InstrumentsPersistenceOptions>();
            var workstation = sp.GetService<IWorkstationInstrumentService>();
            var selection = workstation?.Selection;
            var targetInstrumentId = workstation is not null
                ? selection?.ActiveInstrumentId ?? string.Empty
                : string.IsNullOrWhiteSpace(instrumentId)
                ? options?.DefaultInstrumentId ?? "inst-phoenix-1"
                : instrumentId.Trim();
            var currentInstrument = selection?.ActiveInstrumentId is { } activeId
                ? await sp.GetRequiredService<IInstrumentRegistrationService>().FindAsync(activeId, ct)
                : null;

            InstrumentRuntimeSnapshot? runtime = null;
            IReadOnlyList<InstrumentOperationRecord> pendingOps = [];
            TechnicalConfirmationSummary? latestConfirm = null;

            if (runtimeService is not null && targetInstrumentId.Length > 0)
            {
                runtime = await runtimeService.GetRuntimeAsync(targetInstrumentId, ct).ConfigureAwait(false);
                if (runtime is not null)
                {
                    pendingOps = await runtimeService.GetPendingConfirmationOperationsAsync(targetInstrumentId, ct).ConfigureAwait(false);
                    latestConfirm = await runtimeService.GetLatestConfirmationAsync(targetInstrumentId, ct).ConfigureAwait(false);
                }
            }

            var hostSession = deviceHostGateway.GetSessionSnapshot();
            var procGate = processGate.GetSnapshot();

            var scientificDataPort = sp.GetService<IAcquisitionScientificDataPort>();
            var publicationReadiness = scientificDataPort is null
                ? new ArtifactPublicationReadiness(IsReady: true)
                : await scientificDataPort.GetArtifactPublicationReadinessAsync(ct).ConfigureAwait(false);

            var targetVerified = workstation is null ||
                targetInstrumentId.Length > 0 && hostSession.SelectedInstrumentId == targetInstrumentId;
            var serverPermitOpen = targetVerified && publicationReadiness.IsReady &&
                procGate.CanAcceptNewWork &&
                hostSession.CanAcceptNewOrdinaryWork &&
                (runtime?.CanAcceptNewWork ?? false);
            var requiresConfirmation = (runtime?.RequiresOperatorConfirmation ?? false) || procGate.RequiresOperatorConfirmation;
            var hasUnknownOp = runtime?.HasUnknownOperation ?? false;
            var dualStreamConnected = hostSession.ControlStreamConnected && hostSession.SpectrumStreamConnected;
            var canSubmitConfirmation = targetVerified &&
                (runtime?.CanSubmitConfirmation(hostSession, procGate.RequiresOperatorConfirmation) ?? false);

            var latestConfirmDto = latestConfirm is not null
                ? new LatestConfirmationHttpDto(
                    latestConfirm.ConfirmationId,
                    latestConfirm.OperatorName,
                    latestConfirm.Reason,
                    latestConfirm.ResultingRuntimeVersion,
                    latestConfirm.ConfirmedAtUtc)
                : null;

            IReadOnlyDictionary<Guid, AcquisitionRecord> acqsByOpId = new Dictionary<Guid, AcquisitionRecord>();
            var acqService = sp.GetService<IMeasurementAcquisitionService>();
            if (acqService is not null && pendingOps.Count > 0)
            {
                acqsByOpId = await acqService.GetAcquisitionsByOperationIdsAsync(
                    pendingOps.Select(op => op.OperationId).ToArray(),
                    ct).ConfigureAwait(false);
            }

            var pendingOpDtos = pendingOps
                .Select(op =>
                {
                    acqsByOpId.TryGetValue(op.OperationId, out var acq);
                    return new PendingConfirmationOperationHttpDto(
                        op.OperationId,
                        op.DeviceCommandId,
                        op.ActionType,
                        op.AuthorityEpoch,
                        op.HostGeneration,
                        op.ConnectionGeneration,
                        op.State.ToString(),
                        op.StatusDetail,
                        op.UpdatedAtUtc,
                        acq?.AcquisitionId,
                        acq?.SampleLabel,
                        acq?.CoverageState.ToString(),
                        acq?.ReceivedPointCount,
                        acq?.ExpectedPointCount);
                })
                .ToArray();

            var serverPermit = new ServerPermitHttpResponse(
                CanAcceptNewWork: serverPermitOpen,
                // A missing runtime snapshot (e.g. no instrument selected) is not missing persistence.
                PersistenceConfigured: runtimeService is not null,
                GateState: !publicationReadiness.IsReady
                    ? "BlockedStoragePublication"
                    : runtime?.GateState ?? (runtimeService is null ? "PersistenceNotConfigured" : "Unavailable"),
                GateReason: publicationReadiness.IsReady
                    ? runtime?.GateReason ?? procGate.CommunicationGateReason
                    : publicationReadiness.Reason,
                IsStartupReconciled: procGate.IsStartupReconciled,
                IsCommunicationHealthy: procGate.IsCommunicationHealthy,
                RequiresOperatorConfirmation: requiresConfirmation,
                HasUnknownOperation: hasUnknownOp,
                AuthorityEpoch: runtime?.AuthorityEpoch ?? 0,
                RuntimeVersion: runtime?.Version,
                ActiveOperationId: runtime?.ActiveOperationId?.ToString("D"),
                CanSubmitConfirmation: canSubmitConfirmation,
                PendingConfirmationOperations: pendingOpDtos,
                LatestConfirmation: latestConfirmDto);

            var hostCanExecute = targetVerified && dualStreamConnected && hostSession.CanExecuteNewScan;
            var confirmationSyncPending = runtime?.GateState == InstrumentGateStates.BlockedReconciling &&
                !runtime.RequiresOperatorConfirmation && latestConfirm?.ResultingRuntimeVersion == runtime.Version;
            var blockingReasonDtos = (hostSession.BlockingReasons ?? [])
                .Select(r => confirmationSyncPending && r.Code is
                    (HostBlockingReasonCode.UnconfirmedUnknownOperation or HostBlockingReasonCode.RecoveryConfirmationRequired)
                        ? new HostBlockingReasonHttpDto(
                            HostStatusCodeFormatter.ToWireCode(HostBlockingReasonCode.ConfirmationSyncPending),
                            "The recovery confirmation is saved and is awaiting DeviceHost synchronization.",
                            "Keep both DeviceHost streams connected while recovery verification completes.")
                        : new HostBlockingReasonHttpDto(HostStatusCodeFormatter.ToWireCode(r.Code), r.Summary, r.NextStep))
                .Distinct()
                .ToArray();

            var deviceHostReadiness = new DeviceHostReadinessHttpResponse(
                DeviceHostId: hostSession.DeviceHostId,
                HostSessionId: hostSession.HostSessionId,
                HostGeneration: hostSession.HostGeneration,
                ConnectionSessionId: hostSession.ConnectionSessionId,
                ConnectionGeneration: hostSession.ConnectionGeneration,
                AccessGeneration: hostSession.AccessGeneration,
                AccessSessionId: hostSession.AccessSessionId,
                AuthorityEpoch: hostSession.AuthorityEpoch,
                ControlStreamConnected: hostSession.ControlStreamConnected,
                SpectrumStreamConnected: hostSession.SpectrumStreamConnected,
                ControlConnectionId: hostSession.ControlConnectionId,
                SpectrumConnectionId: hostSession.SpectrumConnectionId,
                InstrumentLinkState: HostStatusCodeFormatter.ToWireCode(hostSession.InstrumentLinkState),
                InstrumentState: hostSession.InstrumentState,
                InstrumentErrorCode: hostSession.InstrumentErrorCode,
                HardwareIdentity: hostSession.HardwareIdentity,
                CanExecuteNewScan: hostCanExecute,
                PendingSpoolChunks: hostSession.PendingSpoolChunks,
                ActiveOperationId: hostSession.ActiveOperationId,
                BlockingReasons: blockingReasonDtos);

            var canAccept = serverPermit.CanAcceptNewWork && deviceHostReadiness.CanExecuteNewScan;
            var telemetry = targetVerified ? InstrumentTelemetryMapper.Map(hostSession) : null;

            return Results.Ok(new SystemStatusHttpResponse(
                InstrumentId: targetInstrumentId,
                CanAcceptNewWork: canAccept,
                ServerPermit: serverPermit,
                DeviceHostReadiness: deviceHostReadiness,
                InstrumentSelection: selection,
                CurrentInstrument: currentInstrument is { SerialNumber: { } serialNumber } ?
                    new CurrentInstrumentHttpResponse(currentInstrument.DisplayName, serialNumber) : null,
                Telemetry: telemetry));
        })
        .WithName("GetSystemStatus")
        .Produces<SystemStatusHttpResponse>(StatusCodes.Status200OK);

        api.MapPost("/system/confirm-recovery", async (
            [FromBody] ConfirmRecoveryHttpRequest body,
            [FromServices] RuntimeGateState processGate,
            [FromServices] IDeviceHostGateway deviceHostGateway,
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

            if (body.ConfirmedOperationIds is { Count: > 0 } && body.ConfirmedOperationIds.Any(id => id == Guid.Empty))
            {
                return Results.BadRequest(new ApiErrorResponse(
                    "InvalidConfirmation",
                    "ConfirmedOperationIds must not contain empty GUIDs."));
            }

            var runtimeService = sp.GetService<IInstrumentRuntimeService>();
            var options = sp.GetService<InstrumentsPersistenceOptions>();
            if (runtimeService is null)
            {
                return PersistenceNotConfiguredResult();
            }

            var hostSession = deviceHostGateway.GetSessionSnapshot();
            if (!hostSession.ControlStreamConnected || !hostSession.SpectrumStreamConnected)
            {
                return Results.Conflict(new ApiErrorResponse(
                    TechnicalConfirmationStatus.BlockedByCommunicationDown.ToString(),
                    "DeviceHost communication is currently down; reconnect and reconcile before confirming."));
            }

            if (hostSession.RequiresReconciliation)
            {
                return Results.Conflict(new ApiErrorResponse(
                    TechnicalConfirmationStatus.BlockedByReconciling.ToString(),
                    "Reconciliation is still in progress; wait until reconciliation completes before confirming."));
            }

            var liveHostState = await deviceHostGateway.QueryHostSessionStateAsync(ct).ConfigureAwait(false);
            var verifiedSession = deviceHostGateway.GetSessionSnapshot();
            if (!liveHostState.Reachable || !hostSession.IsSameRecoverySession(verifiedSession))
            {
                return Results.Conflict(new ApiErrorResponse(
                    TechnicalConfirmationStatus.BlockedByCommunicationDown.ToString(),
                    liveHostState.Detail ?? "DeviceHost is unreachable; cannot verify reconciliation status."));
            }

            if (verifiedSession.RequiresReconciliation || liveHostState.PendingSpoolChunks > 0 ||
                !string.IsNullOrWhiteSpace(liveHostState.ActiveOperationId) ||
                liveHostState.BlockingReasons?.Any(r => !r.AllowsRecoveryConfirmation) == true)
            {
                return Results.Conflict(new ApiErrorResponse(
                    TechnicalConfirmationStatus.BlockedByReconciling.ToString(),
                    $"DeviceHost still has {liveHostState.PendingSpoolChunks} un-ACKed spool chunk(s) or an active operation pending reconciliation."));
            }

            if (liveHostState.InstrumentLinkState != InstrumentLinkState.Connected ||
                !string.Equals(liveHostState.InstrumentState, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Conflict(new ApiErrorResponse(
                    "InstrumentNotConnectedOrIdle",
                    $"PreSecurityTechnicalConfirmation requires InstrumentLinkState=CONNECTED and InstrumentState=Idle (actual: {HostStatusCodeFormatter.ToWireCode(liveHostState.InstrumentLinkState)} / {liveHostState.InstrumentState})."));
            }

            var targetInstrumentId = string.IsNullOrWhiteSpace(body.InstrumentId)
                ? options?.DefaultInstrumentId ?? "inst-phoenix-1"
                : body.InstrumentId.Trim();
            if (sp.GetService<IWorkstationInstrumentService>() is { } workstation &&
                (workstation.Selection.ActiveInstrumentId != targetInstrumentId ||
                 verifiedSession.SelectedInstrumentId != targetInstrumentId))
            {
                return Results.Conflict(TargetChanged());
            }

            var result = await runtimeService.TryApplyTechnicalConfirmationAsync(
                new TechnicalConfirmationRequest(
                    targetInstrumentId,
                    body.OperatorName.Trim(),
                    body.Reason.Trim(),
                    body.ExpectedRuntimeVersion,
                    body.ConfirmedOperationIds ?? []),
                ct).ConfigureAwait(false);

            if (result.Status != TechnicalConfirmationStatus.Confirmed)
            {
                return Results.Conflict(new ApiErrorResponse(
                    result.Status.ToString(),
                    result.DiagnosticMessage ?? "Technical confirmation rejected."));
            }

            processGate.ApplyOperatorConfirmation(body.OperatorName.Trim(), body.Reason.Trim());
            var dispatcher = sp.GetService<ISignalDispatcher>();
            if (dispatcher is not null)
            {
                await dispatcher.SignalWorkAvailableAsync("recovery-confirmation-saved").ConfigureAwait(false);
            }

            var publisher = sp.GetService<IAcquisitionEventPublisher>();
            if (publisher is not null && result.Runtime is not null)
            {
                await publisher.PublishSystemStatusChangedAsync(
                    result.Runtime.InstrumentId,
                    result.Runtime.GateState,
                    result.Runtime.GateReason,
                    ct).ConfigureAwait(false);
            }

            return Results.Ok(new ConfirmRecoveryHttpResponse(
                ConfirmationId: result.ConfirmationId,
                Status: result.Status.ToString(),
                Runtime: result.Runtime,
                ConfirmedOperationIds: result.ConfirmedOperationIds ?? [],
                ConfirmedAtUtc: result.ConfirmedAtUtc));
        })
        .WithName("ConfirmRecovery")
        .Produces<ConfirmRecoveryHttpResponse>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapPost("/system/rebuild-instrument-session", async (
            HttpContext httpContext,
            [FromServices] IDeviceHostGateway deviceHostGateway,
            IServiceProvider sp,
            CancellationToken ct) =>
        {
            RebuildInstrumentSessionHttpRequest? body = null;
            if (httpContext.Request.ContentLength is > 0 || httpContext.Request.Headers.TransferEncoding.Count > 0)
            {
                try
                {
                    body = await httpContext.Request.ReadFromJsonAsync<RebuildInstrumentSessionHttpRequest>(ct).ConfigureAwait(false);
                }
                catch (JsonException)
                {
                    return Results.BadRequest(new ApiErrorResponse("InvalidRequest", "Invalid JSON payload."));
                }
            }

            var options = sp.GetService<InstrumentsPersistenceOptions>();
            var targetInstrumentId = string.IsNullOrWhiteSpace(body?.InstrumentId)
                ? options?.DefaultInstrumentId ?? "inst-phoenix-1"
                : body.InstrumentId.Trim();

            var hostSession = deviceHostGateway.GetSessionSnapshot();
            if (sp.GetService<IWorkstationInstrumentService>() is { } workstation &&
                (workstation.Selection.ActiveInstrumentId != targetInstrumentId ||
                 hostSession.SelectedInstrumentId != targetInstrumentId))
            {
                return Results.Conflict(TargetChanged());
            }
            if (!hostSession.ControlStreamConnected)
            {
                return Results.Conflict(new ApiErrorResponse(
                    "DeviceHostDisconnected",
                    "DeviceHost ControlStream is not connected; cannot rebuild instrument session."));
            }

            if (!string.IsNullOrWhiteSpace(hostSession.ActiveOperationId))
            {
                return Results.Conflict(new ApiErrorResponse(
                    "ActiveOperationInProgress",
                    $"Cannot rebuild instrument session while operation '{hostSession.ActiveOperationId}' is active."));
            }

            var liveHostState = await deviceHostGateway.QueryHostSessionStateAsync(ct).ConfigureAwait(false);
            if (!liveHostState.Reachable)
            {
                return Results.Conflict(new ApiErrorResponse(
                    "DeviceHostDisconnected",
                    liveHostState.Detail ?? "DeviceHost is unreachable; cannot rebuild instrument session."));
            }

            if (!string.IsNullOrWhiteSpace(liveHostState.ActiveOperationId))
            {
                return Results.Conflict(new ApiErrorResponse(
                    "ActiveOperationInProgress",
                    $"Cannot rebuild instrument session while operation '{liveHostState.ActiveOperationId}' is active."));
            }

            var result = await deviceHostGateway.RebuildInstrumentSessionAsync(body?.Reason, ct).ConfigureAwait(false);

            var publisher = sp.GetService<IAcquisitionEventPublisher>();
            if (publisher is not null)
            {
                try
                {
                    await publisher.PublishSystemStatusChangedAsync(
                        targetInstrumentId,
                        HostStatusCodeFormatter.ToWireCode(result.InstrumentLinkState),
                        result.Detail,
                        ct).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort non-authoritative SignalR broadcast.
                }
            }

            if (!result.Accepted)
            {
                return Results.Conflict(new ApiErrorResponse(
                    "RebuildRejected",
                    result.Detail ?? "Rebuild instrument session was rejected."));
            }

            if (!result.Succeeded)
            {
                return Results.Conflict(new ApiErrorResponse(
                    "RebuildFailed",
                    result.Detail ?? "Instrument session rebuild did not reach Connected & Idle."));
            }

            return Results.Ok(new RebuildInstrumentSessionHttpResponse(
                Accepted: result.Accepted,
                Succeeded: result.Succeeded,
                ConnectionSessionId: result.ConnectionSessionId,
                ConnectionGeneration: result.ConnectionGeneration,
                InstrumentLinkState: HostStatusCodeFormatter.ToWireCode(result.InstrumentLinkState),
                Detail: result.Detail));
        })
        .WithName("RebuildInstrumentSession")
        .Accepts<RebuildInstrumentSessionHttpRequest>(isOptional: true, "application/json")
        .Produces<RebuildInstrumentSessionHttpResponse>(StatusCodes.Status200OK)
        .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
        .AddEndpointFilter(async (context, next) =>
        {
            var workstation = context.HttpContext.RequestServices.GetService<IWorkstationInstrumentService>();
            return workstation is null
                ? await next(context)
                : await workstation.WithSelectionAsync(_ => next(context).AsTask(), context.HttpContext.RequestAborted);
        });
    }

    internal sealed record StartAcquisitionHttpRequest
    {
        public string? IdempotencyKey { get; init; }
        public string? InstrumentId { get; init; }
        [Required] public double StartWavelengthNm { get; init; }
        [Required] public double EndWavelengthNm { get; init; }
        [Required] public double IntervalNm { get; init; }
        public uint? ScanSpeedCode { get; init; }
        public string? SampleLabel { get; init; }
        public Guid? MethodRevisionId { get; init; }
    }

    internal sealed record StopAcquisitionHttpRequest
    {
        public string? Reason { get; init; }
    }

    internal sealed record ConfirmRecoveryHttpRequest
    {
        public string? InstrumentId { get; init; }
        [Required] public string OperatorName { get; init; } = string.Empty;
        [Required] public string Reason { get; init; } = string.Empty;
        [Required] public long ExpectedRuntimeVersion { get; init; }
        public IReadOnlyList<Guid>? ConfirmedOperationIds { get; init; }
    }

    internal sealed record RebuildInstrumentSessionHttpRequest
    {
        public string? InstrumentId { get; init; }
        public string? Reason { get; init; }
    }

    internal sealed record StopAcquisitionHttpResponse(
        string Status,
        string? Detail,
        AcquisitionRecord? Acquisition);

    internal sealed record ConfirmRecoveryHttpResponse(
        Guid? ConfirmationId,
        string Status,
        InstrumentRuntimeSnapshot? Runtime,
        IReadOnlyList<Guid> ConfirmedOperationIds,
        DateTimeOffset? ConfirmedAtUtc);

    internal sealed record RebuildInstrumentSessionHttpResponse(
        bool Accepted,
        bool Succeeded,
        string? ConnectionSessionId,
        long ConnectionGeneration,
        string InstrumentLinkState,
        string? Detail);

    internal sealed record ApiErrorResponse(string Code, string Message);

    internal sealed record SystemStatusHttpResponse(
        string InstrumentId,
        bool CanAcceptNewWork,
        ServerPermitHttpResponse ServerPermit,
        DeviceHostReadinessHttpResponse DeviceHostReadiness,
        WorkstationInstrumentSelection? InstrumentSelection = null,
        CurrentInstrumentHttpResponse? CurrentInstrument = null,
        InstrumentTelemetryDto? Telemetry = null);

    internal sealed record CurrentInstrumentHttpResponse(string? DisplayName, string SerialNumber);

    private static ApiErrorResponse TargetChanged() =>
        new("CurrentInstrumentChanged", "The current instrument has changed or is disconnected. Verify the displayed instrument and submit a new scan.");

    internal sealed record ServerPermitHttpResponse(
        bool CanAcceptNewWork,
        bool PersistenceConfigured,
        string GateState,
        string? GateReason,
        bool IsStartupReconciled,
        bool IsCommunicationHealthy,
        bool RequiresOperatorConfirmation,
        bool HasUnknownOperation,
        long AuthorityEpoch,
        long? RuntimeVersion,
        string? ActiveOperationId,
        bool CanSubmitConfirmation,
        IReadOnlyList<PendingConfirmationOperationHttpDto> PendingConfirmationOperations,
        LatestConfirmationHttpDto? LatestConfirmation);

    internal sealed record PendingConfirmationOperationHttpDto(
        Guid OperationId,
        Guid DeviceCommandId,
        string ActionType,
        long AuthorityEpoch,
        long HostGeneration,
        long ConnectionGeneration,
        string State,
        string? StatusDetail,
        DateTimeOffset UpdatedAtUtc,
        Guid? AcquisitionId = null,
        string? SampleLabel = null,
        string? CoverageState = null,
        int? ReceivedPointCount = null,
        int? ExpectedPointCount = null);

    internal sealed record LatestConfirmationHttpDto(
        Guid ConfirmationId,
        string OperatorName,
        string Reason,
        long ResultingRuntimeVersion,
        DateTimeOffset ConfirmedAtUtc);

    internal sealed record DeviceHostReadinessHttpResponse(
        string? DeviceHostId,
        string? HostSessionId,
        long HostGeneration,
        string? ConnectionSessionId,
        long ConnectionGeneration,
        long AccessGeneration,
        string? AccessSessionId,
        long AuthorityEpoch,
        bool ControlStreamConnected,
        bool SpectrumStreamConnected,
        string? ControlConnectionId,
        string? SpectrumConnectionId,
        string InstrumentLinkState,
        string InstrumentState,
        uint? InstrumentErrorCode,
        DeviceHardwareIdentity? HardwareIdentity,
        bool CanExecuteNewScan,
        uint PendingSpoolChunks,
        string? ActiveOperationId,
        IReadOnlyList<HostBlockingReasonHttpDto> BlockingReasons);

    internal sealed record HostBlockingReasonHttpDto(
        string Code,
        string Summary,
        string NextStep);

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

    internal sealed record MethodCompatibilityIssueHttpDto(
        string Code,
        string Message,
        string? Field = null);

    internal sealed record MethodCheckTargetInstrumentHttpDto(
        string? InstrumentId,
        string? DisplayName,
        string? Model,
        string? ProtocolModel,
        string? SerialNumber,
        bool IsEnabled,
        bool IsVerified,
        string InstrumentLinkState,
        string InstrumentState,
        bool CanAcceptNewWork);

    internal sealed record AcquisitionMethodCheckHttpResponse(
        bool IsCompatible,
        bool CanStartAcquisition,
        MethodCheckTargetInstrumentHttpDto TargetInstrument,
        WavelengthScanMethodRevision Revision,
        IReadOnlyList<MethodCompatibilityIssueHttpDto> CompatibilityIssues,
        IReadOnlyList<MethodCompatibilityIssueHttpDto> ReadinessBlockingReasons);

    private static async Task<AcquisitionMethodCheckHttpResponse> EvaluateMethodRevisionCheckAsync(
        WavelengthScanMethodRevision revision,
        string? requestedInstrumentId,
        IMethodQueries methods,
        IMethodCapabilities methodCapabilities,
        IMethodValidation validator,
        IServiceProvider sp,
        CancellationToken ct)
    {
        var workstation = sp.GetService<IWorkstationInstrumentService>();
        var options = sp.GetService<InstrumentsPersistenceOptions>();
        var registrationService = sp.GetService<IInstrumentRegistrationService>();
        var runtimeService = sp.GetService<IInstrumentRuntimeService>();
        var deviceHostGateway = sp.GetService<IDeviceHostGateway>();
        var processGate = sp.GetService<RuntimeGateState>();
        var scientificDataPort = sp.GetService<IAcquisitionScientificDataPort>();

        var targetInstrumentId = !string.IsNullOrWhiteSpace(requestedInstrumentId)
            ? requestedInstrumentId.Trim()
            : workstation is not null
                ? workstation.Selection.ActiveInstrumentId ?? string.Empty
                : options?.DefaultInstrumentId ?? "inst-phoenix-1";

        RegisteredInstrument? registered = null;
        if (registrationService is not null && targetInstrumentId.Length > 0)
        {
            registered = await registrationService.FindAsync(targetInstrumentId, ct).ConfigureAwait(false);
        }

        InstrumentRuntimeSnapshot? runtime = null;
        if (runtimeService is not null && targetInstrumentId.Length > 0)
        {
            runtime = await runtimeService.GetRuntimeAsync(targetInstrumentId, ct).ConfigureAwait(false);
        }

        var hostSession = deviceHostGateway?.GetSessionSnapshot();
        var procGate = processGate?.GetSnapshot();
        var publicationReadiness = scientificDataPort is null
            ? new ArtifactPublicationReadiness(IsReady: true)
            : await scientificDataPort.GetArtifactPublicationReadinessAsync(ct).ConfigureAwait(false);

        var capabilities = methodCapabilities.GetLambda35PeakCapabilities();
        var compatibilityIssues = new List<MethodCompatibilityIssueHttpDto>();
        var blockingReasons = new List<MethodCompatibilityIssueHttpDto>();

        // Standalone admission uses current library eligibility. Immutable revisions still resolve for pinned workflows.
        if (await methods.IsMethodArchivedAsync(revision.MethodId, ct).ConfigureAwait(false))
        {
            compatibilityIssues.Add(new("MethodArchived", "该方法已归档。可查看固定修订；开始新扫描前请选择其他方法。"));
        }

        if (string.IsNullOrEmpty(targetInstrumentId) || registered is null || registered.ArchivedAtUtc is not null)
        {
            compatibilityIssues.Add(new MethodCompatibilityIssueHttpDto(
                "InstrumentNotSelected",
                "尚未选定或登记可用的目标仪器，请先在仪器管理中选定仪器。"));
        }
        else
        {
            if (!registered.IsEnabled)
            {
                compatibilityIssues.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentDisabled",
                    $"目标仪器「{registered.DisplayName ?? registered.InstrumentId}」当前已停用。"));
            }

            if (string.IsNullOrWhiteSpace(registered.SerialNumber) || string.IsNullOrWhiteSpace(registered.ProtocolModel))
            {
                compatibilityIssues.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentIdentityUnverified",
                    "目标仪器尚未完成型号与序列号连接核验，请先在仪器管理中测试连接。"));
            }
            else if (!IsLambda35CompatibleInstrument(registered, hostSession, targetInstrumentId, capabilities.TargetModel, out var incompatibleModel))
            {
                compatibilityIssues.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentModelIncompatible",
                    $"目标仪器型号（{incompatibleModel}）与方法目标机型（{capabilities.TargetModel}）不兼容。"));
            }
        }

        EvaluateMethodConfigurationCompatibility(revision, capabilities, validator, compatibilityIssues);

        if (workstation is not null &&
            (string.IsNullOrEmpty(targetInstrumentId) || workstation.Selection.ActiveInstrumentId != targetInstrumentId))
        {
            blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                "InstrumentNotSelected",
                "请先在仪器管理中选中并连接目标仪器。"));
        }

        if (!publicationReadiness.IsReady)
        {
            blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                "StoragePublicationBlocked",
                publicationReadiness.Reason ?? "正式数据存储发布条件未就绪。"));
        }

        if (hostSession is null || !hostSession.ControlStreamConnected || !hostSession.SpectrumStreamConnected)
        {
            blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                "DeviceHostDisconnected",
                "DeviceHost 通信未连接，当前无法开始扫描。"));
        }
        else
        {
            if ((workstation is not null || !string.IsNullOrEmpty(hostSession.SelectedInstrumentId)) &&
                targetInstrumentId.Length > 0 &&
                hostSession.SelectedInstrumentId != targetInstrumentId)
            {
                blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentTargetMismatch",
                    "DeviceHost 当前连接的仪器与目标仪器不一致。"));
            }

            if (hostSession.InstrumentLinkState != InstrumentLinkState.Connected)
            {
                blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentNotConnected",
                    $"仪器链路状态为 {HostStatusCodeFormatter.ToWireCode(hostSession.InstrumentLinkState)}，尚未就绪。"));
            }

            if (!string.Equals(hostSession.InstrumentState, "Idle", StringComparison.OrdinalIgnoreCase))
            {
                blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                    "InstrumentNotIdle",
                    $"仪器当前状态为 {hostSession.InstrumentState}，需处于 Idle 状态才可开始扫描。"));
            }

            if (!hostSession.CanExecuteNewScan && hostSession.BlockingReasons is { Count: > 0 })
            {
                foreach (var reason in hostSession.BlockingReasons)
                {
                    var code = HostStatusCodeFormatter.ToWireCode(reason.Code);
                    if (!blockingReasons.Any(b => string.Equals(b.Code, code, StringComparison.Ordinal)))
                    {
                        blockingReasons.Add(new MethodCompatibilityIssueHttpDto(code, reason.Summary));
                    }
                }
            }
        }

        if (runtime?.RequiresOperatorConfirmation == true ||
            procGate?.RequiresOperatorConfirmation == true ||
            runtime?.HasUnknownOperation == true)
        {
            blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                "RecoveryConfirmationRequired",
                RecoveryConfirmationRequiredMessage));
        }

        if (runtime is null || !runtime.CanAcceptNewWork || procGate is { CanAcceptNewWork: false })
        {
            blockingReasons.Add(new MethodCompatibilityIssueHttpDto(
                "ServerGateClosed",
                runtime?.GateReason ?? procGate?.CommunicationGateReason ?? ServerGateClosedMessage));
        }

        var targetVerified = workstation is null ||
            (targetInstrumentId.Length > 0 && hostSession?.SelectedInstrumentId == targetInstrumentId);
        var serverPermitOpen = targetVerified && publicationReadiness.IsReady &&
            (procGate?.CanAcceptNewWork ?? true) &&
            (hostSession?.CanAcceptNewOrdinaryWork ?? false) &&
            (runtime?.CanAcceptNewWork ?? false);
        var hostCanExecute = targetVerified &&
            hostSession is { ControlStreamConnected: true, SpectrumStreamConnected: true, CanExecuteNewScan: true };
        var isCompatible = compatibilityIssues.Count == 0;
        var canStart = isCompatible && blockingReasons.Count == 0 && serverPermitOpen && hostCanExecute;

        var targetDto = new MethodCheckTargetInstrumentHttpDto(
            InstrumentId: targetInstrumentId.Length > 0 ? targetInstrumentId : null,
            DisplayName: registered?.DisplayName,
            Model: registered?.Model ?? capabilities.TargetModel,
            ProtocolModel: registered?.ProtocolModel,
            SerialNumber: registered?.SerialNumber,
            IsEnabled: registered?.IsEnabled ?? false,
            IsVerified: registered?.VerifiedAtUtc is not null,
            InstrumentLinkState: hostSession is not null
                ? HostStatusCodeFormatter.ToWireCode(hostSession.InstrumentLinkState)
                : "NOT_SELECTED",
            InstrumentState: hostSession?.InstrumentState ?? "Unknown",
            CanAcceptNewWork: serverPermitOpen && hostCanExecute);

        return new AcquisitionMethodCheckHttpResponse(
            IsCompatible: isCompatible,
            CanStartAcquisition: canStart,
            TargetInstrument: targetDto,
            Revision: revision,
            CompatibilityIssues: compatibilityIssues,
            ReadinessBlockingReasons: blockingReasons);
    }

    private static bool IsLambda35CompatibleInstrument(
        RegisteredInstrument registered,
        DeviceHostSessionSnapshot? hostSession,
        string targetInstrumentId,
        string targetModel,
        out string incompatibleModel)
    {
        var modelOk = registered.Model is null ||
            string.Equals(registered.Model, targetModel, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(registered.Model, "Phoenix", StringComparison.OrdinalIgnoreCase);
        var protocolOk = registered.ProtocolModel is null ||
            string.Equals(registered.ProtocolModel, "GA", StringComparison.OrdinalIgnoreCase);

        if (!modelOk || !protocolOk)
        {
            incompatibleModel = registered.Model ?? registered.ProtocolModel ?? "未知型号";
            return false;
        }

        if (hostSession is not null &&
            hostSession.SelectedInstrumentId == targetInstrumentId &&
            hostSession.HardwareIdentity is { } hw &&
            !string.Equals(hw.Model, "GA", StringComparison.OrdinalIgnoreCase))
        {
            incompatibleModel = hw.Model;
            return false;
        }

        incompatibleModel = string.Empty;
        return true;
    }

    private static void EvaluateMethodConfigurationCompatibility(
        WavelengthScanMethodRevision revision,
        Lambda35PeakCapabilities capabilities,
        IMethodValidation validator,
        List<MethodCompatibilityIssueHttpDto> issues)
    {
        if (revision.MethodType != WavelengthScanMethodConstants.DefaultMethodType)
        {
            issues.Add(new("UnsupportedMethodType", "此方法类型不支持扫描执行。"));
            return;
        }

        if (!string.Equals(revision.AcquisitionType, capabilities.AcquisitionType, StringComparison.Ordinal))
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "UnsupportedAcquisitionType",
                $"方法采集类型（{revision.AcquisitionType}）与当前工作区支持的 {capabilities.AcquisitionType} 不匹配。"));
        }

        if (revision.Publication is { } publication)
        {
            EvaluateFrozenConfigurationCompatibility(revision, publication.Configuration, capabilities, validator, issues);
            return;
        }

        // Legacy revisions published before publication provenance was stored retain parameter-only validation.
        var validation = validator.ValidateDraft(new ValidateMethodDraftRequest(
            revision.MethodName,
            new ScanMethodConfiguration(1, capabilities.TargetModel, revision.Parameters),
            revision.MethodDescription));
        foreach (var issue in validation.Issues)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(issue.Code, issue.Message, issue.Field));
        }
    }

    private static void EvaluateFrozenConfigurationCompatibility(
        WavelengthScanMethodRevision revision,
        MethodConfiguration? frozen,
        Lambda35PeakCapabilities capabilities,
        IMethodValidation validator,
        List<MethodCompatibilityIssueHttpDto> issues)
    {
        if (frozen is null)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "MethodExecutionUnavailable",
                "已发布方法缺少冻结配置，无法在当前机型上执行。",
                "configuration"));
            return;
        }

        if (frozen.SchemaVersion != 1)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "UnsupportedSchemaVersion",
                $"方法配置版本（{frozen.SchemaVersion}）与当前执行器支持的版本（1）不兼容。",
                "configuration.schemaVersion"));
        }

        if (!string.Equals(frozen.InstrumentModel, capabilities.TargetModel, StringComparison.Ordinal))
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "InstrumentModelIncompatible",
                $"冻结方法目标机型（{frozen.InstrumentModel}）与当前执行器支持机型（{capabilities.TargetModel}）不兼容。",
                "configuration.instrumentModel"));
        }

        if (MethodPeakThresholdPair.HasAny(frozen.Processing))
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "MethodPeakThresholdsExecutionUnavailable",
                "独立的吸光度和透射率峰阈值仅支持草稿和预览，不能执行。",
                "configuration.processing"));
        }

        if (frozen.Processing is { } processing &&
            (processing.PreProcessChain?.Any(step => step?.Enabled == true) == true ||
             processing.PostProcessChain?.Any(step => step?.Enabled == true) == true))
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "MethodProcessingExecutionUnavailable",
                "已启用的数据处理步骤目前仅支持编辑，不能执行。",
                "configuration.processing"));
        }

        if (frozen.Accessories?.Peltier?.Enabled == true)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "MethodTemperatureExecutionUnavailable",
                "温控附件仅支持离线配置，尚未验证真实执行能力。",
                "configuration.accessories.peltier.enabled"));
        }

        if (frozen.Accessories?.Sipper?.Enabled == true)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "MethodFluidicsExecutionUnavailable",
                "Sipper 仅支持离线配置，尚未验证真实执行能力。",
                "configuration.accessories.sipper.enabled"));
        }

        if (frozen.Accessories?.Stirrer?.Enabled == true)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "MethodFluidicsExecutionUnavailable",
                "磁力搅拌器仅支持离线配置，尚未验证真实执行能力。",
                "configuration.accessories.stirrer.enabled"));
        }

        if (frozen.Accessories?.LegacyAutoSampler?.Enabled == true)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "MethodAutoSamplerExecutionUnavailable",
                "AutoSampler 仅支持离线配置，尚未验证真实执行能力。",
                "configuration.accessories.legacyAutoSampler.enabled"));
        }

        if (frozen.Accessories?.LinearCellChanger?.Enabled == true)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "MethodAccessoryExecutionUnavailable",
                "线性池架仅支持配置，尚未验证真实执行能力。",
                "configuration.accessories.linearCellChanger.enabled"));
        }

        if (frozen is not ScanMethodConfiguration scan)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                "MethodExecutionUnavailable",
                "冻结配置不是可执行的扫描方法。",
                "configuration"));
        }
        else
        {
            if (scan.Use100Baseline)
            {
                issues.Add(new MethodCompatibilityIssueHttpDto(
                    "MethodExecutionUnavailable",
                    "不支持启用 100%T / 0A 基线的扫描配置。",
                    "configuration.use100Baseline"));
            }

            if (scan.Use0Baseline)
            {
                issues.Add(new MethodCompatibilityIssueHttpDto(
                    "MethodExecutionUnavailable",
                    "不支持启用 0%T 基线的扫描配置。",
                    "configuration.use0Baseline"));
            }

            if (scan.Cycles is { Count: > 1 })
            {
                issues.Add(new MethodCompatibilityIssueHttpDto(
                    "MethodCycleExecutionUnavailable",
                    "多周期扫描仅支持草稿编辑和预估，不能执行。",
                    "configuration.cycles.count"));
            }
            else if (scan.Cycles is { Count: < 1 })
            {
                issues.Add(new MethodCompatibilityIssueHttpDto(
                    "MethodExecutionUnavailable",
                    "扫描周期配置无效，无法执行。",
                    "configuration.cycles.count"));
            }

            if (scan.ReferenceAcquisition is not null || scan.Acquisition is null)
            {
                issues.Add(new MethodCompatibilityIssueHttpDto(
                    "MethodExecutionUnavailable",
                    $"目前仅支持执行 {capabilities.TargetModel} 的原生扫描参数配置。",
                    "configuration"));
            }
            else if (scan.Acquisition.MeasurementMode is not
                (WavelengthScanMethodConstants.AbsorbanceMode or WavelengthScanMethodConstants.PercentTransmittanceMode))
            {
                issues.Add(new MethodCompatibilityIssueHttpDto(
                    "MethodExecutionUnavailable",
                    $"目前仅支持执行 {capabilities.TargetModel} 的吸光度或透射率扫描。",
                    "configuration.acquisition.measurementMode"));
            }
        }

        EvaluateSampleTemplateCompatibility(frozen.SampleTemplate, issues);

        // Allow peak threshold pairs here so ValidateDraft continues checking the rest of the frozen configuration
        // without duplicating or short-circuiting the MethodPeakThresholdsExecutionUnavailable issue above.
        var frozenValidation = validator.ValidateDraft(
            new ValidateMethodDraftRequest(revision.MethodName, frozen, revision.MethodDescription),
            allowPeakThresholdPair: true);
        foreach (var issue in frozenValidation.Issues)
        {
            if (!issues.Any(existing =>
                string.Equals(existing.Code, issue.Code, StringComparison.Ordinal) &&
                string.Equals(existing.Field, issue.Field, StringComparison.Ordinal)))
            {
                issues.Add(new MethodCompatibilityIssueHttpDto(issue.Code, issue.Message, issue.Field));
            }
        }
    }

    internal static void EvaluateSampleTemplateCompatibility(
        MethodSampleTemplate? template,
        List<MethodCompatibilityIssueHttpDto> issues)
    {
        if (template is null) return;

        if (template.Rows is { Count: > 1 })
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                MultiSampleAcquisitionNotSupportedCode,
                $"独立单次扫描采集不支持多样品表运行（当前包含 {template.Rows.Count} 行样品），不能自动退化为单次扫描。",
                "configuration.sampleTemplate.rows"));
        }

        if (template.ReplicatesPerSample is > 1)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                MultiSampleAcquisitionNotSupportedCode,
                $"独立单次扫描采集不支持重复测定（replicatesPerSample={template.ReplicatesPerSample}），不能自动退化为单次扫描。",
                "configuration.sampleTemplate.replicatesPerSample"));
        }

        if (template.FormatSettings is { } fmt &&
            (fmt.ControlAtStart == true || fmt.ControlAtEnd == true || fmt.ControlEveryRows is not null))
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                MultiSampleAcquisitionNotSupportedCode,
                "独立单次扫描采集不支持自动插入控制样配置（controlAtStart / controlEveryRows / controlAtEnd），不能自动退化为单次扫描。",
                "configuration.sampleTemplate.formatSettings"));
        }

        if (template.Rows?.Any(r => r?.Type == "Control") == true)
        {
            issues.Add(new MethodCompatibilityIssueHttpDto(
                MultiSampleAcquisitionNotSupportedCode,
                "独立单次扫描采集不支持控制样（Control）行运行，不能自动退化为单次扫描。",
                "configuration.sampleTemplate.rows"));
        }
    }

    internal sealed record AcquisitionSpectrumHttpResponse(
        Guid AcquisitionId,
        Guid? ArtifactId,
        bool IsPartial,
        int PointCount,
        string XUnit,
        string YUnit,
        IReadOnlyList<SpectrumPointJsonDto> Points);
}
