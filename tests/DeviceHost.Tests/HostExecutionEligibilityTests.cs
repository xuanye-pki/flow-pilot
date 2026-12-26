using System.Text.Json;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.LocalAdmin;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Protocol.V1;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;

namespace FlowPilot.Tests.DeviceHost;

public sealed class HostExecutionEligibilityTests : IAsyncDisposable
{
    private readonly string _tempDir;
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<IDisposable> _disposables = [];

    public HostExecutionEligibilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-elig-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public async ValueTask DisposeAsync()
    {
        for (var i = _asyncDisposables.Count - 1; i >= 0; i--)
        {
            try { await _asyncDisposables[i].DisposeAsync(); } catch { }
        }

        for (var i = _disposables.Count - 1; i >= 0; i--)
        {
            try { _disposables[i].Dispose(); } catch { }
        }

        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch { }
    }

    private PhoenixVirtualInstrument StartSimulator(out SimulatorFaultController faults)
    {
        var opts = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "SIM-ELIG-001",
            Model = "GA",
        };
        opts.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        faults = new SimulatorFaultController();
        var sim = new PhoenixVirtualInstrument(opts, faults: faults);
        sim.Start();
        _asyncDisposables.Add(sim);
        return sim;
    }

    private ISingleInstanceLock AcquireLock(string dbPath)
    {
        var lockObj = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(dbPath),
            LockDirectory = Path.Combine(_tempDir, "locks"),
        });
        _disposables.Add(lockObj);
        return lockObj;
    }

    [Fact]
    public void DeriverMapsAllTwelveBlockingReasonsAndLinkStatesDeterministically()
    {
        var clean = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: false,
            InstrumentConnected: true,
            LinkState: InstrumentLinkState.Connected,
            InstrumentState: PhoenixSystemState.Idle,
            ActiveOperationId: null,
            HasUnsettledJournalCommands: false,
            PendingSpoolChunks: 0,
            HasBlockingSpoolBacklog: false,
            UnconfirmedUnknownOperationIds: [],
            RequiresRecoveryConfirmation: false,
            ServerGateConfirmed: true,
            StorageCapacity: new StorageCapacityCheckResult(true, 100_000_000, 32_000_000, 1000, 0, 0, null)));

        Assert.True(clean.CanExecuteNewScan);
        Assert.Equal(InstrumentLinkState.Connected, clean.InstrumentLinkState);
        Assert.Empty(clean.BlockingReasons);

        var allBlocked = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: true,
            InstrumentConnected: false,
            LinkState: InstrumentLinkState.ReconnectingFast,
            InstrumentState: PhoenixSystemState.Busy,
            ActiveOperationId: "op-busy-1",
            HasUnsettledJournalCommands: false,
            PendingSpoolChunks: 4,
            HasBlockingSpoolBacklog: true,
            UnconfirmedUnknownOperationIds: ["op-unk-1"],
            RequiresRecoveryConfirmation: true,
            ServerGateConfirmed: false,
            StorageCapacity: new StorageCapacityCheckResult(false, 1024, 33_554_432, 64, 0, 0, "disk low")));

        Assert.False(allBlocked.CanExecuteNewScan);
        Assert.Equal(InstrumentLinkState.ReconnectingFast, allBlocked.InstrumentLinkState);
        Assert.Contains(allBlocked.BlockingReasons, r => r.Code == HostBlockingReasonCode.ShuttingDown);
        Assert.Contains(allBlocked.BlockingReasons, r => r.Code == HostBlockingReasonCode.InstrumentReconnecting);
        Assert.Contains(allBlocked.BlockingReasons, r => r.Code == HostBlockingReasonCode.ActiveOperationInProgress);
        Assert.Contains(allBlocked.BlockingReasons, r => r.Code == HostBlockingReasonCode.PendingSpoolBacklog);
        Assert.Contains(allBlocked.BlockingReasons, r => r.Code == HostBlockingReasonCode.UnconfirmedUnknownOperation);
        Assert.Contains(allBlocked.BlockingReasons, r => r.Code == HostBlockingReasonCode.RecoveryConfirmationRequired);
        Assert.Contains(allBlocked.BlockingReasons, r => r.Code == HostBlockingReasonCode.InsufficientStorageSpace);

        var offline = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: false,
            InstrumentConnected: false,
            LinkState: InstrumentLinkState.OfflineRetrying,
            InstrumentState: PhoenixSystemState.Error,
            ActiveOperationId: null,
            HasUnsettledJournalCommands: false,
            PendingSpoolChunks: 0,
            HasBlockingSpoolBacklog: false,
            UnconfirmedUnknownOperationIds: [],
            RequiresRecoveryConfirmation: false,
            ServerGateConfirmed: true,
            StorageCapacity: null));
        Assert.Contains(offline.BlockingReasons, r => r.Code == HostBlockingReasonCode.InstrumentOffline);

        var timeoutHold = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: false,
            InstrumentConnected: true,
            LinkState: InstrumentLinkState.PollingTimeoutHold,
            InstrumentState: PhoenixSystemState.Idle,
            ActiveOperationId: null,
            HasUnsettledJournalCommands: false,
            PendingSpoolChunks: 0,
            HasBlockingSpoolBacklog: false,
            UnconfirmedUnknownOperationIds: [],
            RequiresRecoveryConfirmation: false,
            ServerGateConfirmed: true,
            StorageCapacity: null));
        Assert.Contains(timeoutHold.BlockingReasons, r => r.Code == HostBlockingReasonCode.InstrumentPollingTimeoutHold);

        var notIdle = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: false,
            InstrumentConnected: true,
            LinkState: InstrumentLinkState.Connected,
            InstrumentState: PhoenixSystemState.Error,
            ActiveOperationId: null,
            HasUnsettledJournalCommands: false,
            PendingSpoolChunks: 0,
            HasBlockingSpoolBacklog: false,
            UnconfirmedUnknownOperationIds: [],
            RequiresRecoveryConfirmation: false,
            ServerGateConfirmed: true,
            StorageCapacity: null));
        Assert.Contains(notIdle.BlockingReasons, r => r.Code == HostBlockingReasonCode.InstrumentNotIdle);

        var mismatch = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: false,
            InstrumentConnected: false,
            LinkState: InstrumentLinkState.HardwareIdentityMismatch,
            InstrumentState: PhoenixSystemState.Idle,
            ActiveOperationId: null,
            HasUnsettledJournalCommands: false,
            PendingSpoolChunks: 0,
            HasBlockingSpoolBacklog: false,
            UnconfirmedUnknownOperationIds: [],
            RequiresRecoveryConfirmation: false,
            ServerGateConfirmed: true,
            StorageCapacity: null));
        Assert.Contains(mismatch.BlockingReasons, r => r.Code == HostBlockingReasonCode.HardwareIdentityMismatch);

        var syncPending = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: false,
            InstrumentConnected: true,
            LinkState: InstrumentLinkState.Connected,
            InstrumentState: PhoenixSystemState.Idle,
            ActiveOperationId: null,
            HasUnsettledJournalCommands: false,
            PendingSpoolChunks: 0,
            HasBlockingSpoolBacklog: false,
            UnconfirmedUnknownOperationIds: [],
            RequiresRecoveryConfirmation: false,
            ServerGateConfirmed: false,
            StorageCapacity: null));
        Assert.Single(syncPending.BlockingReasons);
        Assert.Equal(HostBlockingReasonCode.ConfirmationSyncPending, syncPending.BlockingReasons[0].Code);
        Assert.False(string.IsNullOrWhiteSpace(syncPending.BlockingReasons[0].Summary));
        Assert.False(string.IsNullOrWhiteSpace(syncPending.BlockingReasons[0].NextStep));

        // When Server is already open/confirmed but local Unknowns have not synced yet -> CONFIRMATION_SYNC_PENDING (NOT UNCONFIRMED_UNKNOWN_OPERATION).
        var serverConfirmedLocalPending = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: false,
            InstrumentConnected: true,
            LinkState: InstrumentLinkState.Connected,
            InstrumentState: PhoenixSystemState.Idle,
            ActiveOperationId: null,
            HasUnsettledJournalCommands: false,
            PendingSpoolChunks: 0,
            HasBlockingSpoolBacklog: false,
            UnconfirmedUnknownOperationIds: ["op-unk-sync"],
            RequiresRecoveryConfirmation: false,
            ServerGateConfirmed: true,
            StorageCapacity: null));
        Assert.False(serverConfirmedLocalPending.CanExecuteNewScan);
        Assert.Single(serverConfirmedLocalPending.BlockingReasons);
        Assert.Equal(HostBlockingReasonCode.ConfirmationSyncPending, serverConfirmedLocalPending.BlockingReasons[0].Code);
        Assert.DoesNotContain(serverConfirmedLocalPending.BlockingReasons, r => r.Code == HostBlockingReasonCode.UnconfirmedUnknownOperation);
    }

    [Fact]
    public void UnsettledJournalCommandWithoutActiveOperationBlocksNewScan()
    {
        var result = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: false,
            InstrumentConnected: true,
            LinkState: InstrumentLinkState.Connected,
            InstrumentState: PhoenixSystemState.Idle,
            ActiveOperationId: null,
            HasUnsettledJournalCommands: true,
            PendingSpoolChunks: 0,
            HasBlockingSpoolBacklog: false,
            UnconfirmedUnknownOperationIds: [],
            RequiresRecoveryConfirmation: false,
            ServerGateConfirmed: true,
            StorageCapacity: null));

        Assert.False(result.CanExecuteNewScan);
        var reason = Assert.Single(result.BlockingReasons);
        Assert.Equal(HostBlockingReasonCode.ActiveOperationInProgress, reason.Code);
        Assert.Equal("An unsettled physical command remains in the command journal.", reason.Summary);
    }

    [Fact]
    public void ActiveOperationReportsSingleReasonEvenWhenItsJournalCommandIsUnsettled()
    {
        var result = HostExecutionEligibility.Evaluate(new HostEligibilityInputs(
            ShuttingDown: false,
            InstrumentConnected: true,
            LinkState: InstrumentLinkState.Connected,
            InstrumentState: PhoenixSystemState.Idle,
            ActiveOperationId: "op-active-1",
            HasUnsettledJournalCommands: true,
            PendingSpoolChunks: 0,
            HasBlockingSpoolBacklog: false,
            UnconfirmedUnknownOperationIds: [],
            RequiresRecoveryConfirmation: false,
            ServerGateConfirmed: true,
            StorageCapacity: null));

        Assert.False(result.CanExecuteNewScan);
        var reason = Assert.Single(result.BlockingReasons);
        Assert.Equal(HostBlockingReasonCode.ActiveOperationInProgress, reason.Code);
        Assert.Contains("op-active-1", reason.Summary);
    }

    [Fact]
    public async Task SessionEligibilityTracksActiveOperationDiskSpaceTimeoutHoldAndDisconnectConsistentlyWithDispatch()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "session-elig.db");
        var heldLock = AcquireLock(dbPath);
        long freeBytes = 512L * 1024 * 1024;
        var monitor = new StubSpaceMonitor(() => Volatile.Read(ref freeBytes));

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromMilliseconds(300),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock, dbPath, options, spaceMonitor: monitor);

        var initialElig = await session.EvaluateExecutionEligibilityAsync();
        Assert.True(initialElig.CanExecuteNewScan);
        Assert.Equal(InstrumentLinkState.Connected, initialElig.InstrumentLinkState);
        Assert.Empty(initialElig.BlockingReasons);

        // Low disk space -> eligibility reports InsufficientStorageSpace and dispatch rejects identically.
        Volatile.Write(ref freeBytes, 1024);
        var lowSpaceElig = await session.EvaluateExecutionEligibilityAsync();
        Assert.False(lowSpaceElig.CanExecuteNewScan);
        Assert.Contains(lowSpaceElig.BlockingReasons, r => r.Code == HostBlockingReasonCode.InsufficientStorageSpace);

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 320, 1, (uint)PhoenixScanSpeed.Speed480);
        var rejLowSpace = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-low-space", "cmd-low-space", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 320, 1, PhoenixScanSpeed.Speed480));
        Assert.True(rejLowSpace.InsufficientDiskSpace);

        // Restore disk space and start active scan paused at barrier.
        Volatile.Write(ref freeBytes, 512L * 1024 * 1024);
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 3);
        var activeScan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-active-elig", "cmd-active-elig", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 320, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, activeScan.JournalOutcome);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(cts.Token);

        var duringScan = await session.EvaluateExecutionEligibilityAsync();
        Assert.False(duringScan.CanExecuteNewScan);
        Assert.Contains(duringScan.BlockingReasons, r => r.Code == HostBlockingReasonCode.ActiveOperationInProgress);

        // Inject silent drop on ScanPassiveRead -> PollingTimeoutHold + UnconfirmedUnknownOperation!
        faults.InjectCommandFault(PhoenixCommandIds.ScanPassiveRead, new CommandFaultRule(DropSilently: true, RemainingCount: 1));
        barrier.Release();
        await activeScan.CompletionTask!;

        var afterTimeout = await session.EvaluateExecutionEligibilityAsync();
        Assert.False(afterTimeout.CanExecuteNewScan);
        Assert.Equal(InstrumentLinkState.PollingTimeoutHold, afterTimeout.InstrumentLinkState);
        Assert.Contains(afterTimeout.BlockingReasons, r => r.Code == HostBlockingReasonCode.InstrumentPollingTimeoutHold);
        Assert.Contains(afterTimeout.BlockingReasons, r => r.Code == HostBlockingReasonCode.UnconfirmedUnknownOperation);
    }

    [Fact]
    public async Task LocalCliQueryAlignsInstrumentLinkStateAndStructuredBlockingReasonsWithEligibility()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "cli-align.db");
        var adminSock = Path.Combine(_tempDir, "cli-align-admin.sock");
        var heldLock = AcquireLock(dbPath);
        long freeBytes = 512L * 1024 * 1024;
        var monitor = new StubSpaceMonitor(() => Volatile.Read(ref freeBytes));

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromMilliseconds(300),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock, dbPath, options, spaceMonitor: monitor);
        await using var adminServer = LocalAdminUdsServer.Start(heldLock, adminSock, session);

        // 1. Clean state -> CLI reports CONNECTED, canExecuteNewScan=true, empty blockingReasons.
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await LocalAdminCliRunner.RunAsync(["query", "--socket", adminSock], stdout, stderr);
            Assert.Equal(0, exitCode);
            using var doc = JsonDocument.Parse(stdout.ToString());
            var sessionEl = doc.RootElement.GetProperty("session");
            Assert.Equal("CONNECTED", sessionEl.GetProperty("instrumentLinkState").GetString());
            Assert.True(sessionEl.GetProperty("canExecuteNewScan").GetBoolean());
            Assert.Equal(0, sessionEl.GetProperty("blockingReasons").GetArrayLength());
        }

        // 2. Low disk space -> CLI reports INSUFFICIENT_STORAGE_SPACE with summary and nextStep.
        Volatile.Write(ref freeBytes, 1024);
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await LocalAdminCliRunner.RunAsync(["query", "--socket", adminSock], stdout, stderr);
            Assert.Equal(0, exitCode);
            using var doc = JsonDocument.Parse(stdout.ToString());
            var sessionEl = doc.RootElement.GetProperty("session");
            Assert.False(sessionEl.GetProperty("canExecuteNewScan").GetBoolean());
            var reasons = sessionEl.GetProperty("blockingReasons");
            Assert.Contains(reasons.EnumerateArray(), r =>
                r.GetProperty("code").GetString() == "INSUFFICIENT_STORAGE_SPACE" &&
                !string.IsNullOrWhiteSpace(r.GetProperty("summary").GetString()) &&
                !string.IsNullOrWhiteSpace(r.GetProperty("nextStep").GetString()));
        }

        // 3. Polling timeout hold -> CLI reports POLLING_TIMEOUT_HOLD and structured reasons.
        Volatile.Write(ref freeBytes, 512L * 1024 * 1024);
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 3);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 320, 1, (uint)PhoenixScanSpeed.Speed480);
        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-cli-timeout", "cmd-cli-timeout", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 320, 1, PhoenixScanSpeed.Speed480));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(cts.Token);
        faults.InjectCommandFault(PhoenixCommandIds.ScanPassiveRead, new CommandFaultRule(DropSilently: true, RemainingCount: 1));
        barrier.Release();
        await scan.CompletionTask!;

        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await LocalAdminCliRunner.RunAsync(["query", "--socket", adminSock], stdout, stderr);
            Assert.Equal(0, exitCode);
            using var doc = JsonDocument.Parse(stdout.ToString());
            var sessionEl = doc.RootElement.GetProperty("session");
            Assert.Equal("POLLING_TIMEOUT_HOLD", sessionEl.GetProperty("instrumentLinkState").GetString());
            Assert.False(sessionEl.GetProperty("canExecuteNewScan").GetBoolean());
            var codes = sessionEl.GetProperty("blockingReasons").EnumerateArray()
                .Select(r => r.GetProperty("code").GetString())
                .ToArray();
            Assert.Contains("INSTRUMENT_POLLING_TIMEOUT_HOLD", codes);
            Assert.Contains("UNCONFIRMED_UNKNOWN_OPERATION", codes);
        }
    }

    [Fact]
    public async Task RestartedPhoenixSessionAllowsNewIndependentScanAfterConfirmedHistoricalUnknown()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "restart-confirmed-unknown.db");
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 310, 1, (uint)PhoenixScanSpeed.Speed480);

        using (var lock1 = AcquireLock(dbPath))
        await using (var session1 = await PhoenixResidentSession.StartStrictAsync(
            lock1, dbPath, new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                CommandTimeout = TimeSpan.FromMilliseconds(300),
                StopTimeout = TimeSpan.FromSeconds(3),
                PollInterval = TimeSpan.FromMilliseconds(15),
            }))
        {
            // Hold sampling after two points while the host continues polling.
            var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 2);
            faults.InjectCommandFault(PhoenixCommandIds.ScanPassiveRead, new CommandFaultRule(DropSilently: true, SkipMatches: 2));
            var scan1 = await session1.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                "op-hist-unk", "cmd-hist-unk", "PassiveScan", "v1", digest,
                session1.Journal.HostGeneration, 300, 310, 1, PhoenixScanSpeed.Speed480));
            try
            {
                await scan1.CompletionTask!;
            }
            finally
            {
                barrier.Release();
            }

            var batch = await session1.Spool.FetchSpoolChunksAsync("op-hist-unk", "primary", 0, 64, 1024 * 1024);
            Assert.NotEmpty(batch.Chunks);
            await session1.Spool.AckSpoolRangeAsync("op-hist-unk", "primary", 0, batch.Chunks[^1].ChunkIndex);

            await session1.ApplyServerGateUpdateAsync(
                allowed: true,
                reason: "Confirmed historical Unknown",
                confirmedOperationIds: ["op-hist-unk"],
                confirmationId: "conf-restart-1",
                confirmedAtUtc: DateTimeOffset.UtcNow);
        }

        faults.Reset();
        using var lock2 = AcquireLock(dbPath);
        await using var session2 = await PhoenixResidentSession.StartStrictAsync(
            lock2, dbPath, new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                CommandTimeout = TimeSpan.FromSeconds(5),
                PollInterval = TimeSpan.FromMilliseconds(15),
            });

        Assert.Empty(session2.Journal.RecoveredUnknownOperationIds);
        Assert.False(session2.Journal.HasUnreconciledState);
        Assert.True((await session2.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        var elig2 = await session2.EvaluateExecutionEligibilityAsync();
        Assert.True(elig2.CanExecuteNewScan);
        Assert.Empty(elig2.BlockingReasons);

        var opHist = await session2.Journal.GetOperationAsync("op-hist-unk");
        Assert.Equal(JournalExecutionState.Unknown, opHist!.State);

        var scan2 = await session2.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-new-indep", "cmd-new-indep", "PassiveScan", "v1", digest,
            session2.Journal.HostGeneration, 300, 310, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, scan2.JournalOutcome);
        await scan2.CompletionTask!;
        var op2 = await session2.Journal.GetOperationAsync("op-new-indep");
        Assert.Equal(JournalExecutionState.Completed, op2!.State);
    }

    private sealed class StubSpaceMonitor(Func<long> getFreeBytes) : ILocalStorageSpaceMonitor
    {
        public long GetAvailableFreeBytes(string path) => getFreeBytes();
    }
}
