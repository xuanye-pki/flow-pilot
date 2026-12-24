using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments.Contracts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Npgsql;

namespace FlowPilot.Server.Endpoints;

public static class InstrumentEndpoints
{
    public static IEndpointRouteBuilder MapInstrumentApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/instruments");
        group.MapGet("", async ([FromServices] IInstrumentRegistrationService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(ct)))
            .WithName("ListInstruments")
            .Produces<IReadOnlyList<RegisteredInstrument>>(StatusCodes.Status200OK);
        group.MapPost("", async (RegisterInstrument request, [FromServices] IInstrumentRegistrationService service,
            IServiceProvider sp, CancellationToken ct) =>
            ToResponse(sp.GetService<IWorkstationInstrumentService>() is { } workstation
                ? await workstation.RegisterAsync(request, ct)
                : await service.RegisterAsync(request, ct), created: true))
            .WithName("RegisterInstrument")
            .Produces<RegisteredInstrument>(StatusCodes.Status201Created)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapPut("/{instrumentId}", async (string instrumentId, UpdateInstrument request,
            [FromServices] IInstrumentRegistrationService service, IServiceProvider sp, CancellationToken ct) =>
            ToResponse(sp.GetService<IWorkstationInstrumentService>() is { } workstation
                ? await workstation.UpdateRegistrationAsync(instrumentId, request, ct)
                : await service.UpdateAsync(instrumentId, request, ct)))
            .WithName("UpdateInstrument")
            .Produces<RegisteredInstrument>(StatusCodes.Status200OK)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapGet("/{instrumentId}", async (string instrumentId, [FromServices] IInstrumentRegistrationService service, CancellationToken ct) =>
            await service.FindAsync(instrumentId, ct) is { ArchivedAtUtc: null } instrument
                ? Results.Ok(instrument) : Results.NotFound())
            .WithName("GetInstrument")
            .Produces<RegisteredInstrument>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
        group.MapPut("/selection", (SelectInstrumentHttpRequest request, IServiceProvider sp, CancellationToken ct) =>
            string.IsNullOrWhiteSpace(request.InstrumentId)
                ? Task.FromResult<IResult>(Results.BadRequest(new AcquisitionEndpoints.ApiErrorResponse("InstrumentRequired", "Select an instrument.")))
                : SelectAsync(request.InstrumentId, sp, ct))
            .WithName("SelectInstrument")
            .Produces<WorkstationInstrumentSelection>(StatusCodes.Status200OK)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound)
            .Produces<InstrumentSelectionResult>(StatusCodes.Status409Conflict);
        group.MapDelete("/selection", (IServiceProvider sp, CancellationToken ct) => SelectAsync(null, sp, ct))
            .WithName("ClearInstrumentSelection")
            .Produces<WorkstationInstrumentSelection>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces<InstrumentSelectionResult>(StatusCodes.Status409Conflict);
        group.MapPost("/test-connection", TestConnectionAsync)
            .WithName("TestInstrumentConnection")
            .Produces<InstrumentConnectionVerification>(StatusCodes.Status200OK)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status409Conflict);
        group.MapPost("/autozero", AutoZeroAsync)
            .WithName("AutoZeroInstrument")
            .Accepts<AutoZeroInstrumentHttpRequest>(isOptional: true, "application/json")
            .Produces<AutoZeroInstrumentHttpResponse>(StatusCodes.Status200OK)
            .Produces<AutoZeroInstrumentHttpResponse>(StatusCodes.Status202Accepted)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status400BadRequest)
            .Produces<AutoZeroInstrumentHttpResponse>(StatusCodes.Status409Conflict);
        group.MapPut("/{instrumentId}/default", async (string instrumentId, IServiceProvider sp, CancellationToken ct) =>
        {
            if (sp.GetService<IWorkstationInstrumentService>() is not { } workstation)
            {
                return Results.NotFound();
            }
            var result = await workstation.SetDefaultAsync(instrumentId, ct);
            return result.Code is null ? Results.Ok(workstation.Selection) : ToError(result.Code, result.Message);
        })
            .WithName("SetDefaultInstrument")
            .Produces<WorkstationInstrumentSelection>(StatusCodes.Status200OK)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status404NotFound);
        group.MapDelete("/{instrumentId}", async (string instrumentId, IServiceProvider sp, CancellationToken ct) =>
        {
            if (sp.GetService<IWorkstationInstrumentService>() is not { } workstation)
            {
                return Results.NotFound();
            }
            var result = await workstation.ArchiveRegistrationAsync(instrumentId, ct);
            return result.Code is null ? Results.NoContent() : ToError(result.Code, result.Message);
        })
            .WithName("ArchiveInstrument")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status404NotFound)
            .Produces<AcquisitionEndpoints.ApiErrorResponse>(StatusCodes.Status409Conflict);
        return app;
    }

    private static async Task<IResult> TestConnectionAsync(
        InstrumentConnectionTest request, IServiceProvider sp, CancellationToken ct)
    {
        if (sp.GetService<IWorkstationInstrumentService>() is not { } workstation)
        {
            return Results.NotFound();
        }
        var result = await workstation.TestConnectionAsync(request, ct);
        return result.Verification is { } verification
            ? Results.Ok(verification) : ToError(result.Code, result.Message);
    }

    private static async Task<IResult> SelectAsync(string? instrumentId, IServiceProvider sp, CancellationToken ct)
    {
        var workstation = sp.GetService<IWorkstationInstrumentService>();
        if (workstation is null)
        {
            return Results.NotFound();
        }

        var result = await workstation.SelectAsync(instrumentId, ct);
        return result.Code is null ? Results.Ok(workstation.Selection) : Results.Conflict(result);
    }

    private static IResult ToResponse(InstrumentRegistrationResult result, bool created = false)
    {
        if (result.Instrument is { } instrument)
        {
            return created
                ? Results.Created($"/api/instruments/{instrument.InstrumentId}", instrument)
                : Results.Ok(instrument);
        }

        return ToError(result.Code, result.Message);
    }

    private static IResult ToError(string? code, string? message)
    {
        var error = new AcquisitionEndpoints.ApiErrorResponse(code ?? "InstrumentError",
            message ?? "Instrument operation failed.");
        return code switch
        {
            "InstrumentNotFound" => Results.NotFound(error),
            "InstrumentAlreadyRegistered" or "DisconnectInstrumentFirst" or "InstrumentRecoveryPending" or
                "InstrumentConnectionFailed" or "InstrumentIdentityMismatch" or "InstrumentVerificationExpired" or
                "InstrumentReleaseBlocked" => Results.Conflict(error),
            _ => Results.BadRequest(error),
        };
    }

    private static readonly JsonSerializerOptions DefaultAutoZeroJsonOptions = new(JsonSerializerDefaults.Web);

    private static async Task<IResult> AutoZeroAsync(
        HttpContext httpContext,
        [FromServices] IDeviceHostGateway deviceHostGateway,
        IServiceProvider sp,
        CancellationToken ct)
    {
        AutoZeroInstrumentHttpRequest? body = null;
        var canHaveBody = httpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody
            ?? (httpContext.Request.ContentLength is > 0 || httpContext.Request.Headers.TransferEncoding.Count > 0);
        if (canHaveBody)
        {
            try
            {
                using var reader = new StreamReader(
                    httpContext.Request.Body,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: true,
                    leaveOpen: true);
                var rawBody = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(rawBody))
                {
                    var jsonOptions = httpContext.RequestServices.GetService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()?.Value.SerializerOptions
                        ?? DefaultAutoZeroJsonOptions;
                    body = JsonSerializer.Deserialize<AutoZeroInstrumentHttpRequest>(rawBody, jsonOptions);
                }
            }
            catch (JsonException)
            {
                return Results.BadRequest(new AcquisitionEndpoints.ApiErrorResponse("InvalidRequest", "Invalid JSON payload."));
            }
        }

        if (!TryParseAutoZeroMode(body?.Mode, out var mode))
        {
            return Results.BadRequest(new AcquisitionEndpoints.ApiErrorResponse(
                "InvalidAutoZeroMode",
                "AutoZero mode must be 'Sample', 'Percent100', or 'Percent0'."));
        }

        var workstation = sp.GetService<IWorkstationInstrumentService>();
        return workstation is not null
            ? await workstation.WithSelectionAsync(_ => ExecuteAutoZeroAsync(body, mode, deviceHostGateway, sp, workstation, ct), ct)
            : await ExecuteAutoZeroAsync(body, mode, deviceHostGateway, sp, workstation: null, ct);
    }

    private static async Task<IResult> ExecuteAutoZeroAsync(
        AutoZeroInstrumentHttpRequest? body,
        DeviceAutoZeroMode mode,
        IDeviceHostGateway deviceHostGateway,
        IServiceProvider sp,
        IWorkstationInstrumentService? workstation,
        CancellationToken ct)
    {
        var modeName = mode.ToString();
        var options = sp.GetService<InstrumentsPersistenceOptions>();
        var requestedInstrumentId = string.IsNullOrWhiteSpace(body?.InstrumentId)
            ? null
            : body.InstrumentId.Trim();
        var targetInstrumentId = requestedInstrumentId
            ?? workstation?.Selection.ActiveInstrumentId
            ?? options?.DefaultInstrumentId
            ?? "inst-phoenix-1";

        if (workstation is not null)
        {
            var activeId = workstation.Selection.ActiveInstrumentId;
            if (string.IsNullOrWhiteSpace(activeId))
            {
                return AutoZeroConflict(null, null, modeName, "InstrumentNotSelected", "Select and connect an instrument before running AutoZero.");
            }

            if (requestedInstrumentId is not null && !string.Equals(activeId, requestedInstrumentId, StringComparison.Ordinal))
            {
                return AutoZeroConflict(null, null, modeName, "InstrumentTargetChanged", "Selected instrument does not match the requested instrumentId.");
            }

            targetInstrumentId = activeId;
        }

        var idempotencyKey = !string.IsNullOrWhiteSpace(body?.IdempotencyKey)
            ? body.IdempotencyKey.Trim()
            : !string.IsNullOrWhiteSpace(body?.RequestId)
                ? body.RequestId.Trim()
                : null;
        var (operationGuid, deviceCommandGuid, operationId, deviceCommandId) = DeriveAutoZeroIdentifiers(idempotencyKey);
        var digest = SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", targetInstrumentId, modeName);

        var runtimeService = sp.GetService<IInstrumentRuntimeService>();
        if (runtimeService is not null && idempotencyKey is not null)
        {
            var existingOp = await runtimeService.GetOperationAsync(operationGuid, ct).ConfigureAwait(false);
            if (existingOp is not null)
            {
                return await ReconcileOrReplayExistingAutoZeroAsync(
                    existingOp,
                    targetInstrumentId,
                    modeName,
                    digest,
                    deviceHostGateway,
                    runtimeService,
                    ct).ConfigureAwait(false);
            }
        }

        var hostSession = deviceHostGateway.GetSessionSnapshot();
        if (workstation is not null && !string.Equals(hostSession.SelectedInstrumentId, targetInstrumentId, StringComparison.Ordinal))
        {
            return AutoZeroConflict(null, null, modeName, "InstrumentTargetChanged", "DeviceHost target instrument does not match the selected instrument.");
        }

        if (!hostSession.ControlStreamConnected || !hostSession.SpectrumStreamConnected)
        {
            return AutoZeroConflict(null, null, modeName, "DeviceHostDisconnected", "DeviceHost control and spectrum streams must both be connected before running AutoZero.");
        }

        if (sp.GetService<RuntimeGateState>()?.GetSnapshot() is { CanAcceptNewWork: false } processGate)
        {
            var reason = processGate.CommunicationGateReason ?? "Server runtime acceptance gate is closed.";
            return AutoZeroConflict(null, null, modeName, "GateClosed", reason);
        }

        if (!hostSession.CanAcceptNewOrdinaryWork)
        {
            return AutoZeroConflict(null, null, modeName, "GateClosed", hostSession.LastGateReason ?? "DeviceHost acceptance gate is closed.");
        }

        if (!string.IsNullOrWhiteSpace(hostSession.ActiveOperationId))
        {
            return AutoZeroConflict(null, null, modeName, "ActiveOperationInProgress", $"Instrument is busy with active operation '{hostSession.ActiveOperationId}'.");
        }

        if (runtimeService is not null)
        {
            var runtime = await runtimeService.GetRuntimeAsync(targetInstrumentId, ct).ConfigureAwait(false);
            if (runtime is null || !runtime.CanAcceptNewWork)
            {
                return AutoZeroConflict(null, null, modeName, "GateClosed", runtime?.GateReason ?? "Instrument runtime acceptance gate is closed.");
            }

            if (runtime.ActiveOperationId is not null)
            {
                return AutoZeroConflict(null, null, modeName, "ActiveOperationInProgress", $"Instrument is busy with active operation '{runtime.ActiveOperationId:D}'.");
            }
        }

        var liveHostState = await deviceHostGateway.QueryHostSessionStateAsync(ct).ConfigureAwait(false);
        var verifiedSession = deviceHostGateway.GetSessionSnapshot();
        if (!liveHostState.Reachable)
        {
            return AutoZeroConflict(null, null, modeName, "DeviceHostDisconnected", liveHostState.Detail ?? "DeviceHost is unreachable.");
        }

        if (workstation is not null && !string.Equals(verifiedSession.SelectedInstrumentId, targetInstrumentId, StringComparison.Ordinal))
        {
            return AutoZeroConflict(null, null, modeName, "InstrumentTargetChanged", "DeviceHost target instrument changed before AutoZero.");
        }

        if (!verifiedSession.ControlStreamConnected || !verifiedSession.SpectrumStreamConnected)
        {
            return AutoZeroConflict(null, null, modeName, "DeviceHostDisconnected", "DeviceHost streams disconnected before AutoZero.");
        }

        if (!verifiedSession.CanAcceptNewOrdinaryWork)
        {
            return AutoZeroConflict(null, null, modeName, "GateClosed", verifiedSession.LastGateReason ?? "DeviceHost acceptance gate closed before AutoZero.");
        }

        if (!string.IsNullOrWhiteSpace(liveHostState.ActiveOperationId))
        {
            return AutoZeroConflict(null, null, modeName, "ActiveOperationInProgress", $"Instrument is busy with active operation '{liveHostState.ActiveOperationId}'.");
        }

        if (liveHostState.PendingSpoolChunks > 0 || verifiedSession.RequiresReconciliation)
        {
            return AutoZeroConflict(null, null, modeName, "ReconciliationRequired", "Complete pending spool handoff and reconciliation before running AutoZero.");
        }

        if (liveHostState.InstrumentLinkState != InstrumentLinkState.Connected ||
            !string.Equals(liveHostState.InstrumentState, "Idle", StringComparison.OrdinalIgnoreCase))
        {
            return AutoZeroConflict(
                null,
                null,
                modeName,
                "InstrumentNotConnectedOrIdle",
                $"AutoZero requires InstrumentLinkState=CONNECTED and InstrumentState=Idle (actual: {HostStatusCodeFormatter.ToWireCode(liveHostState.InstrumentLinkState)} / {liveHostState.InstrumentState}).");
        }

        InstrumentOperationRecord? armedOp = null;
        if (runtimeService is not null)
        {
            ArmOperationResult armResult;
            try
            {
                armResult = await runtimeService.TryArmOperationAsync(
                    new ArmOperationRequest(
                        OperationId: operationGuid,
                        InstrumentId: targetInstrumentId,
                        DeviceCommandId: deviceCommandGuid,
                        ActionType: "AutoZero",
                        ActionVersion: 1,
                        SemanticDigest: digest,
                        ConnectionSessionId: verifiedSession.ConnectionSessionId,
                        AccessSessionId: verifiedSession.AccessSessionId),
                    ct).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                var racedOp = await runtimeService.GetOperationAsync(operationGuid, ct).ConfigureAwait(false);
                if (racedOp is not null)
                {
                    return await ReconcileOrReplayExistingAutoZeroAsync(
                        racedOp,
                        targetInstrumentId,
                        modeName,
                        digest,
                        deviceHostGateway,
                        runtimeService,
                        ct).ConfigureAwait(false);
                }

                return AutoZeroConflict(
                    operationId,
                    deviceCommandId,
                    modeName,
                    "SemanticConflict",
                    "AutoZero idempotency key conflicted with an existing operation.",
                    executionState: DeviceOperationState.SemanticConflict.ToString());
            }

            if (armResult.Status != ArmOperationStatus.Armed || armResult.Operation is null)
            {
                var armStatus = armResult.Status switch
                {
                    ArmOperationStatus.InstrumentBusy => "ActiveOperationInProgress",
                    ArmOperationStatus.UnknownOperationBlocking => "ReconciliationRequired",
                    ArmOperationStatus.InstrumentNotFound => "InstrumentNotFound",
                    _ => "GateClosed",
                };
                return AutoZeroConflict(
                    null,
                    null,
                    modeName,
                    armStatus,
                    armResult.DiagnosticMessage ?? "Instrument cannot accept AutoZero right now.");
            }

            armedOp = armResult.Operation;
        }

        DeviceCommandDispatchResult result;
        try
        {
            result = await deviceHostGateway.DispatchAutoZeroAsync(
                new AutoZeroCommandRequest(
                    OperationId: operationId,
                    DeviceCommandId: deviceCommandId,
                    ActionType: "AutoZero",
                    ActionVersion: "v1",
                    SemanticDigest: digest,
                    Mode: mode,
                    ExpectedConnectionSessionId: armedOp?.ConnectionSessionId ?? verifiedSession.ConnectionSessionId,
                    ExpectedAccessSessionId: armedOp?.AccessSessionId ?? verifiedSession.AccessSessionId,
                    AuthorityEpoch: armedOp?.AuthorityEpoch ?? verifiedSession.AuthorityEpoch),
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException or OperationCanceledException)
        {
            var detail = $"AutoZero dispatch interrupted ({ex.Message}). Do not retry before reconciling instrument state.";
            if (armedOp is not null && runtimeService is not null)
            {
                // Keep active_operation_id held because DeviceHost may still be executing the command.
                await TryAdvanceAutoZeroOperationAsync(
                    runtimeService,
                    armedOp,
                    InstrumentOperationState.Unknown,
                    detail,
                    requiresRecoveryConfirmation: true,
                    releaseActiveSlotAfterUnknown: false,
                    CancellationToken.None).ConfigureAwait(false);
            }

            return AutoZeroConflict(
                operationId,
                deviceCommandId,
                modeName,
                "Unknown",
                detail,
                executionState: DeviceOperationState.Unknown.ToString());
        }

        var execState = result.ExecutionState.ToString();
        if (result.ExecutionState == DeviceOperationState.Completed &&
            result.Status is DeviceCommandStatus.Accepted or DeviceCommandStatus.IdempotentReplay)
        {
            if (armedOp is not null && runtimeService is not null)
            {
                await TryAdvanceAutoZeroOperationAsync(
                    runtimeService,
                    armedOp,
                    InstrumentOperationState.Completed,
                    result.Detail,
                    requiresRecoveryConfirmation: false,
                    releaseActiveSlotAfterUnknown: false,
                    CancellationToken.None).ConfigureAwait(false);
            }

            var status = result.Status == DeviceCommandStatus.IdempotentReplay ? "IdempotentReplay" : "Completed";
            return Results.Ok(new AutoZeroInstrumentHttpResponse(
                result.OperationId,
                result.DeviceCommandId,
                modeName,
                status,
                execState,
                result.Detail));
        }

        if (result.Status is DeviceCommandStatus.Accepted or DeviceCommandStatus.IdempotentReplay &&
            result.ExecutionState is DeviceOperationState.InFlight or DeviceOperationState.PreInvokeJournaled)
        {
            if (armedOp is not null && runtimeService is not null)
            {
                await TryAdvanceAutoZeroOperationAsync(
                    runtimeService,
                    armedOp,
                    InstrumentOperationState.Running,
                    result.Detail,
                    requiresRecoveryConfirmation: false,
                    releaseActiveSlotAfterUnknown: false,
                    CancellationToken.None).ConfigureAwait(false);
            }

            return Results.Accepted(
                value: new AutoZeroInstrumentHttpResponse(
                    result.OperationId,
                    result.DeviceCommandId,
                    modeName,
                    result.Status.ToString(),
                    execState,
                    result.Detail));
        }

        if (armedOp is not null && runtimeService is not null)
        {
            if (result.ExecutionState == DeviceOperationState.Unknown)
            {
                // DeviceHost finished the exchange with Unknown; release active slot so operator confirmation is not stuck on BlockedByReconciling.
                await TryAdvanceAutoZeroOperationAsync(
                    runtimeService,
                    armedOp,
                    InstrumentOperationState.Unknown,
                    result.Detail,
                    requiresRecoveryConfirmation: true,
                    releaseActiveSlotAfterUnknown: true,
                    CancellationToken.None).ConfigureAwait(false);
            }
            else if (result.ExecutionState == DeviceOperationState.Failed)
            {
                await TryAdvanceAutoZeroOperationAsync(
                    runtimeService,
                    armedOp,
                    InstrumentOperationState.Failed,
                    result.Detail,
                    requiresRecoveryConfirmation: false,
                    releaseActiveSlotAfterUnknown: false,
                    CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await TryAdvanceAutoZeroOperationAsync(
                    runtimeService,
                    armedOp,
                    InstrumentOperationState.Failed,
                    $"NotExecuted: {result.Detail ?? result.Status.ToString()}",
                    requiresRecoveryConfirmation: false,
                    releaseActiveSlotAfterUnknown: false,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }

        var conflictStatus = result.ExecutionState == DeviceOperationState.Unknown
            ? "Unknown"
            : result.ExecutionState == DeviceOperationState.Failed
                ? "Failed"
                : result.Status.ToString();
        return Results.Conflict(new AutoZeroInstrumentHttpResponse(
            result.OperationId,
            result.DeviceCommandId,
            modeName,
            conflictStatus,
            execState,
            result.Detail));
    }

    private static bool TryParseAutoZeroMode(string? raw, out DeviceAutoZeroMode mode)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = DeviceAutoZeroMode.Percent100;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "sample":
                mode = DeviceAutoZeroMode.Sample;
                return true;
            case "percent100":
                mode = DeviceAutoZeroMode.Percent100;
                return true;
            case "percent0":
                mode = DeviceAutoZeroMode.Percent0;
                return true;
            default:
                mode = default;
                return false;
        }
    }

    private static async Task<IResult> ReconcileOrReplayExistingAutoZeroAsync(
        InstrumentOperationRecord existingOp,
        string targetInstrumentId,
        string modeName,
        string expectedDigest,
        IDeviceHostGateway deviceHostGateway,
        IInstrumentRuntimeService runtimeService,
        CancellationToken ct)
    {
        var opId = existingOp.OperationId.ToString("D");
        var cmdId = existingOp.DeviceCommandId.ToString("D");

        if (!string.Equals(existingOp.ActionType, "AutoZero", StringComparison.Ordinal) ||
            !string.Equals(existingOp.InstrumentId, targetInstrumentId, StringComparison.Ordinal) ||
            !string.Equals(existingOp.SemanticDigest, expectedDigest, StringComparison.Ordinal))
        {
            return AutoZeroConflict(
                opId,
                cmdId,
                modeName,
                "SemanticConflict",
                "Idempotency key was already used with a different action, instrument target, or AutoZero mode.",
                executionState: DeviceOperationState.SemanticConflict.ToString());
        }

        if (existingOp.State == InstrumentOperationState.Completed)
        {
            return Results.Ok(new AutoZeroInstrumentHttpResponse(
                opId,
                cmdId,
                modeName,
                "IdempotentReplay",
                DeviceOperationState.Completed.ToString(),
                existingOp.StatusDetail));
        }

        if (existingOp.State == InstrumentOperationState.Failed)
        {
            var isNotExecuted = existingOp.StatusDetail?.StartsWith("NotExecuted:", StringComparison.Ordinal) == true;
            return AutoZeroConflict(
                opId,
                cmdId,
                modeName,
                isNotExecuted ? "NotExecuted" : "Failed",
                existingOp.StatusDetail ?? "Original AutoZero operation failed.",
                executionState: isNotExecuted ? DeviceOperationState.NotExecuted.ToString() : DeviceOperationState.Failed.ToString());
        }

        if (existingOp.State == InstrumentOperationState.Unknown)
        {
            return AutoZeroConflict(
                opId,
                cmdId,
                modeName,
                "Unknown",
                existingOp.StatusDetail ?? "Original AutoZero operation outcome is Unknown; reconcile and confirm before retrying.",
                executionState: DeviceOperationState.Unknown.ToString());
        }

        if (existingOp.State == InstrumentOperationState.Interrupted)
        {
            return AutoZeroConflict(
                opId,
                cmdId,
                modeName,
                "Interrupted",
                existingOp.StatusDetail ?? "Original AutoZero operation was interrupted.",
                executionState: DeviceOperationState.Interrupted.ToString());
        }

        DeviceOperationQueryResult query;
        try
        {
            query = await deviceHostGateway.QueryOperationAsync(opId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException or OperationCanceledException)
        {
            return AutoZeroConflict(
                opId,
                cmdId,
                modeName,
                "Unknown",
                $"Original AutoZero operation '{opId}' is unresolved and DeviceHost could not be queried ({ex.Message}). Do not retry before reconciling.",
                executionState: DeviceOperationState.Unknown.ToString());
        }

        if (!query.Found)
        {
            return AutoZeroConflict(
                opId,
                cmdId,
                modeName,
                "Unknown",
                $"Original AutoZero operation '{opId}' was admitted by Server but not found in DeviceHost journal. Absence does not prove non-execution; reconcile before retrying.",
                executionState: DeviceOperationState.Unknown.ToString());
        }

        return query.ExecutionState switch
        {
            DeviceOperationState.Completed => await FinishReconciledAutoZeroAsync(
                runtimeService, existingOp, InstrumentOperationState.Completed, query.Detail, false, false,
                Results.Ok(new AutoZeroInstrumentHttpResponse(opId, cmdId, modeName, "IdempotentReplay", DeviceOperationState.Completed.ToString(), query.Detail))),
            DeviceOperationState.Failed => await FinishReconciledAutoZeroAsync(
                runtimeService, existingOp, InstrumentOperationState.Failed, query.Detail, false, false,
                AutoZeroConflict(opId, cmdId, modeName, "Failed", query.Detail ?? "AutoZero failed on DeviceHost.", DeviceOperationState.Failed.ToString())),
            DeviceOperationState.NotExecuted => await FinishReconciledAutoZeroAsync(
                runtimeService, existingOp, InstrumentOperationState.Failed, $"NotExecuted: {query.Detail ?? "Command was not executed."}", false, false,
                AutoZeroConflict(opId, cmdId, modeName, "NotExecuted", query.Detail ?? "AutoZero was not executed.", DeviceOperationState.NotExecuted.ToString())),
            DeviceOperationState.Unknown => await FinishReconciledAutoZeroAsync(
                runtimeService, existingOp, InstrumentOperationState.Unknown, query.Detail, true, true,
                AutoZeroConflict(opId, cmdId, modeName, "Unknown", query.Detail ?? "AutoZero outcome is Unknown on DeviceHost.", DeviceOperationState.Unknown.ToString())),
            DeviceOperationState.InFlight or DeviceOperationState.PreInvokeJournaled =>
                Results.Accepted(value: new AutoZeroInstrumentHttpResponse(opId, cmdId, modeName, "InFlight", query.ExecutionState.ToString(), query.Detail)),
            _ => AutoZeroConflict(opId, cmdId, modeName, query.ExecutionState.ToString(), query.Detail ?? "AutoZero reconciliation returned an unexpected state.", query.ExecutionState.ToString()),
        };
    }

    private static async Task<IResult> FinishReconciledAutoZeroAsync(
        IInstrumentRuntimeService runtimeService,
        InstrumentOperationRecord existingOp,
        InstrumentOperationState targetState,
        string? detail,
        bool requiresRecoveryConfirmation,
        bool releaseActiveSlotAfterUnknown,
        IResult response)
    {
        await TryAdvanceAutoZeroOperationAsync(
            runtimeService,
            existingOp,
            targetState,
            detail,
            requiresRecoveryConfirmation,
            releaseActiveSlotAfterUnknown,
            CancellationToken.None).ConfigureAwait(false);
        return response;
    }

    private static async Task TryAdvanceAutoZeroOperationAsync(
        IInstrumentRuntimeService runtimeService,
        InstrumentOperationRecord operation,
        InstrumentOperationState targetState,
        string? detail,
        bool requiresRecoveryConfirmation,
        bool releaseActiveSlotAfterUnknown,
        CancellationToken ct)
    {
        await runtimeService.TryAdvanceOperationAsync(
            new AdvanceOperationStateRequest(
                OperationId: operation.OperationId,
                TargetState: targetState,
                ExpectedVersion: operation.Version,
                ExpectedAuthorityEpoch: operation.AuthorityEpoch,
                StatusDetail: detail,
                RequiresRecoveryConfirmation: requiresRecoveryConfirmation),
            ct).ConfigureAwait(false);

        if (releaseActiveSlotAfterUnknown && targetState == InstrumentOperationState.Unknown)
        {
            await runtimeService.ReleaseActiveOperationSlotAsync(operation.InstrumentId, operation.OperationId, ct).ConfigureAwait(false);
        }
    }

    private static (Guid OperationGuid, Guid DeviceCommandGuid, string OperationId, string DeviceCommandId) DeriveAutoZeroIdentifiers(string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var opId = Guid.NewGuid();
            var opText = opId.ToString("D");
            return (opId, opId, opText, opText);
        }

        var opHash = SHA256.HashData(Encoding.UTF8.GetBytes($"flowpilot-autozero:{idempotencyKey}"));
        var cmdHash = SHA256.HashData(Encoding.UTF8.GetBytes($"flowpilot-autozero-cmd:{idempotencyKey}"));
        var deterministicOpId = new Guid(opHash.AsSpan(0, 16));
        var deterministicCmdId = new Guid(cmdHash.AsSpan(0, 16));
        return (deterministicOpId, deterministicCmdId, deterministicOpId.ToString("D"), deterministicCmdId.ToString("D"));
    }

    private static IResult AutoZeroConflict(
        string? operationId,
        string? deviceCommandId,
        string mode,
        string status,
        string detail,
        string executionState = "NotExecuted") =>
        Results.Conflict(new AutoZeroInstrumentHttpResponse(
            operationId,
            deviceCommandId,
            mode,
            status,
            executionState,
            detail));

    private sealed record SelectInstrumentHttpRequest(string? InstrumentId = null);

    internal sealed record AutoZeroInstrumentHttpRequest
    {
        public string? InstrumentId { get; init; }
        public string? Mode { get; init; }
        public string? IdempotencyKey { get; init; }
        public string? RequestId { get; init; }
    }

    internal sealed record AutoZeroInstrumentHttpResponse(
        string? OperationId,
        string? DeviceCommandId,
        string Mode,
        string Status,
        string ExecutionState,
        string? Detail);
}
