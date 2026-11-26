using System.Text.Json;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Cli;
using FlowPilot.S0Probe.Runner;
using FlowPilot.S0Probe.Safety;
using FlowPilot.S0Probe.Tracing;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Tests;

public sealed class W4DisconnectReconnectTests : IDisposable
{
    private readonly string _tempDir;

    public W4DisconnectReconnectTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"flowpilot-s0-w4-{Guid.NewGuid():N}");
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
    public async Task Transport_SendCommandWithoutWaitingAndAbruptDisconnect_RecordsTxAndDisconnect()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var tracePath = Path.Combine(_tempDir, "transport-abrupt.jsonl");
        await using (var tracer = new ProbeTraceLogger(tracePath))
        {
            await using var client = new PhoenixProbeClient(tracer, "w4a-conn-1", "W4a");
            await client.ConnectAsync("127.0.0.1", instrument.Port);

            // Whitelist must still block disallowed commands on SendCommandWithoutWaitingAsync
            await Assert.ThrowsAsync<UnsafeCommandBlockedException>(
                () => client.SendCommandWithoutWaitingAsync(PhoenixCommandIds.Reboot));

            var login = await client.SendCommandAsync(
                PhoenixCommandIds.UserLogin,
                PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, 1234, "w4-tester"));
            Assert.True(login.Succeeded);

            var seq = await client.SendCommandWithoutWaitingAsync(
                PhoenixCommandIds.ScanPassive,
                PhoenixPayloadCodec.EncodeScanRangeRequest(600f, 500f, 1f));
            Assert.True(seq > 0);

            await client.DisconnectAbruptlyAsync("w4a-pre-response-disconnect");
            Assert.False(client.IsConnected);
            tracer.Flush();
        }

        var lines = await File.ReadAllLinesAsync(tracePath);
        var events = lines.Select(line => JsonDocument.Parse(line).RootElement.Clone()).ToList();

        Assert.Contains(events, e =>
            e.GetProperty("connection").GetString() == "w4a-conn-1" &&
            e.GetProperty("eventType").GetString() == "TX" &&
            e.GetProperty("frame").GetProperty("commandName").GetString() == "ScanPassive");

        Assert.Contains(events, e =>
            e.GetProperty("connection").GetString() == "w4a-conn-1" &&
            e.GetProperty("eventType").GetString() == "DISCONNECT" &&
            e.GetProperty("detail").GetString() == "w4a-pre-response-disconnect");
    }

    [Fact]
    public async Task W4_WhenBufferClearedOnDisconnect_ClassifiesW4aUnknownAndW4bBranchAInterrupted()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            ClearPassiveBufferOnDisconnect = true,
        });
        instrument.Start();

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w4-tester",
            StartWavelengthNm = 600f,
            EndWavelengthNm = 400f,
            IntervalNm = 1f,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            ReconnectDelay = TimeSpan.FromMilliseconds(50),
            ReconnectLoginMaxAttempts = 5,
            ReconnectLoginRetryInterval = TimeSpan.FromMilliseconds(50),
            Windows = ["W4"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w4 = Assert.Single(result.Summary.Windows);
        Assert.Equal("W4", w4.WindowId);
        Assert.Equal(ProbeWindowVerdict.Passed, w4.Verdict);
        Assert.NotNull(w4.W4Metrics);

        // W4a: strictly Unknown even when PostReconnectSystemState == Idle; never NotExecuted
        var w4a = w4.W4Metrics.W4a;
        Assert.Equal(W4aStartClassification.Unknown, w4a.StartClassification);
        Assert.True(w4a.ReconnectLogin.LoginSucceeded);
        Assert.Equal(PhoenixSystemState.Idle, w4a.PostReconnectSystemState);
        Assert.True(w4a.CleanupLogoutSucceeded);

        // W4b: Branch A (buffer cleared -> InvalidParameter + Idle -> Interrupted + preserved prefix)
        var w4b = w4.W4Metrics.W4b;
        Assert.Equal(201, w4b.ExpectedPointCount);
        Assert.True(w4b.PreDisconnectConfirmedPointCount > 0);
        Assert.True(w4b.PreDisconnectConfirmedPointCount < 201);
        Assert.Equal(PhoenixSystemState.Idle, w4b.PostReconnectSystemState);
        Assert.Equal(PhoenixResponseType.InvalidParameter, w4b.FirstPostReconnectReadResponseType);
        Assert.Equal(W4bBranchClassification.BranchABufferCleared, w4b.BranchClassification);
        Assert.Equal(W4bSettlementOutcome.Interrupted, w4b.SettlementOutcome);
        Assert.Equal(0, w4b.PostReconnectResumedPointCount);
        Assert.Equal(w4b.PreDisconnectConfirmedPointCount, w4b.TotalPreservedPointCount);
        Assert.True(w4b.CleanupLogoutSucceeded);

        // Exclusive controller cleanly released
        Assert.Null(instrument.State.GetActiveController());

        // .jsonl records both pre-disconnect and post-reconnect connection labels
        var jsonlLines = await File.ReadAllLinesAsync(result.FramesJsonlPath);
        var traceEvents = jsonlLines.Select(line => JsonDocument.Parse(line).RootElement.Clone()).ToList();
        Assert.Contains(traceEvents, e => e.GetProperty("connection").GetString() == w4a.PreDisconnectConnectionLabel);
        Assert.Contains(traceEvents, e => e.GetProperty("connection").GetString() == w4a.PostReconnectConnectionLabel);
        Assert.Contains(traceEvents, e => e.GetProperty("connection").GetString() == w4b.PreDisconnectConnectionLabel);
        Assert.Contains(traceEvents, e => e.GetProperty("connection").GetString() == w4b.PostReconnectConnectionLabel);

        // Report artifacts reflect W4a Unknown and W4b Branch A / Interrupted, never NotExecuted
        var markdown = await File.ReadAllTextAsync(result.SummaryMarkdownPath);
        Assert.Contains("W4a", markdown, StringComparison.Ordinal);
        Assert.Contains("W4b", markdown, StringComparison.Ordinal);
        Assert.Contains("BranchABufferCleared", markdown, StringComparison.Ordinal);
        Assert.Contains("Interrupted", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("NotExecuted", markdown, StringComparison.Ordinal);

        var summaryJson = await File.ReadAllTextAsync(result.SummaryJsonPath);
        Assert.DoesNotContain("NotExecuted", summaryJson, StringComparison.Ordinal);
        using var summaryDoc = JsonDocument.Parse(summaryJson);
        var w4Json = summaryDoc.RootElement.GetProperty("windows")[0].GetProperty("w4Metrics");
        Assert.Equal("Unknown", w4Json.GetProperty("w4a").GetProperty("startClassification").GetString());
        Assert.Equal("BranchABufferCleared", w4Json.GetProperty("w4b").GetProperty("branchClassification").GetString());
        Assert.Equal("Interrupted", w4Json.GetProperty("w4b").GetProperty("settlementOutcome").GetString());
    }

    [Fact]
    public async Task W4_WhenBufferRetainedOnDisconnect_ClassifiesW4bBranchBAndPreservesMatchingGrid()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            ClearPassiveBufferOnDisconnect = false,
        });
        instrument.Start();

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w4-branch-b-tester",
            StartWavelengthNm = 600f,
            EndWavelengthNm = 400f,
            IntervalNm = 1f,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            ReconnectDelay = TimeSpan.FromMilliseconds(50),
            ReconnectLoginMaxAttempts = 5,
            ReconnectLoginRetryInterval = TimeSpan.FromMilliseconds(50),
            Windows = ["W4"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w4 = Assert.Single(result.Summary.Windows);
        Assert.Equal("W4", w4.WindowId);
        Assert.Equal(ProbeWindowVerdict.Passed, w4.Verdict);
        Assert.NotNull(w4.W4Metrics);

        // W4a must remain strictly Unknown even when buffer is retained
        Assert.Equal(W4aStartClassification.Unknown, w4.W4Metrics.W4a.StartClassification);

        // W4b Branch B: retained buffer verified against ownership and frozen grid
        var w4b = w4.W4Metrics.W4b;
        Assert.Equal(201, w4b.ExpectedPointCount);
        Assert.True(w4b.PreDisconnectConfirmedPointCount > 0);
        Assert.True(w4b.PostReconnectResumedPointCount > 0);
        Assert.Equal(w4b.PreDisconnectConfirmedPointCount + w4b.PostReconnectResumedPointCount, w4b.TotalPreservedPointCount);
        Assert.True(w4b.OwnershipVerified);
        Assert.True(w4b.ResumedGridMatched);
        Assert.Equal(W4bBranchClassification.BranchBBufferRetained, w4b.BranchClassification);
        Assert.True(w4b.SettlementOutcome is W4bSettlementOutcome.Completed or W4bSettlementOutcome.Interrupted);
        Assert.True(w4b.CleanupLogoutSucceeded);
        Assert.Null(instrument.State.GetActiveController());

        var markdown = await File.ReadAllTextAsync(result.SummaryMarkdownPath);
        Assert.Contains("BranchBBufferRetained", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("NotExecuted", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task W4b_WhenResumedGridMismatchesFrozenGrid_HaltsImmediatelyAndDowngradesToUnknown()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            ClearPassiveBufferOnDisconnect = false,
        });
        instrument.Start();

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w4-mismatch-tester",
            StartWavelengthNm = 600f,
            EndWavelengthNm = 400f,
            IntervalNm = 1f,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            ReconnectDelay = TimeSpan.FromMilliseconds(600),
            ReconnectLoginMaxAttempts = 5,
            ReconnectLoginRetryInterval = TimeSpan.FromMilliseconds(50),
            Windows = ["W4"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        // Wait deterministically for W4b pre-disconnect event, then overwrite the shared buffer with a foreign wavelength grid
        await WaitForTraceMarkerAsync(_tempDir, "w4b-mid-read-disconnect", TimeSpan.FromSeconds(5));
        await Task.Delay(30); // Let server disconnect cleanup release controller

        var intruderTrace = Path.Combine(_tempDir, "intruder-grid.jsonl");
        await using (var intruderTracer = new ProbeTraceLogger(intruderTrace))
        await using (var intruder = new PhoenixProbeClient(intruderTracer, "intruder", "Inject"))
        {
            await intruder.ConnectAsync("127.0.0.1", instrument.Port);
            var login = await intruder.SendCommandAsync(
                PhoenixCommandIds.UserLogin,
                PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, 1234, "foreign-scan"));
            Assert.Equal(PhoenixResponseType.Success, login.Response!.ResponseType);

            // Start a different wavelength grid (500 -> 400 instead of 600 -> 400) so index 41 has 459 nm instead of 559 nm
            var start = await intruder.SendCommandAsync(
                PhoenixCommandIds.ScanPassive,
                PhoenixPayloadCodec.EncodeScanRangeRequest(500f, 400f, 1f));
            Assert.Equal(PhoenixResponseType.Success, start.Response!.ResponseType);

            // Wait briefly for filler to populate > 41 points, then logout cleanly so w4b-conn-2 can login and read
            for (var i = 0; i < 20; i++)
            {
                var st = await intruder.SendCommandAsync(PhoenixCommandIds.GetSysState);
                if (st.Succeeded && st.Response!.Data.Length >= 5 && (PhoenixSystemState)st.Response.Data[0] == PhoenixSystemState.Idle)
                {
                    break;
                }

                await Task.Delay(15);
            }

            await intruder.SendCommandAsync(
                PhoenixCommandIds.UserLogin,
                PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Logout, 1234, "foreign-scan"));
            await intruder.DisconnectGracefullyAsync("intruder-done");
        }

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var w4 = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Failed, w4.Verdict);
        Assert.NotNull(w4.W4Metrics);

        var w4b = w4.W4Metrics.W4b;
        Assert.False(w4b.ResumedGridMatched);
        Assert.Equal(W4bBranchClassification.Unknown, w4b.BranchClassification);
        Assert.Equal(W4bSettlementOutcome.Unknown, w4b.SettlementOutcome);
        Assert.Equal(0, w4b.PostReconnectResumedPointCount);
        Assert.Equal(w4b.PreDisconnectConfirmedPointCount, w4b.TotalPreservedPointCount);
        Assert.Contains("mismatch", w4b.MismatchOrUnknownReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task W4b_WhenInterveningControllerHoldsInstrument_DowngradesToUnknown()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            ClearPassiveBufferOnDisconnect = false,
        });
        instrument.Start();

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w4-ownership-tester",
            StartWavelengthNm = 600f,
            EndWavelengthNm = 400f,
            IntervalNm = 1f,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            ReconnectDelay = TimeSpan.FromMilliseconds(350),
            ReconnectLoginMaxAttempts = 2,
            ReconnectLoginRetryInterval = TimeSpan.FromMilliseconds(30),
            Windows = ["W4"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        await WaitForTraceMarkerAsync(_tempDir, "w4b-mid-read-disconnect", TimeSpan.FromSeconds(5));
        await Task.Delay(30);

        var intruderTrace = Path.Combine(_tempDir, "intruder-hold.jsonl");
        await using var intruderTracer = new ProbeTraceLogger(intruderTrace);
        await using var intruder = new PhoenixProbeClient(intruderTracer, "intruder-holder", "Inject");
        await intruder.ConnectAsync("127.0.0.1", instrument.Port);
        var login = await intruder.SendCommandAsync(
            PhoenixCommandIds.UserLogin,
            PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, 1234, "other-operator"));
        Assert.Equal(PhoenixResponseType.Success, login.Response!.ResponseType);

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var w4 = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Failed, w4.Verdict);
        Assert.NotNull(w4.W4Metrics);

        var w4b = w4.W4Metrics.W4b;
        Assert.False(w4b.OwnershipVerified);
        Assert.False(w4b.ReconnectLogin.LoginSucceeded);
        Assert.Equal(2, w4b.ReconnectLogin.AttemptCount);
        Assert.Equal(2, w4b.ReconnectLogin.LoginFailedCount);
        Assert.Equal("other-operator", w4b.ReconnectLogin.ObservedActiveUserBeforeLogin);
        Assert.Equal(W4bBranchClassification.Unknown, w4b.BranchClassification);
        Assert.Equal(W4bSettlementOutcome.Unknown, w4b.SettlementOutcome);
        Assert.Equal(0, w4b.PostReconnectResumedPointCount);
        Assert.Equal(w4b.PreDisconnectConfirmedPointCount, w4b.TotalPreservedPointCount);
    }

    [Fact]
    public async Task W4b_HalfOpenTransientLoginFailed_RetriesBoundedAndRecovers()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            ClearPassiveBufferOnDisconnect = true,
        });
        instrument.Start();

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w4-retry-tester",
            StartWavelengthNm = 600f,
            EndWavelengthNm = 400f,
            IntervalNm = 1f,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            ReconnectDelay = TimeSpan.FromMilliseconds(250),
            ReconnectLoginMaxAttempts = 4,
            ReconnectLoginRetryInterval = TimeSpan.FromMilliseconds(25),
            Windows = ["W4"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        await WaitForTraceMarkerAsync(_tempDir, "w4b-mid-read-disconnect", TimeSpan.FromSeconds(5));
        instrument.Faults.InjectCommandFault(
            PhoenixCommandIds.UserLogin,
            new CommandFaultRule(OverrideResponse: PhoenixResponseType.LoginFailed, RemainingCount: 2));

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w4 = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Passed, w4.Verdict);
        Assert.NotNull(w4.W4Metrics);

        var w4b = w4.W4Metrics.W4b;
        Assert.True(w4b.ReconnectLogin.LoginSucceeded);
        Assert.Equal(2, w4b.ReconnectLogin.LoginFailedCount);
        Assert.Equal(3, w4b.ReconnectLogin.AttemptCount);
        Assert.Equal(W4bBranchClassification.BranchABufferCleared, w4b.BranchClassification);
        Assert.Equal(W4bSettlementOutcome.Interrupted, w4b.SettlementOutcome);
    }

    [Fact]
    public async Task Cli_ExecutesW4WithReconnectOptionsAndReturnsZero()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            ClearPassiveBufferOnDisconnect = false,
        });
        instrument.Start();

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await Program.RunAsync(
            [
                "--endpoint", $"127.0.0.1:{instrument.Port}",
                "--target", "simulator",
                "--operator", "w4-cli-tester",
                "--start-nm", "600",
                "--end-nm", "400",
                "--interval-nm", "1",
                "--windows", "W4",
                "--reconnect-delay-ms", "40",
                "--reconnect-login-retries", "4",
                "--reconnect-login-retry-ms", "30",
                "--output-dir", _tempDir,
            ],
            stdout,
            stderr,
            CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.Contains("Passed", stdout.ToString(), StringComparison.Ordinal);

        var runDir = Assert.Single(Directory.GetDirectories(_tempDir));
        var markdown = await File.ReadAllTextAsync(Path.Combine(runDir, "summary.md"));
        Assert.Contains("W4a", markdown, StringComparison.Ordinal);
        Assert.Contains("BranchBBufferRetained", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--windows", "W4", "--reconnect-delay-ms", "-1")]
    [InlineData("--windows", "W4", "--reconnect-login-retries", "0")]
    [InlineData("--windows", "W4", "--reconnect-login-retry-ms", "-5")]
    public async Task Cli_InvalidW4ReconnectOptions_ReturnsExitCode2(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await Program.RunAsync(args, stdout, stderr, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.False(string.IsNullOrWhiteSpace(stderr.ToString()));
    }

    private static async Task WaitForTraceMarkerAsync(string outputRoot, string marker, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            foreach (var framesFile in Directory.EnumerateFiles(outputRoot, "frames.jsonl", SearchOption.AllDirectories))
            {
                try
                {
                    using var stream = new FileStream(framesFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream);
                    var content = await reader.ReadToEndAsync();
                    if (content.Contains(marker, StringComparison.Ordinal))
                    {
                        return;
                    }
                }
                catch (IOException)
                {
                }
            }

            await Task.Delay(10);
        }

        throw new TimeoutException($"Timed out waiting for trace marker '{marker}' under '{outputRoot}'.");
    }

    [Fact]
    public async Task W4b_WhenShortScanCompletesBeforeDisconnect_PreservesCompletedOutcomeAndFailsWindow()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            ClearPassiveBufferOnDisconnect = true,
        });
        instrument.Start();

        var runner = new S0ProbeRunner();
        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w4b-short-scan-tester",
            StartWavelengthNm = 501f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            Windows = ["W4"],
            ReconnectDelay = TimeSpan.FromMilliseconds(20),
            OutputDirectory = _tempDir,
        };

        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        var window = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Failed, window.Verdict);
        var w4 = Assert.IsType<W4DisconnectReconnectMetrics>(window.W4Metrics);
        Assert.Equal(2, w4.W4b.PreDisconnectConfirmedPointCount);
        Assert.Equal(2, w4.W4b.TotalPreservedPointCount);
        Assert.Equal(W4bSettlementOutcome.Completed, w4.W4b.SettlementOutcome);
        Assert.Equal(W4bBranchClassification.Unknown, w4.W4b.BranchClassification);
        Assert.NotNull(w4.W4b.FailureReason);
    }
}
