using System.Text.Json;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Cli;
using FlowPilot.S0Probe.Runner;

namespace FlowPilot.S0Probe.Tests;

public sealed class W5IdempotencyAndErrorsTests : IDisposable
{
    private readonly string _tempDir;

    public W5IdempotencyAndErrorsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"flowpilot-s0-w5-{Guid.NewGuid():N}");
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
    public async Task W5_NominalRun_VerifiesIdempotencyRewindSkipAheadNotLoginAndSystemBusy()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "L35P-SIM-W5",
            Model = "Lambda35Peak",
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = false,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w5-tester",
            StartWavelengthNm = 520f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            ScanSpeed = PhoenixScanSpeed.Speed2880,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W5"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);

        var w5 = Assert.Single(result.Summary.Windows);
        Assert.Equal("W5", w5.WindowId);
        Assert.Equal(ProbeWindowVerdict.Passed, w5.Verdict);
        Assert.Null(w5.FailureReason);
        Assert.NotNull(w5.W5Metrics);

        var m = w5.W5Metrics;
        // (e) Unauthenticated ScanPassive
        Assert.Equal(PhoenixResponseType.NotLogin, m.UnauthenticatedScanResponse);
        // (f) Conflicting ScanPassive while busy
        Assert.Equal(PhoenixResponseType.SystemBusy, m.BusyScanResponse);
        // (a) Same-StartIndex idempotent re-read
        Assert.Equal(0u, m.RepeatReadStartIndex);
        Assert.True(m.RepeatReadResponse is PhoenixResponseType.MoreData or PhoenixResponseType.Success);
        Assert.True(m.RepeatReadReturnedPointCount > 0);
        Assert.True(m.IdempotentDuplicatePointsDeduplicated > 0);
        Assert.Equal(21, m.ExpectedPointCount);
        Assert.Equal(21, m.ObservedPointCount);
        Assert.True(m.IsContiguousFromZero);
        // (b) No integrity conflict in nominal run
        Assert.False(m.IntegrityConflictDetected);
        Assert.False(m.AcquisitionIsolated);
        Assert.Null(m.IntegrityConflict);
        // (c) Rewind behind cursor
        Assert.Equal(PhoenixResponseType.InvalidParameter, m.RewindReadResponse);
        Assert.Equal(0u, m.RewindRequestedIndex);
        Assert.True(m.RewindCursorBefore > 0u);
        // (d) Skip-ahead beyond currently buffered indices mid-scan
        Assert.True(m.SkipAheadRequestedIndex > 10u);
        Assert.True(m.SkipAheadResponse is PhoenixResponseType.MoreData or PhoenixResponseType.Success);
        Assert.Equal(0, m.SkipAheadReturnedPointCount);
        // Cleanup
        Assert.Equal(PhoenixSystemState.Idle, m.PostScanState);
        Assert.True(m.LogoutSucceeded);
        Assert.Null(instrument.State.GetActiveController());

        // Verify artifacts on disk
        Assert.True(File.Exists(result.FramesJsonlPath));
        Assert.True(File.Exists(result.SummaryJsonPath));
        Assert.True(File.Exists(result.SummaryMarkdownPath));

        var jsonlLines = await File.ReadAllLinesAsync(result.FramesJsonlPath);
        Assert.Contains(jsonlLines, line => line.Contains("\"window\":\"W5\"", StringComparison.Ordinal));

        using (var summaryDoc = JsonDocument.Parse(await File.ReadAllTextAsync(result.SummaryJsonPath)))
        {
            var winElem = summaryDoc.RootElement.GetProperty("windows")[0];
            var w5Elem = winElem.GetProperty("w5Metrics");
            Assert.Equal("NotLogin", w5Elem.GetProperty("unauthenticatedScanResponse").GetString());
            Assert.Equal("SystemBusy", w5Elem.GetProperty("busyScanResponse").GetString());
            Assert.Equal("InvalidParameter", w5Elem.GetProperty("rewindReadResponse").GetString());
            Assert.False(w5Elem.GetProperty("integrityConflictDetected").GetBoolean());
        }

        var markdown = await File.ReadAllTextAsync(result.SummaryMarkdownPath);
        Assert.Contains("### W5", markdown, StringComparison.Ordinal);
        Assert.Contains("NotLogin", markdown, StringComparison.Ordinal);
        Assert.Contains("SystemBusy", markdown, StringComparison.Ordinal);
        Assert.Contains("InvalidParameter", markdown, StringComparison.Ordinal);
        Assert.Contains("21 / 21", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task W5_MultiChunkScan_PreservesContiguousCoverageAcrossIdempotentRereadAndRewind()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = false,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        // 61 points (> MaxScanBatchPoints=41) at Speed2880 (~1.25s total) exercises multi-chunk draining
        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w5-multichunk-tester",
            StartWavelengthNm = 560f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            ScanSpeed = PhoenixScanSpeed.Speed2880,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W5"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w5 = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Passed, w5.Verdict);
        Assert.NotNull(w5.W5Metrics);
        Assert.Equal(61, w5.W5Metrics.ExpectedPointCount);
        Assert.Equal(61, w5.W5Metrics.ObservedPointCount);
        Assert.True(w5.W5Metrics.IsContiguousFromZero);
        Assert.True(w5.W5Metrics.ChunkCount >= 3);
        Assert.Equal(PhoenixResponseType.NotLogin, w5.W5Metrics.UnauthenticatedScanResponse);
        Assert.Equal(PhoenixResponseType.SystemBusy, w5.W5Metrics.BusyScanResponse);
        Assert.Equal(PhoenixResponseType.InvalidParameter, w5.W5Metrics.RewindReadResponse);
        Assert.True(w5.W5Metrics.IdempotentDuplicatePointsDeduplicated > 0);
        Assert.False(w5.W5Metrics.IntegrityConflictDetected);
        Assert.Null(instrument.State.GetActiveController());
    }

    [Fact]
    public async Task W5_SkipAheadProbe_ExecutesMidScanBeyondBufferedIndicesWithoutCorruptingCoverage()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        // Pause Scan 1 at point 5 so we can deterministically arm a fresh barrier for Scan 2 (the dedicated skip-ahead scan).
        var scan1Barrier = instrument.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w5-skipahead-midscan-tester",
            StartWavelengthNm = 520f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W5"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var runTask = runner.RunAsync(options);

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await scan1Barrier.WaitUntilReachedAsync(waitCts.Token);

        try
        {
            // Keep Scan 1 active until the probe has observed the conflicting start's rejection.
            var tracePath = Path.Combine(Assert.Single(Directory.GetDirectories(_tempDir)), "frames.jsonl");
            using var trace = new StreamReader(File.Open(tracePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            while (true)
            {
                var line = await trace.ReadLineAsync(waitCts.Token);
                if (line?.Contains("\"commandName\":\"ScanPassive\"", StringComparison.Ordinal) == true &&
                    line.Contains("\"responseType\":\"SystemBusy\"", StringComparison.Ordinal))
                {
                    break;
                }

                if (line is null)
                {
                    await Task.Delay(10, waitCts.Token);
                }
            }

            // Scan 2 must retain only its initial points until the skip-ahead check.
            _ = instrument.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
        }
        finally
        {
            scan1Barrier.Release();
        }

        // W5 reads 1..5 initial points, probes ScanPassiveRead(buffered + 10) mid-scan (MoreData, 0 pts),
        // then cancels Scan 2 cleanly (cancelling any barrier wait without deadlock).
        var result = await runTask;

        Assert.Equal(ProbeOverallOutcome.Passed, result.OverallOutcome);
        var w5 = Assert.Single(result.Summary.Windows);
        Assert.Equal(ProbeWindowVerdict.Passed, w5.Verdict);
        Assert.NotNull(w5.W5Metrics);

        var m = w5.W5Metrics;
        Assert.Equal(21, m.ExpectedPointCount);
        Assert.Equal(21, m.ObservedPointCount);
        Assert.True(m.IsContiguousFromZero);
        Assert.NotNull(m.SkipAheadRequestedIndex);
        Assert.InRange(m.SkipAheadRequestedIndex.Value, 11u, 15u);
        Assert.Equal(PhoenixResponseType.MoreData, m.SkipAheadResponse);
        Assert.Equal(0, m.SkipAheadReturnedPointCount);
        Assert.Equal(PhoenixSystemState.Idle, m.PostScanState);
        Assert.True(m.LogoutSucceeded);
        Assert.Null(instrument.State.GetActiveController());
    }

    [Theory]
    [InlineData(0.5f, 0, 0, "WavelengthNm")]
    [InlineData(0f, 150, 0, "SampleAdc")]
    [InlineData(0f, 0, -85, "ReferenceAdc")]
    public async Task W5_ConflictingValueOnRepeatRead_IsolatesAcquisitionAndPreservesOriginalValue(
        float wavelengthDeltaNm,
        int sampleAdcDelta,
        int referenceAdcDelta,
        string expectedConflictingField)
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = false,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        instrument.Faults.InjectPassiveReadValueMutation(new PassiveReadValueMutationRule(
            TargetStartIndex: 0,
            ReadOrdinal: 2,
            PointOffsetInBatch: 0,
            WavelengthDeltaNm: wavelengthDeltaNm,
            SampleAdcDelta: sampleAdcDelta,
            ReferenceAdcDelta: referenceAdcDelta,
            RemainingCount: 1));

        var options = new S0ProbeOptions
        {
            Host = "127.0.0.1",
            Port = instrument.Endpoint!.Port,
            TargetType = ProbeTargetType.Simulator,
            OperatorName = "w5-conflict-tester",
            StartWavelengthNm = 520f,
            EndWavelengthNm = 500f,
            IntervalNm = 1f,
            ScanSpeed = PhoenixScanSpeed.Speed2880,
            CommandTimeout = TimeSpan.FromSeconds(5),
            ScanTimeout = TimeSpan.FromSeconds(30),
            Windows = ["W5"],
            OutputDirectory = _tempDir,
        };

        var runner = new S0ProbeRunner();
        var result = await runner.RunAsync(options);

        Assert.Equal(ProbeOverallOutcome.Failed, result.OverallOutcome);

        var w5 = Assert.Single(result.Summary.Windows);
        Assert.Equal("W5", w5.WindowId);
        Assert.Equal(ProbeWindowVerdict.Failed, w5.Verdict);
        Assert.NotNull(w5.FailureReason);
        Assert.Contains("integrity conflict", w5.FailureReason, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(w5.W5Metrics);

        var m = w5.W5Metrics;
        Assert.True(m.IntegrityConflictDetected);
        Assert.True(m.AcquisitionIsolated);
        Assert.NotNull(m.IntegrityConflict);
        Assert.Equal(0u, m.IntegrityConflict.PointIndex);
        Assert.True(m.IntegrityConflict.OriginalValuePreserved);
        Assert.Contains(expectedConflictingField, m.IntegrityConflict.ConflictingFields);
        Assert.Equal(m.IntegrityConflict.ExistingWavelengthNm + wavelengthDeltaNm, m.IntegrityConflict.IncomingWavelengthNm);
        Assert.Equal(m.IntegrityConflict.ExistingSampleAdc + sampleAdcDelta, m.IntegrityConflict.IncomingSampleAdc);
        Assert.Equal(m.IntegrityConflict.ExistingReferenceAdc + referenceAdcDelta, m.IntegrityConflict.IncomingReferenceAdc);

        // Must have cancelled active scan and released controller cleanly
        Assert.True(m.LogoutSucceeded);
        Assert.Null(instrument.State.GetActiveController());

        var markdown = await File.ReadAllTextAsync(result.SummaryMarkdownPath);
        Assert.Contains(expectedConflictingField, markdown, StringComparison.Ordinal);
        Assert.Contains("Integrity Conflict", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cli_ExecutesW5StandaloneAndCombinedW1W5_ReturnsZero()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = false,
            MoreDataCompletionDelay = TimeSpan.Zero,
        });
        instrument.Start();

        // 1. Standalone W5
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await Program.RunAsync(
                [
                    "--endpoint", $"127.0.0.1:{instrument.Endpoint!.Port}",
                    "--target", "simulator",
                    "--operator", "cli-w5-tester",
                    "--start-nm", "515",
                    "--end-nm", "500",
                    "--interval-nm", "1",
                    "--scan-speed", "2880",
                    "--windows", "W5",
                    "--output-dir", _tempDir,
                ],
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, stderr.ToString());
        }

        // 2. Combined W1,W5
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await Program.RunAsync(
                [
                    "--endpoint", $"127.0.0.1:{instrument.Endpoint!.Port}",
                    "--target", "simulator",
                    "--operator", "cli-w1-w5-tester",
                    "--start-nm", "515",
                    "--end-nm", "500",
                    "--interval-nm", "1",
                    "--scan-speed", "2880",
                    "--windows", "W1,W5",
                    "--output-dir", _tempDir,
                ],
                stdout,
                stderr,
                CancellationToken.None);

            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, stderr.ToString());
        }
    }
}
