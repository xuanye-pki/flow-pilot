using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Modules.Instruments.Domain;

/// <summary>
/// Pure domain policy governing instrument acceptance gates, restart reconciliation resets,
/// arm eligibility, and PreSecurityTechnicalConfirmation invariants.
/// </summary>
internal static class InstrumentGatePolicy
{
    public static bool ShouldResetToReconcilingOnRestart(
        InstrumentRuntimeSnapshot existing,
        bool openGateImmediately)
    {
        if (openGateImmediately)
        {
            return false;
        }

        return !existing.HasUnknownOperation &&
               !string.Equals(existing.GateState, InstrumentGateStates.BlockedUnknownOperation, StringComparison.Ordinal);
    }

    public static (string GateState, string? GateReason, bool RequiresConfirmation) EvaluateGateTransition(
        InstrumentRuntimeSnapshot current,
        string requestedGateState,
        string? requestedGateReason,
        bool requestedRequiresConfirmation,
        long? hostGeneration)
    {
        if (requestedGateState == InstrumentGateStates.BlockedCommunication)
        {
            return (requestedGateState, requestedGateReason,
                current.RequiresOperatorConfirmation || requestedRequiresConfirmation);
        }

        if (current.HasUnknownOperation &&
            string.Equals(requestedGateState, InstrumentGateStates.Open, StringComparison.Ordinal))
        {
            return (
                InstrumentGateStates.BlockedUnknownOperation,
                "Unresolved Unknown operation blocks new acceptance.",
                requestedRequiresConfirmation);
        }

        if (hostGeneration.HasValue && current.HostGeneration > 0 &&
            hostGeneration.Value != current.HostGeneration && requestedGateState == InstrumentGateStates.Open)
        {
            return (InstrumentGateStates.BlockedReconciling,
                "DeviceHost generation changed; current session and original responsibilities require verification.",
                requestedRequiresConfirmation);
        }

        return (requestedGateState, requestedGateReason, requestedRequiresConfirmation);
    }

