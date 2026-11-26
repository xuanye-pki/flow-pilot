using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.S0Probe.Runner.Windows;

public enum W3PhysicalOutcome
{
    Interrupted,
    Completed,
    Unknown,
}

public enum W3DrainClosureKind
{
    NotAttempted,
    CompletedWithSuccess,
    ClearedWithInvalidParameter,
    ClearedWithCommandNotExecuted,
    TimedOut,
    TransportError,
    UnexpectedResponse,
}

public sealed record W3CancelReceipt(
    bool AckReceived,
    bool MoreDataReceived,
    bool SuccessReceived,
    PhoenixResponseType? FinalResponseType,
    bool TimedOut,
    bool Disconnected,
    double ElapsedMs,
    int ResponseFrameCount,
    string? ErrorDetail)
{
    public static readonly W3CancelReceipt NotSent = new(
        AckReceived: false,
        MoreDataReceived: false,
        SuccessReceived: false,
        FinalResponseType: null,
        TimedOut: false,
        Disconnected: false,
        ElapsedMs: 0,
        ResponseFrameCount: 0,
        ErrorDetail: null);
}

public sealed record W3aMidScanAbortMetrics(
    bool Executed,
    bool Skipped,
    bool Passed,
    float StartWavelengthNm,
    float EndWavelengthNm,
    float IntervalNm,
    int ExpectedPointCount,
    int PointsBeforeCancel,
    int TotalObservedPointCount,
    W3CancelReceipt CancelReceipt,
    W3DrainClosureKind DrainClosure,
    int DrainReadCount,
    PhoenixSystemState? PostStopSystemState,
    bool SafeStopMinimumEvidenceSatisfied,
    W3PhysicalOutcome PhysicalOutcome,
    string? FailureReason)
{
    public static W3aMidScanAbortMetrics CreateSkipped(float startNm, float endNm, float intervalNm) => new(
        Executed: false,
        Skipped: true,
        Passed: true,
        StartWavelengthNm: startNm,
        EndWavelengthNm: endNm,
        IntervalNm: intervalNm,
        ExpectedPointCount: 0,
        PointsBeforeCancel: 0,
        TotalObservedPointCount: 0,
        CancelReceipt: W3CancelReceipt.NotSent,
        DrainClosure: W3DrainClosureKind.NotAttempted,
        DrainReadCount: 0,
        PostStopSystemState: null,
        SafeStopMinimumEvidenceSatisfied: false,
        PhysicalOutcome: W3PhysicalOutcome.Unknown,
        FailureReason: null);
}

public sealed record W3bNaturalCompletionRaceMetrics(
    bool Executed,
    bool Skipped,
    bool Passed,
    float StartWavelengthNm,
    float EndWavelengthNm,
    float IntervalNm,
    int ExpectedPointCount,
    int ObservedPointCount,
    bool IsFullSpectrumComplete,
    W3CancelReceipt CancelReceipt,
    W3DrainClosureKind DrainClosure,
    W3PhysicalOutcome PhysicalOutcome,
    PhoenixSystemState? PostStopSystemState,
    string? FailureReason)
{
    public static W3bNaturalCompletionRaceMetrics CreateSkipped(float startNm, float endNm, float intervalNm) => new(
        Executed: false,
        Skipped: true,
        Passed: true,
        StartWavelengthNm: startNm,
        EndWavelengthNm: endNm,
        IntervalNm: intervalNm,
        ExpectedPointCount: 0,
        ObservedPointCount: 0,
        IsFullSpectrumComplete: false,
        CancelReceipt: W3CancelReceipt.NotSent,
        DrainClosure: W3DrainClosureKind.NotAttempted,
        PhysicalOutcome: W3PhysicalOutcome.Unknown,
        PostStopSystemState: null,
        FailureReason: null);
}

public sealed record W3cLateStopIsolationMetrics(
    bool Executed,
    bool Skipped,
    bool Passed,
    W3CancelReceipt? CancelReceipt,
    bool CancelTimedOutOrUnclosed,
    bool IsolatedByDisconnect,
    bool Reconnected,
    PhoenixSystemState? ReconnectedSystemState,
    bool NoNewScanSentOnStaleConnection,
    string? FailureReason)
{
    public static W3cLateStopIsolationMetrics CreateSkipped() => new(
        Executed: false,
        Skipped: true,
        Passed: true,
        CancelReceipt: null,
        CancelTimedOutOrUnclosed: false,
        IsolatedByDisconnect: false,
        Reconnected: false,
        ReconnectedSystemState: null,
        NoNewScanSentOnStaleConnection: true,
        FailureReason: null);
}

public sealed record W3ActiveAbortMetrics(
    W3aMidScanAbortMetrics W3a,
    W3bNaturalCompletionRaceMetrics W3b,
    W3cLateStopIsolationMetrics W3c,
    bool LogoutSucceeded);
