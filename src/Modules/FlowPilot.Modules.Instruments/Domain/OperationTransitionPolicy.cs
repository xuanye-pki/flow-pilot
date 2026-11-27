using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Modules.Instruments.Domain;

/// <summary>
/// Pure domain transition invariants for instrument operations (FT-04 fencing & terminal-evidence protection).
/// </summary>
internal static class OperationTransitionPolicy
{
    public static bool IsTerminal(InstrumentOperationState state) =>
        state is InstrumentOperationState.Completed
            or InstrumentOperationState.Interrupted
            or InstrumentOperationState.Failed
            or InstrumentOperationState.Unknown;

    public static (AdvanceOperationStatus Status, string? DiagnosticMessage) ValidateAdvance(
        InstrumentOperationRecord currentOp,
        InstrumentRuntimeSnapshot? runtime,
        long expectedVersion,
        long expectedAuthorityEpoch)
    {
        if (currentOp.AuthorityEpoch != expectedAuthorityEpoch ||
            (runtime is not null && runtime.AuthorityEpoch != expectedAuthorityEpoch && !IsTerminal(currentOp.State)))
        {
            return (
                AdvanceOperationStatus.RejectedStaleEpoch,
                $"Stale authority epoch: expected {expectedAuthorityEpoch}, current operation epoch is {currentOp.AuthorityEpoch} (runtime epoch {runtime?.AuthorityEpoch}).");
        }

        if (currentOp.Version != expectedVersion)
        {
            return (
                AdvanceOperationStatus.RejectedStaleVersion,
                $"Stale operation version: expected {expectedVersion}, current is {currentOp.Version}.");
        }

        if (IsTerminal(currentOp.State))
        {
            return (
                AdvanceOperationStatus.RejectedTerminalState,
                $"Operation '{currentOp.OperationId:D}' is already in terminal state '{currentOp.State}'.");
        }

        return (AdvanceOperationStatus.Updated, null);
    }
}
