using System.Text.Json;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Protocol.V1;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;

namespace FlowPilot.Tests.DeviceHost;

public sealed class PhoenixOpticalSetupTests : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _tempDir;
    private readonly List<IAsyncDisposable> _disposables = [];

    public PhoenixOpticalSetupTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-optical-test-{Guid.NewGuid():N}");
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

    private PhoenixVirtualInstrument StartSimulator(
        out SimulatorFaultController faults,
        bool calibrated = true)
    {
        var opts = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "SIM-L35-OPT-001",
            Model = "GA",
            InitialPowerOnCalibrated = calibrated,
        };
        opts.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);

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

    private static PassiveScanDispatchCommand BuildCommand(
        string opId,
        double startNm,
        double endNm,
        double intervalNm,
        PhoenixScanSpeed speed,
        OpticalSetupOptions optical)
    {
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest(
            "PassiveScan", "1", startNm, endNm, intervalNm, (uint)speed);
        return new PassiveScanDispatchCommand(
            OperationId: opId,
            DeviceCommandId: $"cmd-{opId}",
            ActionType: "PassiveScan",
            ActionVersion: "1",
            SemanticDigest: digest,
            ExpectedHostGeneration: null,
            StartWavelengthNm: startNm,
            EndWavelengthNm: endNm,
            IntervalNm: intervalNm,
            ScanSpeed: speed,
            OpticalSetup: optical);
    }

    [Fact]
    public async Task MoveSlitsPositionIndexRejectsOutOfRangeIndexWithInvalidParameter()
    {
        var sim = StartSimulator(out _, calibrated: true);
        await using var transport = new PhoenixTcpTransport();
        await transport.ConnectAsync("127.0.0.1", sim.Port, TimeSpan.FromSeconds(3));

        var login = await transport.SendSingleResponseAsync(
            PhoenixCommandIds.UserLogin,
            PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, 1, "test-user"),
            TimeSpan.FromSeconds(3));
        Assert.Equal(PhoenixResponseType.Success, login.FinalResponse?.ResponseType);

        var invalidSlit = await transport.SendSingleResponseAsync(
            PhoenixCommandIds.MoveSlitsPositionIndex,
            [5],
            TimeSpan.FromSeconds(3));
        Assert.True(invalidSlit.Succeeded);
        Assert.Equal(PhoenixResponseType.InvalidParameter, invalidSlit.FinalResponse?.ResponseType);
    }

    [Fact]
    public async Task SingleLampOpticalSetupAppliesSlitLampsSpeedSkipsLampSwitchAndRecordsVerifiedEvidence()
    {
        var sim = StartSimulator(out var faults, calibrated: true);
        var commandsObserved = new List<PhoenixCommandId>();
        sim.CommandReceived += id =>
        {
            lock (commandsObserved)
            {
                commandsObserved.Add(id);
            }
        };

        var dbPath = Path.Combine(_tempDir, "single-lamp.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var cmd = BuildCommand(
            opId,
            startNm: 600,
            endNm: 590,
            intervalNm: 1,
            speed: PhoenixScanSpeed.Speed300,
            optical: new OpticalSetupOptions(
                SlitPositionIndex: 1,
                SlitBandwidthNm: 1.0,
                UvLampEnabled: false,
                VisibleLampEnabled: true,
                LampSwitchWavelengthNm: null,
                MeasurementMode: "Absorbance"));

        var outcome = await session.DispatchPassiveScanAsync(cmd);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, outcome.JournalOutcome);
        await outcome.CompletionTask!;

        var record = await session.Store.GetOperationAsync(opId);
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.Completed, record.State);
        Assert.Equal(1, faults.ObservedPassiveScanCommands);
        Assert.False(string.IsNullOrWhiteSpace(record.OpticalEvidenceJson));

        var evidence = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(record.OpticalEvidenceJson!, JsonOptions)!;
        Assert.True(evidence.ReadinessVerified);
        Assert.True(evidence.BaselineOrReferenceVerified);
        Assert.True(evidence.SlitApplied);
        Assert.Equal(1, evidence.VerifiedSlitPositionIndex);
        Assert.Equal(1.0, evidence.VerifiedSlitBandwidthNm);
        Assert.True(evidence.LampsApplied);
        Assert.False(evidence.VerifiedUvLampEnabled);
        Assert.True(evidence.VerifiedVisibleLampEnabled);
        Assert.False(evidence.LampSwitchApplied);
        Assert.Null(evidence.VerifiedLampSwitchWavelengthNm);
        Assert.True(evidence.SpeedApplied);
        Assert.Equal(6u, evidence.VerifiedScanSpeedCode);
        Assert.Empty(evidence.UnverifiedFields);

        lock (commandsObserved)
        {
            Assert.Contains(PhoenixCommandIds.GetPowerOnCalibrationState, commandsObserved);
            Assert.Contains(PhoenixCommandIds.MoveSlitsPositionIndex, commandsObserved);
            Assert.Contains(PhoenixCommandIds.LampControl, commandsObserved);
            Assert.Contains(PhoenixCommandIds.SetScanSpeed, commandsObserved);
            Assert.Contains(PhoenixCommandIds.GetLampState, commandsObserved);
            Assert.Contains(PhoenixCommandIds.GetScanSpeed, commandsObserved);
            Assert.DoesNotContain(PhoenixCommandIds.SetLampChangePoint, commandsObserved);
            Assert.DoesNotContain(PhoenixCommandIds.GetLampChangePoint, commandsObserved);
        }
    }

    [Fact]
    public async Task DualLampOpticalSetupAppliesAndVerifiesLampChangePointBeforeScanPassive()
    {
        var sim = StartSimulator(out var faults, calibrated: true);
        var commandsObserved = new List<PhoenixCommandId>();
        sim.CommandReceived += id =>
        {
            lock (commandsObserved)
            {
                commandsObserved.Add(id);
            }
        };

        var dbPath = Path.Combine(_tempDir, "dual-lamp.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var cmd = BuildCommand(
            opId,
            startNm: 420,
            endNm: 320,
            intervalNm: 5,
            speed: PhoenixScanSpeed.Speed480,
            optical: new OpticalSetupOptions(
                SlitPositionIndex: 2,
                SlitBandwidthNm: 2.0,
                UvLampEnabled: true,
                VisibleLampEnabled: true,
                LampSwitchWavelengthNm: 350,
                MeasurementMode: "Absorbance"));

        var outcome = await session.DispatchPassiveScanAsync(cmd);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, outcome.JournalOutcome);
        await outcome.CompletionTask!;

        var record = await session.Store.GetOperationAsync(opId);
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.Completed, record.State);
        Assert.Equal(1, faults.ObservedPassiveScanCommands);
        Assert.Equal(350, sim.State.GetLampChangePoint());

        var evidence = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(record.OpticalEvidenceJson!, JsonOptions)!;
        Assert.True(evidence.LampSwitchApplied);
        Assert.Equal(350, evidence.VerifiedLampSwitchWavelengthNm);
        Assert.Equal(2, evidence.VerifiedSlitPositionIndex);
        Assert.Equal(2.0, evidence.VerifiedSlitBandwidthNm);
        Assert.True(evidence.VerifiedUvLampEnabled);
        Assert.True(evidence.VerifiedVisibleLampEnabled);
        Assert.Empty(evidence.UnverifiedFields);

        lock (commandsObserved)
        {
            var calIdx = commandsObserved.IndexOf(PhoenixCommandIds.GetPowerOnCalibrationState);
            var slitIdx = commandsObserved.IndexOf(PhoenixCommandIds.MoveSlitsPositionIndex);
            var lampIdx = commandsObserved.IndexOf(PhoenixCommandIds.LampControl);
            var switchIdx = commandsObserved.IndexOf(PhoenixCommandIds.SetLampChangePoint);
            var speedIdx = commandsObserved.IndexOf(PhoenixCommandIds.SetScanSpeed);
            var readSpeedIdx = commandsObserved.IndexOf(PhoenixCommandIds.GetScanSpeed);
            var darkIdx = commandsObserved.IndexOf(PhoenixCommandIds.GetDarkSignal);
            var readPointIdx = commandsObserved.IndexOf(PhoenixCommandIds.ReadPoint);
            var scanIdx = commandsObserved.IndexOf(PhoenixCommandIds.ScanPassive);

            Assert.True(calIdx >= 0 && slitIdx > calIdx, "Calibration readiness check must precede MoveSlitsPositionIndex.");
            Assert.True(lampIdx > slitIdx && switchIdx > lampIdx && speedIdx > switchIdx, "Optical setup must apply slit -> lamps -> lamp switch -> scan speed.");
            Assert.True(readSpeedIdx > speedIdx, "Readback verification must follow optical setup.");
            Assert.True(darkIdx > readSpeedIdx && readPointIdx > darkIdx, "Baseline/reference verification (GetDarkSignal + ReadPoint) must execute after optical setup & readback.");
            Assert.True(scanIdx > readPointIdx, "Baseline/reference verification must complete before ScanPassive.");
        }
    }

    [Fact]
    public async Task UncalibratedInstrumentFailsReadinessBeforeScanPassiveAndPreservesEvidence()
    {
        var sim = StartSimulator(out var faults, calibrated: false);
        var dbPath = Path.Combine(_tempDir, "uncalibrated.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var cmd = BuildCommand(opId, 600, 500, 1, PhoenixScanSpeed.Speed480,
            new OpticalSetupOptions(2, 2.0, true, true, 340, "Absorbance"));

        var outcome = await session.DispatchPassiveScanAsync(cmd);
        await outcome.CompletionTask!;

        var record = await session.Store.GetOperationAsync(opId);
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.Failed, record.State);
        Assert.Equal(0, faults.ObservedPassiveScanCommands);

        var evidence = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(record.OpticalEvidenceJson!, JsonOptions)!;
        Assert.Equal("ReadinessCheck", evidence.Stage);
        Assert.False(evidence.ReadinessVerified);
        Assert.False(string.IsNullOrWhiteSpace(evidence.BlockingReason));
    }

    [Fact]
    public async Task OpticalSetupCommandFailureStopsBeforeScanPassiveAndPreservesStage()
    {
        var sim = StartSimulator(out var faults, calibrated: true);
        faults.InjectCommandFault(PhoenixCommandIds.MoveSlitsPositionIndex, new CommandFaultRule(
            OverrideResponse: PhoenixResponseType.Failure));

        var dbPath = Path.Combine(_tempDir, "slit-fail.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var cmd = BuildCommand(opId, 600, 500, 1, PhoenixScanSpeed.Speed480,
            new OpticalSetupOptions(1, 1.0, true, true, 340, "Absorbance"));

        var outcome = await session.DispatchPassiveScanAsync(cmd);
        await outcome.CompletionTask!;

        var record = await session.Store.GetOperationAsync(opId);
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.Failed, record.State);
        Assert.Equal(0, faults.ObservedPassiveScanCommands);

        var evidence = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(record.OpticalEvidenceJson!, JsonOptions)!;
        Assert.Equal("SlitSetup", evidence.Stage);
        Assert.True(evidence.ReadinessVerified);
        Assert.False(evidence.SlitApplied);
        Assert.False(string.IsNullOrWhiteSpace(evidence.BlockingReason));
    }

    [Fact]
    public async Task ReadbackMismatchStopsBeforeScanPassiveAndPreservesObservedEvidence()
    {
        var sim = StartSimulator(out var faults, calibrated: true);
        // Requested UV=true, Vis=true (0x03), override GetLampState to report only Vis (0x02)
        faults.InjectCommandFault(PhoenixCommandIds.GetLampState, new CommandFaultRule(
            OverrideResponse: PhoenixResponseType.Success,
            OverridePayload: [0x02]));

        var dbPath = Path.Combine(_tempDir, "readback-mismatch.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var cmd = BuildCommand(opId, 600, 500, 1, PhoenixScanSpeed.Speed480,
            new OpticalSetupOptions(2, 2.0, true, true, 340, "Absorbance"));

        var outcome = await session.DispatchPassiveScanAsync(cmd);
        await outcome.CompletionTask!;

        var record = await session.Store.GetOperationAsync(opId);
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.Failed, record.State);
        Assert.Equal(0, faults.ObservedPassiveScanCommands);

        var evidence = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(record.OpticalEvidenceJson!, JsonOptions)!;
        Assert.Equal("ReadbackVerification", evidence.Stage);
        Assert.False(evidence.VerifiedUvLampEnabled);
        Assert.True(evidence.VerifiedVisibleLampEnabled);
        Assert.False(string.IsNullOrWhiteSpace(evidence.BlockingReason));
    }

    [Fact]
    public async Task MidSetupReceiptLossTransitionsToUnknownWithPreservedOperationIdAndPartialEvidence()
    {
        var sim = StartSimulator(out var faults, calibrated: true);
        faults.InjectCommandFault(PhoenixCommandIds.LampControl, new CommandFaultRule(
            DropSilently: true));

        var dbPath = Path.Combine(_tempDir, "mid-setup-timeout.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromMilliseconds(350),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var cmd = BuildCommand(opId, 600, 500, 1, PhoenixScanSpeed.Speed480,
            new OpticalSetupOptions(1, 1.0, true, true, 340, "Absorbance"));

        var outcome = await session.DispatchPassiveScanAsync(cmd);
        await outcome.CompletionTask!;

        var record = await session.Store.GetOperationAsync(opId);
        Assert.NotNull(record);
        Assert.Equal(opId, record.OperationId);
        Assert.Equal(JournalExecutionState.Unknown, record.State);
        Assert.True(record.RequiresRecoveryConfirmation);
        Assert.Equal(0, faults.ObservedPassiveScanCommands);

        var evidence = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(record.OpticalEvidenceJson!, JsonOptions)!;
        Assert.Equal("LampSetup", evidence.Stage);
        Assert.True(evidence.ReadinessVerified);
        Assert.True(evidence.SlitApplied);
        Assert.False(evidence.LampsApplied);
    }

    [Fact]
    public async Task PercentTransmittanceOpticalSetupVerifiesReadinessAppliesOpticsAndCompletesScan()
    {
        var sim = StartSimulator(out var faults, calibrated: true);
        var dbPath = Path.Combine(_tempDir, "pct-t-optics.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var cmd = BuildCommand(
            opId,
            startNm: 600,
            endNm: 590,
            intervalNm: 2,
            speed: PhoenixScanSpeed.Speed300,
            optical: new OpticalSetupOptions(
                SlitPositionIndex: 1,
                SlitBandwidthNm: 1.0,
                UvLampEnabled: false,
                VisibleLampEnabled: true,
                LampSwitchWavelengthNm: null,
                MeasurementMode: "PercentTransmittance"));

        var outcome = await session.DispatchPassiveScanAsync(cmd);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, outcome.JournalOutcome);
        await outcome.CompletionTask!;

        var record = await session.Store.GetOperationAsync(opId);
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.Completed, record.State);
        Assert.Equal(1, faults.ObservedPassiveScanCommands);

        var evidence = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(record.OpticalEvidenceJson!, JsonOptions)!;
        Assert.True(evidence.ReadinessVerified);
        Assert.True(evidence.BaselineOrReferenceVerified);
        Assert.True(evidence.SlitApplied);
        Assert.True(evidence.LampsApplied);
        Assert.True(evidence.SpeedApplied);
        Assert.Empty(evidence.UnverifiedFields);
    }

    [Fact]
    public async Task UnsupportedMeasurementModeFailsReadinessBeforeScanPassiveAndPreservesEvidence()
    {
        var sim = StartSimulator(out var faults, calibrated: true);
        var dbPath = Path.Combine(_tempDir, "unsupported-mode.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var opId = Guid.NewGuid().ToString("D");
        var cmd = BuildCommand(opId, 600, 500, 1, PhoenixScanSpeed.Speed480,
            new OpticalSetupOptions(2, 2.0, true, true, 340, "PercentReflectance"));

        var outcome = await session.DispatchPassiveScanAsync(cmd);
        await outcome.CompletionTask!;

        var record = await session.Store.GetOperationAsync(opId);
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.Failed, record.State);
        Assert.Equal(0, faults.ObservedPassiveScanCommands);

        var evidence = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(record.OpticalEvidenceJson!, JsonOptions)!;
        Assert.Equal("ReadinessCheck", evidence.Stage);
        Assert.False(evidence.ReadinessVerified);
        Assert.Contains("PercentReflectance", evidence.BlockingReason);
    }

    [Fact]
    public async Task PercentTransmittanceAcceptsZeroSampleAdcWhileAbsorbanceRejectsZeroSampleAdc()
    {
        var sim = StartSimulator(out var faults, calibrated: true);
        var zeroSamplePayload = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(zeroSamplePayload.AsSpan(0, 4), 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(zeroSamplePayload.AsSpan(4, 4), 100_000);
        faults.InjectCommandFault(PhoenixCommandIds.ReadPoint, new CommandFaultRule(
            OverrideResponse: PhoenixResponseType.Success,
            OverridePayload: zeroSamplePayload));

        var dbPath = Path.Combine(_tempDir, "zero-sample-adc.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        // 1. PercentTransmittance accepts sampleAdc == 0 && referenceAdc > 0 (0%T)
        var pctOpId = Guid.NewGuid().ToString("D");
        var pctCmd = BuildCommand(
            pctOpId,
            startNm: 600,
            endNm: 594,
            intervalNm: 2,
            speed: PhoenixScanSpeed.Speed300,
            optical: new OpticalSetupOptions(1, 1.0, false, true, null, "PercentTransmittance"));
        var pctOutcome = await session.DispatchPassiveScanAsync(pctCmd);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, pctOutcome.JournalOutcome);
        await pctOutcome.CompletionTask!;

        var pctRecord = await session.Store.GetOperationAsync(pctOpId);
        Assert.NotNull(pctRecord);
        Assert.Equal(JournalExecutionState.Completed, pctRecord.State);
        Assert.Equal(1, faults.ObservedPassiveScanCommands);
        var pctEvidence = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(pctRecord.OpticalEvidenceJson!, JsonOptions)!;
        Assert.True(pctEvidence.BaselineOrReferenceVerified);

        // 2. Absorbance rejects sampleAdc == 0 before ScanPassive
        faults.InjectCommandFault(PhoenixCommandIds.ReadPoint, new CommandFaultRule(
            OverrideResponse: PhoenixResponseType.Success,
            OverridePayload: zeroSamplePayload));
        var absOpId = Guid.NewGuid().ToString("D");
        var absCmd = BuildCommand(
            absOpId,
            startNm: 600,
            endNm: 594,
            intervalNm: 2,
            speed: PhoenixScanSpeed.Speed300,
            optical: new OpticalSetupOptions(1, 1.0, false, true, null, "Absorbance"));
        var absOutcome = await session.DispatchPassiveScanAsync(absCmd);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, absOutcome.JournalOutcome);
        await absOutcome.CompletionTask!;

        var absRecord = await session.Store.GetOperationAsync(absOpId);
        Assert.NotNull(absRecord);
        Assert.Equal(JournalExecutionState.Failed, absRecord.State);
        Assert.Equal(1, faults.ObservedPassiveScanCommands);
        var absEvidence = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(absRecord.OpticalEvidenceJson!, JsonOptions)!;
        Assert.False(absEvidence.BaselineOrReferenceVerified);
        Assert.Equal("BaselineVerification", absEvidence.Stage);
    }

    [Fact]
    public async Task StatusSnapshotChangedAfterPassiveScanCompletionReportsCanExecuteNewScan()
    {
        var sim = StartSimulator(out _, calibrated: true);
        var dbPath = Path.Combine(_tempDir, "status-snapshot-completion.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        var observedSnapshots = new List<(string? ActiveOperationId, HostExecutionEligibilityResult Eligibility)>();
        var sync = new object();
        session.StatusSnapshotChanged += () =>
        {
            var activeOpId = session.ActiveOperationId;
            var eligibility = session.EvaluateExecutionEligibilityAsync().GetAwaiter().GetResult();
            lock (sync)
            {
                observedSnapshots.Add((activeOpId, eligibility));
            }
        };

        var opId = Guid.NewGuid().ToString("D");
        var cmd = BuildCommand(
            opId,
            startNm: 600,
            endNm: 594,
            intervalNm: 2,
            speed: PhoenixScanSpeed.Speed300,
            optical: new OpticalSetupOptions(1, 1.0, false, true, null, "Absorbance"));

        var outcome = await session.DispatchPassiveScanAsync(cmd);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, outcome.JournalOutcome);
        await outcome.CompletionTask!;

        var record = await session.Store.GetOperationAsync(opId);
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.Completed, record.State);

        List<(string? ActiveOperationId, HostExecutionEligibilityResult Eligibility)> snapshots;
        lock (sync)
        {
            snapshots = [.. observedSnapshots];
        }

        Assert.True(snapshots.Count >= 2, $"Expected at least dispatch and completion snapshots, observed {snapshots.Count}.");
        Assert.Equal(opId, snapshots[0].ActiveOperationId);
        Assert.False(snapshots[0].Eligibility.CanExecuteNewScan);

        var finalSnapshot = snapshots[^1];
        Assert.Null(finalSnapshot.ActiveOperationId);
        Assert.True(
            finalSnapshot.Eligibility.CanExecuteNewScan,
            $"Expected final StatusSnapshotChanged after scan completion to allow new scan, but got blocking reasons: [{string.Join(", ", finalSnapshot.Eligibility.BlockingReasons.Select(r => $"{r.Code}: {r.Summary}"))}]");
        Assert.DoesNotContain(
            finalSnapshot.Eligibility.BlockingReasons,
            r => r.Code == HostBlockingReasonCode.ActiveOperationInProgress);
    }

    [Fact]
    public async Task MeasurementModeIsClearedAcrossSessionRebuildAndIgnoredAfterFailedOpticalSetup()
    {
        var sim = StartSimulator(out var faults, calibrated: true);
        var dbPath = Path.Combine(_tempDir, "pct-t-mode-reset.db");
        using var heldLock = AcquireTempLock(dbPath);
        await using var session = await PhoenixResidentSession.StartStrictAsync(heldLock, dbPath, new PhoenixConnectionOptions
        {
            Host = "127.0.0.1",
            Port = sim.Port,
            ExpectedSerialNumber = "SIM-L35-OPT-001",
            ExpectedModel = "GA",
            CommandTimeout = TimeSpan.FromSeconds(3),
            PollInterval = TimeSpan.FromMilliseconds(10),
            IdleObservationInterval = TimeSpan.FromMinutes(1),
        });
        await session.ApplyServerGateUpdateAsync(true, "Open");

        // 1. Successful %T scan sets MeasurementMode = "PercentTransmittance".
        var op1 = Guid.NewGuid().ToString("D");
        var outcome1 = await session.DispatchPassiveScanAsync(BuildCommand(
            op1, 600, 596, 2, PhoenixScanSpeed.Speed300,
            new OpticalSetupOptions(1, 1.0, false, true, null, "PercentTransmittance")));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, outcome1.JournalOutcome);
        await outcome1.CompletionTask!;
        Assert.Equal("PercentTransmittance", (await session.ObserveIdleTelemetryAsync())?.MeasurementMode);

        // 2. Rebuilding the session clears cached MeasurementMode so a new session/instrument does not inherit %T.
        var rebuild = await session.RebuildInstrumentSessionAsync("Switch session verification");
        Assert.True(rebuild.Succeeded, rebuild.Detail);
        Assert.Null((await session.ObserveIdleTelemetryAsync())?.MeasurementMode);

        // 3. A failed optical setup (lamp verification failure after slit read) must not leak MeasurementMode.
        faults.InjectCommandFault(PhoenixCommandIds.GetLampState, new CommandFaultRule(OverrideResponse: PhoenixResponseType.CommandNotExecuted, RemainingCount: 1));
        var op2 = Guid.NewGuid().ToString("D");
        var outcome2 = await session.DispatchPassiveScanAsync(BuildCommand(
            op2, 600, 596, 2, PhoenixScanSpeed.Speed300,
            new OpticalSetupOptions(1, 1.0, false, true, null, "PercentTransmittance")));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, outcome2.JournalOutcome);
        await outcome2.CompletionTask!;
        Assert.NotEqual(JournalExecutionState.Completed, (await session.Store.GetOperationAsync(op2))!.State);
        Assert.Null((await session.ObserveIdleTelemetryAsync())?.MeasurementMode);
    }
}
