using System.Security.Cryptography;
using System.Text;
using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Modules.Instruments.Domain;

internal static class AutoZeroPolicy
{
    public const string ActionType = "AutoZero";
    public const string ActionVersionText = "v1";
    public const int ActionVersionNumber = 1;

    public static bool TryParseMode(string? raw, out DeviceAutoZeroMode mode) =>
        AutoZeroModeParser.TryParse(raw, out mode);

    public static (Guid OperationGuid, Guid DeviceCommandGuid, string OperationId, string DeviceCommandId) DeriveIdentifiers(
        string? idempotencyKey)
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

    public static (string? TargetInstrumentId, AutoZeroExecutionResult? Error) ResolveTargetInstrument(
        AutoZeroExecutionRequest request,
        string modeName,
        string defaultInstrumentId)
    {
        var requestedInstrumentId = string.IsNullOrWhiteSpace(request.InstrumentId)
            ? null
            : request.InstrumentId.Trim();
        var targetInstrumentId = requestedInstrumentId
            ?? request.ActiveSelectionInstrumentId
            ?? defaultInstrumentId;

        if (request.UseManagedSelection)
        {
            var activeId = request.ActiveSelectionInstrumentId;
            if (string.IsNullOrWhiteSpace(activeId))
            {
                return (null, Conflict(null, null, modeName, "InstrumentNotSelected",
                    "Select and connect an instrument before running AutoZero."));
            }

            if (requestedInstrumentId is not null && !string.Equals(activeId, requestedInstrumentId, StringComparison.Ordinal))
            {
                return (null, Conflict(null, null, modeName, "InstrumentTargetChanged",
                    "Selected instrument does not match the requested instrumentId."));
            }

            targetInstrumentId = activeId;
        }

        return (targetInstrumentId, null);
    }

    public static AutoZeroExecutionResult? EvaluateSessionGates(
        DeviceHostSessionSnapshot hostSession,
        string targetInstrumentId,
        bool useManagedSelection,
        bool processGateOpen,
        string? processGateReason,
        string modeName)
    {
        if (useManagedSelection && !string.Equals(hostSession.SelectedInstrumentId, targetInstrumentId, StringComparison.Ordinal))
        {
            return Conflict(null, null, modeName, "InstrumentTargetChanged",
                "DeviceHost target instrument does not match the selected instrument.");
        }

        if (!hostSession.ControlStreamConnected || !hostSession.SpectrumStreamConnected)
        {
            return Conflict(null, null, modeName, "DeviceHostDisconnected",
                "DeviceHost control and spectrum streams must both be connected before running AutoZero.");
        }

        if (!processGateOpen)
        {
            return Conflict(null, null, modeName, "GateClosed",
                processGateReason ?? "Server runtime acceptance gate is closed.");
        }

        if (!hostSession.CanAcceptNewOrdinaryWork)
        {
            return Conflict(null, null, modeName, "GateClosed",
                hostSession.LastGateReason ?? "DeviceHost acceptance gate is closed.");
        }

        if (!string.IsNullOrWhiteSpace(hostSession.ActiveOperationId))
        {
            return Conflict(null, null, modeName, "ActiveOperationInProgress",
                $"Instrument is busy with active operation '{hostSession.ActiveOperationId}'.");
        }

        return null;
    }

    public static AutoZeroExecutionResult? EvaluateRuntimeGates(
        InstrumentRuntimeSnapshot? runtime,
        string modeName)
    {
        if (runtime is null || !runtime.CanAcceptNewWork)
        {
            return Conflict(null, null, modeName, "GateClosed",
                runtime?.GateReason ?? "Instrument runtime acceptance gate is closed.");
        }

        if (runtime.ActiveOperationId is not null)
        {
            return Conflict(null, null, modeName, "ActiveOperationInProgress",
                $"Instrument is busy with active operation '{runtime.ActiveOperationId:D}'.");
        }

        return null;
    }

