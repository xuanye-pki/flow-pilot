using System.Text.Json;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Cli;
using FlowPilot.S0Probe.Runner;
using FlowPilot.S0Probe.Runner.Windows;

namespace FlowPilot.S0Probe.Tests;

public sealed class W2ExclusivityTests : IDisposable
{
    private readonly string _tempDir;

    public W2ExclusivityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"flowpilot-s0-w2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task W2_AgainstSimulatorWithBarrier_EnforcesExclusivityAndPreservesPrimaryScan()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "L35P-SIM-W2-01",
            Model = "Lambda35Peak",
            FirmwareVersion = "0.4.5.99",
            HardwareVersion = "02",
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        // Pause passive scan at point 15 so conn-2 active-scan interference deterministically hits mid-scan.
        var barrier = instrument.Faults.ArmPassiveScanBarrier(15);

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w2-tester",
            UserName = "s0-primary",
            StartWavelengthNm = 600f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W2"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(waitCts.Token);
        await WaitForSecondaryActiveScanInterferenceAsync(_tempDir, waitCts.Token);
        barrier.Release();

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w2 = Assert.Single(result.Summary.Windows);
        Assert.Equal("W2", w2.WindowId);
        Assert.Equal(ProbeWindowVerdict.Passed, w2.Verdict);
        Assert.NotNull(w2.W2Metrics);

        var m = w2.W2Metrics;
        Assert.Equal(W2ExclusivityConclusion.Enforced, m.Conclusion);
        Assert.Equal("conn-1", m.PrimaryConnectionLabel);
        Assert.Equal("conn-2", m.SecondaryConnectionLabel);
        Assert.True(m.SecondaryConnected);
        Assert.True(m.IdentityPreservedAfterIdleHold);
        Assert.True(m.IdentityPreservedAfterActiveScan);
        Assert.True(m.ActiveScanObservedBusyDuringInterference);

        Assert.Equal(3, m.IdleHoldAttempts.Count);
        AssertAttemptRejected(m.IdleHoldAttempts[0], W2InterferencePhase.IdleHold, "UserLogin", PhoenixResponseType.LoginFailed);
        AssertAttemptRejected(m.IdleHoldAttempts[1], W2InterferencePhase.IdleHold, "ScanPassive", PhoenixResponseType.NotLogin);
        AssertAttemptRejected(m.IdleHoldAttempts[2], W2InterferencePhase.IdleHold, "CancelStop", PhoenixResponseType.NotLogin);

        Assert.Equal(3, m.ActiveScanAttempts.Count);
        AssertAttemptRejected(m.ActiveScanAttempts[0], W2InterferencePhase.ActiveScan, "UserLogin", PhoenixResponseType.LoginFailed);
        AssertAttemptRejected(m.ActiveScanAttempts[1], W2InterferencePhase.ActiveScan, "ScanPassive", PhoenixResponseType.NotLogin);
        AssertAttemptRejected(m.ActiveScanAttempts[2], W2InterferencePhase.ActiveScan, "CancelStop", PhoenixResponseType.NotLogin);

        Assert.Equal(101, m.ExpectedPointCount);
        Assert.Equal(101, m.ObservedPointCount);
        Assert.True(m.PrimaryScanContiguousFromZero);
        Assert.True(m.PrimaryScanDescendingMonotonic);
        Assert.True(m.PrimaryScanAllValuesFinite);
        Assert.True(m.PrimaryScanMaxWavelengthResidualNm < 0.001);
        Assert.True(m.PrimaryScanIntact);
        Assert.Equal(PhoenixSystemState.Idle, m.PostScanState);
        Assert.True(m.LogoutSucceeded);
        Assert.Null(instrument.State.GetActiveController());

