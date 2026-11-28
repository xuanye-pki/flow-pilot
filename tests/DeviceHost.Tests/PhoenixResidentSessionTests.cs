using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;

namespace FlowPilot.Tests.DeviceHost;

public sealed class PhoenixResidentSessionTests : IAsyncDisposable
{
    private readonly string _tempDir;
    private readonly List<IAsyncDisposable> _disposables = [];

    public PhoenixResidentSessionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-phoenix-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var d in _disposables)
        {
            await d.DisposeAsync();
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

    private PhoenixVirtualInstrument StartSimulator(out SimulatorFaultController faults, Action<PhoenixInstrumentOptions>? configure = null)
    {
        var opts = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "SIM-L35-001",
            Model = "GA",
        };
        opts.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        configure?.Invoke(opts);

        faults = new SimulatorFaultController();
        var sim = new PhoenixVirtualInstrument(opts, faults: faults);
        sim.Start();
        _disposables.Add(sim);
        return sim;
    }

    private ISingleInstanceLock AcquireTempLock(string dbPath)
    {
        var lockDir = Path.Combine(_tempDir, "locks");
        return SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(dbPath),
            LockDirectory = lockDir,
        });
    }

    [Fact]
    public async Task StrictStartupOrderConnectsExclusiveControllerVerifiesHardwareIdentityAndOpensAcceptance()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "startup.db");
        using var heldLock = AcquireTempLock(dbPath);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        Assert.True(session.IsConnected);
        Assert.True(session.CanAcceptNewOrdinaryWork);
        Assert.Equal("SIM-L35-001", session.HardwareIdentity!.SerialNumber);
        Assert.Equal("0.4.5.18", session.HardwareIdentity.FirmwareVersion);
        Assert.Equal(1, session.Store.HostGeneration);
        Assert.Equal(1, session.Store.ConnectionGeneration);

        // Verify strict startup stages were executed in exact order.
        Assert.Equal(
            [
                StartupStage.LockVerified,
                StartupStage.DirectoryPermissionsVerified,
                StartupStage.SqliteOpenedAndRecovered,
                StartupStage.InstrumentConnectedAndLoggedIn,
                StartupStage.HardwareIdentityVerified,
                StartupStage.Reconciled,
            ],
            session.CompletedStartupStages);

        await session.GracefulLogoutAndCloseAsync();
        Assert.False(session.IsConnected);
    }

    [Fact]
    public async Task HardwareIdentityMismatchRefusesOpeningNewOrdinaryAcceptance()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "mismatch.db");
        using var heldLock = AcquireTempLock(dbPath);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "WRONG-SERIAL",
            CommandTimeout = TimeSpan.FromSeconds(3),
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options));
    }

    [Fact]
    public async Task IdleResidentConnectionRemainsUsablePastSimulatorIdleTimeout()
    {
        var sim = StartSimulator(out _, options => options.SessionIdleTimeout = TimeSpan.FromMilliseconds(400));
        var dbPath = Path.Combine(_tempDir, "idle-keepalive.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                IdleObservationInterval = TimeSpan.FromMilliseconds(50),
            });
        var originalGeneration = session.Store.ConnectionGeneration;

        await Task.Delay(TimeSpan.FromMilliseconds(1200));

        var observation = await session.ObserveIdleSystemStateAsync();
        Assert.True(observation.Succeeded, observation.ErrorDetail);
        Assert.Equal(originalGeneration, session.Store.ConnectionGeneration);
        Assert.True(session.CanAcceptNewOrdinaryWork);

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest(
            "PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-after-idle", "cmd-after-idle", "PassiveScan", "v1", digest,
            session.Store.HostGeneration, 200, 210, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, dispatch.JournalOutcome);
        Assert.NotNull(dispatch.CompletionTask);
        await dispatch.CompletionTask!.WaitAsync(TimeSpan.FromSeconds(5));
        var operation = await session.Store.GetOperationAsync("op-after-idle");
        Assert.NotNull(operation);
        Assert.Equal(JournalExecutionState.Completed, operation.State);
        Assert.Equal(11u, operation.ObservedPoints);
    }

    [Fact]
    public async Task IdleGetSysStateFailureDoesNotTriggerBlindDisconnectOrRetry()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "idle-obs.db");
        using var heldLock = AcquireTempLock(dbPath);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromMilliseconds(250),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        var initialConnGen = session.Store.ConnectionGeneration;

        // Inject a single silent drop on GetSysState -> observation fails, but resident connection MUST stay open!
        faults.InjectCommandFault(PhoenixCommandIds.GetSysState, new CommandFaultRule(DropSilently: true, RemainingCount: 1));

        var failedObs = await session.ObserveIdleSystemStateAsync();
        Assert.False(failedObs.Succeeded);
        Assert.True(session.IsConnected);
        Assert.Equal(initialConnGen, session.Store.ConnectionGeneration);

        // Next observation succeeds on the SAME resident connection without reconnecting.
        var okObs = await session.ObserveIdleSystemStateAsync();
        Assert.True(okObs.Succeeded);
        Assert.Equal(PhoenixSystemState.Idle, okObs.SystemState);
        Assert.Equal(initialConnGen, session.Store.ConnectionGeneration);
    }

    [Fact]
    public async Task JournalWriteFailureBlocksSdkInvocationAndPassiveScanSpoolsPoints()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "scan.db");
        using var heldLock = AcquireTempLock(dbPath);

        var failNextJournal = true;
        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            options,
            journalDecorator: inner => new FaultingCommandJournalDecorator(inner, _ => failNextJournal));

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);

        // 1. Journal write failure -> refuses to touch SDK!
        var failedDispatch = await session.DispatchPassiveScanAsync(
            new PassiveScanDispatchCommand(
                "op-fail", "cmd-fail", "PassiveScan", "v1", digest,
                session.Store.HostGeneration, 200, 210, 1, PhoenixScanSpeed.Speed480));

        Assert.Equal(PreInvokeJournalOutcome.JournalWriteFailed, failedDispatch.JournalOutcome);
        Assert.Null(await session.Store.GetOperationAsync("op-fail"));

        // 2. Allow journal write -> scan runs and spools discrete wavelength points.
        failNextJournal = false;
        var okDispatch = await session.DispatchPassiveScanAsync(
            new PassiveScanDispatchCommand(
                "op-scan-1", "cmd-scan-1", "PassiveScan", "v1", digest,
                session.Store.HostGeneration, 200, 210, 1, PhoenixScanSpeed.Speed480));

        Assert.Equal(PreInvokeJournalOutcome.Journaled, okDispatch.JournalOutcome);
        Assert.NotNull(okDispatch.CompletionTask);
        await okDispatch.CompletionTask!;

        var op = await session.Store.GetOperationAsync("op-scan-1");
        Assert.NotNull(op);
        Assert.Equal(JournalExecutionState.Completed, op.State);
        Assert.True(op.ObservedPoints >= 11);

        var batch = await session.Store.FetchSpoolChunksAsync("op-scan-1", "primary", 0, 64, 1024 * 1024);
        Assert.NotEmpty(batch.Chunks);
        Assert.True(batch.Chunks[^1].IsFinalChunk);
    }

    [Fact]
    public async Task StopTimeoutTriggersControlledFaultIsolationDisconnect()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "stop-timeout.db");
        using var heldLock = AcquireTempLock(dbPath);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            StopTimeout = TimeSpan.FromMilliseconds(250),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);

        // Pause scan mid-flight so Stop is guaranteed to hit an active scan.
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 3);
        faults.InjectCommandFault(PhoenixCommandIds.CancelStop, new CommandFaultRule(DropSilently: true, RemainingCount: 1));

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 260, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await session.DispatchPassiveScanAsync(
            new PassiveScanDispatchCommand(
                "op-stop-iso", "cmd-stop-iso", "PassiveScan", "v1", digest,
                session.Store.HostGeneration, 200, 260, 1, PhoenixScanSpeed.Speed480));

        Assert.Equal(PreInvokeJournalOutcome.Journaled, dispatch.JournalOutcome);
        await barrier.WaitUntilReachedAsync(CancellationToken.None);

        var stopResult = await session.DispatchStopAsync("stop-1", "op-stop-iso", "operator-stop");
        Assert.Equal(StopExecutionStatus.TimedOutIsolated, stopResult.Status);
        Assert.False(session.IsConnected); // Controlled fault isolation closed TCP!

        barrier.Release();
        if (dispatch.CompletionTask is not null)
        {
            await dispatch.CompletionTask;
        }
    }

    private sealed class FaultingCommandJournalDecorator(
        ICommandJournal inner,
        Func<string, bool> shouldFailPreInvoke) : ICommandJournal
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

        public Task<PreInvokeJournalResult> TryJournalPreInvokeAsync(
            string operationId, string deviceCommandId, string actionType, string actionVersion,
            string semanticDigest, long? expectedHostGeneration = null, CancellationToken cancellationToken = default)
        {
            if (shouldFailPreInvoke(deviceCommandId))
            {
                return Task.FromResult(new PreInvokeJournalResult(
                    PreInvokeJournalOutcome.JournalWriteFailed, null, "Seam B injected journal write failure."));
            }

            return inner.TryJournalPreInvokeAsync(operationId, deviceCommandId, actionType, actionVersion, semanticDigest, expectedHostGeneration, cancellationToken);
        }

        public Task<PreInvokeJournalResult> TryJournalStopAsync(string stopOperationId, string targetOperationId, string reason, string? technicalOriginSummary = null, CancellationToken cancellationToken = default)
            => inner.TryJournalStopAsync(stopOperationId, targetOperationId, reason, technicalOriginSummary, cancellationToken);

        public Task TransitionOperationStateAsync(string operationId, JournalExecutionState newState, uint? observedPoints = null, bool? evidenceGap = null, string? detail = null, CancellationToken cancellationToken = default)
            => inner.TransitionOperationStateAsync(operationId, newState, observedPoints, evidenceGap, detail, cancellationToken);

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
}