    public static AutoZeroExecutionResult? EvaluateLiveHostGates(
        DeviceHostLiveSessionState liveHostState,
        DeviceHostSessionSnapshot verifiedSession,
        string targetInstrumentId,
        bool useManagedSelection,
        string modeName)
    {
        if (!liveHostState.Reachable)
        {
            return Conflict(null, null, modeName, "DeviceHostDisconnected",
                liveHostState.Detail ?? "DeviceHost is unreachable.");
        }

        if (useManagedSelection && !string.Equals(verifiedSession.SelectedInstrumentId, targetInstrumentId, StringComparison.Ordinal))
        {
            return Conflict(null, null, modeName, "InstrumentTargetChanged",
                "DeviceHost target instrument changed before AutoZero.");
        }

        if (!verifiedSession.ControlStreamConnected || !verifiedSession.SpectrumStreamConnected)
        {
            return Conflict(null, null, modeName, "DeviceHostDisconnected",
                "DeviceHost streams disconnected before AutoZero.");
        }

        if (!verifiedSession.CanAcceptNewOrdinaryWork)
        {
            return Conflict(null, null, modeName, "GateClosed",
                verifiedSession.LastGateReason ?? "DeviceHost acceptance gate closed before AutoZero.");
        }

        if (!string.IsNullOrWhiteSpace(liveHostState.ActiveOperationId))
        {
            return Conflict(null, null, modeName, "ActiveOperationInProgress",
                $"Instrument is busy with active operation '{liveHostState.ActiveOperationId}'.");
        }

        if (liveHostState.PendingSpoolChunks > 0 || verifiedSession.RequiresReconciliation)
        {
            return Conflict(null, null, modeName, "ReconciliationRequired",
                "Complete pending spool handoff and reconciliation before running AutoZero.");
        }

        if (liveHostState.InstrumentLinkState != InstrumentLinkState.Connected ||
            !string.Equals(liveHostState.InstrumentState, "Idle", StringComparison.OrdinalIgnoreCase))
        {
            return Conflict(null, null, modeName, "InstrumentNotConnectedOrIdle",
                $"AutoZero requires InstrumentLinkState=CONNECTED and InstrumentState=Idle (actual: {HostStatusCodeFormatter.ToWireCode(liveHostState.InstrumentLinkState)} / {liveHostState.InstrumentState}).");
        }

        return null;
    }

    public static string MapArmFailureStatus(ArmOperationStatus status) => status switch
    {
        ArmOperationStatus.InstrumentBusy => "ActiveOperationInProgress",
        ArmOperationStatus.UnknownOperationBlocking => "ReconciliationRequired",
        ArmOperationStatus.InstrumentNotFound => "InstrumentNotFound",
        _ => "GateClosed",
    };

    public static AutoZeroExecutionResult? TryMapExistingOperation(
        InstrumentOperationRecord existingOp,
        string targetInstrumentId,
        string modeName,
        string expectedDigest)
    {
        var opId = existingOp.OperationId.ToString("D");
        var cmdId = existingOp.DeviceCommandId.ToString("D");

        if (!string.Equals(existingOp.ActionType, ActionType, StringComparison.Ordinal) ||
            !string.Equals(existingOp.InstrumentId, targetInstrumentId, StringComparison.Ordinal) ||
            !string.Equals(existingOp.SemanticDigest, expectedDigest, StringComparison.Ordinal))
        {
            return Conflict(opId, cmdId, modeName, "SemanticConflict",
                "Idempotency key was already used with a different action, instrument target, or AutoZero mode.",
                DeviceOperationState.SemanticConflict.ToString());
        }

        if (existingOp.State == InstrumentOperationState.Completed)
        {
            return new AutoZeroExecutionResult(
                AutoZeroExecutionOutcome.Completed,
                opId,
                cmdId,
                modeName,
                "IdempotentReplay",
                DeviceOperationState.Completed.ToString(),
                existingOp.StatusDetail);
        }

        if (existingOp.State == InstrumentOperationState.Failed)
        {
            var isNotExecuted = existingOp.StatusDetail?.StartsWith("NotExecuted:", StringComparison.Ordinal) == true;
            return Conflict(opId, cmdId, modeName,
                isNotExecuted ? "NotExecuted" : "Failed",
                existingOp.StatusDetail ?? "Original AutoZero operation failed.",
                isNotExecuted ? DeviceOperationState.NotExecuted.ToString() : DeviceOperationState.Failed.ToString());
        }

        if (existingOp.State == InstrumentOperationState.Unknown)
        {
            return Conflict(opId, cmdId, modeName, "Unknown",
                existingOp.StatusDetail ?? "Original AutoZero operation outcome is Unknown; reconcile and confirm before retrying.",
                DeviceOperationState.Unknown.ToString());
        }

        if (existingOp.State == InstrumentOperationState.Interrupted)
        {
            return Conflict(opId, cmdId, modeName, "Interrupted",
                existingOp.StatusDetail ?? "Original AutoZero operation was interrupted.",
                DeviceOperationState.Interrupted.ToString());
        }

        return null;
    }

    public static AutoZeroExecutionResult Conflict(
        string? operationId,
        string? deviceCommandId,
        string mode,
        string status,
        string detail,
        string executionState = "NotExecuted") =>
        new(
            AutoZeroExecutionOutcome.Conflict,
            operationId,
            deviceCommandId,
            mode,
            status,
            executionState,
            detail);
}
