using System.Net.Sockets;
using FlowPilot.HostRuntime;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowPilot.Tests.Host;

public sealed class HostRuntimeLockTests : IDisposable
{
    private readonly string _tempDir;

    public HostRuntimeLockTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-lock-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup in tests.
        }
    }

    [Fact]
    public void ServerLockNameIsFixedAndDeviceHostLockNameNormalizesCanonicalPath()
    {
        Assert.Equal("flowpilot-server", SingleInstanceLockIdentity.ServerLockName);

        var pathA = Path.Combine(_tempDir, "journal", "device.db");
        var pathB = Path.Combine(_tempDir, "journal", ".", "sub", "..", "device.db");

        var lockNameA = SingleInstanceLockIdentity.ComputeDeviceHostLockName(pathA);
        var lockNameB = SingleInstanceLockIdentity.ComputeDeviceHostLockName(pathB);

        Assert.StartsWith("flowpilot-devicehost-v1-", lockNameA, StringComparison.Ordinal);
        Assert.Equal("flowpilot-devicehost-v1-".Length + 16, lockNameA.Length);
        Assert.Equal(lockNameA, lockNameB);

        var otherPath = Path.Combine(_tempDir, "journal", "other.db");
        Assert.NotEqual(lockNameA, SingleInstanceLockIdentity.ComputeDeviceHostLockName(otherPath));
    }

    [Fact]
    public void LinuxLockRejectsContentionAndNeverUnlinksLockFileOnDispose()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var options = new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = _tempDir,
        };

        string lockFilePath;
        using (var first = SingleInstanceLockFactory.Acquire(options, NullLogger.Instance))
        {
            Assert.NotNull(first.LockFilePath);
            lockFilePath = first.LockFilePath!;
            Assert.True(File.Exists(lockFilePath));
            Assert.True(first.VerifyIntegrity().IsValid);

            Assert.Throws<SingleInstanceLockException>(() =>
                SingleInstanceLockFactory.Acquire(options, NullLogger.Instance));
        }

        // Lock file MUST NOT be unlinked on release (ADR-0003).
        Assert.True(File.Exists(lockFilePath));

        using var reacquired = SingleInstanceLockFactory.Acquire(options, NullLogger.Instance);
        Assert.True(reacquired.VerifyIntegrity().IsValid);
    }

    [Fact]
    public async Task ExternalLockFileDeletionTripsIrreversibleLatchThatCannotBeCleared()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var options = new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = _tempDir,
            WatchdogInterval = TimeSpan.FromMilliseconds(25),
        };

        using var heldLock = SingleInstanceLockFactory.Acquire(options, NullLogger.Instance);
        var gate = new RuntimeGateState();
        gate.MarkStartupReconciled(requiresOperatorConfirmation: false);
        Assert.True(gate.CanAcceptNewWork);

        using var watchdog = new SingleInstanceLockWatchdog(heldLock, gate, options, NullLogger<SingleInstanceLockWatchdog>.Instance);
        await watchdog.StartAsync(CancellationToken.None);

        try
        {
            File.Delete(heldLock.LockFilePath!);

            await WaitUntilAsync(() => gate.IsExclusivityLost, TimeSpan.FromSeconds(2));

            Assert.True(gate.IsExclusivityLost);
            Assert.False(gate.CanAcceptNewWork);

            // Neither communication recovery nor operator confirmation may clear exclusivity loss.
            gate.NotifyCommunicationRecovered();
            var confirmed = gate.ApplyOperatorConfirmation("operator-a", "attempting recovery after lock loss");
            Assert.False(confirmed);
            Assert.True(gate.IsExclusivityLost);
            Assert.False(gate.CanAcceptNewWork);
        }
        finally
        {
            await watchdog.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void ExternalLockFileReplacementDetectsInodeMismatchAndTripsLatch()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var options = new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = _tempDir,
        };

        using var heldLock = SingleInstanceLockFactory.Acquire(options, NullLogger.Instance);
        var gate = new RuntimeGateState();
        gate.MarkStartupReconciled(requiresOperatorConfirmation: false);

        // Delete and recreate a different file at the same path (different inode).
        var lockPath = heldLock.LockFilePath!;
        File.Delete(lockPath);
        File.WriteAllText(lockPath, "impostor");

        var check = heldLock.VerifyIntegrity();
        Assert.False(check.IsValid);

        using var watchdog = new SingleInstanceLockWatchdog(heldLock, gate, options, NullLogger<SingleInstanceLockWatchdog>.Instance);
        watchdog.CheckNow();

        Assert.True(gate.IsExclusivityLost);
        Assert.False(gate.CanAcceptNewWork);
    }

    [Fact]
    public void CommunicationGateCanBeClearedAfterRecoveryAndOperatorConfirmationWhenExclusivityIntact()
    {
        var gate = new RuntimeGateState();
        gate.MarkStartupReconciled(requiresOperatorConfirmation: false);
        Assert.True(gate.CanAcceptNewWork);

        gate.TripCommunicationGate("gRPC control stream disconnected");
        Assert.False(gate.CanAcceptNewWork);
        Assert.False(gate.IsExclusivityLost);

        // Cannot confirm before communication recovers.
        Assert.False(gate.ApplyOperatorConfirmation("operator-a", "too early"));
        Assert.False(gate.CanAcceptNewWork);

        gate.NotifyCommunicationRecovered();
        // Still blocked until operator confirms.
        Assert.False(gate.CanAcceptNewWork);

        Assert.True(gate.ApplyOperatorConfirmation("operator-a", "reconciled and verified safe"));
        Assert.True(gate.CanAcceptNewWork);
    }

    [Fact]
    public void UdsSocketCleanerRemovesStaleSocketOnlyForServerLockAndRefusesRegularFiles()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var serverLockOptions = new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = _tempDir,
        };
        using var serverLock = SingleInstanceLockFactory.Acquire(serverLockOptions, NullLogger.Instance);

        var hostLockOptions = new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(Path.Combine(_tempDir, "journal.db")),
            LockDirectory = _tempDir,
        };
        using var hostLock = SingleInstanceLockFactory.Acquire(hostLockOptions, NullLogger.Instance);

        // Create a real Unix domain socket file on disk (keep listener alive so .NET Socket.Dispose doesn't unlink it prematurely).
        var socketPath = Path.Combine(_tempDir, "server.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(socketPath));

        Assert.True(Path.Exists(socketPath));

        // DeviceHost lock MUST NOT clean up Server's UDS socket.
        Assert.Throws<InvalidOperationException>(() =>
            UdsSocketCleaner.CleanupStaleSocket(hostLock, socketPath));
        Assert.True(Path.Exists(socketPath));

        // Server lock cleans up actual socket file.
        var result = UdsSocketCleaner.CleanupStaleSocket(serverLock, socketPath);
        Assert.Equal(UdsCleanupResult.RemovedStaleSocket, result);
        Assert.False(Path.Exists(socketPath));

        // Missing socket returns NotPresent.
        Assert.Equal(UdsCleanupResult.NotPresent, UdsSocketCleaner.CleanupStaleSocket(serverLock, socketPath));

        // Regular file MUST NOT be deleted.
        var regularFile = Path.Combine(_tempDir, "not-a-socket.txt");
        File.WriteAllText(regularFile, "keep-me");
        Assert.Throws<InvalidOperationException>(() =>
            UdsSocketCleaner.CleanupStaleSocket(serverLock, regularFile));
        Assert.True(File.Exists(regularFile));
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (!predicate() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(15);
        }
    }
}
