using System.Text.Json;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Cli;
using FlowPilot.S0Probe.Runner;
using FlowPilot.S0Probe.Runner.Windows;
using FlowPilot.S0Probe.Tracing;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Tests;

public sealed class W3ActiveAbortTests : IDisposable
{
    private readonly string _tempDir;

    public W3ActiveAbortTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"flowpilot-s0-w3-{Guid.NewGuid():N}");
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
    public async Task Transport_SendCommandMultiResponseAsync_CapturesAckMoreDataAndSuccessForCancelStop()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();
        var port = instrument.Endpoint!.Port;

        var barrier = instrument.Faults.ArmPassiveScanBarrier(5);
        var tracePath = Path.Combine(_tempDir, "cancel-two-phase.jsonl");

        await using (var tracer = new ProbeTraceLogger(tracePath))
        await using (var client = new PhoenixProbeClient(tracer, "conn-1", "W3a"))
        {
            await client.ConnectAsync("127.0.0.1", port);

            var login = await client.SendCommandAsync(
                PhoenixCommandIds.UserLogin,
                PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, 1234, "w3-user"));
            Assert.Equal(PhoenixResponseType.Success, login.Response!.ResponseType);

            var start = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassive,
                PhoenixPayloadCodec.EncodeScanRangeRequest(600f, 500f, 1f));
            Assert.Equal(PhoenixResponseType.Success, start.Response!.ResponseType);

            using var barrierCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await barrier.WaitUntilReachedAsync(barrierCts.Token);

            byte[] cancelPayload = [PhoenixCommandIds.ScanPassive.Command, PhoenixCommandIds.ScanPassive.SubCommand];
            var cancel = await client.SendCommandMultiResponseAsync(PhoenixCommandIds.CancelStop, cancelPayload);

            Assert.True(cancel.HasAck);
            Assert.True(cancel.HasMoreData);
            Assert.True(cancel.CompletedWithSuccess);
            Assert.Equal(2, cancel.Responses.Count);
            Assert.Equal(PhoenixResponseType.MoreData, cancel.Responses[0].ResponseType);
            Assert.Equal(PhoenixResponseType.Success, cancel.Responses[1].ResponseType);

            await client.DisconnectAbruptlyAsync("test-abrupt");
            Assert.False(client.IsConnected);
        }

        var lines = await File.ReadAllLinesAsync(tracePath);
        Assert.Contains(lines, line =>
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.GetProperty("eventType").GetString() == "DISCONNECT"
                && doc.RootElement.GetProperty("detail").GetString() == "test-abrupt";
        });
    }

    [Fact]
    public async Task W3a_MidScanAbort_VerifiesAckMoreDataSuccessDrainSuccessAndIdle()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(10);

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w3a-tester",
            W3aStartWavelengthNm = 600f,
            W3aEndWavelengthNm = 400f,
            W3aIntervalNm = 1f,
            EnableW3aMidScanAbort = true,
            EnableW3bNaturalCompletionRace = false,
            EnableW3cLateStop = false,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W3"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        using var barrierCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(barrierCts.Token);

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w3Window = Assert.Single(result.Summary.Windows);
        Assert.Equal("W3", w3Window.WindowId);
        Assert.Equal(ProbeWindowVerdict.Passed, w3Window.Verdict);
        Assert.NotNull(w3Window.W3Metrics);

        var w3a = w3Window.W3Metrics.W3a;
        Assert.True(w3a.Executed);
        Assert.True(w3a.Passed);
        Assert.Equal(201, w3a.ExpectedPointCount);
        Assert.True(w3a.PointsBeforeCancel > 0 && w3a.PointsBeforeCancel < w3a.ExpectedPointCount);
        Assert.True(w3a.CancelReceipt.AckReceived);
        Assert.True(w3a.CancelReceipt.MoreDataReceived);
        Assert.True(w3a.CancelReceipt.SuccessReceived);
        Assert.Equal(PhoenixResponseType.Success, w3a.CancelReceipt.FinalResponseType);
        Assert.Equal(W3DrainClosureKind.CompletedWithSuccess, w3a.DrainClosure);
        Assert.Equal(PhoenixSystemState.Idle, w3a.PostStopSystemState);
        Assert.True(w3a.SafeStopMinimumEvidenceSatisfied);
        Assert.Equal(W3PhysicalOutcome.Interrupted, w3a.PhysicalOutcome);
        Assert.Null(instrument.State.GetActiveController());
    }

    [Fact]
    public async Task W3a_MidScanAbort_AcceptsInvalidParameterDrainClosureAsBufferCleared()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            MoreDataCompletionDelay = TimeSpan.FromMilliseconds(100),
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(10);

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w3a-invalid-param-tester",
            W3aStartWavelengthNm = 600f,
            W3aEndWavelengthNm = 400f,
            W3aIntervalNm = 1f,
            EnableW3aMidScanAbort = true,
            EnableW3bNaturalCompletionRace = false,
            EnableW3cLateStop = false,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W3"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(waitCts.Token);

        // Once CancelStop cancels the active passive scan, IsInstrumentBusy transitions to false
        // while CancelStop is still inside its 100ms MoreDataCompletionDelay before sending Success.
        while (instrument.State.IsInstrumentBusy)
        {
            await Task.Delay(2, waitCts.Token);
        }

        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.ScanPassiveRead,
            new CommandFaultRule(OverrideResponse: PhoenixResponseType.InvalidParameter, RemainingCount: 1));

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w3a = Assert.Single(result.Summary.Windows).W3Metrics!.W3a;
        Assert.True(w3a.Passed);
        Assert.True(w3a.CancelReceipt.AckReceived);
        Assert.True(w3a.CancelReceipt.MoreDataReceived);
        Assert.True(w3a.CancelReceipt.SuccessReceived);
        Assert.Equal(W3DrainClosureKind.ClearedWithInvalidParameter, w3a.DrainClosure);
        Assert.Equal(PhoenixSystemState.Idle, w3a.PostStopSystemState);
        Assert.True(w3a.SafeStopMinimumEvidenceSatisfied);
    }

    [Fact]
    public async Task W3a_WhenCancelStopDoesNotReachSuccess_SafeStopMinimumEvidenceIsNotSatisfied()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(10);
        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.CancelStop,
            new CommandFaultRule(DropSilently: true, RemainingCount: 1));

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w3a-neg-tester",
            W3aStartWavelengthNm = 600f,
            W3aEndWavelengthNm = 400f,
            W3aIntervalNm = 1f,
            EnableW3aMidScanAbort = true,
            EnableW3bNaturalCompletionRace = false,
            EnableW3cLateStop = false,
            W3CancelTimeout = TimeSpan.FromMilliseconds(350),
            W3DrainTimeout = TimeSpan.FromMilliseconds(350),
            CommandTimeout = TimeSpan.FromSeconds(2),
            ScanTimeout = TimeSpan.FromSeconds(10),
            Windows = ["W3"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(waitCts.Token);

        var result = await runTask;
        barrier.Release();

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var w3Window = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Failed, w3Window.Verdict);
        var w3a = w3Window.W3Metrics!.W3a;
        Assert.True(w3a.Executed);
        Assert.False(w3a.Passed);
        Assert.True(w3a.CancelReceipt.TimedOut);
        Assert.False(w3a.CancelReceipt.SuccessReceived);
        Assert.False(w3a.SafeStopMinimumEvidenceSatisfied);
    }

    [Fact]
    public async Task W3a_WhenScanCompletesBeforeCancelStop_FailsWithSafeStopMinimumEvidenceFalse()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        // Short 6-point range with IgnoreScanSpeed=true completes before CancelStop can be issued.
        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w3a-premature-complete-tester",
            W3aStartWavelengthNm = 505f,
            W3aEndWavelengthNm = 500f,
            W3aIntervalNm = 1f,
            EnableW3aMidScanAbort = true,
            EnableW3bNaturalCompletionRace = false,
            EnableW3cLateStop = false,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(10),
            Windows = ["W3"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var w3Window = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Failed, w3Window.Verdict);
        var w3a = w3Window.W3Metrics!.W3a;
        Assert.True(w3a.Executed);
        Assert.False(w3a.Passed);
        Assert.False(w3a.SafeStopMinimumEvidenceSatisfied);
        Assert.Equal(W3PhysicalOutcome.Completed, w3a.PhysicalOutcome);
        Assert.NotNull(w3a.FailureReason);
        Assert.Contains("before CancelStop", w3a.FailureReason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(instrument.State.GetActiveController());
    }

    [Fact]
    public async Task W3b_NaturalCompletionRace_PreservesCompletedOutcomeAndRecordsCancelReceipt()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w3b-tester",
            W3bStartWavelengthNm = 505f,
            W3bEndWavelengthNm = 500f,
            W3bIntervalNm = 1f,
            EnableW3aMidScanAbort = false,
            EnableW3bNaturalCompletionRace = true,
            EnableW3cLateStop = false,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W3"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w3Window = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Passed, w3Window.Verdict);
        var w3b = w3Window.W3Metrics!.W3b;
        Assert.True(w3b.Executed);
        Assert.True(w3b.Passed);
        Assert.Equal(6, w3b.ExpectedPointCount);
        Assert.Equal(6, w3b.ObservedPointCount);
        Assert.True(w3b.IsFullSpectrumComplete);
        Assert.Equal(W3DrainClosureKind.CompletedWithSuccess, w3b.DrainClosure);
        Assert.Equal(W3PhysicalOutcome.Completed, w3b.PhysicalOutcome);
        Assert.True(w3b.CancelReceipt.AckReceived);
        Assert.True(w3b.CancelReceipt.MoreDataReceived);
        Assert.True(w3b.CancelReceipt.SuccessReceived);
        Assert.Equal(PhoenixSystemState.Idle, w3b.PostStopSystemState);
        Assert.Null(instrument.State.GetActiveController());
    }

    [Fact]
    public async Task W3b_NaturalCompletionRace_WhenCancelStopReturnsNonSuccessAfterCompletion_StillPassesWithCompletedOutcome()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.CancelStop,
            new CommandFaultRule(OverrideResponse: PhoenixResponseType.InvalidParameter, RemainingCount: 1));

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w3b-nonsuccess-cancel-tester",
            W3bStartWavelengthNm = 505f,
            W3bEndWavelengthNm = 500f,
            W3bIntervalNm = 1f,
            EnableW3aMidScanAbort = false,
            EnableW3bNaturalCompletionRace = true,
            EnableW3cLateStop = false,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W3"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w3Window = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Passed, w3Window.Verdict);
        var w3b = w3Window.W3Metrics!.W3b;
        Assert.True(w3b.Executed);
        Assert.True(w3b.Passed);
        Assert.Null(w3b.FailureReason);
        Assert.Equal(6, w3b.ExpectedPointCount);
        Assert.Equal(6, w3b.ObservedPointCount);
        Assert.True(w3b.IsFullSpectrumComplete);
        Assert.Equal(W3DrainClosureKind.CompletedWithSuccess, w3b.DrainClosure);
        Assert.Equal(W3PhysicalOutcome.Completed, w3b.PhysicalOutcome);
        Assert.True(w3b.CancelReceipt.AckReceived);
        Assert.False(w3b.CancelReceipt.SuccessReceived);
        Assert.Equal(PhoenixResponseType.InvalidParameter, w3b.CancelReceipt.FinalResponseType);
        Assert.Equal(PhoenixSystemState.Idle, w3b.PostStopSystemState);
        Assert.Null(instrument.State.GetActiveController());
    }

    [Fact]
    public async Task W3b_WhenScanInterruptedBeforeLastPoint_DoesNotMisclassifyAsCompleted()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(5);

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w3b-interrupted-tester",
            W3bStartWavelengthNm = 505f,
            W3bEndWavelengthNm = 500f,
            W3bIntervalNm = 1f,
            EnableW3aMidScanAbort = false,
            EnableW3bNaturalCompletionRace = true,
            EnableW3cLateStop = false,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W3"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(waitCts.Token);

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var w3b = Assert.Single(result.Summary.Windows).W3Metrics!.W3b;
        Assert.True(w3b.Executed);
        Assert.False(w3b.Passed);
        Assert.Equal(6, w3b.ExpectedPointCount);
        Assert.Equal(5, w3b.ObservedPointCount);
        Assert.False(w3b.IsFullSpectrumComplete);
        Assert.Equal(W3PhysicalOutcome.Interrupted, w3b.PhysicalOutcome);
        Assert.True(w3b.CancelReceipt.SuccessReceived);
    }

    [Fact]
    public async Task W3c_LateStopTimeout_DisconnectsStaleConnectionReconnectsAndVerifiesIdleWithJsonlTrace()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(10);
        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.CancelStop,
            new CommandFaultRule(DropSilently: true, RemainingCount: 1));

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w3c-tester",
            W3aStartWavelengthNm = 600f,
            W3aEndWavelengthNm = 400f,
            W3aIntervalNm = 1f,
            EnableW3aMidScanAbort = false,
            EnableW3bNaturalCompletionRace = false,
            EnableW3cLateStop = true,
            W3CancelTimeout = TimeSpan.FromMilliseconds(350),
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W3"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(waitCts.Token);

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w3Window = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Passed, w3Window.Verdict);
        var w3c = w3Window.W3Metrics!.W3c;
        Assert.True(w3c.Executed);
        Assert.False(w3c.Skipped);
        Assert.True(w3c.Passed);
        Assert.NotNull(w3c.CancelReceipt);
        Assert.True(w3c.CancelReceipt.TimedOut);
        Assert.True(w3c.CancelTimedOutOrUnclosed);
        Assert.True(w3c.IsolatedByDisconnect);
        Assert.True(w3c.NoNewScanSentOnStaleConnection);
        Assert.True(w3c.Reconnected);
        Assert.Equal(PhoenixSystemState.Idle, w3c.ReconnectedSystemState);
        Assert.Null(instrument.State.GetActiveController());

        // Verify .jsonl records TIMEOUT -> DISCONNECT on stale conn, then CONNECT -> GetSysState on fresh conn
        var lines = await File.ReadAllLinesAsync(result.FramesJsonlPath);
        long timeoutSeq = -1;
        long disconnectSeq = -1;
        long reconnectSeq = -1;
        long getSysStateAfterReconnectSeq = -1;
        var scanSentAfterTimeoutOnStale = false;

        foreach (var line in lines)
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var seq = root.GetProperty("seq").GetInt64();
            var window = root.GetProperty("window").GetString();
            var conn = root.GetProperty("connection").GetString();
            var eventType = root.GetProperty("eventType").GetString();

            if (window != "W3c")
            {
                continue;
            }

            if (conn == "conn-w3c-1" && eventType == "TIMEOUT" && timeoutSeq < 0)
            {
                timeoutSeq = seq;
            }

            if (conn == "conn-w3c-1" && timeoutSeq > 0 && eventType == "TX"
                && root.TryGetProperty("frame", out var txFrame)
                && txFrame.ValueKind == JsonValueKind.Object
                && txFrame.GetProperty("commandName").GetString() == "ScanPassive")
            {
                scanSentAfterTimeoutOnStale = true;
            }

            if (conn == "conn-w3c-1" && eventType == "DISCONNECT" && disconnectSeq < 0)
            {
                disconnectSeq = seq;
            }

            if (conn == "conn-w3c-2" && eventType == "CONNECT" && reconnectSeq < 0)
            {
                reconnectSeq = seq;
            }

            if (conn == "conn-w3c-2" && eventType == "RX"
                && root.TryGetProperty("frame", out var rxFrame)
                && rxFrame.ValueKind == JsonValueKind.Object
                && rxFrame.GetProperty("commandName").GetString() == "GetSysState")
            {
                getSysStateAfterReconnectSeq = seq;
            }
        }

        Assert.False(scanSentAfterTimeoutOnStale);
        Assert.True(timeoutSeq > 0, "Expected TIMEOUT event on conn-w3c-1.");
        Assert.True(disconnectSeq > timeoutSeq, "Expected DISCONNECT after TIMEOUT on conn-w3c-1.");
        Assert.True(reconnectSeq > disconnectSeq, "Expected CONNECT on conn-w3c-2 after DISCONNECT.");
        Assert.True(getSysStateAfterReconnectSeq > reconnectSeq, "Expected GetSysState RX on conn-w3c-2 after CONNECT.");
    }

    [Fact]
    public async Task Cli_ExecutesStandaloneW3WithLongAndNarrowRanges_WritesStructuredMarkdownAndJsonReport()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(10);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var runTask = Program.RunAsync(
            [
                "--endpoint", $"127.0.0.1:{instrument.Endpoint!.Port}",
                "--target", "simulator",
                "--operator", "w3-cli-tester",
                "--windows", "W3",
                "--w3a-start-nm", "600",
                "--w3a-end-nm", "400",
                "--w3a-interval-nm", "1",
                "--w3b-start-nm", "505",
                "--w3b-end-nm", "500",
                "--w3b-interval-nm", "1",
                "--w3-cancel-timeout-ms", "4000",
                "--w3-drain-timeout-ms", "4000",
                "--output-dir", _tempDir,
            ],
            stdout,
            stderr,
            CancellationToken.None);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(waitCts.Token);

        var exitCode = await runTask;

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());

        var runDir = Assert.Single(Directory.GetDirectories(_tempDir));
        var summaryJsonPath = Path.Combine(runDir, "summary.json");
        var summaryMdPath = Path.Combine(runDir, "summary.md");
        Assert.True(File.Exists(summaryJsonPath));
        Assert.True(File.Exists(summaryMdPath));

        using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(summaryJsonPath)))
        {
            var window = doc.RootElement.GetProperty("windows")[0];
            Assert.Equal("W3", window.GetProperty("windowId").GetString());
            var w3Metrics = window.GetProperty("w3Metrics");
            Assert.True(w3Metrics.GetProperty("w3a").GetProperty("safeStopMinimumEvidenceSatisfied").GetBoolean());
            Assert.Equal("Completed", w3Metrics.GetProperty("w3b").GetProperty("physicalOutcome").GetString());
            Assert.True(w3Metrics.GetProperty("w3c").GetProperty("skipped").GetBoolean());
        }

        var markdown = await File.ReadAllTextAsync(summaryMdPath);
        Assert.Contains("W3a", markdown, StringComparison.Ordinal);
        Assert.Contains("W3b", markdown, StringComparison.Ordinal);
        Assert.Contains("W3c", markdown, StringComparison.Ordinal);
        Assert.Contains("Safe Stop Minimum Evidence", markdown, StringComparison.Ordinal);
        Assert.Contains("CompletedWithSuccess", markdown, StringComparison.Ordinal);
        Assert.Contains("Completed", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cli_EnableW3cSwitch_ExecutesW3cSubScenario()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        // Without fault injection, W3c runs and reports that late-stop timeout was not triggered.
        var exitCode = await Program.RunAsync(
            [
                "--endpoint", $"127.0.0.1:{instrument.Endpoint!.Port}",
                "--target", "simulator",
                "--windows", "W3",
                "--w3a-start-nm", "520",
                "--w3a-end-nm", "500",
                "--w3a-interval-nm", "1",
                "--w3b-start-nm", "505",
                "--w3b-end-nm", "500",
                "--w3b-interval-nm", "1",
                "--enable-w3c",
                "--w3-cancel-timeout-ms", "1000",
                "--output-dir", _tempDir,
            ],
            stdout,
            stderr,
            CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());

        var runDir = Assert.Single(Directory.GetDirectories(_tempDir));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(runDir, "summary.json")));
        var w3c = doc.RootElement.GetProperty("windows")[0].GetProperty("w3Metrics").GetProperty("w3c");
        Assert.True(w3c.GetProperty("executed").GetBoolean());
        Assert.False(w3c.GetProperty("skipped").GetBoolean());
    }

    [Fact]
    public async Task W3a_WhenCancelStopTimesOutAndDeviceRemainsBusy_IsolatesStaleConnectionBeforeW3b()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(10);
        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.CancelStop,
            new CommandFaultRule(DropSilently: true, RemainingCount: 1));

        var runner = new S0ProbeRunner();
        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w3a-isolation-tester",
            Windows = ["W3"],
            W3aStartWavelengthNm = 600f,
            W3aEndWavelengthNm = 400f,
            W3aIntervalNm = 1f,
            W3bStartWavelengthNm = 505f,
            W3bEndWavelengthNm = 500f,
            W3bIntervalNm = 1f,
            EnableW3aMidScanAbort = true,
            EnableW3bNaturalCompletionRace = true,
            EnableW3cLateStop = false,
            W3CancelTimeout = TimeSpan.FromMilliseconds(250),
            W3DrainTimeout = TimeSpan.FromMilliseconds(350),
            CommandTimeout = TimeSpan.FromSeconds(3),
            OutputDirectory = _tempDir,
        };

        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(waitCts.Token);

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var window = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Failed, window.Verdict);
        var w3 = Assert.IsType<W3ActiveAbortMetrics>(window.W3Metrics);
        Assert.False(w3.W3a.Passed);
        Assert.True(w3.W3a.CancelReceipt.TimedOut);

        // Verify in frames.jsonl that conn-1 was abruptly disconnected after W3a timeout
        // and NEVER reused to send W3b's ScanPassive.
        var lines = await File.ReadAllLinesAsync(result.FramesJsonlPath);
        long w3aTimeoutSeq = -1;
        long conn1DisconnectSeq = -1;
        var scanSentOnConn1AfterTimeout = false;

        foreach (var line in lines)
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var seq = root.GetProperty("seq").GetInt64();
            var conn = root.GetProperty("connection").GetString();
            var eventType = root.GetProperty("eventType").GetString();
            var win = root.GetProperty("window").GetString();

            if (conn == "conn-1" && win == "W3a" && eventType == "TIMEOUT" && w3aTimeoutSeq < 0)
            {
                w3aTimeoutSeq = seq;
            }

            if (w3aTimeoutSeq > 0 && conn == "conn-1" && eventType == "DISCONNECT" && conn1DisconnectSeq < 0)
            {
                conn1DisconnectSeq = seq;
            }

            if (w3aTimeoutSeq > 0 && conn == "conn-1" && eventType == "TX"
                && root.TryGetProperty("frame", out var txFrame)
                && txFrame.ValueKind == JsonValueKind.Object
                && txFrame.GetProperty("commandName").GetString() == "ScanPassive")
            {
                scanSentOnConn1AfterTimeout = true;
            }
        }

        Assert.True(w3aTimeoutSeq > 0, "Expected W3a TIMEOUT event on conn-1.");
        Assert.True(conn1DisconnectSeq > w3aTimeoutSeq, "Expected conn-1 to be disconnected after W3a unclosed stop.");
        Assert.False(scanSentOnConn1AfterTimeout, "Stale conn-1 must NEVER be reused to send ScanPassive after unclosed W3a stop.");
    }

    [Fact]
    public async Task W3b_WhenCancelStopTimesOutAndDeviceRemainsBusy_IsolatesStaleConnectionBeforeSubsequentWindow()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        // Barrier at index 5 blocks W3b (11 points, 510->500) mid-scan while never blocking W1 (4 points, 503->500).
        var barrier = instrument.Faults.ArmPassiveScanBarrier(5);
        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.CancelStop,
            new CommandFaultRule(DropSilently: true, RemainingCount: 1));

        var runner = new S0ProbeRunner();
        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w3b-isolation-tester",
            Windows = ["W3", "W1"],
            StartWavelengthNm = 503f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            W3bStartWavelengthNm = 510f,
            W3bEndWavelengthNm = 500f,
            W3bIntervalNm = 1f,
            EnableW3aMidScanAbort = false,
            EnableW3bNaturalCompletionRace = true,
            EnableW3cLateStop = false,
            W3CancelTimeout = TimeSpan.FromMilliseconds(250),
            W3DrainTimeout = TimeSpan.FromMilliseconds(350),
            CommandTimeout = TimeSpan.FromSeconds(3),
            ScanTimeout = TimeSpan.FromSeconds(5),
            OutputDirectory = _tempDir,
        };

        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(waitCts.Token);

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        Assert.Equal(2, result.Summary.Windows.Count);
        Assert.Equal(ProbeWindowVerdict.Failed, result.Summary.Windows[0].Verdict);
        Assert.Equal(ProbeWindowVerdict.Passed, result.Summary.Windows[1].Verdict);

        var lines = await File.ReadAllLinesAsync(result.FramesJsonlPath);
        long w3bTimeoutSeq = -1;
        long conn1DisconnectSeq = -1;
        var scanSentOnConn1AfterTimeout = false;

        foreach (var line in lines)
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var seq = root.GetProperty("seq").GetInt64();
            var conn = root.GetProperty("connection").GetString();
            var eventType = root.GetProperty("eventType").GetString();
            var win = root.GetProperty("window").GetString();

            if (conn == "conn-1" && win == "W3b" && eventType == "TIMEOUT" && w3bTimeoutSeq < 0)
            {
                w3bTimeoutSeq = seq;
            }

            if (w3bTimeoutSeq > 0 && conn == "conn-1" && eventType == "DISCONNECT" && conn1DisconnectSeq < 0)
            {
                conn1DisconnectSeq = seq;
            }

            if (w3bTimeoutSeq > 0 && conn == "conn-1" && eventType == "TX"
                && root.TryGetProperty("frame", out var txFrame)
                && txFrame.ValueKind == JsonValueKind.Object
                && txFrame.GetProperty("commandName").GetString() == "ScanPassive")
            {
                scanSentOnConn1AfterTimeout = true;
            }
        }

        Assert.True(w3bTimeoutSeq > 0, "Expected W3b TIMEOUT event on conn-1.");
        Assert.True(conn1DisconnectSeq > w3bTimeoutSeq, "Expected conn-1 to be disconnected after W3b unclosed stop.");
        Assert.False(scanSentOnConn1AfterTimeout, "Stale conn-1 must NEVER be reused for W1 after unclosed W3b stop.");
    }

    [Fact]
    public async Task Runner_WhenRecoveryDoesNotConfirmIdle_ContinuesBlockingAllSubsequentWindows()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(10);
        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.CancelStop,
            new CommandFaultRule(DropSilently: true, RemainingCount: 1));

        var runner = new S0ProbeRunner();
        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "runner-lockout-tester",
            Windows = ["W3", "W1", "W5"],
            W3aStartWavelengthNm = 600f,
            W3aEndWavelengthNm = 400f,
            W3aIntervalNm = 1f,
            EnableW3aMidScanAbort = true,
            EnableW3bNaturalCompletionRace = false,
            EnableW3cLateStop = false,
            W3CancelTimeout = TimeSpan.FromMilliseconds(200),
            W3DrainTimeout = TimeSpan.FromMilliseconds(250),
            CommandTimeout = TimeSpan.FromSeconds(2),
            OutputDirectory = _tempDir,
        };

        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(waitCts.Token);

        // After Pre-Flight has passed and W3a is mid-scan, force GetSysState to fail so post-disconnect recovery cannot confirm Idle.
        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.GetSysState,
            new CommandFaultRule(OverrideResponse: PhoenixResponseType.SystemBusy, RemainingCount: int.MaxValue));

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        Assert.Equal(3, result.Summary.Windows.Count);
        Assert.Equal(ProbeWindowVerdict.Failed, result.Summary.Windows[0].Verdict);
        Assert.Equal(ProbeWindowVerdict.Skipped, result.Summary.Windows[1].Verdict);
        Assert.Equal(ProbeWindowVerdict.Skipped, result.Summary.Windows[2].Verdict);
    }
}
