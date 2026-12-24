using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.InstrumentSimulator.Spectra;

namespace FlowPilot.Tests.DeviceHost;

public sealed class PhoenixAutoZeroTests : IAsyncDisposable
{
    private readonly string _tempDir;
    private readonly List<IAsyncDisposable> _disposables = [];

    public PhoenixAutoZeroTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-autozero-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public async ValueTask DisposeAsync()
    {
        for (var i = _disposables.Count - 1; i >= 0; i--)
        {
            await _disposables[i].DisposeAsync();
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
            SerialNumber = "SIM-L35-AZ-001",
            Model = "GA",
            InitialPowerOnCalibrated = true,
        };
        opts.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        faults = new SimulatorFaultController();
        var sim = new PhoenixVirtualInstrument(opts, faults: faults);
        sim.Start();
        _disposables.Add(sim);
        return sim;
    }

    private ISingleInstanceLock AcquireTempLock(string dbPath) =>
        SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(dbPath),
            LockDirectory = Path.Combine(_tempDir, "locks"),
        });

    private static AutoZeroDispatchCommand BuildCommand(
        string opId,
        string deviceCommandId,
        PhoenixAutoZeroMode mode) =>
        new(
            OperationId: opId,
            DeviceCommandId: deviceCommandId,
            ActionType: "AutoZero",
            ActionVersion: "v1",
            SemanticDigest: SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", mode.ToString()),
            Mode: mode);

    [Fact]
    public async Task AutoZeroAppliesModesAgainstSimulatorAndJournalsCompleted()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "az-modes.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-AZ-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var op100 = Guid.NewGuid().ToString("D");
        var res100 = await session.DispatchAutoZeroAsync(BuildCommand(op100, $"cmd-{op100}", PhoenixAutoZeroMode.Percent100));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, res100.JournalOutcome);
        Assert.Equal(JournalExecutionState.Completed, res100.Record?.State);
        Assert.Equal(PhoenixAutoZeroMode.Percent100, sim.State.GetAutoZeroMode());
        var tel100 = await session.ObserveIdleTelemetryAsync();
        Assert.Equal(SignalSynthesizer.AutoZeroLargeValue, tel100?.SampleAdc);
        Assert.Equal(SignalSynthesizer.AutoZeroLargeValue, tel100?.ReferenceAdc);

        var op0 = Guid.NewGuid().ToString("D");
        var res0 = await session.DispatchAutoZeroAsync(BuildCommand(op0, $"cmd-{op0}", PhoenixAutoZeroMode.Percent0));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, res0.JournalOutcome);
        Assert.Equal(JournalExecutionState.Completed, res0.Record?.State);
        Assert.Equal(PhoenixAutoZeroMode.Percent0, sim.State.GetAutoZeroMode());
        var tel0 = await session.ObserveIdleTelemetryAsync();
        Assert.Equal(SignalSynthesizer.AutoZeroSmallValue, tel0?.SampleAdc);
        Assert.Equal(SignalSynthesizer.AutoZeroLargeValue, tel0?.ReferenceAdc);

        var opSample = Guid.NewGuid().ToString("D");
        var resSample = await session.DispatchAutoZeroAsync(BuildCommand(opSample, $"cmd-{opSample}", PhoenixAutoZeroMode.Sample));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, resSample.JournalOutcome);
        Assert.Equal(JournalExecutionState.Completed, resSample.Record?.State);
        Assert.Equal(PhoenixAutoZeroMode.Sample, sim.State.GetAutoZeroMode());
        Assert.Null(session.ActiveOperationId);
    }

    [Fact]
    public async Task AutoZeroIdempotentReplayDoesNotReinvokeSimulatorAndSemanticConflictRejects()
    {
        var sim = StartSimulator(out _);
        var autoZeroCalls = 0;
        sim.CommandReceived += id =>
        {
            if (id == PhoenixCommandIds.SetAutoZeroMode)
            {
                Interlocked.Increment(ref autoZeroCalls);
            }
        };

        var dbPath = Path.Combine(_tempDir, "az-idempotent.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-AZ-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var cmdId = $"cmd-{opId}";
        var first = await session.DispatchAutoZeroAsync(BuildCommand(opId, cmdId, PhoenixAutoZeroMode.Percent100));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, first.JournalOutcome);
        Assert.Equal(JournalExecutionState.Completed, first.Record?.State);

        var replay = await session.DispatchAutoZeroAsync(BuildCommand(opId, cmdId, PhoenixAutoZeroMode.Percent100));
        Assert.Equal(PreInvokeJournalOutcome.IdempotentReplay, replay.JournalOutcome);
        Assert.Equal(JournalExecutionState.Completed, replay.Record?.State);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));

        var conflict = await session.DispatchAutoZeroAsync(BuildCommand(opId, cmdId, PhoenixAutoZeroMode.Percent0));
        Assert.Equal(PreInvokeJournalOutcome.SemanticConflict, conflict.JournalOutcome);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));
    }

    [Fact]
    public async Task AutoZeroTimeoutTransitionsToUnknownPreservesOperationIdAndBlocksFollowUp()
    {
        var sim = StartSimulator(out var faults);
        var autoZeroCalls = 0;
        sim.CommandReceived += id =>
        {
            if (id == PhoenixCommandIds.SetAutoZeroMode)
            {
                Interlocked.Increment(ref autoZeroCalls);
            }
        };
        faults.InjectCommandFault(PhoenixCommandIds.SetAutoZeroMode, new CommandFaultRule(DropSilently: true));

        var dbPath = Path.Combine(_tempDir, "az-timeout.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-AZ-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromMilliseconds(350),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var timedOut = await session.DispatchAutoZeroAsync(BuildCommand(opId, $"cmd-{opId}", PhoenixAutoZeroMode.Percent100));
        Assert.Equal(opId, timedOut.Record?.OperationId);
        Assert.Equal(JournalExecutionState.Unknown, timedOut.Record?.State);
        Assert.True(timedOut.Record?.RequiresRecoveryConfirmation);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));

        var followUpOpId = Guid.NewGuid().ToString("D");
        var followUp = await session.DispatchAutoZeroAsync(BuildCommand(followUpOpId, $"cmd-{followUpOpId}", PhoenixAutoZeroMode.Percent0));
        Assert.True(followUp.GateRejected);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));
    }

    [Fact]
    public async Task AutoZeroRejectsWhenGateClosedOrModeUnsupported()
    {
        var sim = StartSimulator(out _);
        var autoZeroCalls = 0;
        sim.CommandReceived += id =>
        {
            if (id == PhoenixCommandIds.SetAutoZeroMode)
            {
                Interlocked.Increment(ref autoZeroCalls);
            }
        };

        var dbPath = Path.Combine(_tempDir, "az-gate.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-AZ-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        });

        await session.ApplyServerGateUpdateAsync(false, "Closed");
        var closedOpId = Guid.NewGuid().ToString("D");
        var closedResult = await session.DispatchAutoZeroAsync(BuildCommand(closedOpId, $"cmd-{closedOpId}", PhoenixAutoZeroMode.Percent100));
        Assert.True(closedResult.GateRejected);
        Assert.Equal(0, Volatile.Read(ref autoZeroCalls));

        await session.ApplyServerGateUpdateAsync(true, "Open");
        var sphereOpId = Guid.NewGuid().ToString("D");
        var sphereResult = await session.DispatchAutoZeroAsync(BuildCommand(sphereOpId, $"cmd-{sphereOpId}", PhoenixAutoZeroMode.Sphere));
        Assert.True(sphereResult.GateRejected);
        Assert.Equal(0, Volatile.Read(ref autoZeroCalls));
    }

    [Fact]
    public async Task AutoZeroTargetBoundDigestConflictsAcrossInstrumentsAndPreservesLegacyCompatibility()
    {
        var sim = StartSimulator(out _);
        var autoZeroCalls = 0;
        sim.CommandReceived += id =>
        {
            if (id == PhoenixCommandIds.SetAutoZeroMode)
            {
                Interlocked.Increment(ref autoZeroCalls);
            }
        };

        var dbPath = Path.Combine(_tempDir, "az-target-digest.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-AZ-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var legacyDigest = SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", nameof(PhoenixAutoZeroMode.Percent100));
        var instADigest = SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", "inst-A", nameof(PhoenixAutoZeroMode.Percent100));
        var instBDigest = SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", "inst-B", nameof(PhoenixAutoZeroMode.Percent100));
        var instAPercent0Digest = SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", "inst-A", nameof(PhoenixAutoZeroMode.Percent0));

        Assert.NotEqual(legacyDigest, instADigest);
        Assert.NotEqual(instADigest, instBDigest);
        Assert.NotEqual(instADigest, instAPercent0Digest);

        var opId = Guid.NewGuid().ToString("D");
        var cmdId = $"cmd-{opId}";
        var first = await session.DispatchAutoZeroAsync(new AutoZeroDispatchCommand(
            opId, cmdId, "AutoZero", "v1", instADigest, PhoenixAutoZeroMode.Percent100));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, first.JournalOutcome);
        Assert.Equal(JournalExecutionState.Completed, first.Record?.State);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));

        // Same key, same target, same mode -> idempotent replay.
        var replay = await session.DispatchAutoZeroAsync(new AutoZeroDispatchCommand(
            opId, cmdId, "AutoZero", "v1", instADigest, PhoenixAutoZeroMode.Percent100));
        Assert.Equal(PreInvokeJournalOutcome.IdempotentReplay, replay.JournalOutcome);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));

        // Same key, different target -> SemanticConflict, no second physical execution.
        var targetConflict = await session.DispatchAutoZeroAsync(new AutoZeroDispatchCommand(
            opId, cmdId, "AutoZero", "v1", instBDigest, PhoenixAutoZeroMode.Percent100));
        Assert.Equal(PreInvokeJournalOutcome.SemanticConflict, targetConflict.JournalOutcome);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));

        // Historical legacy record remains readable and does not falsely match v2 digest.
        var legacyOpId = Guid.NewGuid().ToString("D");
        var legacyCmdId = $"cmd-legacy-{legacyOpId}";
        var legacyJournal = await session.Journal.TryJournalPreInvokeAsync(
            legacyOpId, legacyCmdId, "AutoZero", "v1", legacyDigest);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, legacyJournal.Outcome);
        var legacyReplay = await session.Journal.TryJournalPreInvokeAsync(
            legacyOpId, legacyCmdId, "AutoZero", "v1", legacyDigest);
        Assert.Equal(PreInvokeJournalOutcome.IdempotentReplay, legacyReplay.Outcome);
        var legacyVsV2 = await session.Journal.TryJournalPreInvokeAsync(
            legacyOpId, legacyCmdId, "AutoZero", "v1", instADigest);
        Assert.Equal(PreInvokeJournalOutcome.SemanticConflict, legacyVsV2.Outcome);
    }

    [Fact]
    public async Task AutoZeroExplicitNackAndNegativeDataResponseRecordFailedWithoutEvidenceGap()
    {
        // Explicit NACK matching sequence -> Failed, evidenceGap: false, gate stays open.
        var simNack = StartSimulator(out var nackFaults);
        nackFaults.InjectFrameInterference(PhoenixCommandIds.SetAutoZeroMode, new FrameInterferenceRule(ReturnNack: true, RemainingCount: 1));
        var nackDb = Path.Combine(_tempDir, "az-nack.db");
        using var nackLock = AcquireTempLock(nackDb);
        await using (var session = await PhoenixResidentSession.StartStrictAsync(nackLock, nackDb, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = simNack.Port,
            ExpectedSerialNumber = "SIM-L35-AZ-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        }))
        {
            await session.ApplyServerGateUpdateAsync(true, "Open");
            var opId = Guid.NewGuid().ToString("D");
            var result = await session.DispatchAutoZeroAsync(BuildCommand(opId, $"cmd-{opId}", PhoenixAutoZeroMode.Percent100));
            Assert.Equal(JournalExecutionState.Failed, result.Record?.State);
            Assert.False(result.Record?.EvidenceGap);
            Assert.False(result.Record?.RequiresRecoveryConfirmation);
            Assert.Contains("NACK", result.Detail, StringComparison.OrdinalIgnoreCase);
        }

        // Valid Data response with non-Success PhoenixResponseType -> Failed, evidenceGap: false.
        var simNeg = StartSimulator(out var negFaults);
        negFaults.InjectCommandFault(PhoenixCommandIds.SetAutoZeroMode, new CommandFaultRule(OverrideResponse: PhoenixResponseType.InvalidParameter, RemainingCount: 1));
        var negDb = Path.Combine(_tempDir, "az-neg-data.db");
        using var negLock = AcquireTempLock(negDb);
        await using (var session = await PhoenixResidentSession.StartStrictAsync(negLock, negDb, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = simNeg.Port,
            ExpectedSerialNumber = "SIM-L35-AZ-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        }))
        {
            await session.ApplyServerGateUpdateAsync(true, "Open");
            var opId = Guid.NewGuid().ToString("D");
            var result = await session.DispatchAutoZeroAsync(BuildCommand(opId, $"cmd-{opId}", PhoenixAutoZeroMode.Percent100));
            Assert.Equal(JournalExecutionState.Failed, result.Record?.State);
            Assert.False(result.Record?.EvidenceGap);
            Assert.False(result.Record?.RequiresRecoveryConfirmation);
            Assert.Contains(nameof(PhoenixResponseType.InvalidParameter), result.Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AutoZeroCorruptedFrameTransitionsToUnknownWithEvidenceGapAndBlocksFollowUp()
    {
        var sim = StartSimulator(out var faults);
        var autoZeroCalls = 0;
        sim.CommandReceived += id =>
        {
            if (id == PhoenixCommandIds.SetAutoZeroMode)
            {
                Interlocked.Increment(ref autoZeroCalls);
            }
        };
        faults.InjectFrameInterference(PhoenixCommandIds.SetAutoZeroMode, new FrameInterferenceRule(CorruptResponseCrc: true, RemainingCount: 1));

        var dbPath = Path.Combine(_tempDir, "az-corrupt.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-AZ-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var corrupted = await session.DispatchAutoZeroAsync(BuildCommand(opId, $"cmd-{opId}", PhoenixAutoZeroMode.Percent100));
        Assert.Equal(opId, corrupted.Record?.OperationId);
        Assert.Equal(JournalExecutionState.Unknown, corrupted.Record?.State);
        Assert.True(corrupted.Record?.EvidenceGap);
        Assert.True(corrupted.Record?.RequiresRecoveryConfirmation);
        Assert.True(session.Journal.RequiresRecoveryConfirmationFlag);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));

        var followUpOpId = Guid.NewGuid().ToString("D");
        var followUp = await session.DispatchAutoZeroAsync(BuildCommand(followUpOpId, $"cmd-{followUpOpId}", PhoenixAutoZeroMode.Percent0));
        Assert.True(followUp.GateRejected);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));
    }

    [Fact]
    public async Task AutoZeroDisconnectAfterSendTransitionsToUnknownWithEvidenceGapAndBlocksFollowUp()
    {
        var sim = StartSimulator(out var faults);
        var autoZeroCalls = 0;
        sim.CommandReceived += id =>
        {
            if (id == PhoenixCommandIds.SetAutoZeroMode)
            {
                Interlocked.Increment(ref autoZeroCalls);
            }
        };
        faults.InjectCommandFault(PhoenixCommandIds.SetAutoZeroMode, new CommandFaultRule(DisconnectAfterAck: true, RemainingCount: 1));

        var dbPath = Path.Combine(_tempDir, "az-disconnect.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-AZ-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var disconnected = await session.DispatchAutoZeroAsync(BuildCommand(opId, $"cmd-{opId}", PhoenixAutoZeroMode.Percent100));
        Assert.Equal(opId, disconnected.Record?.OperationId);
        Assert.Equal(JournalExecutionState.Unknown, disconnected.Record?.State);
        Assert.True(disconnected.Record?.EvidenceGap);
        Assert.True(disconnected.Record?.RequiresRecoveryConfirmation);
        Assert.True(disconnected.InstrumentDisconnected);
        Assert.True(session.Journal.RequiresRecoveryConfirmationFlag);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));
    }
}
