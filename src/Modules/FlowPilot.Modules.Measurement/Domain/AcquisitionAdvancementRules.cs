using FlowPilot.Modules.Measurement.Contracts;

namespace FlowPilot.Modules.Measurement.Domain;

/// <summary>
/// Pure domain rules for acquisition advancement timing, stop handling, retry equivalence,
/// optical verification comparison, and terminal settlement decisions.
/// </summary>
internal static class AcquisitionAdvancementRules
{
    public static readonly TimeSpan DefaultRescanInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan DefaultActivePollDelay = TimeSpan.FromMilliseconds(50);
    public const int MinPageLimit = 1;
    public const int MaxPageLimit = 200;

    public static TimeSpan ResolveRescanInterval(TimeSpan configured) =>
        configured > TimeSpan.Zero ? configured : DefaultRescanInterval;

    public static TimeSpan ResolveActivePollDelay(TimeSpan configured) =>
        configured > TimeSpan.Zero ? configured : DefaultActivePollDelay;

    public static int ClampPageLimit(int configured) =>
        Math.Clamp(configured, MinPageLimit, MaxPageLimit);

    public static StopAcquisitionStatus MapStopStatus(PortStopStatus status) => status switch
    {
        PortStopStatus.Stopped or PortStopStatus.StopLogDegradedStopped or PortStopStatus.AlreadyCompleted => StopAcquisitionStatus.StopRequested,
        PortStopStatus.TimedOutIsolated => StopAcquisitionStatus.StopRequested,
        _ => StopAcquisitionStatus.Failed,
    };

    public static bool ShouldMarkUnknownOnStopTimeout(
        PortStopStatus stopStatus,
        PortOperationExecutionState operationState) =>
        stopStatus == PortStopStatus.TimedOutIsolated &&
        !AcquisitionStateMachine.IsTerminalOperation(operationState);

    public static bool ShouldEnterCompleting(
        PortOperationExecutionState executionState,
        uint unackedChunkCount,
        bool drainedAllUnacked) =>
        AcquisitionStateMachine.IsTerminalOperation(executionState) &&
        (unackedChunkCount == 0 || drainedAllUnacked);

    public static bool RequiresRecoveryConfirmation(
        PortOperationExecutionState executionState,
        bool hostFlag) =>
        executionState == PortOperationExecutionState.Unknown || hostFlag;

    public static bool IsOperationAlreadyAtTargetOrTerminal(
        PortOperationExecutionState targetState,
        PortOperationExecutionState refreshedState) =>
        refreshedState == targetState ||
        (AcquisitionStateMachine.IsTerminalOperation(targetState) &&
         AcquisitionStateMachine.IsTerminalOperation(refreshedState));

    public static bool ShouldPublishAsPartial(
        AcquisitionState finalAcquisitionState,
        int totalPoints,
        int expectedPointCount) =>
        finalAcquisitionState != AcquisitionState.Completed || totalPoints < expectedPointCount;

    public static PublishedSettlementDecision DecidePublishedSettlement(
        AcquisitionState finalAcquisitionState,
        bool artifactIsPartial,
        string? evidenceStatusDetail)
    {
        var coverage = artifactIsPartial ? SpectrumCoverageState.Partial : SpectrumCoverageState.Full;
        var failureReason = finalAcquisitionState == AcquisitionState.Completed ? null : evidenceStatusDetail;
        // Release instrument_runtime.active_operation_id ONLY after partial .sp Artifact and terminal Unknown settle.
        var releaseActiveOperationSlot = finalAcquisitionState == AcquisitionState.Unknown;

        return new PublishedSettlementDecision(coverage, failureReason, releaseActiveOperationSlot);
    }

    public static EmptySettlementDecision DecideEmptySettlement(
        AcquisitionState finalAcquisitionState,
        string? evidenceStatusDetail)
    {
        var settledTerminalState = finalAcquisitionState == AcquisitionState.Completed
            ? AcquisitionState.Failed
            : finalAcquisitionState;
        var failureReason = evidenceStatusDetail ?? "No spectrum points received.";
        var releaseActiveOperationSlot = settledTerminalState == AcquisitionState.Unknown;

        return new EmptySettlementDecision(
            settledTerminalState,
            SpectrumCoverageState.None,
            failureReason,
            releaseActiveOperationSlot);
    }

    public static bool AreOpticalEvidenceEquivalent(
        OpticalVerificationEvidence? left,
        OpticalVerificationEvidence? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        return string.Equals(left.Stage, right.Stage, StringComparison.Ordinal) &&
               string.Equals(left.BlockingReason, right.BlockingReason, StringComparison.Ordinal) &&
               left.SlitApplied == right.SlitApplied &&
               left.VerifiedSlitPositionIndex == right.VerifiedSlitPositionIndex &&
               Nullable.Equals(left.VerifiedSlitBandwidthNm, right.VerifiedSlitBandwidthNm) &&
               left.LampsApplied == right.LampsApplied &&
               left.VerifiedUvLampEnabled == right.VerifiedUvLampEnabled &&
               left.VerifiedVisibleLampEnabled == right.VerifiedVisibleLampEnabled &&
               left.LampSwitchApplied == right.LampSwitchApplied &&
               left.VerifiedLampSwitchWavelengthNm == right.VerifiedLampSwitchWavelengthNm &&
               left.SpeedApplied == right.SpeedApplied &&
               left.VerifiedScanSpeedCode == right.VerifiedScanSpeedCode &&
               left.ReadinessVerified == right.ReadinessVerified &&
               left.BaselineOrReferenceVerified == right.BaselineOrReferenceVerified &&
               (left.UnverifiedFields ?? []).SequenceEqual(right.UnverifiedFields ?? [], StringComparer.Ordinal);
    }
}

internal sealed record PublishedSettlementDecision(
    SpectrumCoverageState Coverage,
    string? FailureReason,
    bool ReleaseActiveOperationSlot);

internal sealed record EmptySettlementDecision(
    AcquisitionState FinalState,
    SpectrumCoverageState Coverage,
    string FailureReason,
    bool ReleaseActiveOperationSlot);
