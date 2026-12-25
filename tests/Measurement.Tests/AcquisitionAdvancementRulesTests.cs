using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Measurement.Domain;

namespace FlowPilot.Modules.Measurement.Tests;

public sealed class AcquisitionAdvancementRulesTests
{
    [Theory]
    [InlineData(0, 2000)]
    [InlineData(-500, 2000)]
    [InlineData(1500, 1500)]
    public void ResolveRescanInterval_UsesConfiguredPositiveOrDefaultTwoSeconds(int configuredMs, int expectedMs)
    {
        var actual = AcquisitionAdvancementRules.ResolveRescanInterval(TimeSpan.FromMilliseconds(configuredMs));
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), actual);
    }

    [Theory]
    [InlineData(0, 50)]
    [InlineData(-10, 50)]
    [InlineData(120, 120)]
    public void ResolveActivePollDelay_UsesConfiguredPositiveOrDefaultFiftyMilliseconds(int configuredMs, int expectedMs)
    {
        var actual = AcquisitionAdvancementRules.ResolveActivePollDelay(TimeSpan.FromMilliseconds(configuredMs));
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), actual);
    }

    [Theory]
    [InlineData(-5, 1)]
    [InlineData(0, 1)]
    [InlineData(50, 50)]
    [InlineData(999, 200)]
    public void ClampPageLimit_ClampsToOneThroughTwoHundred(int configured, int expected)
    {
        Assert.Equal(expected, AcquisitionAdvancementRules.ClampPageLimit(configured));
    }

    [Theory]
    [InlineData(PortStopStatus.Stopped, StopAcquisitionStatus.StopRequested)]
    [InlineData(PortStopStatus.StopLogDegradedStopped, StopAcquisitionStatus.StopRequested)]
    [InlineData(PortStopStatus.AlreadyCompleted, StopAcquisitionStatus.StopRequested)]
    [InlineData(PortStopStatus.TimedOutIsolated, StopAcquisitionStatus.StopRequested)]
    [InlineData(PortStopStatus.TargetNotFound, StopAcquisitionStatus.Failed)]
    [InlineData(PortStopStatus.Failed, StopAcquisitionStatus.Failed)]
    public void MapStopStatus_MapsPortOutcomesToStopAcquisitionStatus(PortStopStatus input, StopAcquisitionStatus expected)
    {
        Assert.Equal(expected, AcquisitionAdvancementRules.MapStopStatus(input));
    }

    [Theory]
    [InlineData(PortStopStatus.TimedOutIsolated, PortOperationExecutionState.Running, true)]
    [InlineData(PortStopStatus.TimedOutIsolated, PortOperationExecutionState.Armed, true)]
    [InlineData(PortStopStatus.TimedOutIsolated, PortOperationExecutionState.Completed, false)]
    [InlineData(PortStopStatus.TimedOutIsolated, PortOperationExecutionState.Unknown, false)]
    [InlineData(PortStopStatus.Stopped, PortOperationExecutionState.Running, false)]
    public void ShouldMarkUnknownOnStopTimeout_OnlyWhenTimedOutAndNotTerminal(
        PortStopStatus stopStatus,
        PortOperationExecutionState operationState,
        bool expected)
    {
        Assert.Equal(expected, AcquisitionAdvancementRules.ShouldMarkUnknownOnStopTimeout(stopStatus, operationState));
    }

    [Theory]
    [InlineData(PortOperationExecutionState.Completed, 0u, false, true)]
    [InlineData(PortOperationExecutionState.Interrupted, 2u, true, true)]
    [InlineData(PortOperationExecutionState.Unknown, 2u, false, false)]
    [InlineData(PortOperationExecutionState.Running, 0u, true, false)]
    public void ShouldEnterCompleting_RequiresTerminalOperationAndNoRemainingUnackedChunks(
        PortOperationExecutionState executionState,
        uint unackedChunkCount,
        bool drainedAllUnacked,
        bool expected)
    {
        Assert.Equal(
            expected,
            AcquisitionAdvancementRules.ShouldEnterCompleting(executionState, unackedChunkCount, drainedAllUnacked));
    }

    [Theory]
    [InlineData(PortOperationExecutionState.Unknown, false, true)]
    [InlineData(PortOperationExecutionState.Interrupted, true, true)]
    [InlineData(PortOperationExecutionState.Completed, false, false)]
    public void RequiresRecoveryConfirmation_IsTrueForUnknownOrHostFlag(
        PortOperationExecutionState executionState,
        bool hostFlag,
        bool expected)
    {
        Assert.Equal(expected, AcquisitionAdvancementRules.RequiresRecoveryConfirmation(executionState, hostFlag));
    }

    [Theory]
    [InlineData(PortOperationExecutionState.Running, PortOperationExecutionState.Running, true)]
    [InlineData(PortOperationExecutionState.Failed, PortOperationExecutionState.Completed, true)]
    [InlineData(PortOperationExecutionState.Failed, PortOperationExecutionState.Unknown, true)]
    [InlineData(PortOperationExecutionState.Failed, PortOperationExecutionState.Running, false)]
    [InlineData(PortOperationExecutionState.Running, PortOperationExecutionState.Armed, false)]
    public void IsOperationAlreadyAtTargetOrTerminal_TreatsTerminalStatesAsSatisfied(
        PortOperationExecutionState targetState,
        PortOperationExecutionState refreshedState,
        bool expected)
    {
        Assert.Equal(
            expected,
            AcquisitionAdvancementRules.IsOperationAlreadyAtTargetOrTerminal(targetState, refreshedState));
    }

    [Theory]
    [InlineData(AcquisitionState.Completed, 10, 10, false)]
    [InlineData(AcquisitionState.Completed, 9, 10, true)]
    [InlineData(AcquisitionState.Interrupted, 10, 10, true)]
    [InlineData(AcquisitionState.Unknown, 10, 10, true)]
    public void ShouldPublishAsPartial_MarksNonCompletedOrShortCountAsPartial(
        AcquisitionState finalState,
        int totalPoints,
        int expectedPointCount,
        bool expectedPartial)
    {
        Assert.Equal(
            expectedPartial,
            AcquisitionAdvancementRules.ShouldPublishAsPartial(finalState, totalPoints, expectedPointCount));
    }

    [Fact]
    public void DecidePublishedSettlement_ClearsFailureReasonOnCompletedAndReleasesSlotOnlyOnUnknown()
    {
        var completed = AcquisitionAdvancementRules.DecidePublishedSettlement(
            AcquisitionState.Completed,
            artifactIsPartial: false,
            evidenceStatusDetail: "ignored-detail");
        Assert.Equal(SpectrumCoverageState.Full, completed.Coverage);
        Assert.Null(completed.FailureReason);
        Assert.False(completed.ReleaseActiveOperationSlot);

        var unknown = AcquisitionAdvancementRules.DecidePublishedSettlement(
            AcquisitionState.Unknown,
            artifactIsPartial: true,
            evidenceStatusDetail: "link dropped");
        Assert.Equal(SpectrumCoverageState.Partial, unknown.Coverage);
        Assert.Equal("link dropped", unknown.FailureReason);
        Assert.True(unknown.ReleaseActiveOperationSlot);
    }

    [Fact]
    public void DecideEmptySettlement_DowngradesCompletedToFailedAndReleasesSlotOnlyOnUnknown()
    {
        var downgraded = AcquisitionAdvancementRules.DecideEmptySettlement(
            AcquisitionState.Completed,
            evidenceStatusDetail: null);
        Assert.Equal(AcquisitionState.Failed, downgraded.FinalState);
        Assert.Equal(SpectrumCoverageState.None, downgraded.Coverage);
        Assert.Equal("No spectrum points received.", downgraded.FailureReason);
        Assert.False(downgraded.ReleaseActiveOperationSlot);

        var unknown = AcquisitionAdvancementRules.DecideEmptySettlement(
            AcquisitionState.Unknown,
            evidenceStatusDetail: "device disconnected");
        Assert.Equal(AcquisitionState.Unknown, unknown.FinalState);
        Assert.Equal(SpectrumCoverageState.None, unknown.Coverage);
        Assert.Equal("device disconnected", unknown.FailureReason);
        Assert.True(unknown.ReleaseActiveOperationSlot);
    }

    [Fact]
    public void AreOpticalEvidenceEquivalent_IgnoresObservedAtTimestampAndComparesFields()
    {
        var t1 = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddSeconds(30);
        var left = CreateEvidence("Verified", unverified: ["lamp"], observedAtUtc: t1);
        var right = CreateEvidence("Verified", unverified: ["lamp"], observedAtUtc: t2);
        var differentStage = CreateEvidence("Blocked", unverified: ["lamp"], observedAtUtc: t1);
        var differentUnverified = CreateEvidence("Verified", unverified: ["slit"], observedAtUtc: t1);

        Assert.True(AcquisitionAdvancementRules.AreOpticalEvidenceEquivalent(left, right));
        Assert.False(AcquisitionAdvancementRules.AreOpticalEvidenceEquivalent(left, differentStage));
        Assert.False(AcquisitionAdvancementRules.AreOpticalEvidenceEquivalent(left, differentUnverified));
        Assert.False(AcquisitionAdvancementRules.AreOpticalEvidenceEquivalent(left, null));
        Assert.True(AcquisitionAdvancementRules.AreOpticalEvidenceEquivalent(null, null));
    }

    private static OpticalVerificationEvidence CreateEvidence(
        string stage,
        IReadOnlyList<string> unverified,
        DateTimeOffset? observedAtUtc) =>
        new(
            Stage: stage,
            BlockingReason: null,
            SlitApplied: true,
            VerifiedSlitPositionIndex: 1,
            VerifiedSlitBandwidthNm: 1.0,
            LampsApplied: true,
            VerifiedUvLampEnabled: true,
            VerifiedVisibleLampEnabled: true,
            LampSwitchApplied: true,
            VerifiedLampSwitchWavelengthNm: 326,
            SpeedApplied: true,
            VerifiedScanSpeedCode: 7,
            ReadinessVerified: true,
            BaselineOrReferenceVerified: false,
            UnverifiedFields: unverified,
            ObservedAtUtc: observedAtUtc);
}
