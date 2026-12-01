using System.Security.Cryptography;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;

namespace FlowPilot.Tests.DeviceHost;

public sealed class LocalStorageCapacityTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<IDisposable> _disposables = [];

    public LocalStorageCapacityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-capacity-test-{Guid.NewGuid():N}");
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
        catch
        {
            // Best-effort cleanup.
        }
    }

    private PhoenixVirtualInstrument StartSimulator(out SimulatorFaultController faults)
    {
        var opts = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "SIM-L35-CAP",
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
    public async Task EvaluatePreScanExcludesExistingDbAndWalAndAppliesBacklogOverheadFactor()
    {
        var dbPath = Path.Combine(_tempDir, "journal.db");
        await using var store = await DeviceHostStore.OpenAndRecoverAsync(dbPath);

        // Journal an operation and append 8 MiB (32 x 256 KiB chunks) of unacked spool payload
        // so both unacked backlog and SQLite DB/WAL files are large on disk.
        const int chunkBytes = 256 * 1024;
        const int chunkCount = 32;
        const int backlogBytes = chunkBytes * chunkCount;
        var payload = new byte[chunkBytes];
        var journalResult = await store.TryJournalPreInvokeAsync(
            "op-backlog",
            "cmd-backlog",
            "PassiveScan",
            "v1",
            "digest-backlog",
            store.HostGeneration);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, journalResult.Outcome);

        for (uint i = 0; i < chunkCount; i++)
        {
            await store.AppendSpoolChunkAsync(
                "op-backlog",
                "primary",
                chunkIndex: i,
                startPointIndex: i * 100,
                pointCount: 100,
                payload: payload,
                chunkDigest: $"sha256-test-{i}",
                isFinalChunk: false);
        }

        var options = new LocalStorageCapacityOptions
        {
            EstimatedScanMarginMultiplier = 3.0,
            PendingBacklogWriteOverheadFactor = 0.25,
            MinimumSafetyMarginBytes = 32L * 1024 * 1024,
            BytesPerSpectrumPointEstimate = 64,
        };

        // expectedPointCount = 100 => estimatedScanBytes = 6,400 => 3x = 19,200
        // unackedBacklogBytes = 8,388,608 => 0.25x = 2,097,152
        // safetyMargin = 33,554,432
        // expectedRequiredBytes = 19,200 + 2,097,152 + 33,554,432 = 35,670,784
        const long expectedRequiredBytes = 19_200L + 2_097_152L + (32L * 1024 * 1024);

        long simulatedFreeBytes = expectedRequiredBytes;
        var monitor = new StubSpaceMonitor(() => simulatedFreeBytes);

        var passResult = await LocalStorageCapacityEvaluator.EvaluatePreScanAsync(
            store, monitor, options, expectedPointCount: 100);

        Assert.True(passResult.Sufficient);
        Assert.Equal(expectedRequiredBytes, passResult.RequiredBytes);
        Assert.Equal(6_400L, passResult.EstimatedScanBytes);
        Assert.Equal(backlogBytes, passResult.UnackedBacklogBytes);
        Assert.Equal(0L, passResult.WalOverheadBytes);

        simulatedFreeBytes = expectedRequiredBytes - 1;
        var failResult = await LocalStorageCapacityEvaluator.EvaluatePreScanAsync(
            store, monitor, options, expectedPointCount: 100);

        Assert.False(failResult.Sufficient);
        Assert.Equal(expectedRequiredBytes, failResult.RequiredBytes);
    }

    [Fact]
    public async Task PreScanGateInSessionAllowsScanWithLargeExistingDbAndUnackedBacklogAndRejectsBelowThreshold()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "session-prescan.db");

        // Pre-seed a completed & acked scan with large DB pages so DB file on disk is sizable
        // while keeping HasUnreconciledState == false on startup.
        await using (var seedStore = await DeviceHostStore.OpenAndRecoverAsync(dbPath))
        {
            var j = await seedStore.TryJournalPreInvokeAsync(
                "op-seed", "cmd-seed", "PassiveScan", "v1", "digest-seed", seedStore.HostGeneration);
            Assert.Equal(PreInvokeJournalOutcome.Journaled, j.Outcome);

            var bigChunk = new byte[256 * 1024];
            for (uint i = 0; i < 20; i++)
            {
                await seedStore.AppendSpoolChunkAsync(
                    "op-seed", "primary", i, i * 10, 10, bigChunk, $"seed-{i}", isFinalChunk: i == 19);
            }

            // Flush WAL pages into the main DB file before acking so the DB file on disk stays > 4 MiB
            // even after AckSpoolRangeAsync runs incremental_vacuum(64).
            await seedStore.CheckpointTruncateAsync();
            await seedStore.AckSpoolRangeAsync("op-seed", "primary", 0, 19);
            await seedStore.TransitionOperationStateAsync("op-seed", JournalExecutionState.Completed, observedPoints: 200);
        }

        // Confirm the SQLite DB file on disk is > 4 MiB.
        Assert.True(new FileInfo(dbPath).Length >= 4L * 1024 * 1024);

        var heldLock = AcquireLock(dbPath);
        long simulatedFreeBytes = 64L * 1024 * 1024;
        var monitor = new StubSpaceMonitor(() => Volatile.Read(ref simulatedFreeBytes));

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
            Capacity = new LocalStorageCapacityOptions
            {
                EstimatedScanMarginMultiplier = 3.0,
                PendingBacklogWriteOverheadFactor = 0.25,
                MinimumSafetyMarginBytes = 1024 * 1024, // 1 MiB for deterministic boundary check
                BytesPerSpectrumPointEstimate = 64,
            },
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock, dbPath, options, spaceMonitor: monitor);

        // Append 256 KiB of unacked spool from a completed scan in the current session.
        var digest1 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 310, 1, (uint)PhoenixScanSpeed.Speed480);
        var scan1 = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-scan-1", "cmd-scan-1", "PassiveScan", "v1", digest1,
            session.Journal.HostGeneration, 300, 310, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, scan1.JournalOutcome);
        await scan1.CompletionTask!;

        var unackedBytes = await session.Spool.GetTotalUnackedSpoolBytesAsync();
        Assert.True(unackedBytes > 0);

        // Scan 2: 300..320 step 1 => 21 points => estimatedScanBytes = 1344 => 3x = 4032.
        // Expected threshold = 4032 + ceil(unackedBytes * 0.25) + 1 MiB (well below 4 MiB DB size + 1 MiB!).
        var expectedThreshold = 4032L + (long)Math.Ceiling(unackedBytes * 0.25) + (1024L * 1024);
        Volatile.Write(ref simulatedFreeBytes, expectedThreshold - 1);

        var digest2 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 320, 1, (uint)PhoenixScanSpeed.Speed480);
        var rejected = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-scan-2-rej", "cmd-scan-2-rej", "PassiveScan", "v1", digest2,
            session.Journal.HostGeneration, 300, 320, 1, PhoenixScanSpeed.Speed480));
        Assert.True(rejected.InsufficientDiskSpace);
        Assert.Null(await session.Journal.GetOperationAsync("op-scan-2-rej"));

        Volatile.Write(ref simulatedFreeBytes, expectedThreshold);
        var accepted = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-scan-2-ok", "cmd-scan-2-ok", "PassiveScan", "v1", digest2,
            session.Journal.HostGeneration, 300, 320, 1, PhoenixScanSpeed.Speed480));
        Assert.False(accepted.InsufficientDiskSpace);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, accepted.JournalOutcome);
        await accepted.CompletionTask!;

        var op2 = await session.Journal.GetOperationAsync("op-scan-2-ok");
        Assert.NotNull(op2);
        Assert.Equal(JournalExecutionState.Completed, op2!.State);
    }

    [Fact]
    public async Task InFlightSpaceCheckEvaluatesBeforeFirstChunkAndOnlyAfterIntervalElapsesWithTimeProvider()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "inflight-interval.db");
        var heldLock = AcquireLock(dbPath);

        var fakeTime = new MutableTimeProvider(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var monitor = new StubSpaceMonitor(() => 128L * 1024 * 1024);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
            TimeProvider = fakeTime,
            Capacity = new LocalStorageCapacityOptions
            {
                InFlightSpaceCheckInterval = TimeSpan.FromSeconds(1),
                MinimumSafetyMarginBytes = 1024 * 1024,
            },
        };

        var checkCountsAtChunkWrite = new List<(uint ChunkIndex, int MonitorCallsBeforeAppend)>();
        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            options,
            spoolDecorator: inner => new ObservingSpoolStoreDecorator(
                inner,
                onBeforeAppend: chunkIndex =>
                {
                    checkCountsAtChunkWrite.Add((chunkIndex, monitor.CallCount));
                    // Advance 400ms after each chunk write:
                    // chunk 0: elapsed=N/A -> checked (call 2), advances to +400ms
                    // chunk 1: elapsed=400ms (<1s) -> skipped (still call 2), advances to +800ms
                    // chunk 2: elapsed=800ms (<1s) -> skipped (still call 2), advances to +1200ms
                    // chunk 3: elapsed=1200ms (>=1s) -> checked (call 3), advances to +1600ms
                    fakeTime.Advance(TimeSpan.FromMilliseconds(400));
                }),
            spaceMonitor: monitor);

        // 300..460 nm step 1 = 161 points => at least 4 chunks (MaxScanBatchPoints = 41).
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 460, 1, (uint)PhoenixScanSpeed.Speed480);

        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-interval", "cmd-interval", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 460, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);

        await scan.CompletionTask!;

        Assert.True(checkCountsAtChunkWrite.Count >= 4, $"Expected >=4 chunks, got {checkCountsAtChunkWrite.Count}.");
        Assert.Equal((0u, 2), checkCountsAtChunkWrite[0]); // 1 pre-scan + 1 before first chunk
        Assert.Equal((1u, 2), checkCountsAtChunkWrite[1]); // 400ms < 1s => skipped
        Assert.Equal((2u, 2), checkCountsAtChunkWrite[2]); // 800ms < 1s => skipped
        Assert.Equal((3u, 3), checkCountsAtChunkWrite[3]); // 1200ms >= 1s => re-checked
    }

    [Fact]
    public async Task InFlightSpaceExhaustionAfterIntervalTriggersControlledStopAndPreservesPartialSpectrum()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "inflight-exhaust.db");
        var heldLock = AcquireLock(dbPath);

        long simulatedFreeBytes = 128L * 1024 * 1024;
        var fakeTime = new MutableTimeProvider(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var monitor = new StubSpaceMonitor(() => Volatile.Read(ref simulatedFreeBytes));

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
            TimeProvider = fakeTime,
            Capacity = new LocalStorageCapacityOptions
            {
                InFlightSpaceCheckInterval = TimeSpan.FromSeconds(1),
                MinimumSafetyMarginBytes = 1024 * 1024,
            },
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            options,
            spoolDecorator: inner => new ObservingSpoolStoreDecorator(
                inner,
                onBeforeAppend: chunkIndex =>
                {
                    if (chunkIndex == 0)
                    {
                        // Drop free space right as chunk 0 is written, but advance < 1s:
                        // chunk 1 must still proceed before the interval check fires on chunk 2.
                        Volatile.Write(ref simulatedFreeBytes, 1024);
                        fakeTime.Advance(TimeSpan.FromMilliseconds(500));
                    }
                    else if (chunkIndex == 1)
                    {
                        fakeTime.Advance(TimeSpan.FromMilliseconds(600));
                    }
                }),
            spaceMonitor: monitor);

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 460, 1, (uint)PhoenixScanSpeed.Speed480);
        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-exhaust", "cmd-exhaust", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 460, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);

        await scan.CompletionTask!;

        var op = await session.Journal.GetOperationAsync("op-exhaust");
        Assert.NotNull(op);
        Assert.Equal(JournalExecutionState.Interrupted, op!.State);
        Assert.True(op.ObservedPoints > 0, "Already-spooled partial points must be preserved.");
        var unackedChunks = await session.Spool.CountUnackedSpoolChunksForOperationAsync("op-exhaust");
        Assert.Equal(2u, unackedChunks); // Chunks 0 and 1 preserved; chunk 2 halted by interval check.
        Assert.Equal(3, monitor.CallCount); // 1 pre-scan + 1 before chunk 0 + 1 before chunk 2.
        // Eligibility evaluation queries the space monitor itself, so assert it after the in-flight call count.
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
    }

    [Fact]
    public async Task InFlightSpaceCheckRunsBeforeFirstChunkEvenWhenScanCompletesInSingleFinalFrame()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "inflight-single-final.db");
        var heldLock = AcquireLock(dbPath);

        var call = 0;
        var monitor = new StubSpaceMonitor(() =>
            Interlocked.Increment(ref call) == 1 ? 128L * 1024 * 1024 : 1024L);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(15),
            Capacity = new LocalStorageCapacityOptions
            {
                InFlightSpaceCheckInterval = TimeSpan.FromSeconds(10),
                MinimumSafetyMarginBytes = 1024 * 1024,
            },
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock, dbPath, options, spaceMonitor: monitor);

        // 11 points fits in a single Success final frame.
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 310, 1, (uint)PhoenixScanSpeed.Speed480);
        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-final-check", "cmd-final-check", "PassiveScan", "v1", digest,
            session.Journal.HostGeneration, 300, 310, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);

        await scan.CompletionTask!;

        var op = await session.Journal.GetOperationAsync("op-final-check");
        Assert.NotNull(op);
        Assert.Equal(JournalExecutionState.Interrupted, op!.State);
        Assert.Equal(0u, op.ObservedPoints);
        Assert.Equal(0u, await session.Spool.CountUnackedSpoolChunksForOperationAsync("op-final-check"));
        Assert.Equal(2, monitor.CallCount);
        // Eligibility evaluation queries the space monitor itself, so assert it after the in-flight call count.
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
    }

    [Fact]
    public async Task CapacityOptionsExposeExpectedDefaultsAndCeilingRoundingAndRejectNegativeInterval()
    {
        var defaults = new LocalStorageCapacityOptions();
        Assert.Equal(3.0, defaults.EstimatedScanMarginMultiplier);
        Assert.Equal(0.25, defaults.PendingBacklogWriteOverheadFactor);
        Assert.Equal(32L * 1024 * 1024, defaults.MinimumSafetyMarginBytes);
        Assert.Equal(64, defaults.BytesPerSpectrumPointEstimate);
        Assert.Equal(TimeSpan.FromSeconds(1), defaults.InFlightSpaceCheckInterval);

        var dbPath = Path.Combine(_tempDir, "ceil-check.db");
        await using var store = await DeviceHostStore.OpenAndRecoverAsync(dbPath);
        var j = await store.TryJournalPreInvokeAsync(
            "op-ceil", "cmd-ceil", "PassiveScan", "v1", "digest-ceil", store.HostGeneration);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, j.Outcome);

        // 5 bytes unacked * 0.25 = 1.25 -> Ceiling must be 2 bytes.
        await store.AppendSpoolChunkAsync("op-ceil", "primary", 0, 0, 1, new byte[5], "d0", isFinalChunk: true);

        var custom = new LocalStorageCapacityOptions
        {
            EstimatedScanMarginMultiplier = 1.5,
            PendingBacklogWriteOverheadFactor = 0.25,
            MinimumSafetyMarginBytes = 100,
            BytesPerSpectrumPointEstimate = 15, // 1 * 15 = 15; 15 * 1.5 = 22.5 -> Ceiling 23
        };
        var monitor = new StubSpaceMonitor(() => 1000);
        var result = await LocalStorageCapacityEvaluator.EvaluatePreScanAsync(store, monitor, custom, expectedPointCount: 1);
        Assert.True(result.Sufficient);
        Assert.Equal(23L + 2L + 100L, result.RequiredBytes);
        Assert.Equal(2L, result.EstimatedBacklogWriteBytes);

        var invalidDbPath = Path.Combine(_tempDir, "neg-interval.db");
        var heldLock = AcquireLock(invalidDbPath);
        var invalidOptions = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = 1,
            Capacity = new LocalStorageCapacityOptions
            {
                InFlightSpaceCheckInterval = TimeSpan.FromMilliseconds(-1),
            },
        };
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            PhoenixResidentSession.StartStrictAsync(heldLock, invalidDbPath, invalidOptions));
    }

    private sealed class StubSpaceMonitor(Func<long> getFreeBytes) : ILocalStorageSpaceMonitor
    {
        private int _callCount;
        public int CallCount => Volatile.Read(ref _callCount);

        public long GetAvailableFreeBytes(string path)
        {
            Interlocked.Increment(ref _callCount);
            return getFreeBytes();
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtcNow) : TimeProvider
    {
        private long _utcNowTicks = initialUtcNow.ToUniversalTime().UtcTicks;

        public override DateTimeOffset GetUtcNow() =>
            new(Interlocked.Read(ref _utcNowTicks), TimeSpan.Zero);

        public void Advance(TimeSpan delta)
        {
            Interlocked.Add(ref _utcNowTicks, delta.Ticks);
        }
    }

    private sealed class ObservingSpoolStoreDecorator(
        ISpoolStore inner,
        Action<uint> onBeforeAppend) : ISpoolStore
    {
        public string DatabasePath => inner.DatabasePath;

        public Task AppendSpoolChunkAsync(
            string operationId,
            string streamId,
            uint chunkIndex,
            uint startPointIndex,
            uint pointCount,
            byte[] payload,
            string chunkDigest,
            bool isFinalChunk,
            CancellationToken cancellationToken = default)
        {
            onBeforeAppend(chunkIndex);
            return inner.AppendSpoolChunkAsync(
                operationId, streamId, chunkIndex, startPointIndex, pointCount, payload, chunkDigest, isFinalChunk, cancellationToken);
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
