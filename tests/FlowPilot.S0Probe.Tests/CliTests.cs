using System.Net;
using System.Net.Sockets;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.S0Probe.Cli;
using FlowPilot.S0Probe.Runner;
using FlowPilot.S0Probe.Runner.Windows;

namespace FlowPilot.S0Probe.Tests;

public sealed class CliTests : IDisposable
{
    private readonly string _tempDir;

    public CliTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"flowpilot-s0-cli-{Guid.NewGuid():N}");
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
    public async Task Cli_ExecutesW1AgainstSimulatorAndReturnsZero()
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

        var exitCode = await Program.RunAsync(
            [
                "--endpoint", $"127.0.0.1:{instrument.Endpoint!.Port}",
                "--target", "simulator",
                "--operator", "cli-tester",
                "--start-nm", "550",
                "--end-nm", "500",
                "--interval-nm", "2",
                "--scan-speed", "960",
                "--timeout-ms", "4000",
                "--windows", "W1",
                "--output-dir", _tempDir,
            ],
            stdout,
            stderr,
            CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.Contains("Passed", stdout.ToString(), StringComparison.Ordinal);

        var runDirs = Directory.GetDirectories(_tempDir);
        var runDir = Assert.Single(runDirs);
        Assert.True(File.Exists(Path.Combine(runDir, "frames.jsonl")));
        Assert.True(File.Exists(Path.Combine(runDir, "summary.json")));
        Assert.True(File.Exists(Path.Combine(runDir, "summary.md")));
    }

    [Theory]
    [InlineData("--unknown-flag")]
    [InlineData("--windows", "W99")]
    [InlineData("--port", "99999")]
    [InlineData("--target", "invalid-target")]
    public async Task Cli_InvalidArguments_ReturnsExitCode2(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await Program.RunAsync(args, stdout, stderr, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.False(string.IsNullOrWhiteSpace(stderr.ToString()));
    }

    [Fact]
    public async Task Cli_TransportFailure_FlushesArtifactsAndReturnsExitCode1()
    {
        // Reserve and immediately release a port so connection is refused quickly.
        int unusedPort;
        using (var probeListener = new TcpListener(IPAddress.Loopback, 0))
        {
            probeListener.Start();
            unusedPort = ((IPEndPoint)probeListener.LocalEndpoint).Port;
        }

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await Program.RunAsync(
            [
                "--host", "127.0.0.1",
                "--port", unusedPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--target", "simulator",
                "--timeout-ms", "1000",
                "--output-dir", _tempDir,
            ],
            stdout,
            stderr,
            CancellationToken.None);

        Assert.Equal(1, exitCode);

        var runDir = Assert.Single(Directory.GetDirectories(_tempDir));
        Assert.True(File.Exists(Path.Combine(runDir, "frames.jsonl")));
        Assert.True(File.Exists(Path.Combine(runDir, "summary.json")));
        Assert.True(File.Exists(Path.Combine(runDir, "summary.md")));
    }

    [Fact]
    public async Task Cli_CancelledMidRun_FlushesArtifactsAndReturnsExitCode130()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = true,
        });
        instrument.Start();

        var barrier = instrument.Faults.ArmPassiveScanBarrier(10);
        using var cts = new CancellationTokenSource();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var runTask = Program.RunAsync(
            [
                "--host", "127.0.0.1",
                "--port", instrument.Endpoint!.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--target", "simulator",
                "--start-nm", "600",
                "--end-nm", "500",
                "--interval-nm", "1",
                "--output-dir", _tempDir,
            ],
            stdout,
            stderr,
            cts.Token);

        using var waitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await barrier.WaitUntilReachedAsync(waitTimeout.Token);
        cts.Cancel();
        barrier.Release();

        var exitCode = await runTask;

        Assert.Equal(130, exitCode);
        var runDir = Assert.Single(Directory.GetDirectories(_tempDir));
        Assert.True(File.Exists(Path.Combine(runDir, "frames.jsonl")));
        Assert.True(File.Exists(Path.Combine(runDir, "summary.json")));
        Assert.True(File.Exists(Path.Combine(runDir, "summary.md")));
    }

    [Fact]
    public async Task Cli_ExecutesAllWindowsW1ThroughW5InSequenceAndReturnsZero()
    {
        await using var instrument = new PhoenixVirtualInstrument(new PhoenixInstrumentOptions
        {
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = false,
        });
        instrument.Start();
        // Let the short W3b scan finish before its start reply while keeping the longer scans active.
        instrument.Faults.InjectFrameInterference(PhoenixCommandIds.ScanPassive,
            new FrameInterferenceRule(ResponseDelay: TimeSpan.FromMilliseconds(200), RemainingCount: int.MaxValue));

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await Program.RunAsync(
            [
                "--endpoint", $"127.0.0.1:{instrument.Endpoint!.Port}",
                "--target", "simulator",
                "--operator", "cli-all-windows",
                "--start-nm", "540",
                "--end-nm", "500",
                "--interval-nm", "1",
                "--scan-speed", "2880",
                "--w3b-start-nm", "501",
                "--w3b-end-nm", "500.5",
                "--w3b-interval-nm", "0.1",
                "--timeout-ms", "4000",
                "--reconnect-delay-ms", "50",
                "--windows", "W1,W2,W3,W4,W5",
                "--output-dir", _tempDir,
            ],
            stdout,
            stderr,
            CancellationToken.None);

        var runDir = Assert.Single(Directory.GetDirectories(_tempDir));
        var summaryMd = await File.ReadAllTextAsync(Path.Combine(runDir, "summary.md"));
        Assert.True(exitCode == 0, $"Expected exitCode 0 but got {exitCode}.\nSummary:\n{summaryMd}");
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.Contains("Passed", stdout.ToString(), StringComparison.Ordinal);

        Assert.Contains("### W1 — **Passed**", summaryMd, StringComparison.Ordinal);
        Assert.Contains("### W2 — **Passed**", summaryMd, StringComparison.Ordinal);
        Assert.Contains("### W3 — **Passed**", summaryMd, StringComparison.Ordinal);
        Assert.Contains("### W4 — **Passed**", summaryMd, StringComparison.Ordinal);
        Assert.Contains("### W5 — **Passed**", summaryMd, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cli_RejectsNonPositiveWavelengthTolerance()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await Program.RunAsync(
            ["--wavelength-tolerance-nm", "0"],
            stdout,
            stderr,
            CancellationToken.None);

        Assert.Equal(Program.ExitInvalidArguments, exitCode);
        Assert.Contains("WavelengthResidualToleranceNm", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void WavelengthGridValidator_DefaultsToleranceByTargetTypeAndRespectsOverride()
    {
        var simOptions = new S0ProbeOptions { TargetType = ProbeTargetType.Simulator };
        var realOptions = new S0ProbeOptions { TargetType = ProbeTargetType.RealHardware };
        var customOptions = new S0ProbeOptions { TargetType = ProbeTargetType.RealHardware, WavelengthResidualToleranceNm = 0.02 };

        Assert.Equal(WavelengthGridValidator.SimulatorResidualToleranceNm, WavelengthGridValidator.GetResidualToleranceNm(simOptions));
        Assert.Equal(WavelengthGridValidator.RealHardwareResidualToleranceNm, WavelengthGridValidator.GetResidualToleranceNm(realOptions));
        Assert.Equal(0.02, WavelengthGridValidator.GetResidualToleranceNm(customOptions));

        var grid = WavelengthGridSpec.FromRange(600f, 598f, 1f);
        var realLikePoints = new Dictionary<uint, WavelengthPoint>
        {
            [0] = new(600.0115f, 1000, 1000),
            [1] = new(599.0080f, 1000, 1000),
            [2] = new(597.9940f, 1000, 1000),
        };

        Assert.False(WavelengthGridValidator.IsFullSpectrumComplete(grid, realLikePoints, WavelengthGridValidator.SimulatorResidualToleranceNm));
        Assert.True(WavelengthGridValidator.IsFullSpectrumComplete(grid, realLikePoints, WavelengthGridValidator.RealHardwareResidualToleranceNm));
    }

    [Fact]
    [Trait("PlatformSensitive", "true")]
    public async Task Cli_ExecutesAllWindows_AgainstLambda35PeakRealHardwareProfile_AndPasses()
    {
        var options = new PhoenixInstrumentOptions
        {
            BindAddress = IPAddress.Loopback,
            Port = 0,
            InitialPowerOnCalibrated = true,
            IgnoreScanSpeed = false,
        }.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);

        await using var instrument = new PhoenixVirtualInstrument(options);
        instrument.Start();
        instrument.Faults.InjectFrameInterference(PhoenixCommandIds.ScanPassive,
            new FrameInterferenceRule(ResponseDelay: TimeSpan.FromMilliseconds(200), RemainingCount: int.MaxValue));

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await Program.RunAsync(
            [
                "--endpoint", $"127.0.0.1:{instrument.Endpoint!.Port}",
                "--target", "real",
                "--operator", "cli-lambda35-profile",
                "--start-nm", "540",
                "--end-nm", "500",
                "--interval-nm", "1",
                "--scan-speed", "2880",
                "--w3b-start-nm", "501",
                "--w3b-end-nm", "500.5",
                "--w3b-interval-nm", "0.1",
                "--timeout-ms", "4000",
                "--reconnect-delay-ms", "50",
                "--windows", "W1,W2,W3,W4,W5",
                "--output-dir", _tempDir,
            ],
            stdout,
            stderr,
            CancellationToken.None);

        var runDir = Assert.Single(Directory.GetDirectories(_tempDir));
        var summaryMd = await File.ReadAllTextAsync(Path.Combine(runDir, "summary.md"));
        Assert.True(exitCode == 0, $"Expected exitCode 0 but got {exitCode}.\nSummary:\n{summaryMd}");
        Assert.Equal(string.Empty, stderr.ToString());

        Assert.Contains("### W1 — **Passed**", summaryMd, StringComparison.Ordinal);
        Assert.Contains("### W2 — **Passed**", summaryMd, StringComparison.Ordinal);
        Assert.Contains("Physical Exclusivity Conclusion | **Enforced**", summaryMd, StringComparison.Ordinal);
        Assert.Contains("0xF0/0xF1", summaryMd, StringComparison.Ordinal);
        Assert.Contains("### W3 — **Passed**", summaryMd, StringComparison.Ordinal);
        Assert.Contains("ClearedWithCommandNotExecuted", summaryMd, StringComparison.Ordinal);
        Assert.Contains("### W4 — **Passed**", summaryMd, StringComparison.Ordinal);
        Assert.Contains("BranchABufferCleared", summaryMd, StringComparison.Ordinal);
        Assert.Contains("empty MoreData(0 points)", summaryMd, StringComparison.Ordinal);
        Assert.Contains("### W5 — **Passed**", summaryMd, StringComparison.Ordinal);
    }
}
