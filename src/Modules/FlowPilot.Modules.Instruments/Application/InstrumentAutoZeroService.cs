using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Domain;

namespace FlowPilot.Modules.Instruments.Application;

internal sealed class InstrumentAutoZeroService(
    IDeviceHostGateway deviceHostGateway,
    IInstrumentRuntimeService? runtimeService,
    InstrumentsPersistenceOptions? options) : IInstrumentAutoZeroService
{
    public async Task<AutoZeroExecutionResult> ExecuteAsync(
        AutoZeroExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.ComputeDigest);

        var modeName = request.Mode.ToString();
        var (targetInstrumentId, targetError) = AutoZeroPolicy.ResolveTargetInstrument(
            request,
            modeName,
            options?.DefaultInstrumentId ?? "inst-phoenix-1");
        if (targetError is not null || targetInstrumentId is null)
        {
            return targetError!;
        }

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : request.IdempotencyKey.Trim();
        var (operationGuid, deviceCommandGuid, operationId, deviceCommandId) = AutoZeroPolicy.DeriveIdentifiers(idempotencyKey);
        var digest = request.ComputeDigest(targetInstrumentId, modeName);

        if (runtimeService is not null && idempotencyKey is not null)
        {
            var existingOp = await runtimeService.GetOperationAsync(operationGuid, cancellationToken).ConfigureAwait(false);
            if (existingOp is not null)
            {
                return await ReconcileOrReplayExistingAsync(
                    existingOp,
                    targetInstrumentId,
                    modeName,
                    digest,
                    runtimeService,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        var hostSession = deviceHostGateway.GetSessionSnapshot();
        if (AutoZeroPolicy.EvaluateSessionGates(
                hostSession,
                targetInstrumentId,
                request.UseManagedSelection,
                request.ProcessGateOpen,
                request.ProcessGateReason,
                modeName) is { } sessionError)
        {
            return sessionError;
        }

        if (runtimeService is not null)
        {
            var runtime = await runtimeService.GetRuntimeAsync(targetInstrumentId, cancellationToken).ConfigureAwait(false);
            if (AutoZeroPolicy.EvaluateRuntimeGates(runtime, modeName) is { } runtimeError)
            {
                return runtimeError;
            }
        }

        var liveHostState = await deviceHostGateway.QueryHostSessionStateAsync(cancellationToken).ConfigureAwait(false);
        var verifiedSession = deviceHostGateway.GetSessionSnapshot();
        if (AutoZeroPolicy.EvaluateLiveHostGates(
                liveHostState,
                verifiedSession,
                targetInstrumentId,
                request.UseManagedSelection,
                modeName) is { } liveError)
        {
            return liveError;
        }

        InstrumentOperationRecord? armedOp = null;
        if (runtimeService is not null)
        {
            var armResult = await runtimeService.TryArmOperationAsync(
                new ArmOperationRequest(
                    OperationId: operationGuid,
                    InstrumentId: targetInstrumentId,
                    DeviceCommandId: deviceCommandGuid,
                    ActionType: AutoZeroPolicy.ActionType,
                    ActionVersion: AutoZeroPolicy.ActionVersionNumber,
                    SemanticDigest: digest,
                    ConnectionSessionId: verifiedSession.ConnectionSessionId,
                    AccessSessionId: verifiedSession.AccessSessionId),
                cancellationToken).ConfigureAwait(false);

            if (armResult.Status == ArmOperationStatus.IdempotencyConflict)
            {
                var racedOp = await runtimeService.GetOperationAsync(operationGuid, cancellationToken).ConfigureAwait(false);
                if (racedOp is not null)
                {
                    return await ReconcileOrReplayExistingAsync(
                        racedOp,
                        targetInstrumentId,
                        modeName,
                        digest,
                        runtimeService,
                        cancellationToken).ConfigureAwait(false);
                }

                return AutoZeroPolicy.Conflict(
                    operationId,
                    deviceCommandId,
                    modeName,
                    "SemanticConflict",
                    "AutoZero idempotency key conflicted with an existing operation.",
                    DeviceOperationState.SemanticConflict.ToString());
            }

            if (armResult.Status != ArmOperationStatus.Armed || armResult.Operation is null)
            {
                return AutoZeroPolicy.Conflict(
                    null,
                    null,
                    modeName,
                    AutoZeroPolicy.MapArmFailureStatus(armResult.Status),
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
                    ActionType: AutoZeroPolicy.ActionType,
                    ActionVersion: AutoZeroPolicy.ActionVersionText,
                    SemanticDigest: digest,
                    Mode: request.Mode,
                    ExpectedConnectionSessionId: armedOp?.ConnectionSessionId ?? verifiedSession.ConnectionSessionId,
                    ExpectedAccessSessionId: armedOp?.AccessSessionId ?? verifiedSession.AccessSessionId,
                    AuthorityEpoch: armedOp?.AuthorityEpoch ?? verifiedSession.AuthorityEpoch),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException or OperationCanceledException)
        {
            var detail = $"AutoZero dispatch interrupted ({ex.Message}). Do not retry before reconciling instrument state.";
            if (armedOp is not null && runtimeService is not null)
            {
                // Keep active_operation_id held because DeviceHost may still be executing the command.
                await TryAdvanceOperationAsync(
                    runtimeService,
                    armedOp,
                    InstrumentOperationState.Unknown,
                    detail,
                    requiresRecoveryConfirmation: true,
                    releaseActiveSlotAfterUnknown: false,
                    CancellationToken.None).ConfigureAwait(false);
            }

            return AutoZeroPolicy.Conflict(
                operationId,
                deviceCommandId,
                modeName,
                "Unknown",
                detail,
                DeviceOperationState.Unknown.ToString());
        }

        var execState = result.ExecutionState.ToString();
        if (result.ExecutionState == DeviceOperationState.Completed &&
            result.Status is DeviceCommandStatus.Accepted or DeviceCommandStatus.IdempotentReplay)
        {
            if (armedOp is not null && runtimeService is not null)
            {
                await TryAdvanceOperationAsync(
                    runtimeService,
                    armedOp,
                    InstrumentOperationState.Completed,
                    result.Detail,
                    requiresRecoveryConfirmation: false,
                    releaseActiveSlotAfterUnknown: false,
                    CancellationToken.None).ConfigureAwait(false);
            }

            var status = result.Status == DeviceCommandStatus.IdempotentReplay ? "IdempotentReplay" : "Completed";
            return new AutoZeroExecutionResult(
                AutoZeroExecutionOutcome.Completed,
                result.OperationId,
                result.DeviceCommandId,
                modeName,
                status,
                execState,
                result.Detail);
        }

        if (result.Status is DeviceCommandStatus.Accepted or DeviceCommandStatus.IdempotentReplay &&
            result.ExecutionState is DeviceOperationState.InFlight or DeviceOperationState.PreInvokeJournaled)
        {
            if (armedOp is not null && runtimeService is not null)
            {
                await TryAdvanceOperationAsync(
                    runtimeService,
                    armedOp,
                    InstrumentOperationState.Running,
                    result.Detail,
                    requiresRecoveryConfirmation: false,
                    releaseActiveSlotAfterUnknown: false,
                    CancellationToken.None).ConfigureAwait(false);
            }

            return new AutoZeroExecutionResult(
                AutoZeroExecutionOutcome.Accepted,
                result.OperationId,
                result.DeviceCommandId,
                modeName,
                result.Status.ToString(),
                execState,
                result.Detail);
        }

        if (armedOp is not null && runtimeService is not null)
        {
            if (result.ExecutionState == DeviceOperationState.Unknown)
            {
                // DeviceHost finished the exchange with Unknown; release active slot so operator confirmation is not stuck on BlockedByReconciling.
                await TryAdvanceOperationAsync(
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
                await TryAdvanceOperationAsync(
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
                await TryAdvanceOperationAsync(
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
        return AutoZeroPolicy.Conflict(
            result.OperationId,
            result.DeviceCommandId,
            modeName,
            conflictStatus,
            result.Detail ?? string.Empty,
            execState);
    }

    private async Task<AutoZeroExecutionResult> ReconcileOrReplayExistingAsync(
        InstrumentOperationRecord existingOp,
        string targetInstrumentId,
        string modeName,
        string expectedDigest,
        IInstrumentRuntimeService runtime,
        CancellationToken ct)
    {
        if (AutoZeroPolicy.TryMapExistingOperation(existingOp, targetInstrumentId, modeName, expectedDigest) is { } terminal)
        {
            return terminal;
        }

        var opId = existingOp.OperationId.ToString("D");
        var cmdId = existingOp.DeviceCommandId.ToString("D");

        DeviceOperationQueryResult query;
        try
        {
            query = await deviceHostGateway.QueryOperationAsync(opId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException or OperationCanceledException)
        {
            return AutoZeroPolicy.Conflict(
                opId,
                cmdId,
                modeName,
                "Unknown",
                $"Original AutoZero operation '{opId}' is unresolved and DeviceHost could not be queried ({ex.Message}). Do not retry before reconciling.",
                DeviceOperationState.Unknown.ToString());
        }

        if (!query.Found)
        {
            return AutoZeroPolicy.Conflict(
                opId,
                cmdId,
                modeName,
                "Unknown",
                $"Original AutoZero operation '{opId}' was admitted by Server but not found in DeviceHost journal. Absence does not prove non-execution; reconcile before retrying.",
                DeviceOperationState.Unknown.ToString());
        }

        return query.ExecutionState switch
        {
            DeviceOperationState.Completed => await FinishReconciledAsync(
                runtime, existingOp, InstrumentOperationState.Completed, query.Detail, false, false,
                new AutoZeroExecutionResult(AutoZeroExecutionOutcome.Completed, opId, cmdId, modeName, "IdempotentReplay", DeviceOperationState.Completed.ToString(), query.Detail)),
            DeviceOperationState.Failed => await FinishReconciledAsync(
                runtime, existingOp, InstrumentOperationState.Failed, query.Detail, false, false,
                AutoZeroPolicy.Conflict(opId, cmdId, modeName, "Failed", query.Detail ?? "AutoZero failed on DeviceHost.", DeviceOperationState.Failed.ToString())),
            DeviceOperationState.NotExecuted => await FinishReconciledAsync(
                runtime, existingOp, InstrumentOperationState.Failed, $"NotExecuted: {query.Detail ?? "Command was not executed."}", false, false,
                AutoZeroPolicy.Conflict(opId, cmdId, modeName, "NotExecuted", query.Detail ?? "AutoZero was not executed.", DeviceOperationState.NotExecuted.ToString())),
            DeviceOperationState.Unknown => await FinishReconciledAsync(
                runtime, existingOp, InstrumentOperationState.Unknown, query.Detail, true, true,
                AutoZeroPolicy.Conflict(opId, cmdId, modeName, "Unknown", query.Detail ?? "AutoZero outcome is Unknown on DeviceHost.", DeviceOperationState.Unknown.ToString())),
            DeviceOperationState.InFlight or DeviceOperationState.PreInvokeJournaled =>
                new AutoZeroExecutionResult(AutoZeroExecutionOutcome.Accepted, opId, cmdId, modeName, "InFlight", query.ExecutionState.ToString(), query.Detail),
            _ => AutoZeroPolicy.Conflict(opId, cmdId, modeName, query.ExecutionState.ToString(), query.Detail ?? "AutoZero reconciliation returned an unexpected state.", query.ExecutionState.ToString()),
        };
    }

    private static async Task<AutoZeroExecutionResult> FinishReconciledAsync(
        IInstrumentRuntimeService runtime,
        InstrumentOperationRecord existingOp,
        InstrumentOperationState targetState,
        string? detail,
        bool requiresRecoveryConfirmation,
        bool releaseActiveSlotAfterUnknown,
        AutoZeroExecutionResult response)
    {
        await TryAdvanceOperationAsync(
            runtime,
            existingOp,
            targetState,
            detail,
            requiresRecoveryConfirmation,
            releaseActiveSlotAfterUnknown,
            CancellationToken.None).ConfigureAwait(false);
        return response;
    }

    private static async Task TryAdvanceOperationAsync(
        IInstrumentRuntimeService runtime,
        InstrumentOperationRecord operation,
        InstrumentOperationState targetState,
        string? detail,
        bool requiresRecoveryConfirmation,
        bool releaseActiveSlotAfterUnknown,
        CancellationToken ct)
    {
        await runtime.TryAdvanceOperationAsync(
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
            await runtime.ReleaseActiveOperationSlotAsync(operation.InstrumentId, operation.OperationId, ct).ConfigureAwait(false);
        }
    }
}
