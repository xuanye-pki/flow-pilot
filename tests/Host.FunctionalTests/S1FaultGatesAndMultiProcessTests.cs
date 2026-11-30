using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Dapper;
using FlowPilot.DeviceHost.Grpc;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.LocalAdmin;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Server.DeviceHostAdapter;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Integration;
using FlowPilot.Server.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
public sealed class S1FaultGatesAndMultiProcessTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _tempDir = CreateTempDir();
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<IDisposable> _disposables = [];
    private readonly List<Process> _childProcesses = [];

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"fp-s1-06-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var proc in _childProcesses)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }

        for (var i = _asyncDisposables.Count - 1; i >= 0; i--)
        {
            try
            {
                if (_asyncDisposables[i] is WebApplication webApp)
                {
                    await webApp.StopAsync();
                }

                await _asyncDisposables[i].DisposeAsync();
            }
            catch { }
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

    private static string? GetPostgresConnectionString() =>
        Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");

    private static string ResolveDeviceHostDllPath()
    {
        var tfmDir = new DirectoryInfo(AppContext.BaseDirectory);
        var configDir = tfmDir.Parent ?? throw new InvalidOperationException("Cannot determine build configuration directory.");
        var binDir = configDir.Parent ?? throw new InvalidOperationException("Cannot determine bin directory.");
        var testProjectDir = binDir.Parent ?? throw new InvalidOperationException("Cannot determine test project directory.");
        var testsDir = testProjectDir.Parent ?? throw new InvalidOperationException("Cannot determine tests directory.");
        var repoRoot = testsDir.Parent ?? throw new InvalidOperationException("Cannot determine repository root.");

        var candidate = Path.Combine(
            repoRoot.FullName,
            "src",
            "Hosts",
            "FlowPilot.DeviceHost",
            "bin",
            configDir.Name,
            tfmDir.Name,
            "FlowPilot.DeviceHost.dll");

        if (File.Exists(candidate))
        {
            return candidate;
        }

        throw new FileNotFoundException($"FlowPilot.DeviceHost.dll not found at '{candidate}'.");
    }

    private static async Task ResetAndMigrateDatabaseAsync(string connectionString, string lockDir)
    {
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync();
            await conn.ExecuteAsync(
                """
                DROP SCHEMA IF EXISTS measurement CASCADE;
                DROP SCHEMA IF EXISTS instruments CASCADE;
                DROP SCHEMA IF EXISTS scientific_data CASCADE;
                DROP TABLE IF EXISTS public.schema_migrations;
                """);
        }

        using var migrationLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = lockDir,
        });
        await DatabaseMigrationRunner.MigrateAsync(migrationLock, connectionString);
    }

    private sealed class FullStackFixture
    {
        public required WebApplication App { get; init; }
        public required HttpClient HttpClient { get; init; }
        public required PhoenixVirtualInstrument Simulator { get; init; }
        public required SimulatorFaultController Faults { get; init; }
        public required PhoenixResidentSession? DeviceSession { get; init; }
        public required DeviceHostDualStreamClient? DualStreamClient { get; init; }
        public required DeviceHostBridgeCoordinator Coordinator { get; init; }
        public required RuntimeGateState GateState { get; init; }
        public required IInstrumentRuntimeService InstrumentRuntime { get; init; }
        public required IMeasurementAcquisitionService AcquisitionService { get; init; }
        public required IManagedSpectrumStorage ManagedStorage { get; init; }
        public required ISpSpectrumCodec SpCodec { get; init; }
        public required string UdsSocketPath { get; init; }
        public required string LockDir { get; init; }
    }

    private async Task<FullStackFixture> StartFullStackAsync(
        string connectionString,
        bool startInProcessDeviceHost = true,
        bool enableBackgroundWorker = true)
    {
        var lockDir = Path.Combine(_tempDir, "locks");
        var storageRoot = Path.Combine(_tempDir, "storage");
        var udsPath = Path.Combine(_tempDir, "devicehost-grpc.sock");
        Directory.CreateDirectory(lockDir);
        Directory.CreateDirectory(storageRoot);

        await ResetAndMigrateDatabaseAsync(connectionString, Path.Combine(_tempDir, "mig-lock"));

        var simOptions = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "SIM-L35-S106-E2E",
            Model = "GA",
        };
        simOptions.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        var faults = new SimulatorFaultController();
        var simulator = new PhoenixVirtualInstrument(simOptions, faults: faults);
        simulator.Start();
        _asyncDisposables.Add(simulator);

        var httpPort = GetFreeTcpPort();
        var serverTransport = new DeviceHostServerTransportOptions
        {
            Transport = "uds",
            UdsSocketPath = udsPath,
        };

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, httpPort);
            DeviceHostServerTransportConfigurator.ConfigureKestrelListener(kestrel, serverTransport);
        });

        var gateState = new RuntimeGateState();
        gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);

        builder.Services.AddHealthChecks();
        builder.Services.AddSingleton(gateState);
        builder.Services.AddSingleton<IDeviceHostGateObserver>(sp => new FixtureGateObserver(gateState, "inst-phoenix-1", sp));

        builder.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
        {
            ConnectionString = connectionString,
            DefaultDeviceHostId = "host-1",
            DefaultInstrumentId = "inst-phoenix-1",
            DefaultInstrumentModel = "GA",
            DefaultInstrumentSerialNumber = "SIM-L35-S106-E2E",
            TransportMode = "uds",
        });

        builder.Services.AddSingleton<IWindowsDurabilityProbe, TestVerifiedWindowsDurabilityProbe>();
        builder.Services.AddScientificDataManagedStorage(new ManagedStorageOptions
        {
            ConnectionString = connectionString,
            StorageRoot = storageRoot,
        });

        builder.Services.AddMeasurementRuntime(
            new MeasurementPersistenceOptions
            {
                ConnectionString = connectionString,
                DefaultInstrumentId = "inst-phoenix-1",
            },
            new MeasurementAdvancementOptions
            {
                RescanInterval = TimeSpan.FromMilliseconds(250),
                PageLimit = 50,
                ActivePollDelay = TimeSpan.FromMilliseconds(25),
                EnableBackgroundWorker = enableBackgroundWorker,
            });

        builder.Services.AddServerDeviceHostAdapter(new DeviceHostRegistration("host-1"));
        builder.Services.AddServerIntegration();

        var app = builder.Build();
        var instrumentRuntime = app.Services.GetRequiredService<IInstrumentRuntimeService>();
        await instrumentRuntime.EnsureDefaultInstrumentSeededAsync(openGateImmediately: false);

        app.MapHealthChecks("/health/live");
        app.MapDeviceHostGrpcBridge();
        app.MapAcquisitionApi();

        await app.StartAsync();
        _asyncDisposables.Add(app);

        PhoenixResidentSession? session = null;
        DeviceHostDualStreamClient? dualClient = null;
        if (startInProcessDeviceHost)
        {
            var hostDbPath = Path.Combine(_tempDir, "devicehost-journal.db");
            var hostLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
            {
                LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(hostDbPath),
                LockDirectory = lockDir,
            });
            _disposables.Add(hostLock);

            session = await PhoenixResidentSession.StartStrictAsync(
                hostLock,
                hostDbPath,
                new PhoenixConnectionOptions
                {
                    Host = "127.0.0.1",
                    Port = simulator.Port,
                    CommandTimeout = TimeSpan.FromSeconds(5),
                    StopTimeout = TimeSpan.FromSeconds(3),
                    PollInterval = TimeSpan.FromMilliseconds(15),
                });
            _asyncDisposables.Add(session);

            dualClient = new DeviceHostDualStreamClient(
                new DeviceHostClientTransportOptions
                {
                    Transport = "uds",
                    UdsSocketPath = udsPath,
                    DeviceHostId = "host-1",
                },
                session);
            _asyncDisposables.Add(dualClient);

            var connectResult = await dualClient.ConnectAsync();
            Assert.True(connectResult.ControlAccepted, connectResult.ControlRejectReason);
            Assert.True(connectResult.SpectrumAccepted, connectResult.SpectrumRejectReason);

            await WaitUntilAsync(async () =>
            {
                var rt = await instrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
                return rt is { CanAcceptNewWork: true };
            }, TimeSpan.FromSeconds(5));
        }

        var httpClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") };
        _disposables.Add(httpClient);

        return new FullStackFixture
        {
            App = app,
            HttpClient = httpClient,
            Simulator = simulator,
            Faults = faults,
            DeviceSession = session,
            DualStreamClient = dualClient,
            Coordinator = app.Services.GetRequiredService<DeviceHostBridgeCoordinator>(),
            GateState = gateState,
            InstrumentRuntime = instrumentRuntime,
            AcquisitionService = app.Services.GetRequiredService<IMeasurementAcquisitionService>(),
            ManagedStorage = app.Services.GetRequiredService<IManagedSpectrumStorage>(),
            SpCodec = app.Services.GetRequiredService<ISpSpectrumCodec>(),
            UdsSocketPath = udsPath,
            LockDir = lockDir,
        };
    }

    [Fact]
    public async Task FT13_ServerArmedOrHostAckLossReconcilesByOriginalOperationIdWithoutReplayingSdkCommand()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        // Disable background worker so we can simulate Host having already received & executed
        // the Armed command while Server's ACK was lost (Server still in Armed state!).
        var fx = await StartFullStackAsync(connStr, enableBackgroundWorker: false);

        var startResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "ft13-ack-loss-001",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "FT13-AckLoss",
        });
        Assert.Equal(HttpStatusCode.Accepted, startResp.StatusCode);
        var created = await startResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        Assert.NotNull(created);
        Assert.Equal(AcquisitionState.Armed, created!.State);

        var opId = created.OperationId!.Value;
        var opEvidence = await fx.InstrumentRuntime.GetOperationAsync(opId);
        Assert.NotNull(opEvidence);
        Assert.Equal(InstrumentOperationState.Armed, opEvidence!.State);

        // Simulate that DeviceHost ALREADY received and completed the scan, but its ACK to Server was lost!
        var hostDispatch = await fx.DeviceSession!.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            OperationId: opId.ToString("D"),
            DeviceCommandId: opEvidence.DeviceCommandId.ToString("D"),
            ActionType: created.MethodSnapshot.ActionType,
            ActionVersion: created.MethodSnapshot.ActionVersion.ToString(),
            SemanticDigest: created.MethodSnapshot.SemanticDigest,
            ExpectedHostGeneration: fx.DeviceSession.Journal.HostGeneration,
            StartWavelengthNm: created.MethodSnapshot.StartWavelengthNm,
            EndWavelengthNm: created.MethodSnapshot.EndWavelengthNm,
            IntervalNm: created.MethodSnapshot.IntervalNm,
            ScanSpeed: (PhoenixScanSpeed)created.MethodSnapshot.ScanSpeedCode));
        Assert.Equal(PreInvokeJournalOutcome.Journaled, hostDispatch.JournalOutcome);
        await hostDispatch.CompletionTask!;

        var hostCompletedBeforeReconcile = await fx.DeviceSession.Journal.GetOperationAsync(opId.ToString("D"));
        Assert.Equal(JournalExecutionState.Completed, hostCompletedBeforeReconcile!.State);

        // Now Server advances from Armed: MUST reconcile via QueryOperation by original OperationId,
        // NEVER re-invoking SDK, then drain Spool, publish .sp, and settle Completed!
        for (var step = 0; step < 10; step++)
        {
            await fx.AcquisitionService.AdvancePendingAcquisitionsOnceAsync();
            var current = await fx.AcquisitionService.GetAcquisitionAsync(created.AcquisitionId);
            if (current is { State: AcquisitionState.Completed })
            {
                break;
            }
        }

        var settled = await fx.AcquisitionService.GetAcquisitionAsync(created.AcquisitionId);
        Assert.NotNull(settled);
        Assert.Equal(AcquisitionState.Completed, settled!.State);
        Assert.Equal(SpectrumCoverageState.Full, settled.CoverageState);
        Assert.NotNull(settled.ArtifactId);

        // Verify DeviceHost journal still has the exact original record and 0 unacked spool chunks.
        var hostAfter = await fx.DeviceSession.Journal.GetOperationAsync(opId.ToString("D"));
        Assert.Equal(hostCompletedBeforeReconcile.CreatedUtc, hostAfter!.CreatedUtc);
        Assert.Equal(0u, await fx.DeviceSession.Spool.CountUnackedSpoolChunksForOperationAsync(opId.ToString("D")));
    }

    [Fact]
    public async Task FT14_RealChildProcessSigkillDuringInstrumentSocketWriteWindowClassifiesAsUnknownOnRestart()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        var fx = await StartFullStackAsync(connStr, startInProcessDeviceHost: false, enableBackgroundWorker: true);
        var hostDbPath = Path.Combine(_tempDir, "sigkill-child.db");
        var adminSock = Path.Combine(_tempDir, "sigkill-admin.sock");

        // Inject silent drop on ScanPassive so when the child DeviceHost writes ScanPassive to the instrument socket,
        // it blocks waiting for the instrument response (inside the socket write/invoke window!).
        fx.Faults.InjectCommandFault(PhoenixCommandIds.ScanPassive, new CommandFaultRule(DropSilently: true, RemainingCount: 1));

        // Spawn REAL FlowPilot.DeviceHost child process.
        var child = StartDeviceHostChildProcess(fx.UdsSocketPath, fx.Simulator.Port, hostDbPath, adminSock, fx.LockDir);

        // Wait for child DeviceHost to connect to Server and open gate.
        await WaitUntilAsync(async () =>
        {
            var rt = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
            return rt is { CanAcceptNewWork: true };
        }, TimeSpan.FromSeconds(15));

        // Trigger a Passive Scan via Server HTTP API -> child DeviceHost journals PreInvoke/InFlight and writes ScanPassive to socket.
        var postResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "ft14-sigkill-window-001",
            startWavelengthNm = 400.0,
            endWavelengthNm = 410.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "FT14-Sigkill",
        });
        Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
        var created = await postResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        var opId = created!.OperationId!.Value.ToString("D");

        // Wait until child DeviceHost has journaled and entered the socket write window (observed via UDS query!).
        await WaitUntilAsync(async () =>
        {
            var q = await LocalAdminUdsClient.QueryAsync(adminSock, opId);
            return q.Succeeded && q.Operation is { Found: true } &&
                   q.Operation.ExecutionState is "PreInvokeJournaled" or "InFlight";
        }, TimeSpan.FromSeconds(10));

        // Real OS SIGKILL while DeviceHost is inside the instrument socket write window!
        child.Kill(entireProcessTree: true);
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        // Clear fault and restart DeviceHost on the SAME SQLite DB -> MUST classify unsettled operation as Unknown!
        fx.Faults.Reset();
        var restartLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(hostDbPath),
            LockDirectory = fx.LockDir,
        });
        _disposables.Add(restartLock);

        await using var restartedSession = await PhoenixResidentSession.StartStrictAsync(
            restartLock,
            hostDbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = fx.Simulator.Port,
                CommandTimeout = TimeSpan.FromSeconds(5),
            });

        var recovered = await restartedSession.Journal.GetOperationAsync(opId);
        Assert.NotNull(recovered);
        Assert.Equal(JournalExecutionState.Unknown, recovered!.State);
        Assert.Contains(opId, restartedSession.Journal.RecoveredUnknownOperationIds);
        Assert.True(restartedSession.Journal.HasUnreconciledState);
        Assert.False(restartedSession.CanAcceptNewOrdinaryWork);

        // FT-16 check on restarted Host: instrument returning Idle MUST NEVER clear the Unknown gate!
        var idleObs = await restartedSession.ObserveIdleSystemStateAsync();
        Assert.True(idleObs.Succeeded);
        Assert.Equal(PhoenixSystemState.Idle, idleObs.SystemState);
        Assert.False(restartedSession.CanAcceptNewOrdinaryWork);
        Assert.True(restartedSession.Journal.HasUnreconciledState);
    }

    [Fact]
    public async Task FT15_And_FT16_HostGenerationJumpBlockedAndInstrumentIdleNeverClearsUnknownConflictGate()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        var fx = await StartFullStackAsync(connStr, enableBackgroundWorker: false);
        var rtBefore = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        Assert.NotNull(rtBefore);
        Assert.Null(await fx.InstrumentRuntime.GetLatestConfirmationAsync("inst-phoenix-1"));
        Assert.True(rtBefore!.CanAcceptNewWork);
        var originalHostGen = rtBefore.HostGeneration;
        var currentSession = fx.Coordinator.GetSessionSnapshot();

        // 1. Stale frozen permit triplet (ConnectionSessionId / AccessSessionId / AuthorityEpoch) rejected by DeviceHost with StalePermit + NotExecuted.
        var staleDispatch = await fx.Coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            OperationId: Guid.NewGuid().ToString("D"),
            DeviceCommandId: Guid.NewGuid().ToString("D"),
            ActionType: "PassiveScan",
            ActionVersion: "1",
            SemanticDigest: "sha256:stale-permit",
            StartWavelengthNm: 400,
            EndWavelengthNm: 405,
            IntervalNm: 1,
            ScanSpeedCode: 7,
            ExpectedConnectionSessionId: currentSession.ConnectionSessionId,
            ExpectedAccessSessionId: "access-stale-mismatch",
            AuthorityEpoch: currentSession.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.StalePermit, staleDispatch.Status);
        Assert.Equal(DeviceOperationState.NotExecuted, staleDispatch.ExecutionState);

        // 2. FT-15: HostGeneration jump on Server MUST NOT automatically open ordinary acceptance!
        var afterJump = await fx.InstrumentRuntime.UpdateGateStateAsync(
            "inst-phoenix-1",
            InstrumentGateStates.Open,
            gateReason: null,
            requiresOperatorConfirmation: false,
            hostGeneration: originalHostGen + 1);
        Assert.Equal(InstrumentGateStates.BlockedOperatorConfirmation, afterJump.GateState);
        Assert.True(afterJump.RequiresOperatorConfirmation);
        Assert.False(afterJump.CanAcceptNewWork);

        // Confirm recovery to restore Open before testing FT-16 Unknown gate.
        var confirmResp = await fx.InstrumentRuntime.TryApplyTechnicalConfirmationAsync(new TechnicalConfirmationRequest(
            "inst-phoenix-1", "Operator-FT15", "Verified after generation jump", afterJump.Version));
        Assert.Equal(TechnicalConfirmationStatus.Confirmed, confirmResp.Status);

        // 3. FT-16: Operation enters Unknown -> instrument returning Idle MUST NEVER clear Unknown conflict gate!
        var unknownOpId = Guid.NewGuid();
        var armed = await fx.InstrumentRuntime.TryArmOperationAsync(new ArmOperationRequest(
            unknownOpId, "inst-phoenix-1", Guid.NewGuid(), "PassiveScan", 1, "sha256:ft16"));
        Assert.Equal(ArmOperationStatus.Armed, armed.Status);

        var toUnknown = await fx.InstrumentRuntime.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            unknownOpId, InstrumentOperationState.Unknown, armed.Operation!.Version, armed.Operation.AuthorityEpoch,
            StatusDetail: "FT-16 simulated invoke-window uncertainty"));
        Assert.Equal(AdvanceOperationStatus.Updated, toUnknown.Status);

        // Instrument is physically Idle:
        var idleObs = await fx.DeviceSession!.ObserveIdleSystemStateAsync();
        Assert.True(idleObs.Succeeded);
        Assert.Equal(PhoenixSystemState.Idle, idleObs.SystemState);

        // Attempting to reopen gate via Idle/UpdateGateStateAsync MUST be blocked by Unknown!
        var attemptOpen = await fx.InstrumentRuntime.UpdateGateStateAsync(
            "inst-phoenix-1", InstrumentGateStates.Open, null, requiresOperatorConfirmation: false);
        Assert.Equal(InstrumentGateStates.BlockedUnknownOperation, attemptOpen.GateState);
        Assert.False(attemptOpen.CanAcceptNewWork);

        // New scan MUST be rejected with 409 Conflict before confirmation!
        var newScanResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "ft16-blocked-scan",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
        });
        Assert.Equal(HttpStatusCode.Conflict, newScanResp.StatusCode);

        // Release slot and apply anti-blind-sign confirmation once -> opens new scans while preserving Unknown!
        Assert.True(await fx.InstrumentRuntime.ReleaseActiveOperationSlotAsync("inst-phoenix-1", unknownOpId));
        var releasedRt = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        var blindConfirm = await fx.InstrumentRuntime.TryApplyTechnicalConfirmationAsync(new TechnicalConfirmationRequest(
            "inst-phoenix-1", "Operator-FT16", "Blind sign", releasedRt!.Version, ConfirmedOperationIds: []));
        Assert.Equal(TechnicalConfirmationStatus.RejectedOperationSetMismatch, blindConfirm.Status);

        var validUnknownConfirm = await fx.InstrumentRuntime.TryApplyTechnicalConfirmationAsync(new TechnicalConfirmationRequest(
            "inst-phoenix-1", "Operator-FT16", "Verified Idle and reviewed Unknown op", releasedRt.Version, ConfirmedOperationIds: [unknownOpId]));
        Assert.Equal(TechnicalConfirmationStatus.Confirmed, validUnknownConfirm.Status);
        Assert.True(validUnknownConfirm.Runtime!.CanAcceptNewWork);

        var latest = Assert.IsType<TechnicalConfirmationSummary>(
            await fx.InstrumentRuntime.GetLatestConfirmationAsync("inst-phoenix-1"));
        Assert.Equal(validUnknownConfirm.ConfirmationId, latest.ConfirmationId);
        Assert.Equal(validUnknownConfirm.ConfirmedAtUtc, latest.ConfirmedAtUtc);
        Assert.Equal(TimeSpan.Zero, latest.ConfirmedAtUtc.Offset);

        var byOperation = await fx.InstrumentRuntime.GetConfirmationsByOperationIdsAsync([unknownOpId]);
        Assert.Equal(latest, byOperation[unknownOpId]);
        Assert.Equal(TimeSpan.Zero, byOperation[unknownOpId].ConfirmedAtUtc.Offset);
        var intersection = await fx.InstrumentRuntime.GetConfirmedOperationIntersectionAsync([unknownOpId]);
        Assert.Equal(latest.ConfirmedAtUtc, intersection.LastConfirmedAtUtc);
        Assert.Equal(TimeSpan.Zero, intersection.LastConfirmedAtUtc!.Value.Offset);

        using var status = await fx.HttpClient.GetAsync("/api/system/status");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);

        var preservedOp = await fx.InstrumentRuntime.GetOperationAsync(unknownOpId);
        Assert.Equal(InstrumentOperationState.Unknown, preservedOp!.State);
    }

    [Fact]
    public async Task S1R6_UnknownOperationSettlesPartialSpReleasesSlotConfirmsOnceAndHostRestartDoesNotReblock()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        var fx = await StartFullStackAsync(connStr, startInProcessDeviceHost: false, enableBackgroundWorker: true);
        var hostDbPath = Path.Combine(_tempDir, "s1r6-e2e.db");
        var adminSock = Path.Combine(_tempDir, "s1r6-e2e-admin.sock");
        var child1 = StartDeviceHostChildProcess(fx.UdsSocketPath, fx.Simulator.Port, hostDbPath, adminSock, fx.LockDir);

        await WaitUntilAsync(async () =>
        {
            var rt = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
            return rt is { CanAcceptNewWork: true };
        }, TimeSpan.FromSeconds(15));

        var barrier = fx.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
        var postResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "s1r6-unknown-e2e-001",
            startWavelengthNm = 300.0,
            endWavelengthNm = 320.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "S1R6-Unknown-E2E",
        });
        Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
        var created = await postResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        var opId = created!.OperationId!.Value;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(cts.Token);

        // Wait until partial points 0..4 are spooled locally on DeviceHost, then inject silent drop on ScanPassiveRead and SIGKILL!
        await WaitUntilAsync(async () =>
        {
            var q = await LocalAdminUdsClient.QueryAsync(adminSock, opId.ToString("D"));
            return q.Succeeded && q.Operation is { Found: true, ObservedPoints: > 0 };
        }, TimeSpan.FromSeconds(10));

        fx.Faults.InjectCommandFault(
            PhoenixCommandIds.ScanPassiveRead,
            new CommandFaultRule(DropSilently: true, RemainingCount: 1));
        barrier.Release();

        // Real OS SIGKILL while DeviceHost is inside the ScanPassiveRead window!
        child1.Kill(entireProcessTree: true);
        await child1.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        // Clear fault and restart child2 on the SAME SQLite DB -> reconciles partial spool, seals .sp, settles Unknown, frees slot!
        fx.Faults.Reset();
        var child2 = StartDeviceHostChildProcess(fx.UdsSocketPath, fx.Simulator.Port, hostDbPath, adminSock, fx.LockDir);

        AcquisitionRecord? settled = null;
        await WaitUntilAsync(async () =>
        {
            settled = await fx.HttpClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{created.AcquisitionId:D}", JsonOptions);
            var rt = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
            using var statusDoc = JsonDocument.Parse(await fx.HttpClient.GetStringAsync("/api/system/status"));
            var canConfirm = statusDoc.RootElement.GetProperty("serverPermit").GetProperty("canSubmitConfirmation").GetBoolean();
            return settled is { State: AcquisitionState.Unknown } && rt is { ActiveOperationId: null } && canConfirm;
        }, TimeSpan.FromSeconds(20));

        Assert.NotNull(settled);
        Assert.Equal(AcquisitionState.Unknown, settled!.State);
        Assert.NotNull(settled.ArtifactId);

        // Blind-sign without confirmedOperationIds MUST return 409 Conflict.
        var rtBeforeConfirm = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        var blindResp = await fx.HttpClient.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            operatorName = "Dr. E2E",
            reason = "Blind sign",
            expectedRuntimeVersion = rtBeforeConfirm!.Version,
            confirmedOperationIds = Array.Empty<Guid>(),
        });
        Assert.Equal(HttpStatusCode.Conflict, blindResp.StatusCode);

        // Submit exact confirmedOperationIds once -> opens Server permit and syncs to child2 SQLite!
        var confirmResp = await fx.HttpClient.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            operatorName = "Dr. E2E",
            reason = "Reviewed partial Unknown scan and verified chamber",
            expectedRuntimeVersion = rtBeforeConfirm.Version,
            confirmedOperationIds = new[] { opId },
        });
        Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);

        // Original Acquisition remains Unknown with RecoveryConfirmation metadata populated!
        var afterConfirmAcq = await fx.HttpClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{created.AcquisitionId:D}", JsonOptions);
        Assert.Equal(AcquisitionState.Unknown, afterConfirmAcq!.State);
        Assert.NotNull(afterConfirmAcq.RecoveryConfirmation);
        Assert.Equal("Dr. E2E", afterConfirmAcq.RecoveryConfirmation!.OperatorName);

        // Kill child2 and restart child3 on the SAME SQLite DB -> confirmed Unknown MUST NOT reblock!
        child2.Kill(entireProcessTree: true);
        await child2.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var child3 = StartDeviceHostChildProcess(fx.UdsSocketPath, fx.Simulator.Port, hostDbPath, adminSock, fx.LockDir);
        await WaitUntilAsync(async () =>
        {
            var (exit, output, _) = await RunDeviceHostCliAsync(["cli", "query", "--socket", adminSock]);
            if (exit != 0) return false;
            using var doc = JsonDocument.Parse(output);
            var codes = doc.RootElement.GetProperty("session").GetProperty("blockingReasons").EnumerateArray()
                .Select(r => r.GetProperty("code").GetString()).ToArray();
            return !codes.Contains("UNCONFIRMED_UNKNOWN_OPERATION") && !codes.Contains("RECOVERY_CONFIRMATION_REQUIRED");
        }, TimeSpan.FromSeconds(15));
        child3.Kill(entireProcessTree: true);
        await child3.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task FT17_ChunkDuplicateOutOfOrderConflictQuarantineAndInstrumentDisconnectBranchAPartialSpectrum()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        var fx = await StartFullStackAsync(connStr, enableBackgroundWorker: true);

        // Part A: Duplicate, out-of-order, and same-key-different-content chunk quarantine in ScientificData.
        var commitOpId = Guid.NewGuid();
        var fakeOpId = Guid.NewGuid();
        await fx.ManagedStorage.EnsureCommitOperationAsync(new BeginCommitOperationRequest(commitOpId, fakeOpId));

        var chunk0Points = new[] { new SpectrumChunkPoint(400.0, 0.12), new SpectrumChunkPoint(401.0, 0.15) };
        var chunk0First = await fx.ManagedStorage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitOpId, fakeOpId, "primary", 0, 0, chunk0Points));
        Assert.Equal(ChunkReceiveStatus.Accepted, chunk0First.Status);
        Assert.NotNull(chunk0First.Ack);

        // Duplicate identical chunk -> idempotent ACK.
        var chunk0Dup = await fx.ManagedStorage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitOpId, fakeOpId, "primary", 0, 0, chunk0Points));
        Assert.Equal(ChunkReceiveStatus.IdempotentReplay, chunk0Dup.Status);
        Assert.NotNull(chunk0Dup.Ack);

        // Out-of-order chunk (skipping chunk 1, sending chunk 2) -> rejected without Durable ACK!
        var outOfOrder = await fx.ManagedStorage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitOpId, fakeOpId, "primary", ChunkIndex: 2, StartIndex: 4, Points: [new SpectrumChunkPoint(404.0, 0.2)]));
        Assert.Equal(ChunkReceiveStatus.RejectedContinuityViolation, outOfOrder.Status);
        Assert.Null(outOfOrder.Ack);

        // Same-key-different-content (chunk 0 with mutated Y value) -> quarantined and NO Durable ACK!
        var conflict = await fx.ManagedStorage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitOpId, fakeOpId, "primary", ChunkIndex: 0, StartIndex: 0, Points: [new SpectrumChunkPoint(400.0, 0.99), new SpectrumChunkPoint(401.0, 0.15)]));
        Assert.Equal(ChunkReceiveStatus.ConflictQuarantined, conflict.Status);
        Assert.Null(conflict.Ack);

        // Part B: Instrument TCP disconnect mid-scan -> ADR-0004 Branch A preserves reliable partial spectrum honestly!
        // Pause at point 10 so points 0..9 are reliably read and spooled BEFORE injecting TCP disconnect.
        var branchABarrier = fx.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 10);

        var postResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "ft17-branch-a-001",
            startWavelengthNm = 300.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "FT17-BranchA",
        });
        Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
        var created = await postResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        Assert.NotNull(created);

        using var barrierCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await branchABarrier.WaitUntilReachedAsync(barrierCts.Token);
        await WaitUntilAsync(async () =>
        {
            var hostOp = await fx.DeviceSession!.Journal.GetOperationAsync(created!.OperationId!.Value.ToString("D"));
            return hostOp is { ObservedPoints: > 0 };
        }, TimeSpan.FromSeconds(5));

        fx.Faults.InjectDisconnectBeforePassiveRead(readOrdinal: 1);
        branchABarrier.Release();

        AcquisitionRecord? settled = null;
        await WaitUntilAsync(async () =>
        {
            settled = await fx.HttpClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{created!.AcquisitionId:D}", JsonOptions);
            return settled is { State: AcquisitionState.Interrupted or AcquisitionState.Unknown };
        }, TimeSpan.FromSeconds(15));

        Assert.NotNull(settled);
        Assert.True(
            settled!.State == AcquisitionState.Interrupted,
            $"Expected Interrupted, got {settled.State} (received={settled.ReceivedPointCount}/{settled.ExpectedPointCount}, failure={settled.FailureReason})");
        Assert.Equal(SpectrumCoverageState.Partial, settled.CoverageState);
        Assert.InRange(settled.ReceivedPointCount, 1, settled.ExpectedPointCount - 1);
        Assert.NotNull(settled.ArtifactId);

        // Verify .sp artifact honestly marks IsPartial=true and has the exact preserved partial point count (never fabricated full spectrum!).
        var downloadResp = await fx.HttpClient.GetAsync($"/api/acquisitions/{created!.AcquisitionId:D}/sp");
        Assert.Equal(HttpStatusCode.OK, downloadResp.StatusCode);
        var spBytes = await downloadResp.Content.ReadAsByteArrayAsync();
        var decoded = fx.SpCodec.Decode(spBytes);
        Assert.Equal(settled.ReceivedPointCount, decoded.DSets["Spectrum"].PointCount);
    }

    [Fact]
    public async Task OfflineFiniteWavelengthScanFinishesLocallyDuringGrpcDisconnectAndReconcilesOnReconnectWithoutOpeningNewScansUntilConfirmed()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        var fx = await StartFullStackAsync(connStr, enableBackgroundWorker: true);
        var barrier = fx.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);

        var postResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "offline-finish-001",
            startWavelengthNm = 400.0,
            endWavelengthNm = 420.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "Offline-Finish",
        });
        Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
        var created = await postResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        var opId = created!.OperationId!.Value.ToString("D");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(cts.Token);

        // Disconnect Server-Host gRPC streams mid-scan while instrument & local SQLite storage remain healthy!
        await fx.DualStreamClient!.DisconnectAllAsync();

        // Release instrument scan barrier -> DeviceHost MUST finish the already-authorized finite-wavelength scan locally into Spool!
        barrier.Release();

        await WaitUntilAsync(async () =>
        {
            var hostOp = await fx.DeviceSession!.Journal.GetOperationAsync(opId);
            return hostOp is { State: JournalExecutionState.Completed };
        }, TimeSpan.FromSeconds(10));

        // Verify DeviceHost refused any new ordinary work while disconnected.
        Assert.False(fx.DeviceSession!.CanAcceptNewOrdinaryWork);
        Assert.True(await fx.DeviceSession.Spool.CountUnackedSpoolChunksForOperationAsync(opId) > 0);

        // Server MUST refuse any next scan while disconnected.
        var nextWhileOffline = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "offline-blocked-next",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
        });
        Assert.Equal(HttpStatusCode.Conflict, nextWhileOffline.StatusCode);

        // Reconnect Server-Host gRPC -> Server MUST drain remaining Spool chunks, ACK them, and settle Completed,
        // while KEEPING new scans blocked until operator confirmation!
        var reconnect = await fx.DualStreamClient.ConnectAsync();
        Assert.True(reconnect.ControlAccepted);
        Assert.True(reconnect.SpectrumAccepted);

        AcquisitionRecord? settled = null;
        await WaitUntilAsync(async () =>
        {
            settled = await fx.HttpClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{created.AcquisitionId:D}", JsonOptions);
            return settled is { State: AcquisitionState.Completed };
        }, TimeSpan.FromSeconds(15), () => $"state={settled?.State}, received={settled?.ReceivedPointCount}/{settled?.ExpectedPointCount}, failure={settled?.FailureReason}, ctrlConn={fx.DualStreamClient.IsControlConnected}, specConn={fx.DualStreamClient.IsSpectrumConnected}");

        Assert.NotNull(settled);
        Assert.Equal(AcquisitionState.Completed, settled!.State);
        Assert.Equal(SpectrumCoverageState.Full, settled.CoverageState);
        Assert.Equal(0u, await fx.DeviceSession.Spool.CountUnackedSpoolChunksForOperationAsync(opId));

        // Gate MUST still require operator confirmation before opening new scans!
        var rtAfterReconnect = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        Assert.NotNull(rtAfterReconnect);
        Assert.False(rtAfterReconnect!.CanAcceptNewWork);
        Assert.True(rtAfterReconnect.RequiresOperatorConfirmation);

        var nextBeforeConfirm = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "offline-blocked-before-confirm",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
        });
        Assert.Equal(HttpStatusCode.Conflict, nextBeforeConfirm.StatusCode);
    }

    [Fact]
    public async Task LocalCliSubprocessStopsRunningManagedDeviceHostWhenServerUnreachableAndTriggersServerRecoveryGate()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        var fx = await StartFullStackAsync(connStr, startInProcessDeviceHost: false, enableBackgroundWorker: true);
        var hostDbPath = Path.Combine(_tempDir, "cli-e2e.db");
        var adminSock = Path.Combine(_tempDir, "cli-e2e-admin.sock");

        var child = StartDeviceHostChildProcess(fx.UdsSocketPath, fx.Simulator.Port, hostDbPath, adminSock, fx.LockDir);

        await WaitUntilAsync(async () =>
        {
            var rt = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
            return rt is { CanAcceptNewWork: true };
        }, TimeSpan.FromSeconds(15));

        var barrier = fx.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
        var postResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "cli-e2e-stop-001",
            startWavelengthNm = 300.0,
            endWavelengthNm = 360.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "CLI-Stop-E2E",
        });
        Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
        var created = await postResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        var opId = created!.OperationId!.Value.ToString("D");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(cts.Token);

        // 1. Invoke real `FlowPilot.DeviceHost cli query` subprocess over UDS.
        var (queryExit, queryOut, _) = await RunDeviceHostCliAsync(["cli", "query", "--socket", adminSock, "--operation-id", opId]);
        Assert.Equal(0, queryExit);
        Assert.Contains(opId, queryOut);

        // 2. Invoke real `FlowPilot.DeviceHost cli stop` subprocess bound to stable StopOperationId + TargetOperationId.
        var (stopExit, stopOut, _) = await RunDeviceHostCliAsync(
        [
            "cli", "stop",
            "--socket", adminSock,
            "--target-operation-id", opId,
            "--stop-operation-id", "cli-e2e-stop-op-001",
            "--reason", "Emergency local CLI stop",
        ]);
        Assert.Equal(0, stopExit);
        Assert.Contains("cli-e2e-stop-op-001", stopOut);
        Assert.Contains("\"recoveryGateTriggered\": true", stopOut);

        barrier.Release();

        // 3. Verify Server recovery confirmation gate was triggered (BlockedOperatorConfirmation)!
        await WaitUntilAsync(async () =>
        {
            var rt = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
            return rt is { RequiresOperatorConfirmation: true, CanAcceptNewWork: false };
        }, TimeSpan.FromSeconds(10));

        var blockedScan = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "cli-e2e-blocked-after-stop",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
        });
        Assert.Equal(HttpStatusCode.Conflict, blockedScan.StatusCode);
    }

    [Fact]
    public async Task ServerRestartOverExistingOpenRowEnforcesBlockedReconcilingThenOperatorConfirmationBeforeNewScans()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        // 1. First Server boot: clean fresh DB -> DeviceHost connects -> gate becomes Open.
        var fx1 = await StartFullStackAsync(connStr, enableBackgroundWorker: true);
        var rtOpen = await fx1.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        Assert.NotNull(rtOpen);
        Assert.Equal(InstrumentGateStates.Open, rtOpen!.GateState);
        Assert.True(rtOpen.CanAcceptNewWork);
        var versionBeforeRestart = rtOpen.Version;

        // Shut down first Server cleanly (normal restart, NOT abandoned lock!) while DB row is still Open.
        await fx1.DualStreamClient!.DisconnectAllAsync();
        await fx1.App.StopAsync();

        // Force DB row back to Open as if Server stopped cleanly right while Open.
        await using (var conn = new NpgsqlConnection(connStr))
        {
            await conn.OpenAsync();
            await conn.ExecuteAsync(
                """
                UPDATE instruments.instrument_runtime
                SET gate_state = 'Open',
                    gate_reason = NULL,
                    requires_operator_confirmation = false
                WHERE instrument_id = 'inst-phoenix-1';
                """);
        }

        // 2. Second Server boot over the EXISTING Open DB row (with openGateImmediately: false).
        var udsPath2 = Path.Combine(_tempDir, "restart-server-grpc.sock");
        var httpPort2 = GetFreeTcpPort();
        var builder2 = WebApplication.CreateSlimBuilder();
        builder2.Logging.ClearProviders();
        builder2.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, httpPort2);
            DeviceHostServerTransportConfigurator.ConfigureKestrelListener(kestrel, new DeviceHostServerTransportOptions
            {
                Transport = "uds",
                UdsSocketPath = udsPath2,
            });
        });

        var gateState2 = new RuntimeGateState();
        gateState2.MarkStartupReconciled(requiresOperatorConfirmation: false);

        builder2.Services.AddHealthChecks();
        builder2.Services.AddSingleton(gateState2);
        builder2.Services.AddSingleton<IDeviceHostGateObserver>(sp => new FixtureGateObserver(gateState2, "inst-phoenix-1", sp));
        builder2.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
        {
            ConnectionString = connStr,
            DefaultDeviceHostId = "host-1",
            DefaultInstrumentId = "inst-phoenix-1",
            DefaultInstrumentModel = "GA",
            DefaultInstrumentSerialNumber = "SIM-L35-S106-E2E",
            TransportMode = "uds",
        });
        builder2.Services.AddSingleton<IWindowsDurabilityProbe, TestVerifiedWindowsDurabilityProbe>();
        builder2.Services.AddScientificDataManagedStorage(new ManagedStorageOptions
        {
            ConnectionString = connStr,
            StorageRoot = Path.Combine(_tempDir, "storage"),
        });
        builder2.Services.AddMeasurementRuntime(
            new MeasurementPersistenceOptions
            {
                ConnectionString = connStr,
                DefaultInstrumentId = "inst-phoenix-1",
            },
            new MeasurementAdvancementOptions
            {
                RescanInterval = TimeSpan.FromMilliseconds(100),
                PageLimit = 50,
                ActivePollDelay = TimeSpan.FromMilliseconds(25),
                EnableBackgroundWorker = true,
            });
        builder2.Services.AddServerDeviceHostAdapter(new DeviceHostRegistration("host-1"));
        builder2.Services.AddServerIntegration();

        var app2 = builder2.Build();
        var runtime2 = app2.Services.GetRequiredService<IInstrumentRuntimeService>();
        var seededAfterRestart = await runtime2.EnsureDefaultInstrumentSeededAsync(openGateImmediately: false);

        // MUST have reset Open -> BlockedReconciling with RequiresOperatorConfirmation = true and bumped Version!
        Assert.Equal(InstrumentGateStates.BlockedReconciling, seededAfterRestart.GateState);
        Assert.True(seededAfterRestart.RequiresOperatorConfirmation);
        Assert.False(seededAfterRestart.CanAcceptNewWork);
        Assert.True(seededAfterRestart.Version > versionBeforeRestart);

        if (seededAfterRestart.RequiresOperatorConfirmation)
        {
            gateState2.MarkStartupReconciled(requiresOperatorConfirmation: true);
            app2.Services.GetRequiredService<IDeviceHostGateway>().MarkReconciliationRequired(
                "Server restarted over existing state; reconciliation and operator confirmation required.");
        }

        app2.MapHealthChecks("/health/live");
        app2.MapDeviceHostGrpcBridge();
        app2.MapAcquisitionApi();
        await app2.StartAsync();
        _asyncDisposables.Add(app2);

        using var http2 = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort2}") };

        // Connect DeviceHost to restarted Server -> reconciles -> transitions to BlockedOperatorConfirmation (NOT Open!).
        await using var client2 = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                Transport = "uds",
                UdsSocketPath = udsPath2,
                DeviceHostId = "host-1",
            },
            fx1.DeviceSession!);
        var conn2 = await client2.ConnectAsync();
        Assert.True(conn2.ControlAccepted);
        Assert.True(conn2.SpectrumAccepted);

        InstrumentRuntimeSnapshot? afterReconcile = null;
        await WaitUntilAsync(async () =>
        {
            afterReconcile = await runtime2.GetRuntimeAsync("inst-phoenix-1");
            return afterReconcile is { GateState: InstrumentGateStates.BlockedOperatorConfirmation, RequiresOperatorConfirmation: true };
        }, TimeSpan.FromSeconds(10));

        // New scan MUST be rejected until operator confirms!
        var rejectedBeforeConfirm = await http2.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "restart-blocked-scan-001",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
        });
        Assert.Equal(HttpStatusCode.Conflict, rejectedBeforeConfirm.StatusCode);

        // Apply PreSecurityTechnicalConfirmation -> opens acceptance!
        var confirmResp = await http2.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            operatorName = "Restart Operator",
            reason = "Verified instrument state after Server restart",
            expectedRuntimeVersion = afterReconcile!.Version,
        });
        Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);

        var acceptedAfterConfirm = await http2.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "restart-accepted-scan-001",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
        });
        Assert.Equal(HttpStatusCode.Accepted, acceptedAfterConfirm.StatusCode);
    }

    [Fact]
    public async Task OperatorConfirmationRejectedWhileReconcilingOrBacklogPendingAndSucceedsAfterReconciliationCompletes()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        // Disable background worker so we control exact timing of reconciliation!
        var fx = await StartFullStackAsync(connStr, enableBackgroundWorker: false);

        // Start an acquisition, dispatch it, and disconnect mid-scan so DeviceHost finishes offline with un-ACKed spool backlog.
        var startResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "confirm-reconcile-gate-001",
            startWavelengthNm = 400.0,
            endWavelengthNm = 410.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "Confirm-Reconcile-Gate",
        });
        Assert.Equal(HttpStatusCode.Accepted, startResp.StatusCode);
        var created = await startResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        var opId = created!.OperationId!.Value.ToString("D");

        // Advance once to dispatch the scan to DeviceHost, then disconnect while DeviceHost finishes locally.
        await fx.AcquisitionService.AdvancePendingAcquisitionsOnceAsync();
        await fx.DualStreamClient!.DisconnectAllAsync();

        await WaitUntilAsync(async () =>
        {
            var hostOp = await fx.DeviceSession!.Journal.GetOperationAsync(opId);
            return hostOp is { State: JournalExecutionState.Completed };
        }, TimeSpan.FromSeconds(10));
        Assert.True(await fx.DeviceSession!.Spool.CountUnackedSpoolChunksForOperationAsync(opId) > 0);

        // Reconnect DeviceHost: gate MUST enter BlockedReconciling (NOT BlockedOperatorConfirmation!) because backlog is pending.
        var reconnect = await fx.DualStreamClient.ConnectAsync();
        Assert.True(reconnect.ControlAccepted);
        Assert.True(reconnect.SpectrumAccepted);

        InstrumentRuntimeSnapshot? reconcilingRt = null;
        await WaitUntilAsync(async () =>
        {
            reconcilingRt = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
            return reconcilingRt is { GateState: InstrumentGateStates.BlockedReconciling, RequiresOperatorConfirmation: true };
        }, TimeSpan.FromSeconds(5));

        // Attempt operator confirmation while BlockedReconciling + un-ACKed backlog exists -> MUST be rejected (409 Conflict)!
        var earlyConfirm = await fx.HttpClient.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            operatorName = "Premature Operator",
            reason = "Trying to confirm before backlog handoff completes",
            expectedRuntimeVersion = reconcilingRt!.Version,
        });
        Assert.Equal(HttpStatusCode.Conflict, earlyConfirm.StatusCode);
        var earlyBody = await earlyConfirm.Content.ReadAsStringAsync();
        Assert.Contains("BlockedByReconciling", earlyBody);

        // Now run reconciliation passes until the acquisition settles, spool is drained/ACKed, and gate transitions to BlockedOperatorConfirmation.
        for (var i = 0; i < 15; i++)
        {
            await fx.AcquisitionService.AdvancePendingAcquisitionsOnceAsync();
            var rtCheck = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
            if (rtCheck is { GateState: InstrumentGateStates.BlockedOperatorConfirmation })
            {
                break;
            }
        }

        Assert.Equal(0u, await fx.DeviceSession.Spool.CountUnackedSpoolChunksForOperationAsync(opId));
        var readyForConfirm = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        Assert.NotNull(readyForConfirm);
        Assert.Equal(InstrumentGateStates.BlockedOperatorConfirmation, readyForConfirm!.GateState);
        Assert.True(readyForConfirm.RequiresOperatorConfirmation);
        Assert.False(readyForConfirm.CanAcceptNewWork);

        // Now operator confirmation MUST succeed and reopen acceptance!
        var validConfirm = await fx.HttpClient.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            operatorName = "Dr. Reconciled",
            reason = "All spool backlog handed off and verified",
            expectedRuntimeVersion = readyForConfirm.Version,
            confirmedOperationIds = new[] { Guid.Parse(opId) },
        });
        Assert.Equal(HttpStatusCode.OK, validConfirm.StatusCode);

        var openRt = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        Assert.NotNull(openRt);
        Assert.Equal(InstrumentGateStates.Open, openRt!.GateState);
        Assert.True(openRt.CanAcceptNewWork);

        // DeviceHost must ALSO have cleared HasUnreconciledState and reopened local acceptance for subsequent scans!
        await WaitUntilAsync(
            () => Task.FromResult(fx.DeviceSession.CanAcceptNewOrdinaryWork && !fx.DeviceSession.Journal.HasUnreconciledState),
            TimeSpan.FromSeconds(5));

        var followUpResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "post-reconcile-scan-002",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "Post-Reconcile-Scan",
        });
        Assert.Equal(HttpStatusCode.Accepted, followUpResp.StatusCode);
        var followUpCreated = await followUpResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);

        AcquisitionRecord? followUpSettled = null;
        await WaitUntilAsync(async () =>
        {
            await fx.AcquisitionService.AdvancePendingAcquisitionsOnceAsync();
            followUpSettled = await fx.HttpClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{followUpCreated!.AcquisitionId:D}", JsonOptions);
            return followUpSettled is { State: AcquisitionState.Completed };
        }, TimeSpan.FromSeconds(10), () => $"followUpState={followUpSettled?.State}, fail={followUpSettled?.FailureReason}, hostHasUnreconciled={fx.DeviceSession.Journal.HasUnreconciledState}");
    }

    [Fact]
    public async Task DeviceHostAutomaticallyReconnectsAfterServerRestartAndHandsOffOfflineSpoolBacklog()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        var fx = await StartFullStackAsync(connStr, startInProcessDeviceHost: false, enableBackgroundWorker: true);
        var hostDbPath = Path.Combine(_tempDir, "auto-reconnect.db");
        var adminSock = Path.Combine(_tempDir, "auto-reconnect-admin.sock");

        // Spawn REAL FlowPilot.DeviceHost child process with fast exponential reconnect backoff.
        var child = StartDeviceHostChildProcess(fx.UdsSocketPath, fx.Simulator.Port, hostDbPath, adminSock, fx.LockDir);

        await WaitUntilAsync(async () =>
        {
            var rt = await fx.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
            return rt is { CanAcceptNewWork: true };
        }, TimeSpan.FromSeconds(15));

        // Start a Passive Scan and pause mid-scan.
        var barrier = fx.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
        var postResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "auto-reconnect-offline-001",
            startWavelengthNm = 400.0,
            endWavelengthNm = 415.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "AutoReconnect-Offline",
        });
        Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
        var created = await postResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        var opId = created!.OperationId!.Value.ToString("D");

        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            await barrier.WaitUntilReachedAsync(cts.Token);
        }

        // Stop Server 1 completely while DeviceHost child stays alive!
        await fx.App.StopAsync();
        if (File.Exists(fx.UdsSocketPath))
        {
            File.Delete(fx.UdsSocketPath);
        }

        // Release barrier so DeviceHost finishes the finite-wavelength scan locally while Server is down!
        barrier.Release();
        await WaitUntilAsync(async () =>
        {
            var q = await LocalAdminUdsClient.QueryAsync(adminSock, opId);
            return q.Succeeded && q.Operation is { Found: true, ExecutionState: "Completed", UnackedChunkCount: > 0 };
        }, TimeSpan.FromSeconds(10));
        Assert.False(child.HasExited);

        // Start Server 2 on the SAME UDS socket & Postgres DB (NO manual ConnectAsync(), NO DeviceHost restart!).
        var httpPort2 = GetFreeTcpPort();
        var builder2 = WebApplication.CreateSlimBuilder();
        builder2.Logging.ClearProviders();
        builder2.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, httpPort2);
            DeviceHostServerTransportConfigurator.ConfigureKestrelListener(kestrel, new DeviceHostServerTransportOptions
            {
                Transport = "uds",
                UdsSocketPath = fx.UdsSocketPath,
            });
        });

        var gateState2 = new RuntimeGateState();
        gateState2.MarkStartupReconciled(requiresOperatorConfirmation: false);

        builder2.Services.AddHealthChecks();
        builder2.Services.AddSingleton(gateState2);
        builder2.Services.AddSingleton<IDeviceHostGateObserver>(sp => new FixtureGateObserver(gateState2, "inst-phoenix-1", sp));
        builder2.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
        {
            ConnectionString = connStr,
            DefaultDeviceHostId = "host-1",
            DefaultInstrumentId = "inst-phoenix-1",
            DefaultInstrumentModel = "GA",
            DefaultInstrumentSerialNumber = "SIM-L35-S106-E2E",
            TransportMode = "uds",
        });
        builder2.Services.AddSingleton<IWindowsDurabilityProbe, TestVerifiedWindowsDurabilityProbe>();
        builder2.Services.AddScientificDataManagedStorage(new ManagedStorageOptions
        {
            ConnectionString = connStr,
            StorageRoot = Path.Combine(_tempDir, "storage"),
        });
        builder2.Services.AddMeasurementRuntime(
            new MeasurementPersistenceOptions
            {
                ConnectionString = connStr,
                DefaultInstrumentId = "inst-phoenix-1",
            },
            new MeasurementAdvancementOptions
            {
                RescanInterval = TimeSpan.FromMilliseconds(150),
                PageLimit = 50,
                ActivePollDelay = TimeSpan.FromMilliseconds(25),
                EnableBackgroundWorker = true,
            });
        builder2.Services.AddServerDeviceHostAdapter(new DeviceHostRegistration("host-1"));
        builder2.Services.AddServerIntegration();

        var app2 = builder2.Build();
        var runtime2 = app2.Services.GetRequiredService<IInstrumentRuntimeService>();
        var seeded2 = await runtime2.EnsureDefaultInstrumentSeededAsync(openGateImmediately: false);
        if (seeded2.RequiresOperatorConfirmation)
        {
            gateState2.MarkStartupReconciled(requiresOperatorConfirmation: true);
            app2.Services.GetRequiredService<IDeviceHostGateway>().MarkReconciliationRequired(
                "Server restarted over existing state; reconciliation and operator confirmation required.");
        }

        app2.MapHealthChecks("/health/live");
        app2.MapDeviceHostGrpcBridge();
        app2.MapAcquisitionApi();
        await app2.StartAsync();
        _asyncDisposables.Add(app2);

        using var http2 = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort2}") };

        // DeviceHost MUST automatically reconnect and hand off all offline spool chunks -> acquisition settles Completed!
        AcquisitionRecord? settled = null;
        await WaitUntilAsync(async () =>
        {
            settled = await http2.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{created.AcquisitionId:D}", JsonOptions);
            return settled is { State: AcquisitionState.Completed };
        }, TimeSpan.FromSeconds(15), () => $"state={settled?.State}, received={settled?.ReceivedPointCount}/{settled?.ExpectedPointCount}");

        Assert.NotNull(settled);
        Assert.Equal(AcquisitionState.Completed, settled!.State);
        Assert.Equal(SpectrumCoverageState.Full, settled.CoverageState);
        Assert.NotNull(settled.ArtifactId);

        // Verify DeviceHost spool backlog is completely drained/ACKed and gate is at BlockedOperatorConfirmation!
        var hostQueryAfter = await LocalAdminUdsClient.QueryAsync(adminSock, opId);
        Assert.True(hostQueryAfter.Succeeded);
        Assert.Equal(0u, hostQueryAfter.Operation!.UnackedChunkCount);

        InstrumentRuntimeSnapshot? rtFinal = null;
        await WaitUntilAsync(async () =>
        {
            rtFinal = await runtime2.GetRuntimeAsync("inst-phoenix-1");
            return rtFinal is { GateState: InstrumentGateStates.BlockedOperatorConfirmation, RequiresOperatorConfirmation: true };
        }, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task QueuedArmedScanPermitTripletIsFrozenAtArmAndRejectedAsTerminalFailedAfterReconnectRestartOrRevocation()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        // Disable background worker so Armed operations stay queued while permit is invalidated.
        var fx = await StartFullStackAsync(connStr, enableBackgroundWorker: false);
        var snapAtArm = fx.Coordinator.GetSessionSnapshot();
        Assert.False(string.IsNullOrWhiteSpace(snapAtArm.ConnectionSessionId));
        Assert.False(string.IsNullOrWhiteSpace(snapAtArm.AccessSessionId));

        var startResp = await fx.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "s1-r3-frozen-armed-001",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "Frozen-Triplet-Test",
        });
        Assert.Equal(HttpStatusCode.Accepted, startResp.StatusCode);
        var created = await startResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        var opId = created!.OperationId!.Value;

        var frozenOp = await fx.InstrumentRuntime.GetOperationAsync(opId);
        Assert.NotNull(frozenOp);
        Assert.Equal(InstrumentOperationState.Armed, frozenOp!.State);
        Assert.Equal(snapAtArm.ConnectionSessionId, frozenOp.ConnectionSessionId);
        Assert.Equal(snapAtArm.AccessSessionId, frozenOp.AccessSessionId);
        Assert.Equal(snapAtArm.AuthorityEpoch, frozenOp.AuthorityEpoch);

        // Disconnect and reconnect gRPC -> new AccessSessionId & incremented AuthorityEpoch!
        await fx.DualStreamClient!.DisconnectAllAsync();
        await WaitUntilAsync(
            () => Task.FromResult(!fx.Coordinator.GetSessionSnapshot().ControlStreamConnected &&
                                  !fx.Coordinator.GetSessionSnapshot().SpectrumStreamConnected),
            TimeSpan.FromSeconds(5));
        var reconnected = await fx.DualStreamClient.ConnectAsync();
        Assert.True(reconnected.ControlAccepted);
        Assert.True(reconnected.SpectrumAccepted);
        Assert.NotEqual(snapAtArm.AccessSessionId, reconnected.BoundAccessSessionId);

        // Advance pending Armed acquisition -> DeviceHost rejects stale permit (NotExecuted) and Server settles Failed!
        await WaitUntilAsync(async () =>
        {
            await fx.AcquisitionService.AdvancePendingAcquisitionsOnceAsync();
            var acq = await fx.AcquisitionService.GetAcquisitionAsync(created.AcquisitionId);
            return acq is { State: AcquisitionState.Failed };
        }, TimeSpan.FromSeconds(10));

        var settled = await fx.AcquisitionService.GetAcquisitionAsync(created.AcquisitionId);
        Assert.NotNull(settled);
        Assert.Equal(AcquisitionState.Failed, settled!.State);
        Assert.Equal(SpectrumCoverageState.None, settled.CoverageState);

        var opAfter = await fx.InstrumentRuntime.GetOperationAsync(opId);
        Assert.Equal(InstrumentOperationState.Failed, opAfter!.State);
        Assert.Null(await fx.DeviceSession!.Journal.GetOperationAsync(opId.ToString("D")));
    }

    private Process StartDeviceHostChildProcess(
        string serverUdsPath,
        int instrumentPort,
        string journalDbPath,
        string adminSocketPath,
        string lockDir)
    {
        var dllPath = ResolveDeviceHostDllPath();
        var psi = new ProcessStartInfo("dotnet", $"\"{dllPath}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.Environment["FlowPilot__DeviceHost__Enabled"] = "true";
        psi.Environment["FlowPilot__DeviceHost__Transport"] = "uds";
        psi.Environment["FlowPilot__DeviceHost__UdsSocketPath"] = serverUdsPath;
        psi.Environment["FlowPilot__DeviceHost__DeviceHostId"] = "host-1";
        psi.Environment["FlowPilot__DeviceHost__JournalPath"] = journalDbPath;
        psi.Environment["FlowPilot__DeviceHost__LocalAdminUdsPath"] = adminSocketPath;
        psi.Environment["FlowPilot__DeviceHost__ReconnectInitialBackoffMs"] = "50";
        psi.Environment["FlowPilot__DeviceHost__ReconnectMaxBackoffMs"] = "200";
        psi.Environment["FlowPilot__Runtime__LockDirectory"] = lockDir;
        psi.Environment["FlowPilot__Instrument__Host"] = "127.0.0.1";
        psi.Environment["FlowPilot__Instrument__Port"] = instrumentPort.ToString();
        psi.Environment["FlowPilot__Instrument__ExpectedModel"] = "GA";
        psi.Environment["FlowPilot__Instrument__ExpectedSerialNumber"] = "SIM-L35-S106-E2E";

        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start FlowPilot.DeviceHost child process.");
        _childProcesses.Add(proc);
        return proc;
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunDeviceHostCliAsync(string[] args)
    {
        var dllPath = ResolveDeviceHostDllPath();
        var psi = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(dllPath);
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start FlowPilot.DeviceHost CLI process.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        return (proc.ExitCode, await stdoutTask, await stderrTask);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> predicate, TimeSpan timeout, Func<string>? diagnostic = null)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await predicate())
            {
                return;
            }

            await Task.Delay(30);
        }

        var extra = diagnostic is not null ? $" ({diagnostic()})" : string.Empty;
        throw new TimeoutException($"Condition was not satisfied within {timeout}.{extra}");
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class FixtureGateObserver(
        RuntimeGateState gateState,
        string instrumentId,
        IServiceProvider serviceProvider) : IDeviceHostGateObserver
    {
        public void OnCommunicationDisconnected(string reason)
        {
            gateState.TripCommunicationGate(reason);
            _ = SyncAsync(InstrumentGateStates.BlockedCommunication, reason, requiresConfirmation: true, null, null);
        }

        public void OnCommunicationReconnected(string deviceHostId, bool hasUnreconciledState)
        {
            gateState.NotifyCommunicationRecovered();
            _ = HandleReconnectedAsync(hasUnreconciledState);
        }

        private async Task HandleReconnectedAsync(bool hasUnreconciledState)
        {
            var rtService = serviceProvider.GetService<IInstrumentRuntimeService>();
            var gateway = serviceProvider.GetService<IDeviceHostGateway>();
            var session = gateway?.GetSessionSnapshot();

            InstrumentRuntimeSnapshot? current = null;
            if (rtService is not null)
            {
                try { current = await rtService.GetRuntimeAsync(instrumentId); } catch { }
            }

            var needsReconciliation =
                hasUnreconciledState ||
                gateState.RequiresOperatorConfirmation ||
                (session?.RequiresReconciliation ?? false) ||
                (session?.RequiresOperatorConfirmation ?? false) ||
                (current?.RequiresOperatorConfirmation ?? false) ||
                current?.ActiveOperationId is not null;

            if (needsReconciliation)
            {
                await SyncAsync(
                    InstrumentGateStates.BlockedReconciling,
                    "DeviceHost connected; reconciling pending operations and spool backlog.",
                    requiresConfirmation: true,
                    session?.HostGeneration,
                    session?.ConnectionGeneration);

                var signal = serviceProvider.GetService<ISignalDispatcher>();
                if (signal is not null)
                {
                    try { await signal.SignalWorkAvailableAsync("devicehost-reconnected"); } catch { }
                }
            }
            else
            {
                await SyncAsync(
                    InstrumentGateStates.Open,
                    null,
                    requiresConfirmation: false,
                    session?.HostGeneration,
                    session?.ConnectionGeneration);
            }
        }

        private async Task SyncAsync(string gateStateName, string? reason, bool requiresConfirmation, long? hostGen, long? connGen)
        {
            var rt = serviceProvider.GetService<IInstrumentRuntimeService>();
            if (rt is null) return;
            try
            {
                await rt.UpdateGateStateAsync(instrumentId, gateStateName, reason, requiresConfirmation, hostGen, connGen);
            }
            catch { }
        }
    }
}
