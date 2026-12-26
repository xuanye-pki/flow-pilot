using System.Net;
using System.Net.Sockets;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Protocol.V1;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.InstrumentSimulator.Spectra;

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
        Assert.True((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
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

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        Assert.False(session.IsConnected);
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        Assert.Equal(InstrumentLinkState.HardwareIdentityMismatch, session.CurrentInstrumentLinkState);
        var elig = await session.EvaluateExecutionEligibilityAsync();
        Assert.False(elig.CanExecuteNewScan);
        Assert.Contains(elig.BlockingReasons, r => r.Code == HostBlockingReasonCode.HardwareIdentityMismatch);
    }

    [Fact]
    public async Task RuntimeReconnectHardwareIdentityMismatchStopsAutoRetryAndHardBlocks()
    {
        var freePort = GetFreeTcpPort();
        var sim = StartSimulator(out _, o =>
        {
            o.Port = freePort;
            o.SerialNumber = "SIM-EXPECTED-001";
            o.Model = "GA";
        });
        var dbPath = Path.Combine(_tempDir, "runtime-mismatch.db");
        using var heldLock = AcquireTempLock(dbPath);
        var fakeTime = new TestFakeTimeProvider(new DateTimeOffset(2026, 11, 28, 4, 20, 0, TimeSpan.Zero));

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = freePort,
            ExpectedSerialNumber = "SIM-EXPECTED-001",
            ExpectedModel = "GA",
            ConnectTimeout = TimeSpan.FromMilliseconds(200),
            CommandTimeout = TimeSpan.FromSeconds(2),
            FastReconnectWindow = TimeSpan.FromSeconds(5),
            FastReconnectBackoffs = [TimeSpan.FromMilliseconds(200)],
            OfflineRetryInterval = TimeSpan.FromSeconds(2),
            IdleObservationInterval = TimeSpan.FromSeconds(30),
            TimeProvider = fakeTime,
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        Assert.True((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        var initialConnGen = session.Store.ConnectionGeneration;

        // Disconnect expected instrument and swap in an instrument with a mismatched model/serial on the same port.
        await sim.DisposeAsync();
        var obs = await session.ObserveIdleSystemStateAsync();
        Assert.False(obs.Succeeded);
        Assert.Equal(InstrumentLinkState.ReconnectingFast, session.CurrentInstrumentLinkState);

        var wrongSim = StartSimulator(out _, o =>
        {
            o.Port = freePort;
            o.SerialNumber = "SIM-WRONG-999";
            o.Model = "GB";
        });

        await AdvanceUntilAsync(
            fakeTime,
            TimeSpan.FromMilliseconds(200),
            () => session.CurrentInstrumentLinkState == InstrumentLinkState.HardwareIdentityMismatch);

        Assert.False(session.IsConnected);
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        Assert.Equal(initialConnGen, session.Store.ConnectionGeneration);

        // Even if the expected instrument is restored later, auto-retry MUST remain stopped in hard-block state.
        await wrongSim.DisposeAsync();
        StartSimulator(out _, o =>
        {
            o.Port = freePort;
            o.SerialNumber = "SIM-EXPECTED-001";
            o.Model = "GA";
        });

        fakeTime.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(100);
        Assert.False(session.IsConnected);
        Assert.Equal(InstrumentLinkState.HardwareIdentityMismatch, session.CurrentInstrumentLinkState);
        var elig = await session.EvaluateExecutionEligibilityAsync();
        Assert.False(elig.CanExecuteNewScan);
        Assert.Contains(elig.BlockingReasons, r => r.Code == HostBlockingReasonCode.HardwareIdentityMismatch);
    }

    [Fact]
    public async Task MidScanDisconnectEntersReconnectAndKeepsRecoveryConfirmationRequiredAfterReconnect()
    {
        var freePort = GetFreeTcpPort();
        var sim = StartSimulator(out var faults, o => o.Port = freePort);
        var dbPath = Path.Combine(_tempDir, "midscan-disconnect.db");
        using var heldLock = AcquireTempLock(dbPath);
        var fakeTime = new TestFakeTimeProvider(new DateTimeOffset(2026, 11, 28, 4, 30, 0, TimeSpan.Zero));

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = freePort,
            ExpectedSerialNumber = "SIM-L35-001",
            ExpectedModel = "GA",
            ConnectTimeout = TimeSpan.FromMilliseconds(200),
            CommandTimeout = TimeSpan.FromSeconds(2),
            FastReconnectWindow = TimeSpan.FromSeconds(5),
            FastReconnectBackoffs = [TimeSpan.FromMilliseconds(200)],
            OfflineRetryInterval = TimeSpan.FromSeconds(2),
            IdleObservationInterval = TimeSpan.FromSeconds(30),
            TimeProvider = fakeTime,
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        var oldConnSessionId = session.Store.ConnectionSessionId;
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 3);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 220, 1, (uint)PhoenixScanSpeed.Speed480);

        var dispatch = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-midscan-disc", "cmd-midscan-disc", "PassiveScan", "v1", digest,
            session.Store.HostGeneration, 200, 220, 1, PhoenixScanSpeed.Speed480));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, dispatch.JournalOutcome);

        await barrier.WaitUntilReachedAsync(CancellationToken.None);
        faults.InjectDisconnectBeforePassiveRead(readOrdinal: 1);
        barrier.Release();
        await dispatch.CompletionTask!;

        Assert.False(session.IsConnected);
        Assert.True(session.Journal.RequiresRecoveryConfirmationFlag);
        Assert.Equal(InstrumentLinkState.ReconnectingFast, session.CurrentInstrumentLinkState);

        // Wait for reconnect on the still-listening simulator -> TCP reconnects and mints new ConnectionSessionId,
        // but CanExecuteNewScan MUST remain false until Server confirms recovery!
        await AdvanceUntilAsync(
            fakeTime,
            TimeSpan.FromMilliseconds(200),
            () => session.IsConnected && !string.Equals(session.Store.ConnectionSessionId, oldConnSessionId, StringComparison.Ordinal));
        Assert.Equal(InstrumentLinkState.Connected, session.CurrentInstrumentLinkState);
        Assert.NotEqual(oldConnSessionId, session.Store.ConnectionSessionId);
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        // Even after spool drains, RequiresRecoveryConfirmationFlag keeps CanExecuteNewScan closed until Server confirms.
        await session.Spool.AckSpoolRangeAsync("op-midscan-disc", "primary", 0, 100);
        var eligBeforeConfirm = await session.EvaluateExecutionEligibilityAsync();
        Assert.False(eligBeforeConfirm.CanExecuteNewScan);
        Assert.Contains(eligBeforeConfirm.BlockingReasons, r => r.Code == HostBlockingReasonCode.RecoveryConfirmationRequired);
    }

    [Fact]
    public async Task PollingTimeoutHoldPreservesTcpAndManualRebuildMintsNewSessionWithoutBypassingUnknownGate()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "polling-timeout-rebuild.db");
        using var heldLock = AcquireTempLock(dbPath);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromMilliseconds(250),
            StopTimeout = TimeSpan.FromSeconds(2),
            IdleObservationInterval = TimeSpan.FromSeconds(30),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        var oldConnSessionId = session.Store.ConnectionSessionId;
        var oldConnGen = session.Store.ConnectionGeneration;

        // 1. Trigger pure polling timeout mid-scan -> preserves TCP connection, marks POLLING_TIMEOUT_HOLD.
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 3);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 220, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-poll-timeout", "cmd-poll-timeout", "PassiveScan", "v1", digest,
            session.Store.HostGeneration, 200, 220, 1, PhoenixScanSpeed.Speed480));
        await barrier.WaitUntilReachedAsync(CancellationToken.None);

        faults.InjectCommandFault(PhoenixCommandIds.ScanPassiveRead, new CommandFaultRule(DropSilently: true, RemainingCount: 1));
        barrier.Release();
        await dispatch.CompletionTask!;

        Assert.True(session.IsConnected);
        Assert.Equal(InstrumentLinkState.PollingTimeoutHold, session.CurrentInstrumentLinkState);
        var holdElig = await session.EvaluateExecutionEligibilityAsync();
        Assert.False(holdElig.CanExecuteNewScan);
        Assert.Contains(holdElig.BlockingReasons, r => r.Code == HostBlockingReasonCode.InstrumentPollingTimeoutHold);
        Assert.Contains(holdElig.BlockingReasons, r => r.Code == HostBlockingReasonCode.UnconfirmedUnknownOperation);

        // Reset simulator faults and let rebuild reconnect cleanly.
        faults.Reset();
        var rebuild = await session.RebuildInstrumentSessionAsync("Operator inspected scan evidence");
        Assert.True(rebuild.Accepted);
        Assert.True(rebuild.Succeeded, rebuild.Detail);
        Assert.Equal(InstrumentLinkState.Connected, rebuild.InstrumentLinkState);
        Assert.NotEqual(oldConnSessionId, rebuild.ConnectionSessionId);
        Assert.Equal(oldConnGen + 1, rebuild.ConnectionGeneration);
        Assert.True(session.IsConnected);
        Assert.Equal(InstrumentLinkState.Connected, session.CurrentInstrumentLinkState);
        Assert.Equal(PhoenixSystemState.Idle, session.LastObservedSystemState);

        // Pending Unknown / confirmation gate MUST NOT be bypassed by RebuildInstrumentSession!
        var afterRebuildElig = await session.EvaluateExecutionEligibilityAsync();
        Assert.False(afterRebuildElig.CanExecuteNewScan);
        Assert.Contains(afterRebuildElig.BlockingReasons, r => r.Code == HostBlockingReasonCode.UnconfirmedUnknownOperation);
        Assert.DoesNotContain(afterRebuildElig.BlockingReasons, r => r.Code == HostBlockingReasonCode.InstrumentPollingTimeoutHold);
    }

    [Fact]
    public async Task RebuildInstrumentSessionRejectsWhenActiveScanIsInProgressAndRecoversFromIdleTimeoutHold()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "rebuild-idle-hold.db");
        using var heldLock = AcquireTempLock(dbPath);

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromMilliseconds(250),
            IdleObservationInterval = TimeSpan.FromSeconds(30),
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);

        // 1. Reject rebuild while an active scan is running.
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 2);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);
        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-active-rebuild", "cmd-active-rebuild", "PassiveScan", "v1", digest,
            session.Store.HostGeneration, 200, 210, 1, PhoenixScanSpeed.Speed480));
        await barrier.WaitUntilReachedAsync(CancellationToken.None);

        var rejectedRebuild = await session.RebuildInstrumentSessionAsync("Should reject while active");
        Assert.False(rejectedRebuild.Accepted);
        Assert.False(rejectedRebuild.Succeeded);

        barrier.Release();
        await scan.CompletionTask!;

        // 2. Idle GetSysState timeout -> POLLING_TIMEOUT_HOLD without Unknown -> rebuild restores CanExecuteNewScan!
        faults.InjectCommandFault(PhoenixCommandIds.GetSysState, new CommandFaultRule(DropSilently: true, RemainingCount: 1));
        var failedObs = await session.ObserveIdleSystemStateAsync();
        Assert.False(failedObs.Succeeded);
        Assert.Equal(InstrumentLinkState.PollingTimeoutHold, session.CurrentInstrumentLinkState);

        var beforeConnGen = session.Store.ConnectionGeneration;
        var okRebuild = await session.RebuildInstrumentSessionAsync("Clear idle polling timeout hold");
        Assert.True(okRebuild.Accepted);
        Assert.True(okRebuild.Succeeded, okRebuild.Detail);
        Assert.Equal(InstrumentLinkState.Connected, okRebuild.InstrumentLinkState);
        Assert.Equal(beforeConnGen + 1, okRebuild.ConnectionGeneration);
        Assert.True((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        var elig = await session.EvaluateExecutionEligibilityAsync();
        Assert.True(elig.CanExecuteNewScan);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PassiveScanForwardsSampleLabelToSimulatorOnlyWhenEnabled(bool enabled)
    {
        var opts = new PhoenixInstrumentOptions { Port = 0, SerialNumber = "SIM-L35-001", Model = "GA" };
        opts.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        var spectra = new InMemorySpectrumSource();
        spectra.Register("chianti-1", InMemorySpectrumSource.CreateFlatAbsorbance("chianti-1", 190, 1100, 1, 0.8));
        var sim = new PhoenixVirtualInstrument(opts, spectra);
        var received = new System.Collections.Concurrent.ConcurrentQueue<PhoenixCommandId>();
        sim.CommandReceived += received.Enqueue;
        sim.Start();
        _disposables.Add(sim);

        var dbPath = Path.Combine(_tempDir, $"sample-label-{enabled}.db");
        using var heldLock = AcquireTempLock(dbPath);
        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromSeconds(3),
            IdleObservationInterval = TimeSpan.FromSeconds(30),
            SendSimulatorScanSampleName = enabled,
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 205, 1, (uint)PhoenixScanSpeed.Speed480);
        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-sample-label", "cmd-sample-label", "PassiveScan", "v1", digest,
            session.Store.HostGeneration, 200, 205, 1, PhoenixScanSpeed.Speed480, SampleLabel: " chianti-1 "));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);
        await scan.CompletionTask!;

        Assert.Equal(enabled, received.Contains(new PhoenixCommandId(0xFE, 0x01)));
        Assert.Equal(enabled, sim.State.LastScanSpectrumName == "chianti-1");
        Assert.Equal(JournalExecutionState.Completed, (await session.Journal.GetOperationAsync("op-sample-label"))?.State);
    }

    [Fact]
    public async Task SimulatorSampleSelectionTimeoutHoldsLinkAndSkipsScanStart()
    {
        var opts = new PhoenixInstrumentOptions { Port = 0, SerialNumber = "SIM-L35-001", Model = "GA" };
        opts.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        var faults = new SimulatorFaultController();
        var sim = new PhoenixVirtualInstrument(opts, faults: faults);
        var received = new System.Collections.Concurrent.ConcurrentQueue<PhoenixCommandId>();
        sim.CommandReceived += received.Enqueue;
        sim.Start();
        _disposables.Add(sim);

        var dbPath = Path.Combine(_tempDir, "sample-label-timeout.db");
        using var heldLock = AcquireTempLock(dbPath);
        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            CommandTimeout = TimeSpan.FromMilliseconds(500),
            IdleObservationInterval = TimeSpan.FromSeconds(30),
            SendSimulatorScanSampleName = true,
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        received.Clear();
        faults.InjectCommandFault(new PhoenixCommandId(0xFE, 0x01), new CommandFaultRule(DropSilently: true, RemainingCount: 1));
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 205, 1, (uint)PhoenixScanSpeed.Speed480);
        var scan = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-sample-timeout", "cmd-sample-timeout", "PassiveScan", "v1", digest,
            session.Store.HostGeneration, 200, 205, 1, PhoenixScanSpeed.Speed480, SampleLabel: "chianti-1"));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, scan.JournalOutcome);
        await scan.CompletionTask!;

        Assert.Equal(InstrumentLinkState.PollingTimeoutHold, session.CurrentInstrumentLinkState);
        Assert.Equal(JournalExecutionState.NotExecuted, (await session.Journal.GetOperationAsync("op-sample-timeout"))?.State);
        Assert.DoesNotContain(PhoenixCommandIds.ScanPassive, received);
        Assert.DoesNotContain(PhoenixCommandIds.SetScanSpeed, received);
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
        Assert.True((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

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

    [Fact]
    public async Task StartupOfflineToleranceTransitionsFastReconnectToOfflineRetryingAndConnectsWhenInstrumentAppears()
    {
        var freePort = GetFreeTcpPort();
        var dbPath = Path.Combine(_tempDir, "startup-offline.db");
        using var heldLock = AcquireTempLock(dbPath);
        var fakeTime = new TestFakeTimeProvider(new DateTimeOffset(2026, 11, 28, 4, 0, 0, TimeSpan.Zero));

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = freePort,
            ExpectedSerialNumber = "SIM-L35-001",
            ExpectedModel = "GA",
            ConnectTimeout = TimeSpan.FromMilliseconds(150),
            CommandTimeout = TimeSpan.FromSeconds(2),
            FastReconnectWindow = TimeSpan.FromSeconds(5),
            FastReconnectBackoffs = [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)],
            OfflineRetryInterval = TimeSpan.FromSeconds(10),
            IdleObservationInterval = TimeSpan.FromSeconds(30),
            TimeProvider = fakeTime,
        };

        // 1. Instrument unreachable at startup -> StartStrictAsync MUST succeed and enter RECONNECTING_FAST!
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        Assert.False(session.IsConnected);
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        Assert.Equal(InstrumentLinkState.ReconnectingFast, session.CurrentInstrumentLinkState);
        Assert.Equal(
            [
                StartupStage.LockVerified,
                StartupStage.DirectoryPermissionsVerified,
                StartupStage.SqliteOpenedAndRecovered,
            ],
            session.CompletedStartupStages);

        var fastElig = await session.EvaluateExecutionEligibilityAsync();
        Assert.False(fastElig.CanExecuteNewScan);
        Assert.Contains(fastElig.BlockingReasons, r => r.Code == HostBlockingReasonCode.InstrumentReconnecting);

        // 2. Advance TimeProvider past 5s FastReconnectWindow -> transitions to OFFLINE_RETRYING.
        await AdvanceUntilAsync(fakeTime, TimeSpan.FromSeconds(1), () => session.CurrentInstrumentLinkState == InstrumentLinkState.OfflineRetrying);
        var offlineElig = await session.EvaluateExecutionEligibilityAsync();
        Assert.False(offlineElig.CanExecuteNewScan);
        Assert.Equal(InstrumentLinkState.OfflineRetrying, offlineElig.InstrumentLinkState);
        Assert.Contains(offlineElig.BlockingReasons, r => r.Code == HostBlockingReasonCode.InstrumentOffline);

        // 3. Start instrument on the configured port and advance past OfflineRetryInterval -> connects, logs in, verifies identity & Idle, opens scan acceptance!
        var sim = StartSimulator(out _, o => o.Port = freePort);
        Assert.Equal(freePort, sim.Port);

        await AdvanceUntilAsync(fakeTime, TimeSpan.FromSeconds(10), async () => session.IsConnected && (await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        Assert.Equal(InstrumentLinkState.Connected, session.CurrentInstrumentLinkState);
        Assert.Equal("SIM-L35-001", session.HardwareIdentity!.SerialNumber);
        Assert.True(session.Store.ConnectionGeneration >= 1);
        Assert.False(session.Journal.RequiresRecoveryConfirmationFlag);

        var readyElig = await session.EvaluateExecutionEligibilityAsync();
        Assert.True(readyElig.CanExecuteNewScan);
        Assert.Empty(readyElig.BlockingReasons);
    }

    [Fact]
    public async Task IdleTcpDisconnectAutoRecoversWithinFastWindowWithoutTriggeringRecoveryConfirmation()
    {
        var freePort = GetFreeTcpPort();
        var sim = StartSimulator(out _, o => o.Port = freePort);
        var dbPath = Path.Combine(_tempDir, "idle-disconnect-autorecover.db");
        using var heldLock = AcquireTempLock(dbPath);
        var fakeTime = new TestFakeTimeProvider(new DateTimeOffset(2026, 11, 28, 4, 10, 0, TimeSpan.Zero));

        var options = new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = freePort,
            ExpectedSerialNumber = "SIM-L35-001",
            ExpectedModel = "GA",
            ConnectTimeout = TimeSpan.FromMilliseconds(200),
            CommandTimeout = TimeSpan.FromSeconds(2),
            FastReconnectWindow = TimeSpan.FromSeconds(5),
            FastReconnectBackoffs = [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)],
            OfflineRetryInterval = TimeSpan.FromSeconds(10),
            IdleObservationInterval = TimeSpan.FromSeconds(30),
            TimeProvider = fakeTime,
        };

        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, options);
        var oldConnSessionId = session.Store.ConnectionSessionId;
        var oldConnGen = session.Store.ConnectionGeneration;
        Assert.True((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        // Drop simulator TCP while completely idle, then detect via idle observation.
        await sim.DisposeAsync();
        var obs = await session.ObserveIdleSystemStateAsync();
        Assert.False(obs.Succeeded);
        Assert.False(session.IsConnected);
        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        Assert.Equal(InstrumentLinkState.ReconnectingFast, session.CurrentInstrumentLinkState);
        Assert.False(session.Journal.RequiresRecoveryConfirmationFlag);
        Assert.False(session.Journal.HasUnreconciledState);

        // Bring simulator back on same port within the 5s fast window.
        StartSimulator(out _, o => o.Port = freePort);
        await AdvanceUntilAsync(fakeTime, TimeSpan.FromMilliseconds(500), async () => session.IsConnected && (await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        Assert.Equal(InstrumentLinkState.Connected, session.CurrentInstrumentLinkState);
        Assert.False(session.Journal.RequiresRecoveryConfirmationFlag);
        Assert.False(session.Journal.HasUnreconciledState);
        Assert.NotEqual(oldConnSessionId, session.Store.ConnectionSessionId);
        Assert.True(session.Store.ConnectionGeneration > oldConnGen);

        var elig = await session.EvaluateExecutionEligibilityAsync();
        Assert.True(elig.CanExecuteNewScan);
        Assert.Empty(elig.BlockingReasons);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static Task AdvanceUntilAsync(
        TestFakeTimeProvider timeProvider,
        TimeSpan step,
        Func<bool> condition,
        int maxSteps = 40)
        => AdvanceUntilAsync(timeProvider, step, () => Task.FromResult(condition()), maxSteps);

    private static async Task AdvanceUntilAsync(
        TestFakeTimeProvider timeProvider,
        TimeSpan step,
        Func<Task<bool>> condition,
        int maxSteps = 40)
    {
        for (var i = 0; i < maxSteps; i++)
        {
            if (await condition())
            {
                return;
            }

            timeProvider.Advance(step);
            // Allow background reconnect tasks to run through TCP/gRPC awaits.
            for (var j = 0; j < 20; j++)
            {
                if (await condition())
                {
                    return;
                }

                await Task.Delay(25);
            }
        }

        Assert.True(await condition(), "Condition was not satisfied within expected TimeProvider advances.");
    }

    private sealed class TestFakeTimeProvider(DateTimeOffset initialUtcNow) : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<FakeTimer> _timers = [];
        private long _utcTicks = initialUtcNow.ToUniversalTime().UtcTicks;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock)
            {
                return new DateTimeOffset(_utcTicks, TimeSpan.Zero);
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state, dueTime, period);
            lock (_lock)
            {
                _timers.Add(timer);
            }

            if (dueTime == TimeSpan.Zero)
            {
                timer.Invoke();
            }

            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            List<FakeTimer> toFire = [];
            lock (_lock)
            {
                _utcTicks += delta.Ticks;
                var now = _utcTicks;
                foreach (var t in _timers)
                {
                    if (!t.Disposed && t.DueTicks <= now)
                    {
                        toFire.Add(t);
                        if (t.PeriodTicks > 0)
                        {
                            t.DueTicks = now + t.PeriodTicks;
                        }
                        else
                        {
                            t.DueTicks = long.MaxValue;
                        }
                    }
                }
            }

            foreach (var t in toFire)
            {
                t.Invoke();
            }
        }

        internal void Remove(FakeTimer timer)
        {
            lock (_lock)
            {
                _timers.Remove(timer);
            }
        }

        internal long CurrentTicks
        {
            get { lock (_lock) return _utcTicks; }
        }

        internal sealed class FakeTimer : ITimer
        {
            private readonly TestFakeTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;

            public FakeTimer(
                TestFakeTimeProvider owner,
                TimerCallback callback,
                object? state,
                TimeSpan dueTime,
                TimeSpan period)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                Change(dueTime, period);
            }

            public long DueTicks { get; set; } = long.MaxValue;
            public long PeriodTicks { get; private set; } = -1;
            public bool Disposed { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (Disposed) return false;
                DueTicks = dueTime == Timeout.InfiniteTimeSpan
                    ? long.MaxValue
                    : _owner.CurrentTicks + Math.Max(0, dueTime.Ticks);
                PeriodTicks = period == Timeout.InfiniteTimeSpan || period <= TimeSpan.Zero
                    ? -1
                    : period.Ticks;
                return true;
            }

            public void Invoke() => ThreadPool.QueueUserWorkItem(_ => _callback(_state));

            public void Dispose()
            {
                Disposed = true;
                _owner.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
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

    [Fact]
    public async Task DispatchPassiveScanRejectsStalePermitWhenRevokedDuringJournalWrite()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "revoke-during-journal.db");
        using var heldLock = AcquireTempLock(dbPath);
        var enteredJournal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseJournal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                ExpectedSerialNumber = "SIM-L35-001",
                ExpectedModel = "GA",
                CommandTimeout = TimeSpan.FromSeconds(5),
                IdleObservationInterval = TimeSpan.FromSeconds(30),
            },
            journalDecorator: inner => new PausingJournalDecorator(inner, enteredJournal, releaseJournal));

        session.UpdateActivePermitBinding("access-1", 5);
        session.SetCanAcceptNewOrdinaryWork(true);

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest(
            "PassiveScan", "v1", 200, 205, 1, (uint)PhoenixScanSpeed.Speed480);

        var dispatchTask = session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-revoke-journal",
            "cmd-revoke-journal",
            "PassiveScan",
            "v1",
            digest,
            session.Store.HostGeneration,
            200,
            205,
            1,
            PhoenixScanSpeed.Speed480,
            ExpectedConnectionSessionId: session.Store.ConnectionSessionId,
            FrozenPermit: new FrozenScanPermit(
                session.Store.HostSessionId,
                session.Store.ConnectionSessionId,
                "access-1",
                5)));

        await enteredJournal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Revoke AuthorityEpoch while DispatchPassiveScanAsync is awaiting Journal persistence.
        session.UpdateActivePermitBinding("access-1", 6);
        releaseJournal.TrySetResult();

        var outcome = await dispatchTask;
        Assert.True(outcome.StalePermit);
        Assert.Null(outcome.CompletionTask);
        Assert.Null(session.ActiveOperationId);

        var persisted = await session.Journal.GetOperationAsync("op-revoke-journal");
        Assert.NotNull(persisted);
        Assert.Equal(JournalExecutionState.NotExecuted, persisted!.State);
        Assert.Equal(0u, persisted.ObservedPoints);
    }

    [Fact]
    public async Task RunPassiveScanLoopRejectsRevokedPermitAfterAcquiringSerialChannelWithoutInvokingInstrument()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "revoke-on-serial-wait.db");
        using var heldLock = AcquireTempLock(dbPath);

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                ExpectedSerialNumber = "SIM-L35-001",
                ExpectedModel = "GA",
                CommandTimeout = TimeSpan.FromSeconds(5),
                IdleObservationInterval = TimeSpan.FromSeconds(30),
            });

        session.UpdateActivePermitBinding("access-1", 10);
        session.SetCanAcceptNewOrdinaryWork(true);

        // Hold _serialChannel via a delayed GetSysState observation so the queued scan waits on _serialChannel.
        faults.InjectFrameInterference(
            PhoenixCommandIds.GetSysState,
            new FrameInterferenceRule(ResponseDelay: TimeSpan.FromMilliseconds(300), RemainingCount: 1));
        var idleObsTask = session.ObserveIdleSystemStateAsync();
        await Task.Delay(40);

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest(
            "PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-revoke-serial",
            "cmd-revoke-serial",
            "PassiveScan",
            "v1",
            digest,
            session.Store.HostGeneration,
            200,
            210,
            1,
            PhoenixScanSpeed.Speed480,
            ExpectedConnectionSessionId: session.Store.ConnectionSessionId,
            FrozenPermit: new FrozenScanPermit(
                session.Store.HostSessionId,
                session.Store.ConnectionSessionId,
                "access-1",
                10)));

        Assert.Equal(PreInvokeJournalOutcome.Journaled, dispatch.JournalOutcome);
        Assert.NotNull(dispatch.CompletionTask);

        // Revoke the permit while RunPassiveScanLoopAsync is waiting to acquire _serialChannel.
        session.UpdateActivePermitBinding(string.Empty, 0);
        session.SetCanAcceptNewOrdinaryWork(false);

        var idleObs = await idleObsTask;
        Assert.True(idleObs.Succeeded);
        await dispatch.CompletionTask!;

        Assert.Null(session.ActiveOperationId);
        var record = await session.Journal.GetOperationAsync("op-revoke-serial");
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.NotExecuted, record!.State);
        Assert.Equal(0u, record.ObservedPoints);
    }

    [Fact]
    public async Task StartStrictAsyncSerializesInitialHandshakeAgainstShortIdleObservationInterval()
    {
        var sim = StartSimulator(out var faults);
        var dbPath = Path.Combine(_tempDir, "handshake-serial.db");
        using var heldLock = AcquireTempLock(dbPath);

        faults.InjectFrameInterference(
            PhoenixCommandIds.UserLogin,
            new FrameInterferenceRule(ResponseDelay: TimeSpan.FromMilliseconds(150), RemainingCount: 1));
        faults.InjectFrameInterference(
            PhoenixCommandIds.GetSysInfo,
            new FrameInterferenceRule(ResponseDelay: TimeSpan.FromMilliseconds(150), RemainingCount: 1));

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                ExpectedSerialNumber = "SIM-L35-001",
                ExpectedModel = "GA",
                CommandTimeout = TimeSpan.FromSeconds(5),
                IdleObservationInterval = TimeSpan.FromMilliseconds(20),
            });

        Assert.True(session.IsConnected);
        Assert.Contains(StartupStage.Reconciled, session.CompletedStartupStages);
        Assert.Equal("SIM-L35-001", session.HardwareIdentity?.SerialNumber);

        var obs = await session.ObserveIdleSystemStateAsync();
        Assert.True(obs.Succeeded);
        Assert.Equal(PhoenixSystemState.Idle, obs.SystemState);
    }

    [Fact]
    public async Task ApplyServerGateUpdateAsyncPersistsConfirmedOperationsEvenWhenAllowedIsFalse()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "coalesced-gate-confirm.db");
        var opId = Guid.NewGuid().ToString("D");
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest(
            "PassiveScan", "v1", 200, 205, 1, (uint)PhoenixScanSpeed.Speed480);

        await using (var preStore = await DeviceHostStore.OpenAndRecoverAsync(dbPath))
        {
            await preStore.TryJournalPreInvokeAsync(opId, Guid.NewGuid().ToString("D"), "PassiveScan", "v1", digest, preStore.HostGeneration);
            await preStore.TransitionOperationStateAsync(opId, JournalExecutionState.InFlight, observedPoints: 2);
        }

        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                ExpectedSerialNumber = "SIM-L35-001",
                ExpectedModel = "GA",
                CommandTimeout = TimeSpan.FromSeconds(5),
                IdleObservationInterval = TimeSpan.FromSeconds(30),
            });

        Assert.Contains(opId, session.Journal.RecoveredUnknownOperationIds);

        var confirmedAt = new DateTimeOffset(2026, 11, 28, 6, 0, 0, TimeSpan.Zero);
        await session.ApplyServerGateUpdateAsync(
            allowed: false,
            reason: "Coalesced revocation after confirmation",
            confirmedOperationIds: [opId],
            confirmationId: "conf-coalesced-1",
            confirmedAtUtc: confirmedAt);

        Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        Assert.Empty(session.Journal.RecoveredUnknownOperationIds);

        var confirmed = await session.Journal.GetConfirmedRecoveryOperationsAsync();
        var record = Assert.Single(confirmed);
        Assert.Equal(opId, record.OperationId);
        Assert.Equal("conf-coalesced-1", record.ConfirmationId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunPassiveScanLoopRejectsRevokedPermitDuringInFlightTransitionWithoutPhysicalInvoke(bool revokeByEpoch)
    {
        var sim = StartSimulator(out _);
        sim.State.SetScanSpeed(PhoenixScanSpeed.Speed480);

        var dbPath = Path.Combine(_tempDir, $"revoke-inflight-{revokeByEpoch}.db");
        using var heldLock = AcquireTempLock(dbPath);
        var enteredInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                ExpectedSerialNumber = "SIM-L35-001",
                ExpectedModel = "GA",
                CommandTimeout = TimeSpan.FromSeconds(5),
                IdleObservationInterval = TimeSpan.FromSeconds(30),
            },
            journalDecorator: inner => new PausingJournalDecorator(
                inner,
                enteredInFlight,
                releaseInFlight,
                pauseOnTransitionState: JournalExecutionState.InFlight));

        session.UpdateActivePermitBinding("access-1", 10);
        session.SetCanAcceptNewOrdinaryWork(true);

        var opId = $"op-revoke-inflight-{revokeByEpoch}";
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest(
            "PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed60);
        var dispatch = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            opId,
            $"cmd-revoke-inflight-{revokeByEpoch}",
            "PassiveScan",
            "v1",
            digest,
            session.Store.HostGeneration,
            200,
            210,
            1,
            PhoenixScanSpeed.Speed60,
            ExpectedConnectionSessionId: session.Store.ConnectionSessionId,
            FrozenPermit: new FrozenScanPermit(
                session.Store.HostSessionId,
                session.Store.ConnectionSessionId,
                "access-1",
                10)));

        Assert.Equal(PreInvokeJournalOutcome.Journaled, dispatch.JournalOutcome);
        Assert.NotNull(dispatch.CompletionTask);

        // Wait until InFlight transition has persisted and RunPassiveScanLoopAsync is paused right before SetScanSpeed.
        await enteredInFlight.Task.WaitAsync(TimeSpan.FromSeconds(5));

        if (revokeByEpoch)
        {
            session.UpdateActivePermitBinding("access-1", 11);
        }
        else
        {
            session.UpdateActivePermitBinding(string.Empty, 0);
            session.SetCanAcceptNewOrdinaryWork(false);
        }

        releaseInFlight.TrySetResult();
        await dispatch.CompletionTask!;

        // Assert zero physical command reached the simulator (SetScanSpeed(Speed60) was never sent).
        Assert.Equal(PhoenixScanSpeed.Speed480, sim.State.GetScanSpeed());
        Assert.False(sim.State.IsInstrumentBusy);
        Assert.Null(session.ActiveOperationId);
        Assert.Equal(0u, await session.Spool.CountUnackedSpoolChunksForOperationAsync(opId));

        var record = await session.Journal.GetOperationAsync(opId);
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.NotExecuted, record!.State);
        Assert.Equal(0u, record.ObservedPoints);
    }

    [Fact]
    public async Task ObserveIdleTelemetryAsyncReadsOpticalStateAndClearsOnDisconnect()
    {
        var sim = StartSimulator(
            out var faults,
            opts => opts.AttachedAccessory = AttachedAccessoryMode.LinearCellChanger);

        sim.State.SetGratingWavelength(PhoenixGratingMotorType.Grating, 260.25f);
        sim.State.MoveMotorPositionIndex(PhoenixMotorType.EntranceSlit, 1); // 1.0 nm
        sim.State.SetLampState(PhoenixLampType.Deuterium, PhoenixSwitchState.On);
        sim.State.SetLampState(PhoenixLampType.Tungsten, PhoenixSwitchState.Off);
        Assert.True(sim.State.TryMoveLinearAccessoryPositionIndex(2)); // Position 3 (1-based)

        var dbPath = Path.Combine(_tempDir, "idle-telemetry.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                ExpectedSerialNumber = "SIM-L35-001",
                ExpectedModel = "GA",
                CommandTimeout = TimeSpan.FromMilliseconds(500),
                IdleObservationInterval = TimeSpan.FromSeconds(30),
            });

        var telemetryChangedCount = 0;
        session.TelemetryChanged += () => Interlocked.Increment(ref telemetryChangedCount);

        var telemetry = await session.ObserveIdleTelemetryAsync();
        Assert.NotNull(telemetry);
        Assert.Equal(260.25, telemetry!.WavelengthNm);
        Assert.NotNull(telemetry.SampleAdc);
        Assert.NotNull(telemetry.ReferenceAdc);
        Assert.Equal(1.0, telemetry.SlitWidthNm);
        Assert.True(telemetry.UvLampOn);
        Assert.False(telemetry.VisibleLampOn);
        Assert.Equal(3, telemetry.CellChangerPosition);
        Assert.NotNull(telemetry.CellChangerModel);
        Assert.Equal(1, telemetryChangedCount);

        // Single optical command timeout must NOT trigger PollingTimeoutHold or disconnect TCP.
        faults.InjectCommandFault(PhoenixCommandIds.GetLampState, new CommandFaultRule(DropSilently: true, RemainingCount: 1));
        var partialTelemetry = await session.ObserveIdleTelemetryAsync();
        Assert.NotNull(partialTelemetry);
        Assert.Null(partialTelemetry!.UvLampOn);
        Assert.Null(partialTelemetry.VisibleLampOn);
        Assert.Equal(260.25, partialTelemetry.WavelengthNm);
        Assert.True(session.IsConnected);
        Assert.Equal(InstrumentLinkState.Connected, session.CurrentInstrumentLinkState);

        // Simulated disconnect during idle observation clears cached telemetry.
        faults.InjectCommandFault(PhoenixCommandIds.GetSysState, new CommandFaultRule(DisconnectAfterAck: true, RemainingCount: 1));
        var disconnectedObs = await session.ObserveIdleSystemStateAsync();
        Assert.False(disconnectedObs.Succeeded);
        Assert.Null(session.LastTelemetry);
    }

    [Fact]
    public async Task ObserveIdleTelemetryAsyncIsBlockedDuringPollingTimeoutHold()
    {
        var sim = StartSimulator(out var faults);
        sim.State.SetGratingWavelength(PhoenixGratingMotorType.Grating, 260.25f);

        var dbPath = Path.Combine(_tempDir, "telemetry-polling-timeout-hold.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = sim.Port,
                ExpectedSerialNumber = "SIM-L35-001",
                ExpectedModel = "GA",
                CommandTimeout = TimeSpan.FromMilliseconds(250),
                StopTimeout = TimeSpan.FromSeconds(2),
                IdleObservationInterval = TimeSpan.FromSeconds(30),
            });

        var before = await session.ObserveIdleTelemetryAsync();
        Assert.NotNull(before);
        Assert.Equal(260.25, before!.WavelengthNm);

        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 3);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 220, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await session.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            "op-telemetry-hold", "cmd-telemetry-hold", "PassiveScan", "v1", digest,
            session.Store.HostGeneration, 200, 220, 1, PhoenixScanSpeed.Speed480));
        await barrier.WaitUntilReachedAsync(CancellationToken.None);

        faults.InjectCommandFault(PhoenixCommandIds.ScanPassiveRead, new CommandFaultRule(DropSilently: true, RemainingCount: 1));
        barrier.Release();
        await dispatch.CompletionTask!;

        Assert.True(session.IsConnected);
        Assert.Null(session.ActiveOperationId);
        Assert.Equal(InstrumentLinkState.PollingTimeoutHold, session.CurrentInstrumentLinkState);

        var telemetrySnapshotBefore = session.LastTelemetry;
        var changedCount = 0;
        session.TelemetryChanged += () => Interlocked.Increment(ref changedCount);

        // If ObserveIdleTelemetryAsync sent GetGratingWavelength on the wire, TCP would disconnect
        // and the cached wavelength would change to 315.5 nm.
        sim.State.SetGratingWavelength(PhoenixGratingMotorType.Grating, 315.5f);
        faults.InjectCommandFault(PhoenixCommandIds.GetGratingWavelength, new CommandFaultRule(DisconnectAfterAck: true, RemainingCount: 1));

        var duringHold = await session.ObserveIdleTelemetryAsync();
        Assert.Same(telemetrySnapshotBefore, duringHold);
        Assert.NotEqual(315.5, duringHold?.WavelengthNm);
        Assert.True(session.IsConnected);
        Assert.Equal(0, changedCount);
    }

    private sealed class PausingJournalDecorator(
        ICommandJournal inner,
        TaskCompletionSource entered,
        TaskCompletionSource release,
        JournalExecutionState? pauseOnTransitionState = null) : ICommandJournal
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

        public async Task<PreInvokeJournalResult> TryJournalPreInvokeAsync(
            string operationId, string deviceCommandId, string actionType, string actionVersion,
            string semanticDigest, long? expectedHostGeneration = null, CancellationToken cancellationToken = default)
        {
            var result = await inner.TryJournalPreInvokeAsync(
                operationId, deviceCommandId, actionType, actionVersion, semanticDigest, expectedHostGeneration, cancellationToken);
            if (pauseOnTransitionState is null)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }

        public Task<PreInvokeJournalResult> TryJournalStopAsync(string stopOperationId, string targetOperationId, string reason, string? technicalOriginSummary = null, CancellationToken cancellationToken = default)
            => inner.TryJournalStopAsync(stopOperationId, targetOperationId, reason, technicalOriginSummary, cancellationToken);

        public async Task TransitionOperationStateAsync(string operationId, JournalExecutionState newState, uint? observedPoints = null, bool? evidenceGap = null, string? detail = null, CancellationToken cancellationToken = default, bool? requiresRecoveryConfirmation = null)
        {
            await inner.TransitionOperationStateAsync(operationId, newState, observedPoints, evidenceGap, detail, cancellationToken, requiresRecoveryConfirmation);
            if (pauseOnTransitionState == newState)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }
        }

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

        public Task<IReadOnlyList<ConfirmedRecoveryOperationRecord>> GetConfirmedRecoveryOperationsAsync(CancellationToken cancellationToken = default)
            => inner.GetConfirmedRecoveryOperationsAsync(cancellationToken);

        public Task<int> PurgeSettledHistoryAsync(DateTimeOffset olderThanUtc, CancellationToken cancellationToken = default)
            => inner.PurgeSettledHistoryAsync(olderThanUtc, cancellationToken);
    }
}
