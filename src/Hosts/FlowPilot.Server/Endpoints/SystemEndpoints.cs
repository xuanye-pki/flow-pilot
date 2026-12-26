using System.Text.Json;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Server.Hubs;
using Microsoft.AspNetCore.Mvc;

namespace FlowPilot.Server.Endpoints;

internal static class SystemEndpoints
{
    public static void MapSystemApi(this RouteGroupBuilder api)
    {
        api.MapGet("/system/status", GetStatusAsync)
            .WithName("GetSystemStatus")
            .WithTags("FlowPilot.Server")
            .Produces<SystemStatusHttpResponse>(StatusCodes.Status200OK);

        api.MapPost("/system/confirm-recovery", ConfirmRecoveryAsync)
            .WithName("ConfirmRecovery")
            .WithTags("FlowPilot.Server")
            .Produces<ConfirmRecoveryHttpResponse>(StatusCodes.Status200OK)
            .Produces<ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<ApiErrorResponse>(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapPost("/system/rebuild-instrument-session", RebuildInstrumentSessionAsync)
            .WithName("RebuildInstrumentSession")
            .WithTags("FlowPilot.Server")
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

    private static async Task<IResult> GetStatusAsync(
        string? instrumentId,
        [FromServices] RuntimeGateState processGate,
        [FromServices] IDeviceHostGateway deviceHostGateway,
        IServiceProvider sp,
        CancellationToken ct)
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
            CurrentInstrument: currentInstrument is { SerialNumber: { } serialNumber }
                ? new CurrentInstrumentHttpResponse(currentInstrument.DisplayName, serialNumber)
                : null,
            Telemetry: telemetry));
    }

    private static async Task<IResult> ConfirmRecoveryAsync(
        [FromBody] ConfirmRecoveryHttpRequest body,
        [FromServices] RuntimeGateState processGate,
        [FromServices] IDeviceHostGateway deviceHostGateway,
        IServiceProvider sp,
        CancellationToken ct)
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
            return AcquisitionEndpoints.PersistenceNotConfiguredResult();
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
            return Results.Conflict(AcquisitionEndpoints.TargetChanged());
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
    }

    private static async Task<IResult> RebuildInstrumentSessionAsync(
        HttpContext httpContext,
        [FromServices] IDeviceHostGateway deviceHostGateway,
        IServiceProvider sp,
        CancellationToken ct)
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
            return Results.Conflict(AcquisitionEndpoints.TargetChanged());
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
    }
}
