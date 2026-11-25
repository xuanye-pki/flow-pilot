using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.S0Probe.Runner;

/// <summary>
/// Strict classification for W4a (pre-response disconnect after sending ScanPassive).
/// Per #3, an unacknowledged/pre-response start MUST always remain Unknown and never be downgraded to NotExecuted.
/// </summary>
public enum W4aStartClassification
{
    Unknown,
}

public enum W4bBranchClassification
{
    BranchABufferCleared,
    BranchBBufferRetained,
    Unknown,
}

public enum W4bSettlementOutcome
{
    Interrupted,
    Completed,
    Unknown,
}

public sealed record W4ReconnectLoginObservation(
    int AttemptCount,
    int LoginFailedCount,
    bool LoginSucceeded,
    string? LastError,
    PhoenixLoginSource? ObservedLoginSourceBeforeLogin,
    string ObservedActiveUserBeforeLogin,
    PhoenixLoginSource? ObservedLoginSourceAfterLogin,
    string ObservedActiveUserAfterLogin);

public sealed record W4aPreResponseDisconnectMetrics(
    string PreDisconnectConnectionLabel,
    string PostReconnectConnectionLabel,
    ushort SentScanPassiveSequenceNumber,
    W4ReconnectLoginObservation ReconnectLogin,
    PhoenixSystemState? PostReconnectSystemState,
    PhoenixResponseType? PostReconnectReadResponseType,
    int PostReconnectReadPointCount,
    W4aStartClassification StartClassification,
    bool CleanupLogoutSucceeded,
    string? FailureReason);

public sealed record W4bMidReadDisconnectMetrics(
    string PreDisconnectConnectionLabel,
    string PostReconnectConnectionLabel,
    int ExpectedPointCount,
    int PreDisconnectConfirmedPointCount,
    uint LastConfirmedNextIndex,
    W4ReconnectLoginObservation ReconnectLogin,
    PhoenixSystemState? PostReconnectSystemState,
    PhoenixResponseType? FirstPostReconnectReadResponseType,
    int PostReconnectResumedPointCount,
    int TotalPreservedPointCount,
    bool OwnershipVerified,
    bool ResumedGridMatched,
    W4bBranchClassification BranchClassification,
    W4bSettlementOutcome SettlementOutcome,
    string? MismatchOrUnknownReason,
    bool CleanupLogoutSucceeded,
    string? FailureReason);

public sealed record W4DisconnectReconnectMetrics(
    TimeSpan ReconnectDelay,
    int ReconnectLoginMaxAttempts,
    TimeSpan ReconnectLoginRetryInterval,
    W4aPreResponseDisconnectMetrics W4a,
    W4bMidReadDisconnectMetrics W4b);
