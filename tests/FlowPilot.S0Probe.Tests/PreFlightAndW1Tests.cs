using System.Text.Json;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Runner;
using FlowPilot.S0Probe.Tracing;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Tests;

public sealed class PreFlightAndW1Tests : IDisposable
{
    private readonly string _tempDir;

    public PreFlightAndW1Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"flowpilot-s0-w1-{Guid.NewGuid():N}");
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
    public async Task PreFlightAndW1_CompletesBaselineScanAndWritesValidEvidenceArtifacts()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "L35P-SIM-009",
            Model = "Lambda35Peak",
            FirmwareVersion = "0.4.5.99",
            HardwareVersion = "02",
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "qa-engineer",
            StartWavelengthNm = 600f,
            EndWavelengthNm = 400f,
            IntervalNm = 1f,
            ScanSpeed = PhoenixScanSpeed.Speed480,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W1"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        Assert.Equal(ProbeTargetType.Simulator, result.Summary.TargetType);
        Assert.Equal("qa-engineer", result.Summary.Operator);
        Assert.Equal("Lambda35Peak", result.Summary.InstrumentIdentity.Model);
        Assert.Equal("L35P-SIM-009", result.Summary.InstrumentIdentity.SerialNumber);
        Assert.Equal("0.4.5.99", result.Summary.InstrumentIdentity.FirmwareVersion);

        Assert.NotNull(result.Summary.PreFlight);
        Assert.True(result.Summary.PreFlight.IsReady);
        Assert.True(result.Summary.PreFlight.PowerOnCalibrated);
        Assert.Equal(PhoenixSystemState.Idle, result.Summary.PreFlight.SystemState);

        var w1 = Assert.Single(result.Summary.Windows);
        Assert.Equal("W1", w1.WindowId);
        Assert.Equal(ProbeWindowVerdict.Passed, w1.Verdict);
        Assert.NotNull(w1.W1Metrics);
        Assert.Equal(201, w1.W1Metrics.ExpectedPointCount);
        Assert.Equal(201, w1.W1Metrics.ObservedPointCount);
        Assert.True(w1.W1Metrics.IsContiguousFromZero);
        Assert.True(w1.W1Metrics.IsDescendingMonotonic);
        Assert.True(w1.W1Metrics.AllValuesFinite);
        Assert.Equal(600f, w1.W1Metrics.ObservedStartWavelengthNm);
        Assert.Equal(400f, w1.W1Metrics.ObservedEndWavelengthNm);
        Assert.True(w1.W1Metrics.MaxWavelengthResidualNm < 0.001);
        Assert.Equal(PhoenixSystemState.Idle, w1.W1Metrics.PostScanState);

        // Verify exclusive controller was released on logout
        Assert.Null(instrument.State.GetActiveController());

        // Verify artifacts on disk
        Assert.True(File.Exists(result.FramesJsonlPath));
        Assert.True(File.Exists(result.SummaryJsonPath));
        Assert.True(File.Exists(result.SummaryMarkdownPath));

        var jsonlLines = await File.ReadAllLinesAsync(result.FramesJsonlPath);
        Assert.NotEmpty(jsonlLines);
        foreach (var line in jsonlLines)
        {
            using var doc = JsonDocument.Parse(line);
            Assert.True(doc.RootElement.TryGetProperty("seq", out _));
            Assert.True(doc.RootElement.TryGetProperty("utcTimestamp", out _));
            Assert.True(doc.RootElement.TryGetProperty("eventType", out _));
        }

        using (var summaryDoc = JsonDocument.Parse(await File.ReadAllTextAsync(result.SummaryJsonPath)))
        {
            Assert.Equal("Simulator", summaryDoc.RootElement.GetProperty("targetType").GetString());
            Assert.Equal("Passed", summaryDoc.RootElement.GetProperty("overallOutcome").GetString());
            Assert.Equal("L35P-SIM-009", summaryDoc.RootElement.GetProperty("instrumentIdentity").GetProperty("serialNumber").GetString());
        }

        var markdown = await File.ReadAllTextAsync(result.SummaryMarkdownPath);
        Assert.Contains("Simulator", markdown, StringComparison.Ordinal);
        Assert.Contains("Lambda35Peak", markdown, StringComparison.Ordinal);
        Assert.Contains("L35P-SIM-009", markdown, StringComparison.Ordinal);
        Assert.Contains("0.4.5.99", markdown, StringComparison.Ordinal);
        Assert.Contains("qa-engineer", markdown, StringComparison.Ordinal);
        Assert.Contains("201 / 201", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelledMidScan_FlushesPartialJsonlAndReportsAbortedOutcome()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        // Pause passive scan at point 15 so we can deterministically cancel mid-scan
        var gate = instrument.Faults.ArmPassiveScanBarrier(15);

        using var cts = new CancellationTokenSource();
        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "interrupt-tester",
            StartWavelengthNm = 600f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W1"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options, cts.Token);

        using var barrierTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await gate.WaitUntilReachedAsync(barrierTimeout.Token);
        cts.Cancel();
        gate.Release();

        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Aborted, result.OverallOutcome);
        var abortedWindow = Assert.Single(result.Summary.Windows);
        Assert.Equal("W1", abortedWindow.WindowId);
        Assert.Equal(ProbeWindowVerdict.Aborted, abortedWindow.Verdict);
        Assert.True(File.Exists(result.FramesJsonlPath));
        Assert.True(File.Exists(result.SummaryJsonPath));
        Assert.True(File.Exists(result.SummaryMarkdownPath));

        var jsonlLines = await File.ReadAllLinesAsync(result.FramesJsonlPath);
        Assert.NotEmpty(jsonlLines);
        foreach (var line in jsonlLines)
        {
            using var _ = JsonDocument.Parse(line);
        }

        var markdown = await File.ReadAllTextAsync(result.SummaryMarkdownPath);
        Assert.Contains("Aborted", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreFlight_WhenInstrumentAlreadyOccupied_BlocksW1AndWritesFailureReport()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
        });
        instrument.Start();
        var port = instrument.Endpoint!.Port;

        // Occupy the instrument with another controller
        var holderTrace = Path.Combine(_tempDir, "holder.jsonl");
        await using var holderTracer = new ProbeTraceLogger(holderTrace);
        await using var holder = new PhoenixProbeClient(holderTracer, "holder", "Setup");
        await holder.ConnectAsync("127.0.0.1", port);
        var login = await holder.SendCommandAsync(
            PhoenixCommandIds.UserLogin,
            PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, 1234, "existing-user"));
        Assert.Equal(PhoenixResponseType.Success, login.Response!.ResponseType);

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "qa-engineer",
            Windows = ["W1"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);
        Assert.NotNull(result.Summary.PreFlight);
        Assert.False(result.Summary.PreFlight.IsReady);
        Assert.Equal("existing-user", result.Summary.PreFlight.ActiveUser);

        var w1 = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Skipped, w1.Verdict);
        Assert.True(File.Exists(result.SummaryJsonPath));
        Assert.True(File.Exists(result.SummaryMarkdownPath));
    }
}
