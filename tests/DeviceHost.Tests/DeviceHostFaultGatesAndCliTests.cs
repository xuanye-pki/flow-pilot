using System.Diagnostics;
using System.Net.Sockets;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.LocalAdmin;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;

namespace FlowPilot.Tests.DeviceHost;

public sealed class DeviceHostFaultGatesAndCliTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<IDisposable> _disposables = [];

    public DeviceHostFaultGatesAndCliTests()
    {
        // Keep the temp directory short so nested .sock paths stay under the 108-byte Unix domain socket limit on Windows CI runners.
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-dh-{Guid.NewGuid().ToString("N")[..12]}");
        Directory.CreateDirectory(_tempDir);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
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
            SerialNumber = "SIM-L35-S106",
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
    public async Task FT14_StopJournalTotalFailureAppliesNarrowExceptionOnlyForKnownActiveTargetWithEvidenceGap()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "ft14-stop-narrow.db");
        var heldLock = AcquireLock(dbPath);

        var failStopJournal = true;
        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            options,
            journalDecorator: inner => new StopFaultingCommandJournalDecorator(inner, () => failStopJournal));

        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 350, 1, (uint)PhoenixScanSpeed.Speed480);

        // Start a real scan and wait until it is mid-flight.
        var dispatch = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-active-1", "cmd-active-1", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 350, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, dispatch.JournalOutcome);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(cts.Token);

        // 1. Unknown/non-active target with failing Stop journal MUST be refused (narrow exception does NOT apply).
        var unknownTargetStop = await session.DispatchStopAsync("stop-bad", "op-never-existed", "bad-target");
        Assert.Equal(StopExecutionStatus.TargetNotFound, unknownTargetStop.Status);
        Assert.Equal("op-active-1", session.ActiveOperationId);

        // 2. Known currently active target with failing Stop journal -> narrow exception applies!
        var degradedStop = await session.DispatchStopAsync("stop-narrow-1", "op-active-1", "emergency-stop-under-journal-fault");
        Assert.Equal(StopExecutionStatus.StopLogDegradedStopped, degradedStop.Status);
        Assert.True(degradedStop.EvidenceGap);
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        barrier.Release();
        if (dispatch.CompletionTask is not null)
        {
            await dispatch.CompletionTask;
        }

        // Verify instrument returned to Idle (physical CancelStop actually succeeded!).
        var obs = await session.ObserveIdleSystemStateAsync();
        Assert.True(obs.Succeeded);
        Assert.Equal(PhoenixSystemState.Idle, obs.SystemState);
    }

    [Fact]
    public async Task StopRacingNaturalCompletionPreservesRealCompletedResult()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "stop-race-complete.db");
        var heldLock = AcquireLock(dbPath);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 400, 405, 1, (uint)PhoenixScanSpeed.Speed2880);

        var dispatch = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-fast-complete", "cmd-fast-complete", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 400, 405, 1, PhoenixScanSpeed.Speed2880));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, dispatch.JournalOutcome);
        await dispatch.CompletionTask!;

        // Stop arrives right after natural completion -> MUST return AlreadyCompleted and preserve Completed!
        var stopResult = await session.DispatchStopAsync("stop-late-1", "op-fast-complete", "late-race-stop");
        Assert.Equal(StopExecutionStatus.AlreadyCompleted, stopResult.Status);

        var record = await session.Journal.GetOperationAsync("op-fast-complete");
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.Completed, record!.State);
        Assert.True(record.ObservedPoints >= 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopJournaledBeforeNaturalCompletionSettlesWithoutBlockingRecovery(bool replayPendingStop)
    {
        const string operationId = "op-completes-before-stop";
        const string stopId = "stop-journaled-before-completion";
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "stop-journal-race.db");
        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var journaled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumeStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 0);
        using (var heldLock = AcquireLock(dbPath))
        {
            await using var session = await PhoenixResidentSession.StartStrictAsync(
                heldLock, dbPath, options,
                journalDecorator: inner => new StopFaultingCommandJournalDecorator(
                    inner, () => false, afterStopJournaled: async () =>
                    {
                        journaled.SetResult();
                        await resumeStop.Task.WaitAsync(cts.Token);
                    }));
            var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 400, 405, 1, (uint)PhoenixScanSpeed.Speed2880);
            var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                operationId, "cmd-completes-before-stop", "PassiveScan", "v1", digest,
                session.Journal.HostGeneration, 400, 405, 1, PhoenixScanSpeed.Speed2880), cts.Token);
            Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);
            await barrier.WaitUntilReachedAsync(cts.Token);

            var stop = session.DispatchStopAsync(stopId, operationId, "operator stop", cancellationToken: cts.Token);
            try
            {
                await journaled.Task.WaitAsync(cts.Token);
                Assert.Equal(JournalExecutionState.InFlight, (await session.Journal.GetOperationAsync(stopId, cts.Token))?.State);
                if (replayPendingStop)
                {
                    var replay = await session.DispatchStopAsync(stopId, operationId, "operator stop", cancellationToken: cts.Token);
                    Assert.Equal(StopExecutionStatus.Failed, replay.Status);
                    Assert.True(replay.EvidenceGap);
                    Assert.Equal(JournalExecutionState.InFlight, (await session.Journal.GetOperationAsync(stopId, cts.Token))?.State);
                }

                barrier.Release();
                await scan.CompletionTask!.WaitAsync(cts.Token);
            }
            finally
            {
                barrier.Release();
                resumeStop.SetResult();
            }

            var result = await stop.WaitAsync(cts.Token);
            Assert.Equal(StopExecutionStatus.AlreadyCompleted, result.Status);
            Assert.Equal(JournalExecutionState.Completed, (await session.Journal.GetOperationAsync(operationId, cts.Token))?.State);
            var settledStop = await session.Journal.GetOperationAsync(stopId, cts.Token);
            Assert.NotNull(settledStop);
            Assert.Equal(JournalExecutionState.NotExecuted, settledStop.State);
            Assert.Contains($"Stop target={operationId}; reason=operator stop", settledStop.Detail);

            var batch = await session.Spool.FetchSpoolChunksAsync(operationId, "primary", 0, 64, 1024 * 1024, cts.Token);
            Assert.NotEmpty(batch.Chunks);
            await session.Spool.AckSpoolRangeAsync(operationId, "primary", 0, batch.Chunks[^1].ChunkIndex, cts.Token);
            Assert.Equal(0u, await session.Spool.CountTotalUnackedSpoolChunksAsync(cts.Token));

            await session.Journal.MarkRequiresRecoveryConfirmationAsync("Test recovery confirmation", cts.Token);
            Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
            await session.ApplyServerGateUpdateAsync(true, "Automatic verification", cts.Token);
            Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
            await session.ApplyServerGateUpdateAsync(true, "Operator confirmed after handoff", [],
                confirmationId: Guid.NewGuid().ToString("D"), cancellationToken: cts.Token);
            Assert.True((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        }

        using var restartedLock = AcquireLock(dbPath);
        await using var restarted = await PhoenixResidentSession.StartStrictAsync(restartedLock, dbPath, options, cancellationToken: cts.Token);
        Assert.Equal(JournalExecutionState.NotExecuted, (await restarted.Journal.GetOperationAsync(stopId, cts.Token))?.State);
        Assert.DoesNotContain(stopId, restarted.Journal.RecoveredUnknownOperationIds);
    }

    [Fact]
    public async Task AcceptedStopCompletesAfterCallerCancellationWithoutBlockingRecovery()
    {
        const string operationId = "op-cancelled-stop-request";
        const string stopId = "stop-cancelled-request";
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "cancelled-stop-request.db");
        using var heldLock = AcquireLock(dbPath);
        using var requestCts = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock, dbPath, options,
            journalDecorator: inner => new StopFaultingCommandJournalDecorator(
                inner, () => false, afterStopJournaled: () =>
                {
                    requestCts.Cancel();
                    return Task.CompletedTask;
                }));
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 400, 430, 1, (uint)PhoenixScanSpeed.Speed480);
        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            operationId, "cmd-cancelled-stop-request", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 400, 430, 1, PhoenixScanSpeed.Speed480), deadline.Token);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);
        await barrier.WaitUntilReachedAsync(deadline.Token);

        try
        {
            var stop = await session.DispatchStopAsync(
                stopId, operationId, "operator stop", cancellationToken: requestCts.Token).WaitAsync(deadline.Token);

            Assert.True(requestCts.IsCancellationRequested);
            Assert.Equal(StopExecutionStatus.Stopped, stop.Status);
            Assert.False(stop.EvidenceGap);
            await scan.CompletionTask!.WaitAsync(deadline.Token);
            Assert.Equal(JournalExecutionState.Interrupted, (await session.Journal.GetOperationAsync(operationId))?.State);
            Assert.Equal(JournalExecutionState.Completed, (await session.Journal.GetOperationAsync(stopId))?.State);
            var observation = await session.ObserveIdleSystemStateAsync(deadline.Token);
            Assert.True(observation.Succeeded);
            Assert.Equal(PhoenixSystemState.Idle, observation.SystemState);
        }
        finally
        {
            barrier.Release();
        }

        var batch = await session.Spool.FetchSpoolChunksAsync(operationId, "primary", 0, 64, 1024 * 1024, deadline.Token);
        if (batch.Chunks.Count > 0)
        {
            await session.Spool.AckSpoolRangeAsync(operationId, "primary", 0, batch.Chunks[^1].ChunkIndex, deadline.Token);
        }

        await session.Journal.MarkRequiresRecoveryConfirmationAsync("Confirm after cancelled request", deadline.Token);
        await session.ApplyServerGateUpdateAsync(true, "Operator confirmed after handoff", [],
            confirmationId: Guid.NewGuid().ToString("D"), cancellationToken: deadline.Token);
        Assert.True((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        var followUp = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-after-cancelled-stop", "cmd-after-cancelled-stop", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 400, 430, 1, PhoenixScanSpeed.Speed480), deadline.Token);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, followUp.JournalOutcome);
        await followUp.CompletionTask!.WaitAsync(deadline.Token);
        Assert.Equal(JournalExecutionState.Completed, (await session.Journal.GetOperationAsync("op-after-cancelled-stop"))?.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcceptedStopRemainsBoundedAndPreservesUnknownWhenExecutionBudgetExpires(bool shutdown)
    {
        const string operationId = "op-stop-budget";
        const string stopId = "stop-budget";
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "stop-budget.db");
        using var heldLock = AcquireLock(dbPath);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var budget = TimeSpan.FromMilliseconds(250);
        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
            GracefulShutdownBudget = shutdown ? TimeSpan.FromSeconds(10) : budget,
        };
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 400, 430, 1, (uint)PhoenixScanSpeed.Speed480);
        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            operationId, "cmd-stop-budget", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 400, 430, 1, PhoenixScanSpeed.Speed480), deadline.Token);
        await barrier.WaitUntilReachedAsync(deadline.Token);
        faults.InjectCommandFault(PhoenixCommandIds.CancelStop, new CommandFaultRule(DropSilently: true));

        try
        {
            var timer = Stopwatch.StartNew();
            if (shutdown)
            {
                await session.GracefulShutdownAsync(budget).WaitAsync(deadline.Token);
            }
            else
            {
                var stop = await session.DispatchStopAsync(stopId, operationId, "operator stop").WaitAsync(deadline.Token);
                Assert.Equal(StopExecutionStatus.TimedOutIsolated, stop.Status);
                Assert.True(stop.EvidenceGap);
                Assert.Equal(JournalExecutionState.Unknown, (await session.Journal.GetOperationAsync(stopId))?.State);
            }

            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(2), $"Stop exceeded execution budget: {timer.Elapsed}");
            Assert.False(session.IsConnected);
            Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
            var original = await session.Journal.GetOperationAsync(operationId);
            Assert.Equal(JournalExecutionState.Unknown, original?.State);
            Assert.True(original!.EvidenceGap);
            await session.ApplyServerGateUpdateAsync(true, "Must not clear unknown operation", deadline.Token);
            Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        }
        finally
        {
            barrier.Release();
        }

        await scan.CompletionTask!.WaitAsync(deadline.Token);
    }

    [Fact]
    public async Task LateStopVerifiedAgainstOriginalTargetAndSessionNeverMisStopsSubsequentScan()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "late-stop-isolation.db");
        var heldLock = AcquireLock(dbPath);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        var digest1 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 400, 404, 1, (uint)PhoenixScanSpeed.Speed2880);
        var digest2 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 500, 520, 1, (uint)PhoenixScanSpeed.Speed480);

        // Scan #1 completes naturally.
        var scan1 = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-scan-1", "cmd-scan-1", "PassiveScan", "v1", digest1,
            session.Journal.HostGeneration, 400, 404, 1, PhoenixScanSpeed.Speed2880));
        await scan1.CompletionTask!;

        // Start Scan #2 and pause it mid-flight.
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 4);
        var scan2 = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-scan-2", "cmd-scan-2", "PassiveScan", "v1", digest2,
            session.Journal.HostGeneration, 500, 520, 1, PhoenixScanSpeed.Speed480));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(cts.Token);

        // 1. Late Stop for Scan #1 arrives while Scan #2 is active -> MUST NOT mis-stop Scan #2!
        var lateStop1 = await session.DispatchStopAsync("stop-late-for-1", "op-scan-1", "late-stop");
        Assert.Equal(StopExecutionStatus.AlreadyCompleted, lateStop1.Status);
        Assert.Equal("op-scan-2", session.ActiveOperationId);

        // 2. Late Stop targeting Scan #2 with WRONG HostSessionId -> MUST be rejected and NOT stop Scan #2!
        var wrongSessionStop = await session.DispatchStopAsync(
            "stop-wrong-session",
            "op-scan-2",
            "wrong-session",
            targetHostSessionId: "host-999-stale-session");
        Assert.Equal(StopExecutionStatus.TargetNotFound, wrongSessionStop.Status);
        Assert.Equal("op-scan-2", session.ActiveOperationId);

        // Release Scan #2 and verify it completes cleanly with all points!
        barrier.Release();
        await scan2.CompletionTask!;
        var scan2Record = await session.Journal.GetOperationAsync("op-scan-2");
        Assert.NotNull(scan2Record);
        Assert.Equal(JournalExecutionState.Completed, scan2Record!.State);
        Assert.True(scan2Record.ObservedPoints >= 21);
    }

    [Fact]
    public async Task PreScanDiskCapacityGateRejectsStartAndInFlightExhaustionOrWriteFailureTriggersControlledStopPreservingPartialSpectrum()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "disk-capacity.db");
        var heldLock = AcquireLock(dbPath);

        long simulatedFreeBytes = 1024; // Only 1 KiB free (< 32 MiB default safety margin).
        var spaceMonitor = new ConfigurableSpaceMonitor(() => Volatile.Read(ref simulatedFreeBytes));
        var failSpoolAfterChunk = int.MaxValue;

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            options,
            spoolDecorator: inner => new FaultingSpoolStoreDecorator(inner, chunkIndex => chunkIndex >= (uint)Volatile.Read(ref failSpoolAfterChunk)),
            spaceMonitor: spaceMonitor);

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 340, 1, (uint)PhoenixScanSpeed.Speed480);

        // 1. Pre-scan insufficient disk space -> rejected BEFORE journaling or touching SDK!
        var rejected = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-no-space", "cmd-no-space", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 340, 1, PhoenixScanSpeed.Speed480));
        Assert.True(rejected.InsufficientDiskSpace);
        Assert.Null(await session.Journal.GetOperationAsync("op-no-space"));

        // 2. Grant ample disk space, start scan paused at barrier so chunk 0 spools first,
        // then inject in-flight spool write failure at chunk 1!
        Volatile.Write(ref simulatedFreeBytes, 512L * 1024 * 1024);
        Volatile.Write(ref failSpoolAfterChunk, 1);
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);

        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-inflight-fail", "cmd-inflight-fail", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 340, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(cts.Token);
        // Wait until chunk 0 is durably spooled before releasing barrier for chunk 1.
        for (var i = 0; i < 40; i++)
        {
            if (await session.Spool.CountUnackedSpoolChunksForOperationAsync("op-inflight-fail") >= 1) break;
            await Task.Delay(25);
        }

        barrier.Release();
        await scan.CompletionTask!;

        var op = await session.Journal.GetOperationAsync("op-inflight-fail");
        Assert.NotNull(op);
        Assert.Equal(JournalExecutionState.Interrupted, op!.State);
        Assert.True(op.ObservedPoints > 0, "Already-spooled partial points must be preserved.");
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        var spooled = await session.Spool.FetchSpoolChunksAsync("op-inflight-fail", "primary", 0, 64, 1024 * 1024);
        Assert.Single(spooled.Chunks); // Chunk 0 preserved!
    }

    [Fact]
    public async Task GracefulShutdownWithin10sBudgetStopsActiveScanPreservesPartialSpectrumAndUnackedSpool()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "graceful-shutdown.db");
        var heldLock = AcquireLock(dbPath);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
            GracefulShutdownBudget = TimeSpan.FromSeconds(10),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 6);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 380, 1, (uint)PhoenixScanSpeed.Speed480);

        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-shutdown", "cmd-shutdown", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 380, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(cts.Token);

        // Wait briefly so at least 1 chunk is spooled before shutdown.
        var spooledCount = 0u;
        for (var i = 0; i < 40; i++)
        {
            spooledCount = await session.Spool.CountUnackedSpoolChunksForOperationAsync("op-shutdown");
            if (spooledCount > 0) break;
            await Task.Delay(25);
        }
        Assert.True(spooledCount > 0);

        var sw = Stopwatch.StartNew();
        barrier.Release();
        await session.GracefulShutdownAsync(TimeSpan.FromSeconds(10));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Graceful shutdown exceeded 10s budget: {sw.Elapsed}");
        Assert.False(session.IsConnected);
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        // Verify unacked spool chunks & settled Interrupted state remain intact in SQLite!
        var op = await session.Journal.GetOperationAsync("op-shutdown");
        Assert.NotNull(op);
        Assert.True(op!.State is JournalExecutionState.Interrupted or JournalExecutionState.Completed);
        Assert.True(await session.Spool.CountUnackedSpoolChunksForOperationAsync("op-shutdown") >= spooledCount);

        // New scan after shutdown MUST be rejected!
        var afterShutdown = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-after-shutdown", "cmd-after-shutdown", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 310, 1, PhoenixScanSpeed.Speed480));
        Assert.Null(await session.Journal.GetOperationAsync("op-after-shutdown"));
    }

    [Fact]
    public async Task LocalUdsAdminServerAndCliQueryAndStopVerifyErrorsAndRecordTechnicalOrigin()
    {
        var missingSocket = Path.Combine(_tempDir, "not-running.sock");

        // 1. When Host is not running -> CLI returns exit code 2 with clear HOST_NOT_RUNNING error.
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await LocalAdminCliRunner.RunAsync(["query", "--socket", missingSocket], stdout, stderr);
            Assert.Equal(2, exitCode);
            Assert.Contains("HOST_NOT_RUNNING", stdout.ToString());
        }

        // 2. Start managed DeviceHost + LocalAdminUdsServer.
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "uds-cli.db");
        var adminSock = Path.Combine(_tempDir, "devicehost-admin.sock");
        var heldLock = AcquireLock(dbPath);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        await using var adminServer = LocalAdminUdsServer.Start(heldLock, adminSock, session);

        // 3. Forbidden action ('start' / 'clear-unknown') MUST be rejected!
        var forbidden = await LocalAdminUdsClient.SendAsync(adminSock, new LocalAdminRequest("start"));
        Assert.False(forbidden.Succeeded);
        Assert.Equal("UNSUPPORTED_ACTION", forbidden.ErrorCode);

        // 4. Start an active scan paused at barrier, then query & stop via CLI!
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 360, 1, (uint)PhoenixScanSpeed.Speed480);
        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-cli-target", "cmd-cli-target", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 360, 1, PhoenixScanSpeed.Speed480));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(cts.Token);

        // Query via UDS client.
        var queryResp = await LocalAdminUdsClient.QueryAsync(adminSock, "op-cli-target");
        Assert.True(queryResp.Succeeded);
        Assert.Equal(session.Journal.HostSessionId, queryResp.Session!.HostSessionId);
        Assert.Equal("op-cli-target", queryResp.Session.ActiveOperationId);
        Assert.NotNull(queryResp.Operation);
        Assert.True(queryResp.Operation!.Found);

        // Unverified target -> CLI returns exit code 3 with TARGET_NOT_VERIFIED.
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await LocalAdminCliRunner.RunAsync(
                ["stop", "--socket", adminSock, "--target-operation-id", "op-does-not-exist", "--stop-operation-id", "stop-bad-1"],
                stdout,
                stderr);
            Assert.Equal(3, exitCode);
            Assert.Contains("TARGET_NOT_VERIFIED", stdout.ToString());
        }

        // Valid CLI stop bound to stable StopOperationId + TargetOperationId!
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            var exitCode = await LocalAdminCliRunner.RunAsync(
                [
                    "stop",
                    "--socket", adminSock,
                    "--target-operation-id", "op-cli-target",
                    "--stop-operation-id", "cli-stop-stable-001",
                    "--target-session-id", session.Journal.HostSessionId,
                    "--reason", "Server unreachable emergency stop",
                ],
                stdout,
                stderr);
            Assert.Equal(0, exitCode);
            Assert.Contains("cli-stop-stable-001", stdout.ToString());
            Assert.Contains("\"recoveryGateTriggered\": true", stdout.ToString());
        }

        barrier.Release();
        await scan.CompletionTask!;

        // Verify technical origin recorded in SQLite & recovery confirmation gate flagged!
        var interventions = await session.Journal.GetLocalCliInterventionsAsync("op-cli-target");
        Assert.Single(interventions);
        Assert.Equal("cli-stop-stable-001", interventions[0].StopOperationId);
        Assert.False(string.IsNullOrWhiteSpace(interventions[0].LocalUser));
        Assert.True(session.Journal.HasUnreconciledState);
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
    }

    [Fact]
    public async Task ClosedAcceptanceGateRejectsPhysicalDispatchAndOperationIdReuseBeforeJournaling()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "closed-gate-dispatch.db");
        var lockDir = Path.Combine(_tempDir, "gate-locks");
        Directory.CreateDirectory(lockDir);

        var lockObj = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(dbPath),
            LockDirectory = lockDir,
        });
        _disposables.Add(lockObj);

        var gateState = new RuntimeGateState();
        gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            lockObj,
            dbPath,
            options,
            runtimeGateState: gateState);

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 400, 410, 1, (uint)PhoenixScanSpeed.Speed480);

        // 1. Closing acceptance gate blocks brand-new scan dispatch BEFORE journaling or SDK call.
        session.SetCanAcceptNewOrdinaryWork(false);
        var gateClosedOutcome = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-gate-closed", "cmd-gate-closed", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 400, 410, 1, PhoenixScanSpeed.Speed480));
        Assert.True(gateClosedOutcome.GateRejected);
        Assert.Null(await session.Journal.GetOperationAsync("op-gate-closed"));

        // 2. Reopening acceptance gate allows normal execution.
        session.SetCanAcceptNewOrdinaryWork(true);
        Assert.True((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        // 3. Reusing an existing OperationId with a NEW DeviceCommandId MUST NEVER bypass a closed gate!
        var sim3 = StartSimulator(out _);
        var options3 = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim3.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
        };
        var dbPath3 = Path.Combine(_tempDir, "opid-bypass-guard.db");
        var lockObj3 = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(dbPath3),
            LockDirectory = lockDir,
        });
        _disposables.Add(lockObj3);
        var gateState3 = new RuntimeGateState();
        gateState3.MarkStartupReconciled(requiresOperatorConfirmation: false);

        await using var session3 = await PhoenixResidentSession.StartStrictAsync(
            lockObj3,
            dbPath3,
            options3,
            runtimeGateState: gateState3);

        var initialScan = await session3.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-shared-1", "cmd-initial-1", "PassiveScan", "v1", digest,
            session3.Journal.HostGeneration, 400, 404, 1, PhoenixScanSpeed.Speed2880));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, initialScan.JournalOutcome);
        await initialScan.CompletionTask!;

        gateState3.TripCommunicationGate("Simulated gate closed after prior operation");
        var bypassAttempt = await session3.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-shared-1", "cmd-new-bypass-2", "PassiveScan", "v1", digest,
            session3.Journal.HostGeneration, 400, 410, 1, PhoenixScanSpeed.Speed480));
        Assert.True(bypassAttempt.GateRejected);
        Assert.Null(await session3.Journal.GetCommandAsync("cmd-new-bypass-2"));
    }

    [Fact]
    public async Task ServerGateConfirmationClearsUnreconciledAndLocalConfirmationGatesAndAllowsSubsequentScan()
    {
        // Case A: Pending spool chunks across restart keep HasUnreconciledState=true until ACKed AND Server confirms.
        {
            var sim = StartSimulator(out _);
            var dbPath = Path.Combine(_tempDir, "reconcile-gate-reopen.db");
            var options = new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                CommandTimeout = TimeSpan.FromSeconds(3),
                StopTimeout = TimeSpan.FromSeconds(3),
                PollInterval = TimeSpan.FromMilliseconds(15),
            };
            var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 400, 404, 1, (uint)PhoenixScanSpeed.Speed2880);

            var lock1 = AcquireLock(dbPath);
            await using (var s1 = await PhoenixResidentSession.StartStrictAsync(lock1, dbPath, options))
            {
                var first = await s1.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                    "op-pre-restart", "cmd-pre-restart", "PassiveScan", "v1", digest,
                    s1.Journal.HostGeneration, 400, 404, 1, PhoenixScanSpeed.Speed2880));
                Assert.Equal(PreInvokeJournalOutcome.Journaled, first.JournalOutcome);
                await first.CompletionTask!;
                Assert.True(await s1.Spool.CountUnackedSpoolChunksForOperationAsync("op-pre-restart") > 0);
            }
            lock1.Dispose();

            var gate2 = new RuntimeGateState();
            gate2.MarkStartupReconciled(requiresOperatorConfirmation: false);
            var lock2 = AcquireLock(dbPath);
            _disposables.Add(lock2);
            await using var s2 = await PhoenixResidentSession.StartStrictAsync(lock2, dbPath, options, runtimeGateState: gate2);
            Assert.True(s2.Journal.HasUnreconciledState);
            Assert.False((await s2.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

            // Premature GateUpdate BEFORE spool is ACKed MUST keep HasUnreconciledState=true and gate closed!
            await s2.ApplyServerGateUpdateAsync(true, "Premature gate open test");
            Assert.True(s2.Journal.HasUnreconciledState);
            Assert.False((await s2.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

            // Drain/ACK all pending spool chunks, then apply Server GateUpdate -> clears unreconciled state and opens scan acceptance.
            var batch = await s2.Spool.FetchSpoolChunksAsync("op-pre-restart", "primary", 0, 64, 1024 * 1024);
            Assert.NotEmpty(batch.Chunks);
            await s2.Spool.AckSpoolRangeAsync("op-pre-restart", "primary", 0, batch.Chunks[^1].ChunkIndex);
            Assert.Equal(0u, await s2.Spool.CountTotalUnackedSpoolChunksAsync());

            await s2.ApplyServerGateUpdateAsync(true, "Operator confirmed after handoff");
            Assert.False(s2.Journal.HasUnreconciledState);
            Assert.True((await s2.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

            var followUp = await s2.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                "op-post-reconcile", "cmd-post-reconcile", "PassiveScan", "v1", digest,
                s2.Journal.HostGeneration, 400, 404, 1, PhoenixScanSpeed.Speed2880));
            Assert.Equal(PreInvokeJournalOutcome.Journaled, followUp.JournalOutcome);
            await followUp.CompletionTask!;
            var followUpRecord = await s2.Journal.GetOperationAsync("op-post-reconcile");
            Assert.Equal(JournalExecutionState.Completed, followUpRecord?.State);
        }

        // Case B: Abandoned lock recovery (Windows pattern: RequiresOperatorConfirmation=true on RuntimeGateState) clears on Server confirmation.
        {
            var sim = StartSimulator(out _);
            var dbPath = Path.Combine(_tempDir, "abandoned-lock-confirm.db");
            var heldLock = AcquireLock(dbPath);
            var options = new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                CommandTimeout = TimeSpan.FromSeconds(3),
                StopTimeout = TimeSpan.FromSeconds(3),
                PollInterval = TimeSpan.FromMilliseconds(15),
            };
            var gate = new RuntimeGateState();
            gate.MarkStartupReconciled(requiresOperatorConfirmation: true);

            await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options, runtimeGateState: gate);
            Assert.True(session.RequiresLocalOperatorConfirmation);
            Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

            var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 400, 404, 1, (uint)PhoenixScanSpeed.Speed2880);
            var blocked = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                "op-win-blocked", "cmd-win-blocked", "PassiveScan", "v1", digest,
                session.Journal.HostGeneration, 400, 404, 1, PhoenixScanSpeed.Speed2880));
            Assert.True(blocked.GateRejected);

            await session.ApplyServerGateUpdateAsync(true, "Server confirmed abandoned-lock recovery", [],
                confirmationId: Guid.NewGuid().ToString("D"));
            Assert.False(session.RequiresLocalOperatorConfirmation);
            Assert.True((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

            var reopenedScan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                "op-win-reopened", "cmd-win-reopened", "PassiveScan", "v1", digest,
                session.Journal.HostGeneration, 400, 404, 1, PhoenixScanSpeed.Speed2880));
            Assert.Equal(PreInvokeJournalOutcome.Journaled, reopenedScan.JournalOutcome);
            await reopenedScan.CompletionTask!;
        }

        // Case C: Unknown operation in Command Journal + EMPTY Spool MUST NEVER be bypassed by ApplyServerGateUpdateAsync(true)!
        {
            var sim = StartSimulator(out var faults);
            var dbPath = Path.Combine(_tempDir, "unknown-empty-spool-block.db");
            var options = new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                CommandTimeout = TimeSpan.FromSeconds(3),
                StopTimeout = TimeSpan.FromSeconds(3),
                PollInterval = TimeSpan.FromMilliseconds(15),
            };
            var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 400, 404, 1, (uint)PhoenixScanSpeed.Speed2880);

            var lock1 = AcquireLock(dbPath);
            await using (var s1 = await PhoenixResidentSession.StartStrictAsync(lock1, dbPath, options))
            {
                var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 0);
                var initial = await s1.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                    "op-unknown-empty", "cmd-unknown-empty", "PassiveScan", "v1", digest,
                    s1.Journal.HostGeneration, 400, 404, 1, PhoenixScanSpeed.Speed2880));
                Assert.Equal(PreInvokeJournalOutcome.Journaled, initial.JournalOutcome);

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await barrier.WaitUntilReachedAsync(cts.Token);

                faults.InjectCommandFault(
                    PhoenixCommandIds.CancelStop,
                    new CommandFaultRule(OverrideResponse: PhoenixResponseType.Failure, RemainingCount: 1));
                var stopRes = await s1.DispatchStopAsync("stop-unknown-empty", "op-unknown-empty", "simulate unknown with zero spool chunks");
                Assert.Equal(StopExecutionStatus.Failed, stopRes.Status);

                barrier.Release();
                await initial.CompletionTask!;
                Assert.Equal(0u, await s1.Spool.CountTotalUnackedSpoolChunksAsync());
            }
            lock1.Dispose();

            var gate2 = new RuntimeGateState();
            gate2.MarkStartupReconciled(requiresOperatorConfirmation: true);
            var lock2 = AcquireLock(dbPath);
            _disposables.Add(lock2);
            await using var s2 = await PhoenixResidentSession.StartStrictAsync(lock2, dbPath, options, runtimeGateState: gate2);

            Assert.Equal(0u, await s2.Spool.CountTotalUnackedSpoolChunksAsync());
            Assert.True(s2.Journal.HasUnreconciledState);
            Assert.Contains("op-unknown-empty", s2.Journal.RecoveredUnknownOperationIds);
            Assert.True(s2.RequiresLocalOperatorConfirmation);
            Assert.False((await s2.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

            // Empty spool MUST NOT allow Server GateUpdate(true) to clear Unknown gate or local confirmation!
            await s2.ApplyServerGateUpdateAsync(true, "Attempt to bypass Unknown with empty spool");
            Assert.True(s2.Journal.HasUnreconciledState);
            Assert.Contains("op-unknown-empty", s2.Journal.RecoveredUnknownOperationIds);
            Assert.True(s2.RequiresLocalOperatorConfirmation);
            Assert.False((await s2.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

            var blockedFollowUp = await s2.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                "op-after-unknown-bypass-attempt", "cmd-after-unknown-bypass-attempt", "PassiveScan", "v1", digest,
                s2.Journal.HostGeneration, 400, 404, 1, PhoenixScanSpeed.Speed2880));
            Assert.True(blockedFollowUp.GateRejected);
            Assert.Null(await s2.Journal.GetOperationAsync("op-after-unknown-bypass-attempt"));
        }
    }

    [Fact]
    public async Task StopWaitsThroughTransientBusyAndPublishesConfirmedIdle()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "stop-transient-busy.db");
        var heldLock = AcquireLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        });
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 4);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 340, 1, (uint)PhoenixScanSpeed.Speed480);
        const string operationId = "op-stop-transient-busy";
        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            operationId, "cmd-stop-transient-busy", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 340, 1, PhoenixScanSpeed.Speed480));

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(deadline.Token);
        var observation = await session.ObserveIdleSystemStateAsync(deadline.Token);
        Assert.True(observation.Succeeded);
        Assert.Equal(PhoenixSystemState.Busy, observation.SystemState);

        var publishedIdle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.StatusSnapshotChanged += () =>
        {
            if (session.LastObservedSystemState == PhoenixSystemState.Idle)
            {
                publishedIdle.TrySetResult();
            }
        };
        faults.InjectCommandFault(PhoenixCommandIds.GetSysState,
            new CommandFaultRule(OverrideResponse: PhoenixResponseType.SystemBusy));

        var stop = await session.DispatchStopAsync("stop-transient-busy", operationId, "operator stop")
            .WaitAsync(deadline.Token);
        Assert.Equal(StopExecutionStatus.Stopped, stop.Status);
        await scan.CompletionTask!.WaitAsync(deadline.Token);
        await publishedIdle.Task.WaitAsync(deadline.Token);
        Assert.Equal(PhoenixSystemState.Idle, session.LastObservedSystemState);
        Assert.Equal(JournalExecutionState.Interrupted, (await session.Journal.GetOperationAsync(operationId, deadline.Token))?.State);
    }

    [Fact]
    public async Task StopRejectedByInstrumentOrUnconfirmedIdleMarksUnknownWithEvidenceGapAndFails()
    {
        // Case A: CancelStop returns Failure from instrument -> MUST NOT settle Interrupted / Stopped!
        {
            var sim = StartSimulator(out var faults);
            var dbPath = Path.Combine(_tempDir, "stop-rejected.db");
            var heldLock = AcquireLock(dbPath);
            var options = new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                CommandTimeout = TimeSpan.FromSeconds(3),
                StopTimeout = TimeSpan.FromSeconds(3),
                PollInterval = TimeSpan.FromMilliseconds(15),
            };

            await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
            var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 4);
            var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 340, 1, (uint)PhoenixScanSpeed.Speed480);

            var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                "op-stop-reject", "cmd-stop-reject", "PassiveScan", "v1", digest,
                session.Journal.HostGeneration, 300, 340, 1, PhoenixScanSpeed.Speed480));
            Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await barrier.WaitUntilReachedAsync(cts.Token);

            faults.InjectCommandFault(
                PhoenixCommandIds.CancelStop,
                new CommandFaultRule(OverrideResponse: PhoenixResponseType.Failure, RemainingCount: 1));

            var stopResult = await session.DispatchStopAsync("stop-err-1", "op-stop-reject", "operator-stop");
            Assert.Equal(StopExecutionStatus.Failed, stopResult.Status);
            Assert.True(stopResult.EvidenceGap);
            Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

            var op = await session.Journal.GetOperationAsync("op-stop-reject");
            Assert.NotNull(op);
            Assert.Equal(JournalExecutionState.Unknown, op!.State);
            Assert.True(op.EvidenceGap);

            barrier.Release();
            await scan.CompletionTask!;
        }

        // Case B: CancelStop returns Success, but GetSysState fails / cannot confirm Idle -> MUST mark Unknown + EvidenceGap!
        {
            var sim = StartSimulator(out var faults);
            var dbPath = Path.Combine(_tempDir, "stop-unconfirmed-idle.db");
            var heldLock = AcquireLock(dbPath);
            var options = new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                CommandTimeout = TimeSpan.FromSeconds(3),
                StopTimeout = TimeSpan.FromSeconds(3),
                PollInterval = TimeSpan.FromMilliseconds(15),
            };

            await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
            var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 4);
            var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 340, 1, (uint)PhoenixScanSpeed.Speed480);

            var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                "op-stop-busy", "cmd-stop-busy", "PassiveScan", "v1", digest,
                session.Journal.HostGeneration, 300, 340, 1, PhoenixScanSpeed.Speed480));
            Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await barrier.WaitUntilReachedAsync(cts.Token);

            faults.InjectCommandFault(
                PhoenixCommandIds.GetSysState,
                new CommandFaultRule(OverrideResponse: PhoenixResponseType.SystemBusy, RemainingCount: int.MaxValue));

            var stopResult = await session.DispatchStopAsync("stop-busy-1", "op-stop-busy", "operator-stop");
            Assert.Equal(StopExecutionStatus.Failed, stopResult.Status);
            Assert.True(stopResult.EvidenceGap);
            Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

            var op = await session.Journal.GetOperationAsync("op-stop-busy");
            Assert.NotNull(op);
            Assert.Equal(JournalExecutionState.Unknown, op!.State);
            Assert.True(op.EvidenceGap);

            barrier.Release();
            await scan.CompletionTask!;
        }

        // Case C: Local fault stop (in-flight spool failure) with CancelStop=Success but GetSysState=Busy
        // MUST record Unknown + EvidenceGap=true rather than settling Interrupted!
        {
            var sim = StartSimulator(out var faults);
            var dbPath = Path.Combine(_tempDir, "local-stop-unconfirmed-idle.db");
            var heldLock = AcquireLock(dbPath);
            var failSpoolAfterChunk = int.MaxValue;
            var options = new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                CommandTimeout = TimeSpan.FromSeconds(3),
                StopTimeout = TimeSpan.FromSeconds(3),
                PollInterval = TimeSpan.FromMilliseconds(15),
            };

            await using var session = await PhoenixResidentSession.StartStrictAsync(
                heldLock,
                dbPath,
                options,
                spoolDecorator: inner => new FaultingSpoolStoreDecorator(inner, chunkIndex => chunkIndex >= (uint)Volatile.Read(ref failSpoolAfterChunk)));

            Volatile.Write(ref failSpoolAfterChunk, 0);
            var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
            var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 600, 1, (uint)PhoenixScanSpeed.Speed480);

            faults.InjectCommandFault(
                PhoenixCommandIds.GetSysState,
                new CommandFaultRule(OverrideResponse: PhoenixResponseType.SystemBusy, RemainingCount: int.MaxValue));

            var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
                "op-local-stop-busy", "cmd-local-stop-busy", "PassiveScan", "v1", digest,
                session.Journal.HostGeneration, 300, 600, 1, PhoenixScanSpeed.Speed480));
            Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await barrier.WaitUntilReachedAsync(cts.Token);

            try
            {
                await scan.CompletionTask!;
            }
            finally
            {
                barrier.Release();
            }

            var op = await session.Journal.GetOperationAsync("op-local-stop-busy");
            Assert.NotNull(op);
            Assert.Equal(JournalExecutionState.Unknown, op!.State);
            Assert.True(op.EvidenceGap);
        }
    }

    [Fact]
    public void DriveInfoSpaceMonitorQueriesMountedDirectoryRatherThanAlwaysRootOnLinux()
    {
        var probeDir = Directory.Exists("/dev/shm") ? "/dev/shm" : Path.GetTempPath();
        var nonexistentNestedDb = Path.Combine(probeDir, $"nonexistent-{Guid.NewGuid():N}", "journal.db");

        var expected = new DriveInfo(probeDir).AvailableFreeSpace;
        var actual = DriveInfoLocalStorageSpaceMonitor.Instance.GetAvailableFreeBytes(nonexistentNestedDb);

        // Both point to the same mount point, so free space must be within small runtime jitter (16 MiB).
        Assert.True(Math.Abs(actual - expected) < 16L * 1024 * 1024,
            $"Expected free space near {expected} for '{probeDir}', got {actual}.");
        Assert.True(actual > 0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("keep this file")]
    public async Task LocalAdminUdsStartupPreservesRegularFile(string contents)
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "journal.db");
        var heldLock = AcquireLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock, dbPath, new PhoenixConnectionOptions { Host = "127.0.0.1", Port = sim.Port });

        var socketPath = Path.Combine(_tempDir, "admin.sock");
        File.WriteAllText(socketPath, contents);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var server = LocalAdminUdsServer.Start(heldLock, socketPath, session);
        });
        Assert.Equal(contents, File.ReadAllText(socketPath));
    }

    [Fact]
    public async Task LocalAdminUdsStartupRebindsLeftBehindSocket()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "journal.db");
        var heldLock = AcquireLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock, dbPath, new PhoenixConnectionOptions { Host = "127.0.0.1", Port = sim.Port });

        var socketPath = Path.Combine(_tempDir, "admin.sock");
        // Keep the bound, non-listening socket open so .NET does not unlink its address on disposal.
        using var leftoverSocket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        leftoverSocket.Bind(new UnixDomainSocketEndPoint(socketPath));
        Assert.True(Path.Exists(socketPath));

        await using var server = LocalAdminUdsServer.Start(heldLock, socketPath, session);
        var response = await LocalAdminUdsClient.QueryAsync(socketPath);
        Assert.True(response.Succeeded);
        Assert.Equal(session.Journal.HostSessionId, response.Session!.HostSessionId);
    }

    [Fact]
    public async Task StartupGuardsRejectNullOrMismatchedLockName()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "guard-check.db");
        var wrongDbPath = Path.Combine(_tempDir, "other-guard.db");
        var lockDir = Path.Combine(_tempDir, "guard-locks");
        Directory.CreateDirectory(lockDir);

        using var serverLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName + "-test-" + Guid.NewGuid().ToString("N")[..8],
            LockDirectory = lockDir,
        });

        using var otherHostLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(wrongDbPath),
            LockDirectory = lockDir,
        });

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
        };

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            PhoenixResidentSession.StartStrictAsync(null!, dbPath, options));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PhoenixResidentSession.StartStrictAsync(otherHostLock, dbPath, options));

        using var matchingLock = AcquireLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(matchingLock, dbPath, options);

        var adminSock = Path.Combine(_tempDir, "guard-admin.sock");
        using var leftoverSocket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        leftoverSocket.Bind(new UnixDomainSocketEndPoint(adminSock));
        Assert.Throws<ArgumentNullException>(() =>
            LocalAdminUdsServer.Start(null!, adminSock, session));
        Assert.Throws<InvalidOperationException>(() =>
            LocalAdminUdsServer.Start(serverLock, adminSock, session));
        Assert.Throws<InvalidOperationException>(() =>
            UdsSocketCleaner.CleanupStaleSocket(matchingLock, adminSock));
        Assert.True(Path.Exists(adminSock));
    }

    private sealed class ConfigurableSpaceMonitor(Func<long> getFreeBytes) : ILocalStorageSpaceMonitor
    {
        public long GetAvailableFreeBytes(string path) => getFreeBytes();
    }

    private sealed class StopFaultingCommandJournalDecorator(
        ICommandJournal inner,
        Func<bool> shouldFailStop,
        Func<Task>? afterStopJournaled = null) : ICommandJournal
    {
        public string DatabasePath => inner.DatabasePath;
        public long HostGeneration => inner.HostGeneration;
        public long ConnectionGeneration => inner.ConnectionGeneration;
        public string HostSessionId => inner.HostSessionId;
        public string ConnectionSessionId => inner.ConnectionSessionId;
        public bool HasUnreconciledState => inner.HasUnreconciledState;
        public IReadOnlyList<string> RecoveredUnknownOperationIds => inner.RecoveredUnknownOperationIds;
        public IReadOnlyList<string> PendingSpoolOperationIds => inner.PendingSpoolOperationIds;

        public Task<(long ConnectionGeneration, string ConnectionSessionId)> IncrementConnectionGenerationAsync(CancellationToken cancellationToken = default)
            => inner.IncrementConnectionGenerationAsync(cancellationToken);

        public Task<PreInvokeJournalResult> TryJournalPreInvokeAsync(string operationId, string deviceCommandId, string actionType, string actionVersion, string semanticDigest, long? expectedHostGeneration = null, CancellationToken cancellationToken = default)
            => inner.TryJournalPreInvokeAsync(operationId, deviceCommandId, actionType, actionVersion, semanticDigest, expectedHostGeneration, cancellationToken);

        public async Task<PreInvokeJournalResult> TryJournalStopAsync(string stopOperationId, string targetOperationId, string reason, string? technicalOriginSummary = null, CancellationToken cancellationToken = default)
        {
            if (shouldFailStop())
            {
                return new PreInvokeJournalResult(
                    PreInvokeJournalOutcome.JournalWriteFailed, null, "Seam B injected total Stop journal failure.");
            }

            var result = await inner.TryJournalStopAsync(stopOperationId, targetOperationId, reason, technicalOriginSummary, cancellationToken);
            if (result.Outcome == PreInvokeJournalOutcome.Journaled && afterStopJournaled is not null)
            {
                await afterStopJournaled();
            }

            return result;
        }

        public Task TransitionOperationStateAsync(string operationId, JournalExecutionState newState, uint? observedPoints = null, bool? evidenceGap = null, string? detail = null, CancellationToken cancellationToken = default, bool? requiresRecoveryConfirmation = null)
            => inner.TransitionOperationStateAsync(operationId, newState, observedPoints, evidenceGap, detail, cancellationToken, requiresRecoveryConfirmation);

        public Task<CommandJournalRecord?> GetOperationAsync(string operationId, CancellationToken cancellationToken = default)
            => inner.GetOperationAsync(operationId, cancellationToken);

        public Task<CommandJournalRecord?> GetCommandAsync(string deviceCommandId, CancellationToken cancellationToken = default)
            => inner.GetCommandAsync(deviceCommandId, cancellationToken);

        public Task<IReadOnlyList<SemanticConflictRecord>> GetSemanticConflictsAsync(string deviceCommandId, CancellationToken cancellationToken = default)
            => inner.GetSemanticConflictsAsync(deviceCommandId, cancellationToken);

        public Task RecordLocalCliInterventionAsync(LocalCliInterventionRecord intervention, CancellationToken cancellationToken = default)
            => inner.RecordLocalCliInterventionAsync(intervention, cancellationToken);

        public Task<IReadOnlyList<LocalCliInterventionRecord>> GetLocalCliInterventionsAsync(string? targetOperationId = null, CancellationToken cancellationToken = default)
            => inner.GetLocalCliInterventionsAsync(targetOperationId, cancellationToken);

        public Task MarkRequiresRecoveryConfirmationAsync(string reason, CancellationToken cancellationToken = default)
            => inner.MarkRequiresRecoveryConfirmationAsync(reason, cancellationToken);

        public Task ClearRecoveryConfirmationAsync(CancellationToken cancellationToken = default)
            => inner.ClearRecoveryConfirmationAsync(cancellationToken);

        public Task RecordConfirmedRecoveryOperationsAsync(
            IReadOnlyList<string> operationIds,
            string confirmationId,
            DateTimeOffset confirmedUtc,
            CancellationToken cancellationToken = default)
            => inner.RecordConfirmedRecoveryOperationsAsync(operationIds, confirmationId, confirmedUtc, cancellationToken);

        public Task<IReadOnlyList<ConfirmedRecoveryOperationRecord>> GetConfirmedRecoveryOperationsAsync(
            CancellationToken cancellationToken = default)
            => inner.GetConfirmedRecoveryOperationsAsync(cancellationToken);

        public Task<int> PurgeSettledHistoryAsync(DateTimeOffset olderThanUtc, CancellationToken cancellationToken = default)
            => inner.PurgeSettledHistoryAsync(olderThanUtc, cancellationToken);
    }

    private sealed class FaultingSpoolStoreDecorator(
        ISpoolStore inner,
        Func<uint, bool> shouldFailChunk) : ISpoolStore
    {
        public string DatabasePath => inner.DatabasePath;

        public Task AppendSpoolChunkAsync(string operationId, string streamId, uint chunkIndex, uint startPointIndex, uint pointCount, byte[] payload, string chunkDigest, bool isFinalChunk, CancellationToken cancellationToken = default)
        {
            if (shouldFailChunk(chunkIndex))
            {
                throw new IOException($"Seam B injected in-flight spool write failure at chunk {chunkIndex}.");
            }

            return inner.AppendSpoolChunkAsync(operationId, streamId, chunkIndex, startPointIndex, pointCount, payload, chunkDigest, isFinalChunk, cancellationToken);
        }

        public Task<SpoolChunkBatch> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, int maxChunks, int maxBytes, CancellationToken cancellationToken = default)
            => inner.FetchSpoolChunksAsync(operationId, streamId, fromChunkIndex, maxChunks, maxBytes, cancellationToken);

        public Task<uint> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default)
            => inner.AckSpoolRangeAsync(operationId, streamId, fromChunkIndex, toChunkIndexInclusive, cancellationToken);

        public Task<uint> CountTotalUnackedSpoolChunksAsync(CancellationToken cancellationToken = default)
            => inner.CountTotalUnackedSpoolChunksAsync(cancellationToken);

        public Task<uint> CountUnackedSpoolChunksForOperationAsync(string operationId, CancellationToken cancellationToken = default)
            => inner.CountUnackedSpoolChunksForOperationAsync(operationId, cancellationToken);

        public Task<long> GetTotalUnackedSpoolBytesAsync(CancellationToken cancellationToken = default)
            => inner.GetTotalUnackedSpoolBytesAsync(cancellationToken);

        public long GetDatabaseAndWalBytes() => inner.GetDatabaseAndWalBytes();

        public Task<WalCheckpointResult> CheckpointTruncateAsync(CancellationToken cancellationToken = default)
            => inner.CheckpointTruncateAsync(cancellationToken);
    }
}
