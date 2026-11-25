using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Runner.Windows;

namespace FlowPilot.S0Probe.Runner;

public enum ProbeTargetType
{
    Simulator,
    RealHardware,
}

public enum ProbeOverallOutcome
{
    Passed,
    Failed,
    Aborted,
}

public enum ProbeWindowVerdict
{
    Passed,
    Failed,
    Aborted,
    Skipped,
}

public sealed class S0ProbeOptions
{
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 7000;
    public ProbeTargetType TargetType { get; init; } = ProbeTargetType.Simulator;
    public string OperatorName { get; init; } = Environment.UserName;
    public string UserName { get; init; } = "s0-probe";
    public int AuthKey { get; init; } = 1234;
    public float StartWavelengthNm { get; init; } = 600f;
    public float EndWavelengthNm { get; init; } = 400f;
    public float IntervalNm { get; init; } = 1f;
    public PhoenixScanSpeed? ScanSpeed { get; init; }
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan ScanTimeout { get; init; } = TimeSpan.FromSeconds(180);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(15);
    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromMilliseconds(200);
    public int ReconnectLoginMaxAttempts { get; init; } = 5;
    public TimeSpan ReconnectLoginRetryInterval { get; init; } = TimeSpan.FromMilliseconds(250);
    public IReadOnlyList<string> Windows { get; init; } = ["W1"];
    public string OutputDirectory { get; init; } = Path.Combine(Directory.GetCurrentDirectory(), "s0-probe-artifacts");

    // W3 (Active Abort) optional range and sub-scenario settings
    public float? W3aStartWavelengthNm { get; init; }
    public float? W3aEndWavelengthNm { get; init; }
    public float? W3aIntervalNm { get; init; }
    public float? W3bStartWavelengthNm { get; init; }
    public float? W3bEndWavelengthNm { get; init; }
    public float? W3bIntervalNm { get; init; }
    public bool EnableW3aMidScanAbort { get; init; } = true;
    public bool EnableW3bNaturalCompletionRace { get; init; } = true;
    public bool EnableW3cLateStop { get; init; }
    public TimeSpan? W3CancelTimeout { get; init; }
    public TimeSpan W3DrainTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new ArgumentException("Host must not be empty.", nameof(Host));
        }

        if (Port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port), Port, "Port must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(OperatorName))
        {
            throw new ArgumentException("OperatorName must not be empty.", nameof(OperatorName));
        }

        if (string.IsNullOrWhiteSpace(UserName))
        {
            throw new ArgumentException("UserName must not be empty.", nameof(UserName));
        }

        if (!float.IsFinite(StartWavelengthNm) || !float.IsFinite(EndWavelengthNm) || !float.IsFinite(IntervalNm))
        {
            throw new ArgumentException("Wavelength parameters must be finite numbers.");
        }

        if (StartWavelengthNm <= EndWavelengthNm)
        {
            throw new ArgumentException(
                $"StartWavelengthNm ({StartWavelengthNm}) must be greater than EndWavelengthNm ({EndWavelengthNm}) for descending wavelength scans.");
        }

        if (IntervalNm <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(IntervalNm), IntervalNm, "IntervalNm must be positive.");
        }

        var intervalCenti = (int)MathF.Round(IntervalNm * PhoenixPayloadCodec.WavelengthScaleFactor);
        if (intervalCenti <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(IntervalNm), IntervalNm, "IntervalNm must be at least 0.01 nm.");
        }

        if (CommandTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(CommandTimeout), CommandTimeout, "CommandTimeout must be positive.");
        }

        if (ScanTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ScanTimeout), ScanTimeout, "ScanTimeout must be positive.");
        }

        if (ReconnectDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ReconnectDelay), ReconnectDelay, "ReconnectDelay must be non-negative.");
        }

        if (ReconnectLoginMaxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(ReconnectLoginMaxAttempts), ReconnectLoginMaxAttempts, "ReconnectLoginMaxAttempts must be at least 1.");
        }

        if (ReconnectLoginRetryInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ReconnectLoginRetryInterval), ReconnectLoginRetryInterval, "ReconnectLoginRetryInterval must be non-negative.");
        }

        if (Windows.Count == 0)
        {
            throw new ArgumentException("At least one window must be specified.", nameof(Windows));
        }

        foreach (var window in Windows)
        {
            var normalized = window.Trim().ToUpperInvariant();
            if (normalized is not ("W1" or "W2" or "W3" or "W4" or "W5"))
            {
                throw new ArgumentException($"Unsupported S0 window '{window}'. Supported windows: W1, W2, W3, W4, W5.", nameof(Windows));
            }
        }

        ValidateW3Range(
            W3aStartWavelengthNm ?? StartWavelengthNm,
            W3aEndWavelengthNm ?? EndWavelengthNm,
            W3aIntervalNm ?? IntervalNm,
            "W3a");

        var w3bInterval = W3bIntervalNm ?? IntervalNm;
        var w3bStart = W3bStartWavelengthNm ?? StartWavelengthNm;
        var w3bEnd = W3bEndWavelengthNm ?? MathF.Max(EndWavelengthNm, w3bStart - (w3bInterval * 5f));
        ValidateW3Range(w3bStart, w3bEnd, w3bInterval, "W3b");

        if (W3CancelTimeout is { } cancelTimeout && cancelTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(W3CancelTimeout), W3CancelTimeout, "W3CancelTimeout must be positive.");
        }

        if (W3DrainTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(W3DrainTimeout), W3DrainTimeout, "W3DrainTimeout must be positive.");
        }

        if (string.IsNullOrWhiteSpace(OutputDirectory))
        {
            throw new ArgumentException("OutputDirectory must not be empty.", nameof(OutputDirectory));
        }
    }

    private static void ValidateW3Range(float startNm, float endNm, float intervalNm, string label)
    {
        if (!float.IsFinite(startNm) || !float.IsFinite(endNm) || !float.IsFinite(intervalNm))
        {
            throw new ArgumentException($"{label} wavelength parameters must be finite numbers.");
        }

        if (startNm <= endNm)
        {
            throw new ArgumentException($"{label} StartWavelengthNm ({startNm}) must be greater than EndWavelengthNm ({endNm}).");
        }

        if (intervalNm <= 0f || (int)MathF.Round(intervalNm * PhoenixPayloadCodec.WavelengthScaleFactor) <= 0)
        {
            throw new ArgumentOutOfRangeException(label, intervalNm, $"{label} IntervalNm must be at least 0.01 nm.");
        }
    }
}

