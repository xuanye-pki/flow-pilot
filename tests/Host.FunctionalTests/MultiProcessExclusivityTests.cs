using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using FlowPilot.HostRuntime;

namespace FlowPilot.Tests.Host;

public sealed class MultiProcessExclusivityTests : IDisposable
{
    private readonly string _tempDir;
    private readonly List<Process> _startedProcesses = [];

    public MultiProcessExclusivityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-mp-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        foreach (var proc in _startedProcesses)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
            finally
            {
                proc.Dispose();
            }
        }

        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public async Task SecondServerProcessExitsNonZeroEvenWithDifferentDatabasePortAndWorkingDirectory()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var lockDir = Path.Combine(_tempDir, "locks");
        var workDir1 = Path.Combine(_tempDir, "wd1");
        var workDir2 = Path.Combine(_tempDir, "wd2");
        Directory.CreateDirectory(workDir1);
        Directory.CreateDirectory(workDir2);

        int port1 = GetAvailableLoopbackPort();
        int port2 = GetAvailableLoopbackPort();

        var server1 = StartDotNetApp(
            GetServerDllPath(),
            workDir1,
            new Dictionary<string, string?>
            {
                ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port1}",
                ["FlowPilot__Runtime__LockDirectory"] = lockDir,
                ["FlowPilot__DeviceHost__Transport"] = "tcp",
            });

        await WaitForHealthLiveAsync(port1, server1, TimeSpan.FromSeconds(10));

        // Second server uses a different port, working directory, and even a different (unreachable) DB config;
        // it must fail-fast on the single-instance lock BEFORE touching DB or listening.
        var server2 = StartDotNetApp(
            GetServerDllPath(),
            workDir2,
            new Dictionary<string, string?>
            {
                ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port2}",
                ["FlowPilot__Runtime__LockDirectory"] = lockDir,
                ["ConnectionStrings__FlowPilot"] = "Host=127.0.0.1;Port=1;Database=different_db",
                ["FlowPilot__DeviceHost__Transport"] = "tcp",
            });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await server2.WaitForExitAsync(cts.Token);
        var stderr = await server2.StandardError.ReadToEndAsync(cts.Token);

        Assert.NotEqual(0, server2.ExitCode);
        Assert.Contains("flowpilot-server", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SecondDeviceHostProcessWithSameJournalPathExitsNonZeroAcrossUdsAndTcpTransports()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var lockDir = Path.Combine(_tempDir, "locks");
        var journalDir = Path.Combine(_tempDir, "journal");
        Directory.CreateDirectory(journalDir);

        var journalPathA = Path.Combine(journalDir, "device.db");
        var journalPathB = Path.Combine(journalDir, ".", "device.db");

        var host1 = StartDotNetApp(
            GetDeviceHostDllPath(),
            _tempDir,
            new Dictionary<string, string?>
            {
                ["FlowPilot__Runtime__LockDirectory"] = lockDir,
                ["FlowPilot__DeviceHost__JournalPath"] = journalPathA,
                ["FlowPilot__DeviceHost__Transport"] = "uds",
            });

        await WaitForStdoutContainsAsync(host1, "FlowPilot.DeviceHost started", TimeSpan.FromSeconds(10));

        var host2 = StartDotNetApp(
            GetDeviceHostDllPath(),
            _tempDir,
            new Dictionary<string, string?>
            {
                ["FlowPilot__Runtime__LockDirectory"] = lockDir,
                ["FlowPilot__DeviceHost__JournalPath"] = journalPathB,
                ["FlowPilot__DeviceHost__Transport"] = "tcp",
            });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await host2.WaitForExitAsync(cts.Token);
        var stderr = await host2.StandardError.ReadToEndAsync(cts.Token);

        Assert.NotEqual(0, host2.ExitCode);
        Assert.Contains("flowpilot-devicehost-v1-", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SigkillServerAllowsNewServerToReacquireLockAndCleanStaleUdsSocketWhileDeviceHostNeverUnlinksIt()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var lockDir = Path.Combine(_tempDir, "locks");
        var udsPath = Path.Combine(_tempDir, "run", "server.sock");
        var journalPath = Path.Combine(_tempDir, "journal", "device.db");
        int port1 = GetAvailableLoopbackPort();
        int port2 = GetAvailableLoopbackPort();

        var server1 = StartDotNetApp(
            GetServerDllPath(),
            _tempDir,
            new Dictionary<string, string?>
            {
                ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port1}",
                ["FlowPilot__Runtime__LockDirectory"] = lockDir,
                ["FlowPilot__DeviceHost__Transport"] = "uds",
                ["FlowPilot__DeviceHost__UdsSocketPath"] = udsPath,
            });

        await WaitForHealthLiveAsync(port1, server1, TimeSpan.FromSeconds(10));
        Assert.True(Path.Exists(udsPath));

        // SIGKILL leaves the Unix domain socket file behind on disk while releasing kernel flock.
        server1.Kill(entireProcessTree: true);
        using (var killCts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            await server1.WaitForExitAsync(killCts.Token);
        }

        Assert.True(Path.Exists(udsPath));

        // DeviceHost started with the same UDS path must NEVER delete Server's stale UDS socket file.
        var deviceHost = StartDotNetApp(
            GetDeviceHostDllPath(),
            _tempDir,
            new Dictionary<string, string?>
            {
                ["FlowPilot__Runtime__LockDirectory"] = lockDir,
                ["FlowPilot__DeviceHost__JournalPath"] = journalPath,
                ["FlowPilot__DeviceHost__Transport"] = "uds",
                ["FlowPilot__DeviceHost__UdsSocketPath"] = udsPath,
            });

        await WaitForStdoutContainsAsync(deviceHost, "FlowPilot.DeviceHost started", TimeSpan.FromSeconds(10));
        Assert.True(Path.Exists(udsPath));

        // New Server re-acquires the lock, verifies the stale file is S_IFSOCK, safely removes it, and re-binds.
        var server2 = StartDotNetApp(
            GetServerDllPath(),
            _tempDir,
            new Dictionary<string, string?>
            {
                ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port2}",
                ["FlowPilot__Runtime__LockDirectory"] = lockDir,
                ["FlowPilot__DeviceHost__Transport"] = "uds",
                ["FlowPilot__DeviceHost__UdsSocketPath"] = udsPath,
            });

        await WaitForHealthLiveAsync(port2, server2, TimeSpan.FromSeconds(10));
        Assert.True(Path.Exists(udsPath));
    }

    [Fact]
    public async Task DeletingLockFileOfRunningServerTripsIrreversibleLatchObservableOverHttp()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var lockDir = Path.Combine(_tempDir, "locks");
        int port = GetAvailableLoopbackPort();

        var server = StartDotNetApp(
            GetServerDllPath(),
            _tempDir,
            new Dictionary<string, string?>
            {
                ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}",
                ["FlowPilot__Runtime__LockDirectory"] = lockDir,
                ["FlowPilot__Runtime__WatchdogIntervalMs"] = "30",
            });

        await WaitForHealthLiveAsync(port, server, TimeSpan.FromSeconds(10));

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        var initialGate = await http.GetFromJsonAsync<RuntimeGateSnapshot>("/health/gate");
        Assert.NotNull(initialGate);
        Assert.True(initialGate!.CanAcceptNewWork);
        Assert.False(initialGate.IsExclusivityLost);

        var lockFilePath = Path.Combine(lockDir, $"{SingleInstanceLockIdentity.ServerLockName}.lock");
        Assert.True(File.Exists(lockFilePath));
        File.Delete(lockFilePath);

        RuntimeGateSnapshot? latchedGate = null;
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            latchedGate = await http.GetFromJsonAsync<RuntimeGateSnapshot>("/health/gate");
            if (latchedGate is { IsExclusivityLost: true })
            {
                break;
            }

            await Task.Delay(30);
        }

        Assert.NotNull(latchedGate);
        Assert.True(latchedGate!.IsExclusivityLost);
        Assert.False(latchedGate.CanAcceptNewWork);
    }

    private Process StartDotNetApp(string dllPath, string workingDirectory, IDictionary<string, string?> envVars)
    {
        var psi = new ProcessStartInfo("dotnet", $"\"{dllPath}\"")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var (key, value) in envVars)
        {
            if (value is null)
            {
                psi.Environment.Remove(key);
            }
            else
            {
                psi.Environment[key] = value;
            }
        }

        var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{dllPath}'.");
        _startedProcesses.Add(process);
        return process;
    }

    private static string GetServerDllPath() =>
        ResolveHostAssemblyPath("FlowPilot.Server");

    private static string GetDeviceHostDllPath() =>
        ResolveHostAssemblyPath("FlowPilot.DeviceHost");

    private static string ResolveHostAssemblyPath(string hostProjectName)
    {
        // AppContext.BaseDirectory is .../tests/Host.FunctionalTests/bin/<Configuration>/net10.0/
        var tfmDir = new DirectoryInfo(AppContext.BaseDirectory);
        var configDir = tfmDir.Parent ?? throw new InvalidOperationException("Cannot determine build configuration directory.");
        var binDir = configDir.Parent ?? throw new InvalidOperationException("Cannot determine bin directory.");
        var testProjectDir = binDir.Parent ?? throw new InvalidOperationException("Cannot determine test project directory.");
        var testsDir = testProjectDir.Parent ?? throw new InvalidOperationException("Cannot determine tests directory.");
        var repoRoot = testsDir.Parent ?? throw new InvalidOperationException("Cannot determine repository root.");

        var dllPath = Path.Combine(
            repoRoot.FullName,
            "src",
            "Hosts",
            hostProjectName,
            "bin",
            configDir.Name,
            tfmDir.Name,
            $"{hostProjectName}.dll");

        if (!File.Exists(dllPath))
        {
            throw new FileNotFoundException($"Built host assembly not found at '{dllPath}'.", dllPath);
        }

        return dllPath;
    }

    private static int GetAvailableLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitForHealthLiveAsync(int port, Process process, TimeSpan timeout)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTimeOffset.UtcNow + timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                var stderr = await process.StandardError.ReadToEndAsync();
                var stdout = await process.StandardOutput.ReadToEndAsync();
                throw new InvalidOperationException(
                    $"Server exited unexpectedly with code {process.ExitCode}.\nSTDOUT: {stdout}\nSTDERR: {stderr}");
            }

            try
            {
                using var response = await client.GetAsync($"http://127.0.0.1:{port}/health/live");
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // Still starting up.
            }
            catch (TaskCanceledException)
            {
                // Still starting up.
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Server on port {port} did not become healthy within {timeout}.");
    }

    private static async Task WaitForStdoutContainsAsync(Process process, string expectedText, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var collected = new List<string>();

        while (!cts.IsCancellationRequested)
        {
            var line = await process.StandardOutput.ReadLineAsync(cts.Token);
            if (line is null)
            {
                var stderr = await process.StandardError.ReadToEndAsync();
                throw new InvalidOperationException(
                    $"Process exited before outputting '{expectedText}' (exitCode={(process.HasExited ? process.ExitCode : -1)}).\nSTDOUT: {string.Join('\n', collected)}\nSTDERR: {stderr}");
            }

            collected.Add(line);
            if (line.Contains(expectedText, StringComparison.Ordinal))
            {
                return;
            }
        }

        throw new TimeoutException($"Timed out waiting for stdout '{expectedText}'.");
    }
}
