using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.S0Probe.Runner.Windows;

public enum W2ExclusivityConclusion
{
    Enforced,
    NotEnforced,
    PartialOrAmbiguous,
}

public enum W2InterferencePhase
{
    IdleHold,
    ActiveScan,
}

public sealed record W2InterferenceAttempt(
    W2InterferencePhase Phase,
    string CommandName,
    string ConnectionLabel,
    bool TransportSucceeded,
    PhoenixResponseType? ResponseType,
    bool TimedOut,
    bool Disconnected,
    bool WasRejected,
    bool WasAccepted,
    string? ErrorDetail);

public sealed record W2ExclusivityMetrics(
    W2ExclusivityConclusion Conclusion,
    string PrimaryConnectionLabel,
    string SecondaryConnectionLabel,
    string PrimaryUserName,
    string SecondaryUserName,
    bool SecondaryConnected,
    string? SecondaryConnectError,
    IReadOnlyList<W2InterferenceAttempt> IdleHoldAttempts,
    IReadOnlyList<W2InterferenceAttempt> ActiveScanAttempts,
    PhoenixLoginSource? PostIdleIdentitySource,
    string PostIdleIdentityUser,
    bool IdentityPreservedAfterIdleHold,
    PhoenixLoginSource? PostActiveScanIdentitySource,
    string PostActiveScanIdentityUser,
    bool IdentityPreservedAfterActiveScan,
    bool ActiveScanObservedBusyDuringInterference,
    int ExpectedPointCount,
    int ObservedPointCount,
    int ChunkCount,
    bool PrimaryScanContiguousFromZero,
    bool PrimaryScanDescendingMonotonic,
    bool PrimaryScanAllValuesFinite,
    double PrimaryScanMaxWavelengthResidualNm,
    bool PrimaryScanIntact,
    PhoenixSystemState? PostScanState,
    bool LogoutSucceeded);