public sealed record InstrumentIdentity(
    string Model,
    string SerialNumber,
    string FirmwareVersion,
    string HardwareVersion)
{
    public static readonly InstrumentIdentity Unknown = new("Unknown", "Unknown", "Unknown", "Unknown");
}

public sealed record PreFlightReport(
    bool IsReady,
    PhoenixSystemState? SystemState,
    uint? ErrorCode,
    PhoenixLoginSource? LoginSource,
    string ActiveUser,
    bool? PowerOnCalibrated,
    PhoenixScanSpeed? InitialScanSpeed,
    IReadOnlyList<string> Warnings,
    string? FailureReason);

public sealed record W1BaselineMetrics(
    float StartWavelengthNm,
    float EndWavelengthNm,
    float IntervalNm,
    PhoenixScanSpeed? ConfiguredScanSpeed,
    int ExpectedPointCount,
    int ObservedPointCount,
    int ChunkCount,
    bool IsContiguousFromZero,
    bool IsDescendingMonotonic,
    bool AllValuesFinite,
    float? ObservedStartWavelengthNm,
    float? ObservedEndWavelengthNm,
    double? MinStepDeltaNm,
    double? MaxStepDeltaNm,
    double MaxWavelengthResidualNm,
    double RmsWavelengthResidualNm,
    int? MinSampleAdc,
    int? MaxSampleAdc,
    int? MinReferenceAdc,
    int? MaxReferenceAdc,
    PhoenixSystemState? PostScanState,
    bool LogoutSucceeded);

public sealed record ProbeWindowResult(
    string WindowId,
    ProbeWindowVerdict Verdict,
    double ElapsedMs,
    W1BaselineMetrics? W1Metrics,
    IReadOnlyList<string> Notes,
    string? FailureReason,
    W2ExclusivityMetrics? W2Metrics = null,
    W5IdempotencyAndErrorsMetrics? W5Metrics = null,
    W4DisconnectReconnectMetrics? W4Metrics = null,
    W3ActiveAbortMetrics? W3Metrics = null);

public sealed record S0EvidenceSummary(
    string RunId,
    ProbeTargetType TargetType,
    ProbeOverallOutcome OverallOutcome,
    string Operator,
    string Endpoint,
    string OsDescription,
    string RuntimeVersion,
    string StartedAtUtc,
    string CompletedAtUtc,
    double DurationMs,
    InstrumentIdentity InstrumentIdentity,
    PreFlightReport? PreFlight,
    IReadOnlyList<ProbeWindowResult> Windows,
    IReadOnlyList<string> Limitations,
    string? ErrorMessage);

public sealed record ProbeRunResult(
    ProbeOverallOutcome OverallOutcome,
    string RunDirectory,
    string FramesJsonlPath,
    string SummaryJsonPath,
    string SummaryMarkdownPath,
    S0EvidenceSummary Summary);
