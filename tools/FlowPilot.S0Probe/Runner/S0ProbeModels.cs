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
            if (normalized is not ("W1" or "W2" or "W4" or "W5"))
            {
                throw new ArgumentException($"Unsupported S0 window '{window}'. Supported windows: W1, W2, W4, W5.", nameof(Windows));
            }
        }

        if (string.IsNullOrWhiteSpace(OutputDirectory))
        {
            throw new ArgumentException("OutputDirectory must not be empty.", nameof(OutputDirectory));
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
    W4DisconnectReconnectMetrics? W4Metrics = null);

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
