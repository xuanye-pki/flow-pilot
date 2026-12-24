using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

public static class MethodLifecycleConstants
{
    public const string LockAction = "lock";
    public const string UnlockAction = "unlock";
    public const string ReviewAction = "review";
    public const string ApproveAction = "approve";

    public const string VerifiedAuthMode = "verified";
    public const string PreSecurityAuthMode = "pre_security";

    public const int MaxActorNameLength = 128;
    public const int MaxReasonLength = 500;
}

/// <summary>
/// Request to transition a method's lifecycle state (lock, unlock, review, approve).
/// In pre-security mode (no authenticated host identity), ActorName is required and
/// recorded as an unverified lightweight e-signature audit entry.
/// When authenticated, the verified host identity is recorded and ActorName may be omitted.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodLifecycleTransitionRequest(
    [property: JsonRequired] string Action,
    [property: JsonRequired] int ExpectedMethodVersion,
    [property: JsonRequired] long ExpectedDraftVersion,
    [property: JsonRequired] string Reason,
    string? ActorName = null,
    Guid? RequestId = null);

public sealed record MethodLifecycleEvent(
    Guid EventId,
    Guid MethodId,
    string Action,
    string FromStatus,
    string ToStatus,
    int FromVersion,
    int ToVersion,
    long DraftVersion,
    Guid? RevisionId,
    string ActorName,
    string AuthMode,
    string Reason,
    Guid? RequestId,
    DateTimeOffset CreatedAtUtc);

public sealed record MethodLifecycleTransitionResponse(
    WavelengthScanMethodDetail Method,
    MethodLifecycleEvent Event);

public sealed record MethodLifecycleTransitionResult(
    WavelengthScanMethodDetail? Method = null,
    MethodLifecycleEvent? Event = null,
    WavelengthScanMethodDetail? CurrentMethod = null,
    IReadOnlyList<MethodValidationIssue>? Issues = null,
    bool NotFound = false,
    bool Archived = false,
    bool RequestConflict = false,
    bool VersionConflict = false,
    bool InvalidTransition = false);
