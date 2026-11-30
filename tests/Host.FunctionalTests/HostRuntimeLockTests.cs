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

            Assert.Throws<SingleInstanceLockException>(() =>
                SingleInstanceLockFactory.Acquire(options, NullLogger.Instance));
        }

        // Lock file MUST NOT be unlinked on release (ADR-0003).
        Assert.True(File.Exists(lockFilePath));

        using var reacquired = SingleInstanceLockFactory.Acquire(options, NullLogger.Instance);
        Assert.False(reacquired.RecoveredFromAbandonedLock);
    }

    [Fact]
    public void WindowsLockRejectsContentionAndDetectsAbandonedMutexTakeover()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var options = new SingleInstanceLockOptions
        {
            LockName = $"flowpilot-test-abandoned-{Guid.NewGuid():N}",
            LockDirectory = _tempDir,
        };

        // Acquire on a background thread and exit without releasing/disposing to simulate process termination.
        Exception? threadError = null;
        var worker = new Thread(() =>
        {
            try
            {
                _ = SingleInstanceLockFactory.Acquire(options, NullLogger.Instance);
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
        });
        worker.Start();
        worker.Join();
        Assert.Null(threadError);

        using var recovered = SingleInstanceLockFactory.Acquire(options, NullLogger.Instance);
        Assert.True(recovered.RecoveredFromAbandonedLock);

        // While held by current thread/process, a separate thread must fail-fast with SingleInstanceLockException.
        Exception? contentionEx = null;
        var contender = new Thread(() =>
        {
            try
            {
                using var _ = SingleInstanceLockFactory.Acquire(options, NullLogger.Instance);
            }
            catch (Exception ex)
            {
                contentionEx = ex;
            }
        });
        contender.Start();
        contender.Join();
        Assert.IsType<SingleInstanceLockException>(contentionEx);
    }

    [Fact]
    public void TransportRecoveryDoesNotCreateOrClearAnOperatorConfirmationRequirement()
    {
        var gate = new RuntimeGateState();
        gate.MarkStartupReconciled(requiresOperatorConfirmation: false);
        gate.TripCommunicationGate("Transport disconnected", requiresOperatorConfirmation: false);
        Assert.False(gate.CanAcceptNewWork);
        Assert.False(gate.RequiresOperatorConfirmation);
        gate.NotifyCommunicationRecovered();
        Assert.True(gate.CanAcceptNewWork);
        Assert.Null(gate.GetSnapshot().LastConfirmedBy);

        gate.MarkStartupReconciled(requiresOperatorConfirmation: true);
        gate.TripCommunicationGate("Transport disconnected again", requiresOperatorConfirmation: false);
        gate.NotifyCommunicationRecovered();
        Assert.True(gate.RequiresOperatorConfirmation);
        Assert.False(gate.CanAcceptNewWork);
    }

    [Fact]
    public void CommunicationGateCanBeClearedAfterRecoveryAndOperatorConfirmation()
    {
        var gate = new RuntimeGateState();
        gate.MarkStartupReconciled(requiresOperatorConfirmation: false);
        Assert.True(gate.CanAcceptNewWork);

        gate.TripCommunicationGate("gRPC control stream disconnected");
        Assert.False(gate.CanAcceptNewWork);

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

}
