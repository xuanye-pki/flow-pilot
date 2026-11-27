using FlowPilot.Modules.ScientificData.Contracts.Storage;

namespace FlowPilot.Modules.ScientificData.Domain;

/// <summary>
/// Pure domain lifecycle invariants for ScientificData CommitOperations.
/// </summary>
internal static class CommitLifecyclePolicy
{
    public static CommitOperationState ParseState(string state) => state switch
    {
        "Staging" => CommitOperationState.Staging,
        "Sealing" => CommitOperationState.Sealing,
        "Committed" => CommitOperationState.Committed,
        "ClosedFailed" => CommitOperationState.ClosedFailed,
        _ => throw new InvalidOperationException($"Unknown CommitOperation state '{state}'."),
    };

    public static bool CanAcceptChunks(CommitOperationState state) =>
        state == CommitOperationState.Staging;

    public static bool CanCleanupStaging(CommitOperationState state) =>
        state is CommitOperationState.Committed or CommitOperationState.ClosedFailed;
}
