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
               !existing.IsExclusivityLost &&
               !string.Equals(existing.GateState, InstrumentGateStates.BlockedUnknownOperation, StringComparison.Ordinal) &&
               !string.Equals(existing.GateState, InstrumentGateStates.BlockedExclusivityLost, StringComparison.Ordinal);
    }

    public static (string GateState, string? GateReason, bool RequiresConfirmation) EvaluateGateTransition(
        InstrumentRuntimeSnapshot current,
        string requestedGateState,
        string? requestedGateReason,
        bool requestedRequiresConfirmation,
        long? hostGeneration,
        bool isExclusivityLost,
        string? exclusivityLossReason)
    {
        if (isExclusivityLost)
        {
            return (
                InstrumentGateStates.BlockedExclusivityLost,
                exclusivityLossReason ?? "Server exclusivity lock lost.",
                requestedRequiresConfirmation);
        }

        if (current.HasUnknownOperation &&
            string.Equals(requestedGateState, InstrumentGateStates.Open, StringComparison.Ordinal))
        {
            return (
                InstrumentGateStates.BlockedUnknownOperation,
                "Unresolved Unknown operation blocks new acceptance.",
                requestedRequiresConfirmation);
        }

        if (hostGeneration.HasValue &&
            current.HostGeneration > 0 &&
            hostGeneration.Value != current.HostGeneration &&
            string.Equals(requestedGateState, InstrumentGateStates.Open, StringComparison.Ordinal))
        {
            // FT-15: A HostGeneration jump MUST NOT automatically reopen ordinary execution rights.
            return (
                InstrumentGateStates.BlockedOperatorConfirmation,
                $"HostGeneration changed ({current.HostGeneration} -> {hostGeneration.Value}); operator confirmation required.",
                true);
        }

        return (requestedGateState, requestedGateReason, requestedRequiresConfirmation);
    }

    public static (ArmOperationStatus Status, string? DiagnosticMessage) EvaluateArmEligibility(
        InstrumentRuntimeSnapshot runtime,
        bool isExclusivityLost,
        string? exclusivityLossReason)
    {
        if (isExclusivityLost ||
            string.Equals(runtime.GateState, InstrumentGateStates.BlockedExclusivityLost, StringComparison.Ordinal))
        {
            return (
                ArmOperationStatus.ExclusivityLost,
                exclusivityLossReason ?? runtime.GateReason ?? "Server exclusivity lock lost.");
        }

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
        bool isExclusivityLost)
    {
        if (isExclusivityLost ||
            string.Equals(runtime.GateState, InstrumentGateStates.BlockedExclusivityLost, StringComparison.Ordinal))
        {
            return (
                TechnicalConfirmationStatus.BlockedByExclusivityLoss,
                "Exclusivity loss is irreversible for this Server process; operator confirmation cannot reopen acceptance.");
        }

        if (runtime.HasUnknownOperation ||
            string.Equals(runtime.GateState, InstrumentGateStates.BlockedUnknownOperation, StringComparison.Ordinal))
        {
            return (
                TechnicalConfirmationStatus.BlockedByUnknownOperation,
                "An unresolved Unknown operation exists; operator confirmation cannot bypass Unknown.");
        }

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

        return (TechnicalConfirmationStatus.Confirmed, null);
    }
}
