using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class MethodLifecycleTests
{
    [Fact]
    public void Initial_StartsAsEditableDraftVersionOne()
    {
        MethodLifecycle initial = MethodLifecycle.Initial;

        Assert.Equal("draft", initial.Status);
        Assert.Equal(1, initial.Version);
        Assert.False(initial.IsReadOnly);
        Assert.Equal(new MethodLifecycle("draft", 1), initial);
    }

    [Theory]
    [InlineData("draft", false)]
    [InlineData("unlocked", false)]
    [InlineData("locked", true)]
    [InlineData("reviewed", true)]
    [InlineData("approved", true)]
    [InlineData("Draft", true)]
    [InlineData("DRAFT", true)]
    [InlineData("Locked", true)]
    [InlineData("LOCKED", true)]
    [InlineData("Reviewed", true)]
    [InlineData("REVIEWED", true)]
    [InlineData("Approved", true)]
    [InlineData("APPROVED", true)]
    [InlineData("Unlocked", true)]
    [InlineData(" locked", true)]
    [InlineData("locked ", true)]
    [InlineData("", true)]
    [InlineData("unknown", true)]
    public void IsReadOnly_AllowsEditingOnlyKnownEditableStates(string status, bool expectedReadOnly)
    {
        var lifecycle = new MethodLifecycle(status, 1);

        Assert.Equal(expectedReadOnly, lifecycle.IsReadOnly);
    }

    [Fact]
    public void IsReadOnly_ReturnsTrueForNullStatus()
    {
        var lifecycle = new MethodLifecycle(null!, 1);

        Assert.True(lifecycle.IsReadOnly);
    }

    [Theory]
    [InlineData("draft", 1, "lock", "locked", 1, true)]
    [InlineData("draft", 5, "lock", "locked", 5, true)]
    [InlineData("unlocked", 1, "lock", "locked", 1, true)]
    [InlineData("unlocked", 7, "lock", "locked", 7, true)]
    [InlineData("locked", 1, "review", "reviewed", 1, true)]
    [InlineData("locked", 3, "review", "reviewed", 3, true)]
    [InlineData("locked", 1, "approve", "approved", 1, true)]
    [InlineData("locked", 4, "approve", "approved", 4, true)]
    [InlineData("reviewed", 1, "approve", "approved", 1, true)]
    [InlineData("reviewed", 6, "approve", "approved", 6, true)]
    [InlineData("locked", 1, "unlock", "unlocked", 2, false)]
    [InlineData("locked", 10, "unlock", "unlocked", 11, false)]
    [InlineData("reviewed", 1, "unlock", "unlocked", 2, false)]
    [InlineData("reviewed", 12, "unlock", "unlocked", 13, false)]
    [InlineData("approved", 1, "unlock", "unlocked", 2, false)]
    [InlineData("approved", 99, "unlock", "unlocked", 100, false)]
    public void Transition_AllowsAllLegalPairsAndOnlyIncrementsVersionOnUnlock(
        string initialStatus,
        int initialVersion,
        string action,
        string expectedStatus,
        int expectedVersion,
        bool expectedReadOnly)
    {
        var current = new MethodLifecycle(initialStatus, initialVersion);

        MethodLifecycle? next = current.Transition(action);

        Assert.NotNull(next);
        Assert.Equal(expectedStatus, next!.Status);
        Assert.Equal(expectedVersion, next.Version);
        Assert.Equal(expectedReadOnly, next.IsReadOnly);
        Assert.Equal(new MethodLifecycle(expectedStatus, expectedVersion), next);
        Assert.Equal(initialStatus, current.Status);
        Assert.Equal(initialVersion, current.Version);
    }

    [Theory]
    [InlineData("draft", "review")]
    [InlineData("draft", "approve")]
    [InlineData("draft", "unlock")]
    [InlineData("locked", "lock")]
    [InlineData("reviewed", "lock")]
    [InlineData("reviewed", "review")]
    [InlineData("approved", "lock")]
    [InlineData("approved", "review")]
    [InlineData("approved", "approve")]
    [InlineData("unlocked", "review")]
    [InlineData("unlocked", "approve")]
    [InlineData("unlocked", "unlock")]
    public void Transition_RejectsAllIllegalStatusActionPairs(string status, string action)
    {
        var current = new MethodLifecycle(status, 1);

        Assert.Null(current.Transition(action));
    }

    [Theory]
    [InlineData("", "lock")]
    [InlineData(" ", "lock")]
    [InlineData("Draft", "lock")]
    [InlineData("DRAFT", "lock")]
    [InlineData(" draft", "lock")]
    [InlineData("draft ", "lock")]
    [InlineData("Locked", "review")]
    [InlineData("LOCKED", "approve")]
    [InlineData("LOCKED", "unlock")]
    [InlineData("Reviewed", "approve")]
    [InlineData("REVIEWED", "unlock")]
    [InlineData("Approved", "unlock")]
    [InlineData("APPROVED", "unlock")]
    [InlineData("Unlocked", "lock")]
    [InlineData("UNLOCKED", "lock")]
    [InlineData("archived", "unlock")]
    [InlineData("signed", "approve")]
    public void Transition_RejectsInvalidOrNonLowerCaseStatuses(string status, string action)
    {
        var current = new MethodLifecycle(status, 1);

        Assert.Null(current.Transition(action));
    }

    [Theory]
    [InlineData("lock")]
    [InlineData("review")]
    [InlineData("approve")]
    [InlineData("unlock")]
    public void Transition_RejectsNullStatus(string action)
    {
        var current = new MethodLifecycle(null!, 1);

        Assert.Null(current.Transition(action));
    }

    [Theory]
    [InlineData("draft", "")]
    [InlineData("draft", " ")]
    [InlineData("draft", "Lock")]
    [InlineData("draft", "LOCK")]
    [InlineData("draft", " lock")]
    [InlineData("draft", "lock ")]
    [InlineData("locked", "Review")]
    [InlineData("locked", "REVIEW")]
    [InlineData("locked", "Approve")]
    [InlineData("locked", "APPROVE")]
    [InlineData("locked", "Unlock")]
    [InlineData("locked", "UNLOCK")]
    [InlineData("reviewed", "Approve")]
    [InlineData("approved", "Unlock")]
    [InlineData("unlocked", "Lock")]
    [InlineData("locked", "sign")]
    [InlineData("approved", "archive")]
    public void Transition_RejectsInvalidOrNonLowerCaseActions(string status, string action)
    {
        var current = new MethodLifecycle(status, 1);

        Assert.Null(current.Transition(action));
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("locked")]
    [InlineData("reviewed")]
    [InlineData("approved")]
    [InlineData("unlocked")]
    public void Transition_RejectsNullAction(string status)
    {
        var current = new MethodLifecycle(status, 1);

        Assert.Null(current.Transition(null!));
    }

    [Theory]
    [InlineData("draft", "lock", 0)]
    [InlineData("draft", "lock", -1)]
    [InlineData("draft", "lock", int.MinValue)]
    [InlineData("unlocked", "lock", 0)]
    [InlineData("unlocked", "lock", -5)]
    [InlineData("unlocked", "lock", int.MinValue)]
    [InlineData("locked", "review", 0)]
    [InlineData("locked", "review", -1)]
    [InlineData("locked", "approve", 0)]
    [InlineData("locked", "approve", -1)]
    [InlineData("reviewed", "approve", 0)]
    [InlineData("reviewed", "approve", -1)]
    [InlineData("locked", "unlock", 0)]
    [InlineData("locked", "unlock", -1)]
    [InlineData("locked", "unlock", int.MinValue)]
    [InlineData("reviewed", "unlock", 0)]
    [InlineData("reviewed", "unlock", -1)]
    [InlineData("approved", "unlock", 0)]
    [InlineData("approved", "unlock", -1)]
    [InlineData("approved", "unlock", int.MinValue)]
    public void Transition_RejectsInvalidVersions(string status, string action, int version)
    {
        var current = new MethodLifecycle(status, version);

        Assert.Null(current.Transition(action));
    }

    [Theory]
    [InlineData("draft", "lock", "locked")]
    [InlineData("unlocked", "lock", "locked")]
    [InlineData("locked", "review", "reviewed")]
    [InlineData("locked", "approve", "approved")]
    [InlineData("reviewed", "approve", "approved")]
    public void Transition_AllowsNonIncrementingTransitionsAtMaxVersion(
        string status,
        string action,
        string expectedStatus)
    {
        var current = new MethodLifecycle(status, int.MaxValue);

        MethodLifecycle? next = current.Transition(action);

        Assert.Equal(new MethodLifecycle(expectedStatus, int.MaxValue), next);
    }

    [Theory]
    [InlineData("locked")]
    [InlineData("reviewed")]
    [InlineData("approved")]
    public void Transition_UnlockIncrementsToMaxVersionWhenOneBelowMax(string status)
    {
        var current = new MethodLifecycle(status, int.MaxValue - 1);

        MethodLifecycle? next = current.Transition("unlock");

        Assert.Equal(new MethodLifecycle("unlocked", int.MaxValue), next);
    }

    [Theory]
    [InlineData("locked")]
    [InlineData("reviewed")]
    [InlineData("approved")]
    public void Transition_UnlockRejectsVersionOverflowAtMaxValue(string status)
    {
        var current = new MethodLifecycle(status, int.MaxValue);

        Assert.Null(current.Transition("unlock"));
    }

    [Fact]
    public void Transition_FullLifecycleWorkflow_TracksReadOnlyAndVersionIncrements()
    {
        MethodLifecycle draft = MethodLifecycle.Initial;
        Assert.False(draft.IsReadOnly);

        MethodLifecycle? lockedV1 = draft.Transition("lock");
        Assert.NotNull(lockedV1);
        Assert.Equal(new MethodLifecycle("locked", 1), lockedV1);
        Assert.True(lockedV1!.IsReadOnly);

        MethodLifecycle? reviewedV1 = lockedV1.Transition("review");
        Assert.NotNull(reviewedV1);
        Assert.Equal(new MethodLifecycle("reviewed", 1), reviewedV1);
        Assert.True(reviewedV1!.IsReadOnly);

        MethodLifecycle? approvedV1 = reviewedV1.Transition("approve");
        Assert.NotNull(approvedV1);
        Assert.Equal(new MethodLifecycle("approved", 1), approvedV1);
        Assert.True(approvedV1!.IsReadOnly);

        MethodLifecycle? unlockedV2 = approvedV1.Transition("unlock");
        Assert.NotNull(unlockedV2);
        Assert.Equal(new MethodLifecycle("unlocked", 2), unlockedV2);
        Assert.False(unlockedV2!.IsReadOnly);

        MethodLifecycle? lockedV2 = unlockedV2.Transition("lock");
        Assert.NotNull(lockedV2);
        Assert.Equal(new MethodLifecycle("locked", 2), lockedV2);
        Assert.True(lockedV2!.IsReadOnly);

        MethodLifecycle? approvedV2 = lockedV2.Transition("approve");
        Assert.NotNull(approvedV2);
        Assert.Equal(new MethodLifecycle("approved", 2), approvedV2);
        Assert.True(approvedV2!.IsReadOnly);

        MethodLifecycle? unlockedV3 = approvedV2.Transition("unlock");
        Assert.NotNull(unlockedV3);
        Assert.Equal(new MethodLifecycle("unlocked", 3), unlockedV3);
        Assert.False(unlockedV3!.IsReadOnly);

        MethodLifecycle? lockedV3 = unlockedV3.Transition("lock");
        Assert.NotNull(lockedV3);
        Assert.Equal(new MethodLifecycle("locked", 3), lockedV3);

        MethodLifecycle? unlockedV4 = lockedV3!.Transition("unlock");
        Assert.NotNull(unlockedV4);
        Assert.Equal(new MethodLifecycle("unlocked", 4), unlockedV4);

        Assert.Equal(new MethodLifecycle("draft", 1), draft);
    }

    [Fact]
    public void ValidateTransitionRequest_AcceptsPreSecurityAndVerifiedIdentities()
    {
        var req = new MethodLifecycleTransitionRequest(
            Action: " lock ",
            ExpectedMethodVersion: 1,
            ExpectedDraftVersion: 2,
            Reason: " Ready for review ",
            ActorName: " Alice ",
            RequestId: Guid.NewGuid());

        var preSecurity = MethodLifecycle.ValidateTransitionRequest(req, null, null);
        Assert.Empty(preSecurity.Issues);
        Assert.Equal("lock", preSecurity.Action);
        Assert.Equal("Alice", preSecurity.ActorName);
        Assert.Equal("Ready for review", preSecurity.Reason);
        Assert.Equal(MethodLifecycleConstants.PreSecurityAuthMode, preSecurity.AuthMode);

        var principal = new MethodVerifiedPrincipal("https://idp.example", "user-123");
        var omittedActor = MethodLifecycle.ValidateTransitionRequest(req with { ActorName = null }, "Alice Verified", principal);
        Assert.Empty(omittedActor.Issues);
        Assert.Equal("Alice Verified", omittedActor.ActorName);
        Assert.Equal(MethodLifecycleConstants.VerifiedAuthMode, omittedActor.AuthMode);

        var mismatch = MethodLifecycle.ValidateTransitionRequest(req with { ActorName = "Bob" }, "Alice Verified", principal);
        Assert.Contains(mismatch.Issues, i => i.Code == "ActorIdentityMismatch");
    }

    [Fact]
    public void ValidateTransitionRequest_RejectsInvalidInputs()
    {
        var invalid = new MethodLifecycleTransitionRequest(
            Action: "archive",
            ExpectedMethodVersion: 0,
            ExpectedDraftVersion: 0,
            Reason: "   ",
            ActorName: "",
            RequestId: Guid.Empty);

        var (_, _, _, _, issues) = MethodLifecycle.ValidateTransitionRequest(invalid, null, null);
        Assert.Contains(issues, i => i.Code == "InvalidLifecycleAction");
        Assert.Contains(issues, i => i.Code == "InvalidExpectedMethodVersion");
        Assert.Contains(issues, i => i.Code == "InvalidExpectedDraftVersion");
        Assert.Contains(issues, i => i.Code == "MissingReason");
        Assert.Contains(issues, i => i.Code == "MissingActorName");
        Assert.Contains(issues, i => i.Code == "InvalidRequestId");

        var overlong = new MethodLifecycleTransitionRequest(
            Action: "lock",
            ExpectedMethodVersion: 1,
            ExpectedDraftVersion: 1,
            Reason: new string('r', MethodLifecycleConstants.MaxReasonLength + 1),
            ActorName: new string('a', MethodLifecycleConstants.MaxActorNameLength + 1));

        var (_, _, _, _, lengthIssues) = MethodLifecycle.ValidateTransitionRequest(overlong, null, null);
        Assert.Contains(lengthIssues, i => i.Code == "InvalidReason");
        Assert.Contains(lengthIssues, i => i.Code == "InvalidActorName");

        var nul = new MethodLifecycleTransitionRequest(
            Action: "lock",
            ExpectedMethodVersion: 1,
            ExpectedDraftVersion: 1,
            Reason: "bad\0reason",
            ActorName: "bad\nactor");

        var (_, _, _, _, controlIssues) = MethodLifecycle.ValidateTransitionRequest(nul, null, null);
        Assert.Contains(controlIssues, i => i.Code == "InvalidReason");
        Assert.Contains(controlIssues, i => i.Code == "InvalidActorName");
    }
}