    public static bool ShouldIncrementAuthorityEpochOnGateTransition(
        InstrumentRuntimeSnapshot current,
        string effectiveGateState,
        bool effectiveRequiresConfirmation)
    {
        if (string.Equals(effectiveGateState, InstrumentGateStates.BlockedCommunication, StringComparison.Ordinal))
        {
            // Increment once when communication drop revokes ordinary acceptance.
            return !string.Equals(current.GateState, InstrumentGateStates.BlockedCommunication, StringComparison.Ordinal);
        }

        if (string.Equals(effectiveGateState, InstrumentGateStates.BlockedUnknownOperation, StringComparison.Ordinal))
        {
            return !string.Equals(current.GateState, InstrumentGateStates.BlockedUnknownOperation, StringComparison.Ordinal);
        }

        if (string.Equals(current.GateState, InstrumentGateStates.Open, StringComparison.Ordinal) &&
            (!string.Equals(effectiveGateState, InstrumentGateStates.Open, StringComparison.Ordinal) || effectiveRequiresConfirmation))
        {
            return true;
        }

        if (string.Equals(effectiveGateState, InstrumentGateStates.BlockedReconciling, StringComparison.Ordinal) &&
            string.Equals(current.GateState, InstrumentGateStates.BlockedOperatorConfirmation, StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    public static (ArmOperationStatus Status, string? DiagnosticMessage) EvaluateArmEligibility(
        InstrumentRuntimeSnapshot runtime)
    {
        if (runtime.HasUnknownOperation ||
            string.Equals(runtime.GateState, InstrumentGateStates.BlockedUnknownOperation, StringComparison.Ordinal))
        {
            return (
                ArmOperationStatus.UnknownOperationBlocking,
                "An unresolved Unknown operation is blocking new acquisition acceptance.");
        }

        if (!string.Equals(runtime.GateState, InstrumentGateStates.Open, StringComparison.Ordinal) ||
            runtime.RequiresOperatorConfirmation)
        {
            return (
                ArmOperationStatus.GateClosed,
                runtime.GateReason ?? $"Instrument gate is '{runtime.GateState}' (requiresConfirmation={runtime.RequiresOperatorConfirmation}).");
        }

        if (runtime.ActiveOperationId is not null)
        {
            return (
                ArmOperationStatus.InstrumentBusy,
                $"Instrument '{runtime.InstrumentId}' already has active operation '{runtime.ActiveOperationId:D}'.");
        }

        return (ArmOperationStatus.Armed, null);
    }

    public static (TechnicalConfirmationStatus Status, string? DiagnosticMessage) EvaluateTechnicalConfirmation(
        InstrumentRuntimeSnapshot runtime,
        long expectedRuntimeVersion,
        IReadOnlyList<Guid> pendingOperationIds,
        IReadOnlyList<Guid>? confirmedOperationIds)
    {
        if (string.Equals(runtime.GateState, InstrumentGateStates.BlockedCommunication, StringComparison.Ordinal))
        {
            return (
                TechnicalConfirmationStatus.BlockedByCommunicationDown,
                "DeviceHost communication is currently down; reconnect and reconcile before confirming.");
        }

        if (string.Equals(runtime.GateState, InstrumentGateStates.BlockedReconciling, StringComparison.Ordinal) ||
            runtime.ActiveOperationId is not null)
        {
            return (
                TechnicalConfirmationStatus.BlockedByReconciling,
                runtime.ActiveOperationId is not null
                    ? $"Active unreconciled operation '{runtime.ActiveOperationId:D}' is still present; wait until reconciliation completes before confirming."
                    : "Reconciliation is still in progress; wait until reconciliation completes before confirming.");
        }

        if (runtime.Version != expectedRuntimeVersion)
        {
            return (
                TechnicalConfirmationStatus.RejectedStaleVersion,
                $"Stale runtime version: expected {expectedRuntimeVersion}, actual is {runtime.Version}.");
        }

        var providedList = confirmedOperationIds ?? [];
        var providedSet = new HashSet<Guid>();
        foreach (var id in providedList)
        {
            if (id == Guid.Empty || !providedSet.Add(id))
            {
                return (
                    TechnicalConfirmationStatus.RejectedOperationSetMismatch,
                    "ConfirmedOperationIds contains an empty or duplicate operation ID.");
            }
        }

        var expectedSet = pendingOperationIds.ToHashSet();
        if (!expectedSet.SetEquals(providedSet))
        {
            return (
                TechnicalConfirmationStatus.RejectedOperationSetMismatch,
                $"ConfirmedOperationIds mismatch: expected [{string.Join(", ", expectedSet.Select(id => id.ToString("D")))}], received [{string.Join(", ", providedSet.Select(id => id.ToString("D")))}].");
        }

        if (expectedSet.Count == 0 && !runtime.RequiresOperatorConfirmation)
        {
            return (
                TechnicalConfirmationStatus.RejectedNoPendingConfirmation,
                "There is no pending recovery action to confirm.");
        }

        return (TechnicalConfirmationStatus.Confirmed, null);
    }

    public static bool CanSubmitConfirmation(
        InstrumentRuntimeSnapshot runtime,
        DeviceHostSessionSnapshot hostSession,
        bool processRequiresOperatorConfirmation = false)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(hostSession);

        var requiresConfirmation = runtime.RequiresOperatorConfirmation || processRequiresOperatorConfirmation;
        var hasUnknownOp = runtime.HasUnknownOperation;
        var dualStreamConnected = hostSession.ControlStreamConnected && hostSession.SpectrumStreamConnected;
        var hostConnectedAndIdle =
            hostSession.InstrumentLinkState == InstrumentLinkState.Connected &&
            string.Equals(hostSession.InstrumentState, "Idle", StringComparison.OrdinalIgnoreCase);
        var needsConfirmation =
            !string.Equals(runtime.GateState, InstrumentGateStates.Open, StringComparison.Ordinal) ||
            requiresConfirmation ||
            hasUnknownOp;

        return dualStreamConnected &&
               hostConnectedAndIdle &&
               !hostSession.RecoveryRevocationPending &&
               hostSession.BlockingReasons?.Any(reason => !reason.AllowsRecoveryConfirmation) != true &&
               !hostSession.RequiresReconciliation &&
               hostSession.PendingSpoolChunks == 0 &&
               string.IsNullOrWhiteSpace(hostSession.ActiveOperationId) &&
               !string.Equals(runtime.GateState, InstrumentGateStates.BlockedCommunication, StringComparison.Ordinal) &&
               !string.Equals(runtime.GateState, InstrumentGateStates.BlockedReconciling, StringComparison.Ordinal) &&
               runtime.ActiveOperationId is null &&
               needsConfirmation &&
               (requiresConfirmation ||
                hasUnknownOp ||
                hostSession.RequiresOperatorConfirmation ||
                string.Equals(runtime.GateState, InstrumentGateStates.BlockedOperatorConfirmation, StringComparison.Ordinal) ||
                string.Equals(runtime.GateState, InstrumentGateStates.BlockedUnknownOperation, StringComparison.Ordinal));
    }
}
