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
}