        // Verify .jsonl records both conn-1 and conn-2 frames under W2
        var lines = await File.ReadAllLinesAsync(result.FramesJsonlPath);
        var w2Connections = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.GetProperty("window").GetString() == "W2")
            {
                w2Connections.Add(doc.RootElement.GetProperty("connection").GetString()!);
            }
        }

        Assert.Contains("conn-1", w2Connections);
        Assert.Contains("conn-2", w2Connections);

        // Verify JSON and Markdown evidence reports
        using (var summaryDoc = JsonDocument.Parse(await File.ReadAllTextAsync(result.SummaryJsonPath)))
        {
            Assert.Equal("Simulator", summaryDoc.RootElement.GetProperty("targetType").GetString());
            var w2Json = summaryDoc.RootElement.GetProperty("windows")[0].GetProperty("w2Metrics");
            Assert.Equal("Enforced", w2Json.GetProperty("conclusion").GetString());
            Assert.Equal(3, w2Json.GetProperty("idleHoldAttempts").GetArrayLength());
            Assert.Equal(3, w2Json.GetProperty("activeScanAttempts").GetArrayLength());
        }

        var markdown = await File.ReadAllTextAsync(result.SummaryMarkdownPath);
        Assert.Contains("Simulator", markdown, StringComparison.Ordinal);
        Assert.Contains("Enforced", markdown, StringComparison.Ordinal);
        Assert.Contains("LoginFailed", markdown, StringComparison.Ordinal);
        Assert.Contains("NotLogin", markdown, StringComparison.Ordinal);
        Assert.Contains("101 / 101", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cli_ExecutesW2Standalone_ReturnsZeroAndWritesDualConnectionEvidence()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = false,
        });
        instrument.Start();

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await Program.RunAsync(
            [
                "--endpoint", $"127.0.0.1:{instrument.Endpoint!.Port}",
                "--target", "simulator",
                "--operator", "cli-w2-tester",
                "--start-nm", "540",
                "--end-nm", "500",
                "--interval-nm", "1",
                "--scan-speed", "2880",
                "--windows", "W2",
                "--output-dir", _tempDir,
            ],
            stdout,
            stderr,
            CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.Contains("Passed", stdout.ToString(), StringComparison.Ordinal);

        var runDir = Assert.Single(Directory.GetDirectories(_tempDir));
        var framesPath = Path.Combine(runDir, "frames.jsonl");
        var summaryJsonPath = Path.Combine(runDir, "summary.json");
        var summaryMdPath = Path.Combine(runDir, "summary.md");
        Assert.True(File.Exists(framesPath));
        Assert.True(File.Exists(summaryJsonPath));
        Assert.True(File.Exists(summaryMdPath));

        var connections = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in await File.ReadAllLinesAsync(framesPath))
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.GetProperty("window").GetString() == "W2")
            {
                connections.Add(doc.RootElement.GetProperty("connection").GetString()!);
            }
        }

        Assert.Contains("conn-1", connections);
        Assert.Contains("conn-2", connections);

        using var summaryDoc = JsonDocument.Parse(await File.ReadAllTextAsync(summaryJsonPath));
        var windows = summaryDoc.RootElement.GetProperty("windows");
        Assert.Equal(1, windows.GetArrayLength());
        Assert.Equal("W2", windows[0].GetProperty("windowId").GetString());
        Assert.Equal("Enforced", windows[0].GetProperty("w2Metrics").GetProperty("conclusion").GetString());
    }

    [Fact]
    public async Task Cli_ExecutesW1AndW2Together_ReturnsZeroAndReportsBothWindows()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = false,
        });
        instrument.Start();

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await Program.RunAsync(
            [
                "--endpoint", $"127.0.0.1:{instrument.Endpoint!.Port}",
                "--target", "simulator",
                "--operator", "suite-tester",
                "--start-nm", "540",
                "--end-nm", "500",
                "--interval-nm", "2",
                "--scan-speed", "2880",
                "--windows", "W1,W2",
                "--output-dir", _tempDir,
            ],
            stdout,
            stderr,
            CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());

        var runDir = Assert.Single(Directory.GetDirectories(_tempDir));
        using var summaryDoc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(runDir, "summary.json")));
        var windows = summaryDoc.RootElement.GetProperty("windows");
        Assert.Equal(2, windows.GetArrayLength());
        Assert.Equal("W1", windows[0].GetProperty("windowId").GetString());
        Assert.Equal("Passed", windows[0].GetProperty("verdict").GetString());
        Assert.Equal("W2", windows[1].GetProperty("windowId").GetString());
        Assert.Equal("Passed", windows[1].GetProperty("verdict").GetString());
        Assert.Equal("Enforced", windows[1].GetProperty("w2Metrics").GetProperty("conclusion").GetString());
    }

    [Fact]
    public async Task W2_WhenSecondaryUserLoginAccepted_ReportsNotEnforcedConclusion()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        // Pause before point 0 so conn-1 has logged in, IdleHold has run, and ActiveScan interference has not yet started.
        var barrier = instrument.Faults.ArmPassiveScanBarrier(0);

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w2-breach-tester",
            StartWavelengthNm = 550f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W2"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(waitCts.Token);

        // Simulate firmware accepting conn-2's active-scan UserLogin.
        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.UserLogin,
            new CommandFaultRule(OverrideResponse: PhoenixResponseType.Success, RemainingCount: 1));
        barrier.Release();

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var w2 = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Failed, w2.Verdict);
        Assert.NotNull(w2.W2Metrics);
        Assert.Equal(W2ExclusivityConclusion.NotEnforced, w2.W2Metrics.Conclusion);
        Assert.Equal(PhoenixResponseType.Success, w2.W2Metrics.ActiveScanAttempts[0].ResponseType);
        Assert.True(w2.W2Metrics.ActiveScanAttempts[0].WasAccepted);

        using var summaryDoc = JsonDocument.Parse(await File.ReadAllTextAsync(result.SummaryJsonPath));
        Assert.Equal("NotEnforced", summaryDoc.RootElement.GetProperty("windows")[0].GetProperty("w2Metrics").GetProperty("conclusion").GetString());

        var markdown = await File.ReadAllTextAsync(result.SummaryMarkdownPath);
        Assert.Contains("NotEnforced", markdown, StringComparison.Ordinal);
        Assert.Contains("Simulator", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task W2_WhenSecondaryCancelStopTimesOut_ReportsPartialOrAmbiguousConclusion()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(0);

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w2-ambiguous-tester",
            StartWavelengthNm = 550f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            CommandTimeout = TimeSpan.FromMilliseconds(350),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W2"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(waitCts.Token);

        // Silently drop conn-2's active-scan CancelStop so its outcome is ambiguous (timeout).
        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.CancelStop,
            new CommandFaultRule(DropSilently: true, RemainingCount: 1));
        barrier.Release();

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var w2 = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Failed, w2.Verdict);
        Assert.NotNull(w2.W2Metrics);
        Assert.Equal(W2ExclusivityConclusion.PartialOrAmbiguous, w2.W2Metrics.Conclusion);
        Assert.True(w2.W2Metrics.ActiveScanAttempts[2].TimedOut);
        Assert.False(w2.W2Metrics.ActiveScanAttempts[2].WasRejected);
        Assert.False(w2.W2Metrics.ActiveScanAttempts[2].WasAccepted);

        using var summaryDoc = JsonDocument.Parse(await File.ReadAllTextAsync(result.SummaryJsonPath));
        Assert.Equal("PartialOrAmbiguous", summaryDoc.RootElement.GetProperty("windows")[0].GetProperty("w2Metrics").GetProperty("conclusion").GetString());

        var markdown = await File.ReadAllTextAsync(result.SummaryMarkdownPath);
        Assert.Contains("PartialOrAmbiguous", markdown, StringComparison.Ordinal);
        Assert.Contains("TIMEOUT", markdown, StringComparison.Ordinal);
    }

    private static void AssertAttemptRejected(
        W2InterferenceAttempt attempt,
        W2InterferencePhase expectedPhase,
        string expectedCommand,
        PhoenixResponseType expectedResponse)
    {
        Assert.Equal(expectedPhase, attempt.Phase);
        Assert.Equal(expectedCommand, attempt.CommandName);
        Assert.Equal("conn-2", attempt.ConnectionLabel);
        Assert.True(attempt.TransportSucceeded);
        Assert.Equal(expectedResponse, attempt.ResponseType);
        Assert.True(attempt.WasRejected);
        Assert.False(attempt.WasAccepted);
    }

    private static async Task WaitForSecondaryActiveScanInterferenceAsync(string outputRoot, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var runDirs = Directory.GetDirectories(outputRoot);
            if (runDirs.Length > 0)
            {
                var framesPath = Path.Combine(runDirs[0], "frames.jsonl");
                if (File.Exists(framesPath))
                {
                    var cancelRxCount = 0;
                    await using var fs = new FileStream(framesPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(fs);
                    while (await reader.ReadLineAsync(ct) is { } line)
                    {
                        if (string.IsNullOrWhiteSpace(line))
                        {
                            continue;
                        }

                        try
                        {
                            using var doc = JsonDocument.Parse(line);
                            var root = doc.RootElement;
                            if (root.GetProperty("connection").GetString() == "conn-2"
                                && root.GetProperty("eventType").GetString() == "RX"
                                && root.TryGetProperty("frame", out var frame)
                                && frame.ValueKind == JsonValueKind.Object
                                && frame.TryGetProperty("messageType", out var msgType)
                                && msgType.GetString() == "Data"
                                && frame.TryGetProperty("commandName", out var cmdName)
                                && cmdName.GetString() == "CancelStop")
                            {
                                cancelRxCount++;
                            }
                        }
                        catch (JsonException)
                        {
                            // Ignore partially flushed line if any
                        }
                    }

                    if (cancelRxCount >= 2)
                    {
                        return;
                    }
                }
            }

            await Task.Delay(10, ct);
        }

        throw new TimeoutException("Timed out waiting for conn-2 active-scan interference frames in frames.jsonl.");
    }

    [Fact]
    public async Task W2_WhenScanCompletesBeforeActiveInterference_ReportsPartialOrAmbiguousAndFails()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var runner = new S0ProbeRunner();
        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w2-short-scan-tester",
            StartWavelengthNm = 501f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            Windows = ["W2"],
            OutputDirectory = _tempDir,
        };

        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var window = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Failed, window.Verdict);
        var w2 = Assert.IsType<W2ExclusivityMetrics>(window.W2Metrics);
        Assert.False(w2.ActiveScanObservedBusyDuringInterference);
        Assert.Equal(W2ExclusivityConclusion.PartialOrAmbiguous, w2.Conclusion);
        Assert.Contains("Busy", window.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task W2_WhenScanFinishesDuringInterferenceSoPostStateIsIdle_ReportsPartialOrAmbiguousAndFails()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(2);
        // Delay CancelStop slightly so releasing the barrier after stateBefore=Busy deterministically
        // lets the 10-point IgnoreScanSpeed scan finish before stateAfter is queried.
        instrument.Faults.InjectFrameInterference(
            PhoenixCommandIds.CancelStop,
            new FrameInterferenceRule(ResponseDelay: TimeSpan.FromMilliseconds(120), RemainingCount: 2));
        var runner = new S0ProbeRunner();
        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w2-busy-bracket-tester",
            StartWavelengthNm = 509f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            Windows = ["W2"],
            OutputDirectory = _tempDir,
        };

        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(waitCts.Token);
        // Release barrier once W2 has observed stateBefore=Busy and started conn-2 ActiveScan interference,
        // allowing the scan to finish before stateAfter is queried.
        await Task.Delay(50, waitCts.Token);
        barrier.Release();

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var window = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Failed, window.Verdict);
        var w2 = Assert.IsType<W2ExclusivityMetrics>(window.W2Metrics);
        Assert.False(w2.ActiveScanObservedBusyDuringInterference);
        Assert.Equal(W2ExclusivityConclusion.PartialOrAmbiguous, w2.Conclusion);
    }

    [Fact]
    public void ClassifyConclusion_MarksTransportLevelExclusivityKickAsEnforced_AndPlainDisconnectAsAmbiguous()
    {
        static IReadOnlyList<W2InterferenceAttempt> BuildTriplet(W2InterferencePhase phase, string conn, bool wasRejected)
            =>
            [
                new(phase, "UserLogin", conn, TransportSucceeded: false, ResponseType: null, TimedOut: false, Disconnected: true, WasRejected: wasRejected, WasAccepted: false, ErrorDetail: wasRejected ? "0xF0/0xF1" : "EOF"),
                new(phase, "ScanPassive", conn, TransportSucceeded: false, ResponseType: null, TimedOut: false, Disconnected: true, WasRejected: wasRejected, WasAccepted: false, ErrorDetail: wasRejected ? "0xF0/0xF1" : "EOF"),
                new(phase, "CancelStop", conn, TransportSucceeded: false, ResponseType: null, TimedOut: false, Disconnected: true, WasRejected: wasRejected, WasAccepted: false, ErrorDetail: wasRejected ? "0xF0/0xF1" : "EOF"),
            ];

        var enforced = W2ExclusivityScenario.ClassifyConclusion(
            secondaryConnected: true,
            idleAttempts: BuildTriplet(W2InterferencePhase.IdleHold, "conn-2", wasRejected: true),
            activeAttempts: BuildTriplet(W2InterferencePhase.ActiveScan, "conn-2-active", wasRejected: true),
            primaryUserName: "s0-probe",
            postIdleUser: "s0-probe",
            identityPreservedAfterIdle: true,
            postActiveUser: "s0-probe",
            identityPreservedAfterActive: true,
            primaryScanIntact: true,
            activeScanObservedBusy: true);

        Assert.Equal(W2ExclusivityConclusion.Enforced, enforced);

        var ambiguous = W2ExclusivityScenario.ClassifyConclusion(
            secondaryConnected: true,
            idleAttempts: BuildTriplet(W2InterferencePhase.IdleHold, "conn-2", wasRejected: false),
            activeAttempts: BuildTriplet(W2InterferencePhase.ActiveScan, "conn-2-active", wasRejected: false),
            primaryUserName: "s0-probe",
            postIdleUser: "s0-probe",
            identityPreservedAfterIdle: true,
            postActiveUser: "s0-probe",
            identityPreservedAfterActive: true,
            primaryScanIntact: true,
            activeScanObservedBusy: true);

        Assert.Equal(W2ExclusivityConclusion.PartialOrAmbiguous, ambiguous);
    }
}
