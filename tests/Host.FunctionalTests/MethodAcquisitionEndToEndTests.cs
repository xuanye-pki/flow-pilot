using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using FlowPilot.DeviceHost.Grpc;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Server;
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
[Trait("RequiresPostgres", "true")]
public sealed partial class MethodAcquisitionEndToEndTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"fp-method-acq-e2e-{Guid.NewGuid():N}");
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<IDisposable> _disposables = [];

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempDir);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        for (var i = _asyncDisposables.Count - 1; i >= 0; i--)
        {
            try
            {
                if (_asyncDisposables[i] is WebApplication app)
                {
                    await app.StopAsync();
                }

                await _asyncDisposables[i].DisposeAsync();
            }
            catch
            {
                // Best-effort cleanup.
            }
        }

        for (var i = _disposables.Count - 1; i >= 0; i--)
        {
            try
            {
                _disposables[i].Dispose();
            }
            catch
            {
                // Best-effort cleanup.
            }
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

    private static string? GetPostgresConnectionString() =>
        Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");

    private sealed class PostgresRequiredFactAttribute : FactAttribute
    {
        public PostgresRequiredFactAttribute()
        {
            Skip = string.IsNullOrWhiteSpace(GetPostgresConnectionString()) ? "FLOWPILOT_TEST_POSTGRES is required." : null;
        }
    }

    private sealed class FullStackHarness
    {
        public required WebApplication App { get; set; }
        public required HttpClient HttpClient { get; set; }
        public required PhoenixVirtualInstrument Simulator { get; init; }
        public required SimulatorFaultController Faults { get; init; }
        public required PhoenixResidentSession DeviceSession { get; set; }
        public required DeviceHostDualStreamClient DualStreamClient { get; set; }
        public required IDisposable DeviceHostLock { get; set; }
        public required ISpSpectrumCodec SpCodec { get; init; }
        public required string LockDir { get; init; }
        public required string StorageRoot { get; init; }
        public required string UdsPath { get; init; }
        public required string HostDbPath { get; init; }
        public required string SerialNumber { get; init; }
        public required List<PhoenixCommandId> ObservedCommands { get; init; }
    }

    private static async Task ResetAndMigrateAsync(string connectionString, string lockDir)
    {
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync();
            await conn.ExecuteAsync(
                """
                DROP SCHEMA IF EXISTS measurement CASCADE;
                DROP SCHEMA IF EXISTS instruments CASCADE;
                DROP SCHEMA IF EXISTS scientific_data CASCADE;
                DROP SCHEMA IF EXISTS scientific_processing CASCADE;
                DROP SCHEMA IF EXISTS workflow CASCADE;
                DROP SCHEMA IF EXISTS methods CASCADE;
                DROP SCHEMA IF EXISTS samples CASCADE;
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

    private async Task<FullStackHarness> StartFullStackAsync(
        string connectionString,
        bool calibrated = true,
        TimeSpan? commandTimeout = null)
    {
        var lockDir = Path.Combine(_tempDir, "locks");
        var storageRoot = Path.Combine(_tempDir, "storage");
        var udsPath = Path.Combine(_tempDir, "devicehost.sock");
        var hostDbPath = Path.Combine(_tempDir, "devicehost-journal.db");
        Directory.CreateDirectory(lockDir);
        Directory.CreateDirectory(storageRoot);

        await ResetAndMigrateAsync(connectionString, Path.Combine(_tempDir, "mig-lock"));

        var serialNumber = "SIM-L35-M71-001";
        var simOptions = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = serialNumber,
            Model = "GA",
            InitialPowerOnCalibrated = calibrated,
        };
        simOptions.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);

        var faults = new SimulatorFaultController();
        var simulator = new PhoenixVirtualInstrument(simOptions, faults: faults);
        var observedCommands = new List<PhoenixCommandId>();
        simulator.CommandReceived += id =>
        {
            lock (observedCommands)
            {
                observedCommands.Add(id);
            }
        };
        simulator.Start();
        _asyncDisposables.Add(simulator);

        var (app, httpClient) = await StartServerAsync(connectionString, serialNumber, storageRoot, udsPath);
        var (session, dualClient, hostLock) = await StartDeviceHostAsync(
            simulator.Port,
            lockDir,
            hostDbPath,
            udsPath,
            commandTimeout ?? TimeSpan.FromSeconds(5));

        await WaitForGateOpenAsync(app);

        return new FullStackHarness
        {
            App = app,
            HttpClient = httpClient,
            Simulator = simulator,
            Faults = faults,
            DeviceSession = session,
            DualStreamClient = dualClient,
            DeviceHostLock = hostLock,
            SpCodec = app.Services.GetRequiredService<ISpSpectrumCodec>(),
            LockDir = lockDir,
            StorageRoot = storageRoot,
            UdsPath = udsPath,
            HostDbPath = hostDbPath,
            SerialNumber = serialNumber,
            ObservedCommands = observedCommands,
        };
    }

    private async Task<(WebApplication App, HttpClient Client)> StartServerAsync(
        string connectionString,
        string serialNumber,
        string storageRoot,
        string udsPath)
    {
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
        builder.Services.AddSingleton<IDeviceHostGateObserver>(sp => new RuntimeGateDeviceHostObserver(gateState, "inst-phoenix-1", sp));

        builder.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
        {
            ConnectionString = connectionString,
            DefaultDeviceHostId = "host-1",
            DefaultInstrumentId = "inst-phoenix-1",
            DefaultInstrumentModel = "GA",
            DefaultInstrumentSerialNumber = serialNumber,
            UseManagedInstrumentSelection = false,
            TransportMode = "uds",
        });

        builder.Services.AddSingleton<IWindowsDurabilityProbe, TestVerifiedWindowsDurabilityProbe>();
        builder.Services.AddScientificDataManagedStorage(new ManagedStorageOptions
        {
            ConnectionString = connectionString,
            StorageRoot = storageRoot,
        });

        builder.Services.AddMethodsModule();
        builder.Services.AddScientificProcessingModule();
        builder.Services.AddSingleton<FlowPilot.Modules.Methods.Contracts.IWorkflowMethodReferenceReader, EmptyWorkflowMethodReferenceReader>();
        builder.Services.AddMethodsPersistence(new MethodsPersistenceOptions
        {
            ConnectionString = connectionString,
        });
        builder.Services.AddSingleton<IMethodRevisionLookupPort, MethodRevisionLookupPortAdapter>();

        builder.Services.AddMeasurementPersistence(
            new MeasurementPersistenceOptions
            {
                ConnectionString = connectionString,
                DefaultInstrumentId = "inst-phoenix-1",
            },
            new MeasurementAdvancementOptions
            {
                RescanInterval = TimeSpan.FromMilliseconds(200),
                PageLimit = 50,
                ActivePollDelay = TimeSpan.FromMilliseconds(25),
                EnableBackgroundWorker = true,
            });

        builder.Services.AddServerDeviceHostAdapter(new DeviceHostRegistration("host-1"));
        builder.Services.AddServerIntegration();

        var app = builder.Build();
        var instrumentRuntime = app.Services.GetRequiredService<IInstrumentRuntimeService>();
        await instrumentRuntime.EnsureDefaultInstrumentSeededAsync(openGateImmediately: false);

        app.MapHealthChecks("/health/live");
        app.MapDeviceHostGrpcBridge();
        app.MapAcquisitionApi();
        app.MapInstrumentApi();
        app.MapMethodApi();

        await app.StartAsync();
        _asyncDisposables.Add(app);

        var httpClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") };
        _disposables.Add(httpClient);
        return (app, httpClient);
    }

    private async Task<(PhoenixResidentSession Session, DeviceHostDualStreamClient Client, IDisposable HostLock)> StartDeviceHostAsync(
        int simulatorPort,
        string lockDir,
        string hostDbPath,
        string udsPath,
        TimeSpan commandTimeout)
    {
        var hostLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(hostDbPath),
            LockDirectory = lockDir,
        });
        _disposables.Add(hostLock);

        var session = await PhoenixResidentSession.StartStrictAsync(
            hostLock,
            hostDbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = simulatorPort,
                AwaitSelectedInstrument = false,
                CommandTimeout = commandTimeout,
                StopTimeout = TimeSpan.FromSeconds(3),
                PollInterval = TimeSpan.FromMilliseconds(15),
            });
        _asyncDisposables.Add(session);

        var dualClient = new DeviceHostDualStreamClient(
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

        return (session, dualClient, hostLock);
    }

    private static async Task WaitForGateOpenAsync(WebApplication app)
    {
        var runtime = app.Services.GetRequiredService<IInstrumentRuntimeService>();
        var gateway = app.Services.GetRequiredService<IDeviceHostGateway>();
        await WaitUntilAsync(async () =>
        {
            var rt = await runtime.GetRuntimeAsync("inst-phoenix-1");
            return rt is { CanAcceptNewWork: true } && gateway.GetSessionSnapshot().CanAcceptNewOrdinaryWork;
        }, TimeSpan.FromSeconds(8));
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> predicate, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await predicate())
            {
                return;
            }

            await Task.Delay(40);
        }

        throw new TimeoutException($"Condition was not met within {timeout}.");
    }

    private static async Task<AcquisitionRecord> WaitForTerminalAcquisitionAsync(
        HttpClient client,
        Guid acquisitionId,
        TimeSpan? timeout = null)
    {
        var deadline = DateTimeOffset.UtcNow + (timeout ?? TimeSpan.FromSeconds(15));
        while (DateTimeOffset.UtcNow < deadline)
        {
            var record = await client.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{acquisitionId:D}", JsonOptions);
            if (record is not null && record.State is
                AcquisitionState.Completed or
                AcquisitionState.Failed or
                AcquisitionState.Interrupted or
                AcquisitionState.Unknown or
                AcquisitionState.Rejected)
            {
                return record;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Acquisition '{acquisitionId:D}' did not reach a terminal state.");
    }

    private static async Task<Guid> CreateAndPublishMethodAsync(
        HttpClient client,
        string name,
        object parameters)
    {
        using var createResp = await client.PostAsJsonAsync("/api/methods", new
        {
            requestId = Guid.NewGuid(),
            name,
            description = $"{name} description",
            configuration = MethodTestBody.Scan(parameters),
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var method = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = method["methodId"]!.GetValue<Guid>();
        var draftVersion = method["draftVersion"]!.GetValue<long>();

        using var pubResp = await client.PostAsJsonAsync($"/api/methods/{methodId}/revisions", new
        {
            expectedDraftVersion = draftVersion, requestId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.Created, pubResp.StatusCode);
        var rev = (await pubResp.Content.ReadFromJsonAsync<JsonObject>())!;
        return rev["revisionId"]!.GetValue<Guid>();
    }

    [PostgresRequiredFact]
    public async Task SelectedV1ExecutesV1ParametersEvenAfterV2PublishedAndPersistsSnapshotAndSpArtifact()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString);

        // Create method and publish V1 (single-lamp, slit 1.0 nm, 520->500 nm @ 2 nm)
        using var createResp = await harness.HttpClient.PostAsJsonAsync("/api/methods", new
        {
            requestId = Guid.NewGuid(),
            name = "V1固定吸光度方法",
            description = "测试 V1/V2 隔离",
            configuration = MethodTestBody.Scan(new
            {
                startWavelengthNm = 520.0,
                endWavelengthNm = 500.0,
                intervalNm = 2.0,
                scanSpeedCode = 6,
                measurementMode = "Absorbance",
                slitBandwidthNm = 1.0,
                uvLampEnabled = false,
                visibleLampEnabled = true,
                lampSwitchWavelengthNm = 340,
            }),
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var methodObj = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = methodObj["methodId"]!.GetValue<Guid>();
        var methodCode = methodObj["methodCode"]!.GetValue<string>();

        using var pub1Resp = await harness.HttpClient.PostAsJsonAsync($"/api/methods/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub1Resp.StatusCode);
        var v1RevId = (await pub1Resp.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();

        // Publish V2 with completely different settings BEFORE starting scan with V1
        using var saveV2Resp = await harness.HttpClient.PutAsJsonAsync($"/api/methods/{methodId}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "V1固定吸光度方法",
            description = "V2",
            configuration = MethodTestBody.Scan(new
            {
                startWavelengthNm = 700.0,
                endWavelengthNm = 400.0,
                intervalNm = 1.0,
                scanSpeedCode = 8,
                measurementMode = "Absorbance",
                slitBandwidthNm = 4.0,
                uvLampEnabled = true,
                visibleLampEnabled = true,
                lampSwitchWavelengthNm = 360,
            }),
        });
        Assert.Equal(HttpStatusCode.OK, saveV2Resp.StatusCode);
        using var pub2Resp = await harness.HttpClient.PostAsJsonAsync($"/api/methods/{methodId}/revisions", new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub2Resp.StatusCode);

        // Start acquisition referencing V1 (passing misleading client parameters to prove Server uses authoritative V1!)
        using var startResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "v1-pinned-e2e-1",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 700.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 8u,
            sampleLabel = "V1-Sample",
            methodRevisionId = v1RevId,
        });
        Assert.Equal(HttpStatusCode.Accepted, startResp.StatusCode);
        var accepted = (await startResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!;

        var settled = await WaitForTerminalAcquisitionAsync(harness.HttpClient, accepted.AcquisitionId);
        Assert.Equal(AcquisitionState.Completed, settled.State);
        Assert.Equal(SpectrumCoverageState.Full, settled.CoverageState);
        Assert.Equal(11, settled.ExpectedPointCount);
        Assert.Equal(11, settled.ReceivedPointCount);
        Assert.Equal(methodId, settled.MethodId);
        Assert.Equal(methodCode, settled.MethodCode);
        Assert.Equal("V1固定吸光度方法", settled.MethodName);
        Assert.Equal(v1RevId, settled.MethodRevisionId);
        Assert.Equal(1, settled.MethodRevisionNumber);
        Assert.Equal("Absorbance", settled.MeasurementMode);
        Assert.Equal("A", settled.ResultUnit);

        Assert.Equal("PublishedMethod", settled.MethodSnapshot.SourceKind);
        Assert.Equal(520.0, settled.MethodSnapshot.StartWavelengthNm);
        Assert.Equal(500.0, settled.MethodSnapshot.EndWavelengthNm);
        Assert.Equal(2.0, settled.MethodSnapshot.IntervalNm);
        Assert.Equal(6u, settled.MethodSnapshot.ScanSpeedCode);
        Assert.Equal(300.0, settled.MethodSnapshot.ScanSpeedNmPerMin);
        Assert.Equal(1.0, settled.MethodSnapshot.SlitBandwidthNm);
        Assert.Equal(1, settled.MethodSnapshot.SlitPositionIndex);
        Assert.False(settled.MethodSnapshot.UvLampEnabled);
        Assert.True(settled.MethodSnapshot.VisibleLampEnabled);
        Assert.Null(settled.MethodSnapshot.EffectiveLampSwitchWavelengthNm);

        Assert.NotNull(settled.DeviceEvidence);
        Assert.True(settled.DeviceEvidence.ReadinessVerified);
        Assert.True(settled.DeviceEvidence.BaselineOrReferenceVerified);
        Assert.True(settled.DeviceEvidence.SlitApplied);
        Assert.Equal(1, settled.DeviceEvidence.VerifiedSlitPositionIndex);
        Assert.Equal(1.0, settled.DeviceEvidence.VerifiedSlitBandwidthNm);
        Assert.True(settled.DeviceEvidence.LampsApplied);
        Assert.False(settled.DeviceEvidence.VerifiedUvLampEnabled);
        Assert.True(settled.DeviceEvidence.VerifiedVisibleLampEnabled);
        Assert.False(settled.DeviceEvidence.LampSwitchApplied);
        Assert.True(settled.DeviceEvidence.SpeedApplied);
        Assert.Equal(6u, settled.DeviceEvidence.VerifiedScanSpeedCode);
        Assert.Empty(settled.DeviceEvidence.UnverifiedFields);

        // Verify .sp artifact carries full frozen snapshot and Absorbance unit A
        var spBytes = await harness.HttpClient.GetByteArrayAsync($"/api/acquisitions/{settled.AcquisitionId:D}/sp");
        var decodedSp = harness.SpCodec.Decode(spBytes);
        Assert.Equal(SpUnitType.Absorbance, decodedSp.DSets["Spectrum"].Y.UnitType);
        Assert.Equal(11, decodedSp.DSets["Spectrum"].PointCount);
        var spSnapshot = JsonSerializer.Deserialize<PassiveScanMethodSnapshot>(decodedSp.AcquisitionMetadata!.MethodSnapshotJson!, JsonOptions)!;
        Assert.Equal(v1RevId, spSnapshot.MethodRevisionId);
        Assert.Equal(1.0, spSnapshot.SlitBandwidthNm);
    }

    [PostgresRequiredFact]
    public async Task TwoOpticalRevisionsVerifyCommandHistoryEvidenceAndPersistAcrossServerAndHostRestart()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString);

        var revSingleLamp = await CreateAndPublishMethodAsync(harness.HttpClient, "单灯窄狭缝", new
        {
            startWavelengthNm = 600.0,
            endWavelengthNm = 590.0,
            intervalNm = 2.0,
            scanSpeedCode = 6,
            measurementMode = "Absorbance",
            slitBandwidthNm = 1.0,
            uvLampEnabled = false,
            visibleLampEnabled = true,
            lampSwitchWavelengthNm = 340,
        });

        var revDualLamp = await CreateAndPublishMethodAsync(harness.HttpClient, "双灯切换", new
        {
            startWavelengthNm = 380.0,
            endWavelengthNm = 320.0,
            intervalNm = 10.0,
            scanSpeedCode = 7,
            measurementMode = "Absorbance",
            slitBandwidthNm = 2.0,
            uvLampEnabled = true,
            visibleLampEnabled = true,
            lampSwitchWavelengthNm = 350,
        });

        // Execute Revision 1 (single-lamp)
        using var start1 = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "two-opt-1",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 600.0,
            endWavelengthNm = 590.0,
            intervalNm = 2.0,
            scanSpeedCode = 6u,
            methodRevisionId = revSingleLamp,
        });
        Assert.Equal(HttpStatusCode.Accepted, start1.StatusCode);
        var acq1 = await WaitForTerminalAcquisitionAsync(
            harness.HttpClient,
            (await start1.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!.AcquisitionId);
        Assert.Equal(AcquisitionState.Completed, acq1.State);

        lock (harness.ObservedCommands)
        {
            Assert.DoesNotContain(PhoenixCommandIds.SetLampChangePoint, harness.ObservedCommands);
            harness.ObservedCommands.Clear();
        }

        // Execute Revision 2 (dual-lamp, switch 350 nm)
        using var start2 = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "two-opt-2",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 380.0,
            endWavelengthNm = 320.0,
            intervalNm = 10.0,
            scanSpeedCode = 7u,
            methodRevisionId = revDualLamp,
        });
        Assert.Equal(HttpStatusCode.Accepted, start2.StatusCode);
        var acq2 = await WaitForTerminalAcquisitionAsync(
            harness.HttpClient,
            (await start2.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!.AcquisitionId);
        Assert.Equal(AcquisitionState.Completed, acq2.State);
        Assert.True(acq2.DeviceEvidence?.LampSwitchApplied);
        Assert.Equal(350, acq2.DeviceEvidence?.VerifiedLampSwitchWavelengthNm);
        Assert.Equal(350, harness.Simulator.State.GetLampChangePoint());

        lock (harness.ObservedCommands)
        {
            Assert.Contains(PhoenixCommandIds.SetLampChangePoint, harness.ObservedCommands);
            Assert.Contains(PhoenixCommandIds.GetLampChangePoint, harness.ObservedCommands);
        }

        // Restart Server + DeviceHost and verify historical records & spectra remain queryable
        await harness.DualStreamClient.DisposeAsync();
        await harness.DeviceSession.DisposeAsync();
        harness.DeviceHostLock.Dispose();
        await harness.App.StopAsync();
        await harness.App.DisposeAsync();

        var (restartedApp, restartedClient) = await StartServerAsync(
            connectionString, harness.SerialNumber, harness.StorageRoot, harness.UdsPath);
        var (restartedSession, restartedDual, restartedLock) = await StartDeviceHostAsync(
            harness.Simulator.Port, harness.LockDir, harness.HostDbPath, harness.UdsPath, TimeSpan.FromSeconds(5));
        harness.App = restartedApp;
        harness.HttpClient = restartedClient;
        harness.DeviceSession = restartedSession;
        harness.DualStreamClient = restartedDual;
        harness.DeviceHostLock = restartedLock;

        var reloaded1 = await restartedClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{acq1.AcquisitionId:D}", JsonOptions);
        var reloaded2 = await restartedClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{acq2.AcquisitionId:D}", JsonOptions);
        Assert.NotNull(reloaded1);
        Assert.NotNull(reloaded2);
        Assert.Equal(1.0, reloaded1.DeviceEvidence?.VerifiedSlitBandwidthNm);
        Assert.False(reloaded1.DeviceEvidence?.LampSwitchApplied);
        Assert.Equal(2.0, reloaded2.DeviceEvidence?.VerifiedSlitBandwidthNm);
        Assert.Equal(350, reloaded2.DeviceEvidence?.VerifiedLampSwitchWavelengthNm);
        Assert.Equal("A", reloaded1.ResultUnit);
        Assert.Equal("A", reloaded2.ResultUnit);

        var list = await restartedClient.GetFromJsonAsync<AcquisitionListResult>("/api/acquisitions", JsonOptions);
        Assert.NotNull(list);
        Assert.Contains(list.Items, item => item.AcquisitionId == acq1.AcquisitionId && item.MethodRevisionId == revSingleLamp);
        Assert.Contains(list.Items, item => item.AcquisitionId == acq2.AcquisitionId && item.MethodRevisionId == revDualLamp);
    }

    [PostgresRequiredFact]
    public async Task RejectsUnknownAndDraftMethodRevisionsWithZeroAcquisitionsAndZeroScans()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString);

        using var draftResp = await harness.HttpClient.PostAsJsonAsync("/api/methods", new { requestId = Guid.NewGuid(), name = "草稿方法", configuration = MethodTestBody.Scan() });
        var draftId = (await draftResp.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();

        using var unknownStart = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "bad-rev-1",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 600.0,
            endWavelengthNm = 500.0,
            intervalNm = 1.0,
            methodRevisionId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.NotFound, unknownStart.StatusCode);

        using var draftStart = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "bad-rev-2",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 600.0,
            endWavelengthNm = 500.0,
            intervalNm = 1.0,
            methodRevisionId = draftId,
        });
        Assert.Equal(HttpStatusCode.BadRequest, draftStart.StatusCode);

        var list = await harness.HttpClient.GetFromJsonAsync<AcquisitionListResult>("/api/acquisitions", JsonOptions);
        Assert.NotNull(list);
        Assert.Equal(0, list.TotalCount);
        Assert.Equal(0, harness.Faults.ObservedPassiveScanCommands);
    }

    [PostgresRequiredFact]
    public async Task ReadinessAndReadbackFailuresSettleFailedWithZeroScanPassiveCommandsAndPreserveEvidence()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString, calibrated: false);

        var revId = await CreateAndPublishMethodAsync(harness.HttpClient, "未校准失败方法", new
        {
            startWavelengthNm = 600.0,
            endWavelengthNm = 580.0,
            intervalNm = 2.0,
            scanSpeedCode = 7,
            measurementMode = "Absorbance",
            slitBandwidthNm = 2.0,
            uvLampEnabled = true,
            visibleLampEnabled = true,
            lampSwitchWavelengthNm = 340,
        });

        // 1. Uncalibrated readiness failure -> 0 ScanPassive commands
        using var resp1 = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "readiness-fail-1",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 600.0,
            endWavelengthNm = 580.0,
            intervalNm = 2.0,
            methodRevisionId = revId,
        });
        Assert.Equal(HttpStatusCode.Accepted, resp1.StatusCode);
        var acq1 = await WaitForTerminalAcquisitionAsync(
            harness.HttpClient,
            (await resp1.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!.AcquisitionId);
        Assert.Equal(AcquisitionState.Failed, acq1.State);
        Assert.Equal(0, harness.Faults.ObservedPassiveScanCommands);
        Assert.Equal("ReadinessCheck", acq1.DeviceEvidence?.Stage);
        Assert.False(acq1.DeviceEvidence?.ReadinessVerified);

        // 2. Calibrate simulator, then inject readback mismatch on GetLampState -> 0 ScanPassive commands
        harness.Simulator.State.SetPowerOnCalibrationEnabled(true);
        harness.Faults.InjectCommandFault(PhoenixCommandIds.GetLampState, new CommandFaultRule(
            OverrideResponse: PhoenixResponseType.Success,
            OverridePayload: [0x01])); // UV only instead of UV+Vis

        using var resp2 = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "readback-fail-1",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 600.0,
            endWavelengthNm = 580.0,
            intervalNm = 2.0,
            methodRevisionId = revId,
        });
        Assert.Equal(HttpStatusCode.Accepted, resp2.StatusCode);
        var acq2 = await WaitForTerminalAcquisitionAsync(
            harness.HttpClient,
            (await resp2.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!.AcquisitionId);
        Assert.Equal(AcquisitionState.Failed, acq2.State);
        Assert.Equal(0, harness.Faults.ObservedPassiveScanCommands);
        Assert.Equal("ReadbackVerification", acq2.DeviceEvidence?.Stage);
        Assert.True(acq2.DeviceEvidence?.VerifiedUvLampEnabled);
        Assert.False(acq2.DeviceEvidence?.VerifiedVisibleLampEnabled);
    }

    [PostgresRequiredFact]
    public async Task MidSetupReceiptLossSettlesUnknownWithOriginalOperationIdAndIdempotentLookupReturnsOriginal()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(
            connectionString,
            calibrated: true,
            commandTimeout: TimeSpan.FromMilliseconds(400));

        var revId = await CreateAndPublishMethodAsync(harness.HttpClient, "回执丢失方法", new
        {
            startWavelengthNm = 600.0,
            endWavelengthNm = 580.0,
            intervalNm = 2.0,
            scanSpeedCode = 7,
            measurementMode = "Absorbance",
            slitBandwidthNm = 1.0,
            uvLampEnabled = true,
            visibleLampEnabled = true,
            lampSwitchWavelengthNm = 340,
        });

        harness.Faults.InjectCommandFault(PhoenixCommandIds.LampControl, new CommandFaultRule(DropSilently: true));

        const string idemKey = "mid-setup-unknown-1";
        using var startResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = idemKey,
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 600.0,
            endWavelengthNm = 580.0,
            intervalNm = 2.0,
            methodRevisionId = revId,
        });
        Assert.Equal(HttpStatusCode.Accepted, startResp.StatusCode);
        var created = (await startResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!;

        var settled = await WaitForTerminalAcquisitionAsync(harness.HttpClient, created.AcquisitionId);
        Assert.Equal(AcquisitionState.Unknown, settled.State);
        Assert.Equal(created.OperationId, settled.OperationId);
        Assert.Equal(0, harness.Faults.ObservedPassiveScanCommands);
        Assert.Equal("LampSetup", settled.DeviceEvidence?.Stage);
        Assert.True(settled.DeviceEvidence?.SlitApplied);
        Assert.False(settled.DeviceEvidence?.LampsApplied);

        // Reconcile by idempotency key returns exact original record with 0 new scans
        var reconciled = await harness.HttpClient.GetFromJsonAsync<AcquisitionRecord>(
            $"/api/acquisitions/by-idempotency-key?idempotencyKey={Uri.EscapeDataString(idemKey)}",
            JsonOptions);
        Assert.NotNull(reconciled);
        Assert.Equal(settled.AcquisitionId, reconciled.AcquisitionId);
        Assert.Equal(settled.OperationId, reconciled.OperationId);
        Assert.Equal(0, harness.Faults.ObservedPassiveScanCommands);
    }

    [PostgresRequiredFact]
    public async Task IdempotencyReplaysSameRevisionAndRejectsDifferentRevisionEvenWithIdenticalParameters()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString, calibrated: true);

        var identicalParams = new
        {
            startWavelengthNm = 550.0,
            endWavelengthNm = 530.0,
            intervalNm = 2.0,
            scanSpeedCode = 7,
            measurementMode = "Absorbance",
            slitBandwidthNm = 2.0,
            uvLampEnabled = false,
            visibleLampEnabled = true,
            lampSwitchWavelengthNm = 340,
        };

        using var createResp = await harness.HttpClient.PostAsJsonAsync("/api/methods", new
        {
            requestId = Guid.NewGuid(),
            name = "同参多版本幂等测试",
            configuration = MethodTestBody.Scan(identicalParams),
        });
        var methodId = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();

        using var pub1 = await harness.HttpClient.PostAsJsonAsync($"/api/methods/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        var rev1 = (await pub1.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();

        // Save identical parameters to bump draftVersion -> publish V2 with identical 9 parameters
        using var save2 = await harness.HttpClient.PutAsJsonAsync($"/api/methods/{methodId}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "同参多版本幂等测试",
            description = "V2 identical params",
            configuration = MethodTestBody.Scan(identicalParams),
        });
        Assert.Equal(HttpStatusCode.OK, save2.StatusCode);
        using var pub2 = await harness.HttpClient.PostAsJsonAsync($"/api/methods/{methodId}/revisions", new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() });
        var rev2 = (await pub2.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
        Assert.NotEqual(rev1, rev2);

        const string idemKey = "idem-rev-conflict-1";
        using var firstResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = idemKey,
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 550.0,
            endWavelengthNm = 530.0,
            intervalNm = 2.0,
            scanSpeedCode = 7u,
            methodRevisionId = rev1,
        });
        Assert.Equal(HttpStatusCode.Accepted, firstResp.StatusCode);
        var first = (await firstResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!;

        var settled = await WaitForTerminalAcquisitionAsync(harness.HttpClient, first.AcquisitionId);
        Assert.Equal(AcquisitionState.Completed, settled.State);

        // Retry with same IdempotencyKey + same rev1 -> IdempotentReplay returning original acquisition
        using var replayResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = idemKey,
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 550.0,
            endWavelengthNm = 530.0,
            intervalNm = 2.0,
            scanSpeedCode = 7u,
            methodRevisionId = rev1,
        });
        Assert.Equal(HttpStatusCode.Accepted, replayResp.StatusCode);
        var replayed = (await replayResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!;
        Assert.Equal(first.AcquisitionId, replayed.AcquisitionId);

        // Retry with same IdempotencyKey + different rev2 (EVEN WITH IDENTICAL 9 PARAMETERS) -> 409 Conflict
        using var conflictResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = idemKey,
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 550.0,
            endWavelengthNm = 530.0,
            intervalNm = 2.0,
            scanSpeedCode = 7u,
            methodRevisionId = rev2,
        });
        Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);
        var err = (await conflictResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("IdempotencyConflict", err["code"]!.GetValue<string>());
        Assert.Equal(1, harness.Faults.ObservedPassiveScanCommands);
    }

    [PostgresRequiredFact]
    public async Task ManualScanAndLegacyNullRevisionRecordsRemainCompatible()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString, calibrated: false);

        // Manual scan (methodRevisionId = null) still runs cleanly without requiring optical setup / calibration
        using var manualResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "manual-compat-1",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 510.0,
            endWavelengthNm = 500.0,
            intervalNm = 2.0,
            scanSpeedCode = 7u,
            sampleLabel = "Manual-Compat",
        });
        Assert.Equal(HttpStatusCode.Accepted, manualResp.StatusCode);
        var manual = await WaitForTerminalAcquisitionAsync(
            harness.HttpClient,
            (await manualResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!.AcquisitionId);
        Assert.Equal(AcquisitionState.Completed, manual.State);
        Assert.Null(manual.MethodRevisionId);
        Assert.Equal("Manual", manual.MethodSnapshot.SourceKind);
        Assert.Equal("A", manual.ResultUnit);

        // Legacy row with pre-#71 JSON shape (no sourceKind/measurementMode/resultUnit) loads cleanly
        var legacyReqId = Guid.NewGuid();
        var legacyAcqId = Guid.NewGuid();
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync();
            var legacyJson = JsonSerializer.Serialize(new
            {
                startWavelengthNm = 600.0,
                endWavelengthNm = 400.0,
                intervalNm = 1.0,
                scanSpeedCode = 7,
                expectedPointCount = 201,
                actionType = "PassiveScan",
                actionVersion = 1,
                semanticDigest = "legacy-digest",
            });
            await conn.ExecuteAsync(
                """
                INSERT INTO measurement.acquisition_requests
                    (request_id, idempotency_key, instrument_id, sample_label, method_snapshot_json, state)
                VALUES (@ReqId, 'legacy-row-1', 'inst-phoenix-1', 'Legacy-Row', @Json::jsonb, 'Completed');

                INSERT INTO measurement.acquisitions
                    (acquisition_id, request_id, instrument_id, operation_id, sample_label, method_snapshot_json,
                     coverage_state, received_point_count, expected_point_count, artifact_id, state)
                VALUES (@AcqId, @ReqId, 'inst-phoenix-1', NULL, 'Legacy-Row', @Json::jsonb,
                        'Full', 201, 201, NULL, 'Completed');
                """,
                new { ReqId = legacyReqId, AcqId = legacyAcqId, Json = legacyJson });
        }

        var loadedLegacy = await harness.HttpClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{legacyAcqId:D}", JsonOptions);
        Assert.NotNull(loadedLegacy);
        Assert.Null(loadedLegacy.MethodRevisionId);
        Assert.Equal("Manual", loadedLegacy.MethodSnapshot.SourceKind);
        Assert.Equal("Absorbance", loadedLegacy.MeasurementMode);
        Assert.Equal("A", loadedLegacy.ResultUnit);
    }

    [PostgresRequiredFact]
    public async Task PercentTransmittanceMethodPublishesAcquiresPersistsHistoryAndSealsPercentTSpArtifact()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString, calibrated: true);

        // 1. Capabilities endpoint reports PercentTransmittance enabled with unit %T.
        var caps = (await harness.HttpClient.GetFromJsonAsync<JsonObject>("/api/methods/capabilities/lambda35-peak"))!;
        var pctTMode = Assert.Single(
            caps["measurementModes"]!.AsArray(),
            m => m!["value"]!.GetValue<string>() == "PercentTransmittance")!;
        Assert.True(pctTMode["enabled"]!.GetValue<bool>());
        Assert.Equal("%T", pctTMode["unit"]!.GetValue<string>());

        // 2. Create & publish a %T method revision (dual-lamp, 420 -> 400 nm @ 2 nm, slit 2.0 nm).
        using var createResp = await harness.HttpClient.PostAsJsonAsync("/api/methods", new
        {
            requestId = Guid.NewGuid(),
            name = "透射率端到端方法",
            description = "%T E2E 验证",
            configuration = MethodTestBody.Scan(new
            {
                startWavelengthNm = 420.0,
                endWavelengthNm = 400.0,
                intervalNm = 2.0,
                scanSpeedCode = 6,
                measurementMode = "PercentTransmittance",
                slitBandwidthNm = 2.0,
                uvLampEnabled = true,
                visibleLampEnabled = true,
                lampSwitchWavelengthNm = 340,
            }),
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var methodObj = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = methodObj["methodId"]!.GetValue<Guid>();
        var methodCode = methodObj["methodCode"]!.GetValue<string>();

        using var pubResp = await harness.HttpClient.PostAsJsonAsync(
            $"/api/methods/{methodId}/revisions",
            new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pubResp.StatusCode);
        var revision = (await pubResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var revId = revision["revisionId"]!.GetValue<Guid>();
        Assert.Equal("%T", revision["resultUnit"]!.GetValue<string>());

        // 3. Method compatibility & readiness check succeeds for %T revision.
        var checkObj = (await harness.HttpClient.GetFromJsonAsync<JsonObject>(
            $"/api/acquisitions/method-check?methodRevisionId={revId:D}&instrumentId=inst-phoenix-1"))!;
        Assert.True(checkObj["isCompatible"]!.GetValue<bool>());
        Assert.True(checkObj["canStartAcquisition"]!.GetValue<bool>());
        Assert.Equal("%T", checkObj["revision"]!["resultUnit"]!.GetValue<string>());

        // 4. Start acquisition referencing the %T revision against Phoenix Simulator (default flat 0.25 A -> ~56.234 %T).
        using var startResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "pct-t-e2e-1",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 420.0,
            endWavelengthNm = 400.0,
            intervalNm = 2.0,
            scanSpeedCode = 6u,
            sampleLabel = "PctT-Sample-01",
            methodRevisionId = revId,
        });
        Assert.Equal(HttpStatusCode.Accepted, startResp.StatusCode);
        var accepted = (await startResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!;

        var settled = await WaitForTerminalAcquisitionAsync(harness.HttpClient, accepted.AcquisitionId);
        Assert.Equal(AcquisitionState.Completed, settled.State);
        Assert.Equal(SpectrumCoverageState.Full, settled.CoverageState);
        Assert.Equal(11, settled.ExpectedPointCount);
        Assert.Equal(11, settled.ReceivedPointCount);
        Assert.Equal(methodId, settled.MethodId);
        Assert.Equal(methodCode, settled.MethodCode);
        Assert.Equal("透射率端到端方法", settled.MethodName);
        Assert.Equal(revId, settled.MethodRevisionId);
        Assert.Equal(1, settled.MethodRevisionNumber);
        Assert.Equal("PercentTransmittance", settled.MeasurementMode);
        Assert.Equal("%T", settled.ResultUnit);
        Assert.Equal("PercentTransmittance", settled.MethodSnapshot.MeasurementMode);
        Assert.Equal("%T", settled.MethodSnapshot.ResultUnit);
        Assert.NotNull(settled.DeviceEvidence);
        Assert.True(settled.DeviceEvidence.ReadinessVerified);
        Assert.True(settled.DeviceEvidence.BaselineOrReferenceVerified);
        Assert.True(settled.DeviceEvidence.SlitApplied);
        Assert.True(settled.DeviceEvidence.LampsApplied);
        Assert.True(settled.DeviceEvidence.SpeedApplied);

        // 5. History endpoint retains %T mode and unit traceability.
        var history = (await harness.HttpClient.GetFromJsonAsync<AcquisitionListResult>("/api/acquisitions?limit=20&offset=0", JsonOptions))!;
        var listed = Assert.Single(history.Items, item => item.AcquisitionId == settled.AcquisitionId);
        Assert.Equal("PercentTransmittance", listed.MeasurementMode);
        Assert.Equal("%T", listed.ResultUnit);
        Assert.Equal(revId, listed.MethodRevisionId);

        // 6. HTTP spectrum endpoint returns yUnit == "%T" and accurate %T values (100 * 10^-0.25 = 56.23413...).
        var spectrum = (await harness.HttpClient.GetFromJsonAsync<JsonObject>(
            $"/api/acquisitions/{settled.AcquisitionId:D}/spectrum"))!;
        Assert.Equal("nm", spectrum["xUnit"]!.GetValue<string>());
        Assert.Equal("%T", spectrum["yUnit"]!.GetValue<string>());
        var points = spectrum["points"]!.AsArray();
        Assert.Equal(11, points.Count);
        var expectedPctT = 100.0 * Math.Pow(10.0, -0.25);
        foreach (var pt in points)
        {
            var val = pt!["signalValue"]!.GetValue<double>();
            Assert.InRange(val, expectedPctT - 1.0, expectedPctT + 1.0);
        }

        // 7. Downloaded .sp file decodes with SpUnitType.PercentTransmittance and exact matching values.
        var spBytes = await harness.HttpClient.GetByteArrayAsync($"/api/acquisitions/{settled.AcquisitionId:D}/sp");
        var decodedSp = harness.SpCodec.Decode(spBytes);
        var yDim = decodedSp.DSets[SpDSetNames.Spectrum].Y;
        Assert.Equal("Transmittance", yDim.Name);
        Assert.Equal(SpUnitType.PercentTransmittance, yDim.UnitType);
        Assert.Equal(11, yDim.Values.Length);
        for (var i = 0; i < points.Count; i++)
        {
            Assert.Equal(points[i]!["signalValue"]!.GetValue<double>(), yDim.Values[i], precision: 9);
        }

        var spSnapshot = JsonSerializer.Deserialize<PassiveScanMethodSnapshot>(
            decodedSp.AcquisitionMetadata!.MethodSnapshotJson!,
            JsonOptions)!;
        Assert.Equal("PercentTransmittance", spSnapshot.MeasurementMode);
        Assert.Equal("%T", spSnapshot.ResultUnit);
        Assert.Equal(revId, spSnapshot.MethodRevisionId);
    }

    [PostgresRequiredFact]
    public async Task IdempotentReplayAndConflictSurviveInstrumentIncompatibilityAfterOriginalAdmission()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString, calibrated: true);

        var rev1 = await CreateAndPublishMethodAsync(harness.HttpClient, "幂等重放方法V1", new
        {
            startWavelengthNm = 540.0,
            endWavelengthNm = 520.0,
            intervalNm = 2.0,
            scanSpeedCode = 7,
            measurementMode = "Absorbance",
            slitBandwidthNm = 2.0,
            uvLampEnabled = false,
            visibleLampEnabled = true,
            lampSwitchWavelengthNm = 340,
        });

        var rev2 = await CreateAndPublishMethodAsync(harness.HttpClient, "幂等冲突方法V2", new
        {
            startWavelengthNm = 560.0,
            endWavelengthNm = 520.0,
            intervalNm = 2.0,
            scanSpeedCode = 7,
            measurementMode = "Absorbance",
            slitBandwidthNm = 1.0,
            uvLampEnabled = false,
            visibleLampEnabled = true,
            lampSwitchWavelengthNm = 340,
        });

        const string idemKey = "idem-after-incompat-1";
        using var initialResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = idemKey,
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 540.0,
            endWavelengthNm = 520.0,
            intervalNm = 2.0,
            scanSpeedCode = 7u,
            methodRevisionId = rev1,
        });
        Assert.Equal(HttpStatusCode.Accepted, initialResp.StatusCode);
        var original = (await initialResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!;
        var settled = await WaitForTerminalAcquisitionAsync(harness.HttpClient, original.AcquisitionId);
        Assert.Equal(AcquisitionState.Completed, settled.State);

        // Mutate instrument registration so method-check now reports incompatible (disabled + model changed).
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync();
            await conn.ExecuteAsync(
                """
                UPDATE instruments.instruments
                SET is_enabled = false, model = 'OtherSpectro'
                WHERE instrument_id = 'inst-phoenix-1';
                """);
        }

        // 1. Retrying SAME IdempotencyKey + SAME rev1 MUST still return 202 IdempotentReplay!
        using var replayResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = idemKey,
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 540.0,
            endWavelengthNm = 520.0,
            intervalNm = 2.0,
            scanSpeedCode = 7u,
            methodRevisionId = rev1,
        });
        Assert.Equal(HttpStatusCode.Accepted, replayResp.StatusCode);
        var replayed = (await replayResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!;
        Assert.Equal(original.AcquisitionId, replayed.AcquisitionId);

        // 2. Rebinding SAME IdempotencyKey to DIFFERENT rev2 MUST return 409 IdempotencyConflict (NOT 400 MethodIncompatible)!
        using var conflictResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = idemKey,
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 560.0,
            endWavelengthNm = 520.0,
            intervalNm = 2.0,
            scanSpeedCode = 7u,
            methodRevisionId = rev2,
        });
        Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);
        var conflictErr = (await conflictResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("IdempotencyConflict", conflictErr["code"]!.GetValue<string>());

        // 3. Brand-new IdempotencyKey while instrument is incompatible MUST still be rejected with 400 MethodIncompatible.
        using var freshIncompatResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "idem-fresh-incompat-2",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 560.0,
            endWavelengthNm = 520.0,
            intervalNm = 2.0,
            scanSpeedCode = 7u,
            methodRevisionId = rev2,
        });
        Assert.Equal(HttpStatusCode.BadRequest, freshIncompatResp.StatusCode);
        var incompatErr = (await freshIncompatResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodIncompatible", incompatErr["code"]!.GetValue<string>());
        Assert.Equal(1, harness.Faults.ObservedPassiveScanCommands);
    }

    [PostgresRequiredFact]
    public async Task AdvancePendingAcquisitionsPublishesLivePreparationStagesWithoutDuplicates()
    {
        var connectionString = GetPostgresConnectionString()!;
        await ResetAndMigrateAsync(connectionString, Path.Combine(_tempDir, "stage-push-lock"));

        var observedStages = new List<string>();
        var recorder = new RecordingAcquisitionEventPublisher(observedStages);
        var stagedPort = new StagedEvidenceInstrumentPort();
        var sciPort = new NoOpScientificDataPort();

        var services = new ServiceCollection();
        services.AddSingleton<IAcquisitionInstrumentPort>(stagedPort);
        services.AddSingleton<IAcquisitionScientificDataPort>(sciPort);
        services.AddSingleton<IAcquisitionEventPublisher>(recorder);
        services.AddMeasurementPersistence(
            new MeasurementPersistenceOptions
            {
                ConnectionString = connectionString,
                DefaultInstrumentId = "inst-phoenix-1",
            },
            new MeasurementAdvancementOptions
            {
                EnableBackgroundWorker = false,
            });
        await using var sp = services.BuildServiceProvider();
        var acqService = sp.GetRequiredService<IMeasurementAcquisitionService>();

        var start = await acqService.StartAcquisitionAsync(new StartAcquisitionRequest(
            IdempotencyKey: "stage-push-idem-1",
            InstrumentId: "inst-phoenix-1",
            StartWavelengthNm: 600,
            EndWavelengthNm: 590,
            IntervalNm: 2,
            ScanSpeedCode: 7));
        Assert.Equal(StartAcquisitionStatus.Accepted, start.Status);

        // Armed -> Running
        await acqService.AdvancePendingAcquisitionsOnceAsync();
        observedStages.Clear();

        var t0 = DateTimeOffset.UtcNow;
        var evReadiness = new OpticalVerificationEvidence(
            "ReadinessCheck", null, false, null, null, false, null, null, false, null, false, null, true, false, [], t0);
        var evReadinessClone = new OpticalVerificationEvidence(
            "ReadinessCheck", null, false, null, null, false, null, null, false, null, false, null, true, false, [], t0.AddMilliseconds(5));
        var evSlit = evReadiness with { Stage = "SlitSetup", SlitApplied = true, ObservedAtUtc = t0.AddMilliseconds(10) };
        var evLamp = evSlit with { Stage = "LampSetup", LampsApplied = true, ObservedAtUtc = t0.AddMilliseconds(20) };
        var evReadback = evLamp with
        {
            Stage = "ReadbackVerification",
            VerifiedSlitPositionIndex = 2,
            VerifiedSlitBandwidthNm = 2.0,
            VerifiedUvLampEnabled = true,
            VerifiedVisibleLampEnabled = true,
            ObservedAtUtc = t0.AddMilliseconds(30),
        };

        stagedPort.EnqueueEvidence(evReadiness);
        stagedPort.EnqueueEvidence(evReadinessClone); // semantically unchanged -> must NOT push duplicate
        stagedPort.EnqueueEvidence(evSlit);
        stagedPort.EnqueueEvidence(evLamp);
        stagedPort.EnqueueEvidence(evReadback);

        for (var i = 0; i < 5; i++)
        {
            await acqService.AdvancePendingAcquisitionsOnceAsync();
        }

        Assert.Equal(["ReadinessCheck", "SlitSetup", "LampSetup", "ReadbackVerification"], observedStages);
    }

    private sealed class RecordingAcquisitionEventPublisher(List<string> stages) : IAcquisitionEventPublisher
    {
        public ValueTask PublishAcquisitionUpdatedAsync(AcquisitionRecord acquisition, CancellationToken cancellationToken = default)
        {
            if (acquisition.DeviceEvidence?.Stage is { } stage)
            {
                stages.Add(stage);
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask PublishSpectrumChunkStagedAsync(Guid acquisitionId, int startIndex, IReadOnlyList<SpectrumPointDto> points, int totalReceivedPoints, string? yUnit = null, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;

        public ValueTask PublishSystemStatusChangedAsync(string instrumentId, string gateState, string? reason, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;
    }

    private sealed class StagedEvidenceInstrumentPort : IAcquisitionInstrumentPort
    {
        private readonly Queue<OpticalVerificationEvidence> _evidenceQueue = new();
        private OpticalVerificationEvidence? _lastEvidence;
        private PortOperationExecutionState _state = PortOperationExecutionState.Armed;
        private Guid _operationId;

        public void EnqueueEvidence(OpticalVerificationEvidence evidence) => _evidenceQueue.Enqueue(evidence);

        public string? GetReconciliationInstrumentId(string defaultInstrumentId) => null;

        public Task<ArmInstrumentOperationOutcome> TryArmOperationInTransactionAsync(System.Data.Common.DbConnection connection, System.Data.Common.DbTransaction transaction, ArmInstrumentOperationCommand command, CancellationToken cancellationToken = default)
        {
            _operationId = command.OperationId;
            _state = PortOperationExecutionState.Armed;
            return Task.FromResult(new ArmInstrumentOperationOutcome(PortArmStatus.Armed, 1, 1));
        }

        public Task<InstrumentOperationEvidence?> GetOperationEvidenceAsync(Guid operationId, CancellationToken cancellationToken = default)
            => Task.FromResult<InstrumentOperationEvidence?>(new InstrumentOperationEvidence(
                operationId, "inst-phoenix-1", Guid.NewGuid(), 1, 1, 1, _state, 1, null, "cs-1", "as-1"));

        public Task<DispatchInstrumentScanOutcome> DispatchScanAsync(DispatchInstrumentScanCommand command, CancellationToken cancellationToken = default)
        {
            _state = PortOperationExecutionState.Running;
            return Task.FromResult(new DispatchInstrumentScanOutcome(PortDispatchStatus.Accepted, 1, 1));
        }

        public Task<StopInstrumentScanOutcome> DispatchStopAsync(StopInstrumentScanCommand command, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<QueryInstrumentOperationOutcome> QueryOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
        {
            if (_state == PortOperationExecutionState.Armed)
            {
                return Task.FromResult(new QueryInstrumentOperationOutcome(true, false, PortOperationExecutionState.Armed, 1, 1, 0, 0, false, null));
            }

            if (_evidenceQueue.Count > 0)
            {
                _lastEvidence = _evidenceQueue.Dequeue();
            }

            return Task.FromResult(new QueryInstrumentOperationOutcome(
                Reachable: true,
                Found: true,
                ExecutionState: PortOperationExecutionState.Running,
                HostGeneration: 1,
                ConnectionGeneration: 1,
                ObservedPoints: 0,
                UnackedChunkCount: 0,
                EvidenceGap: false,
                Detail: null,
                DeviceEvidence: _lastEvidence));
        }

        public Task<FetchSpoolBatchOutcome> FetchSpoolChunksAsync(Guid operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, string? measurementMode = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new FetchSpoolBatchOutcome(true, [], false, 0));

        public Task<AckSpoolRangeOutcome> AckSpoolRangeAsync(Guid operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default)
            => Task.FromResult(new AckSpoolRangeOutcome(true, 0));

        public Task<AdvanceInstrumentOperationOutcome> AdvanceOperationStateAsync(AdvanceInstrumentOperationCommand command, CancellationToken cancellationToken = default)
        {
            _state = command.TargetState;
            return Task.FromResult(new AdvanceInstrumentOperationOutcome(true));
        }

        public Task<bool> ReleaseActiveOperationSlotAsync(string instrumentId, Guid operationId, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<IReadOnlyDictionary<Guid, RecoveryConfirmationInfo>> GetRecoveryConfirmationsByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, RecoveryConfirmationInfo>>(new Dictionary<Guid, RecoveryConfirmationInfo>());

        public Task<ReconciliationCompletionOutcome> TryCompleteReconciliationAsync(string instrumentId, bool hasPendingAcquisitions, CancellationToken cancellationToken = default)
            => Task.FromResult(new ReconciliationCompletionOutcome(false, null, null));
    }

    private sealed class NoOpScientificDataPort : IAcquisitionScientificDataPort
    {
        public Task<ArtifactPublicationReadiness> GetArtifactPublicationReadinessAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new ArtifactPublicationReadiness(true));
        public Task EnsureCommitOperationAsync(Guid commitOperationId, Guid operationId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task<StageChunkOutcome> StageChunkAsync(StageChunkCommand command, CancellationToken cancellationToken = default)
            => Task.FromResult(new StageChunkOutcome(true, false, command.Points.Count));
        public Task<PublishArtifactOutcome> SealAndPublishAsync(PublishArtifactCommand command, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task CloseFailedAsync(Guid commitOperationId, string reason, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task<ReadSpectrumOutcome?> ReadArtifactSpectrumAsync(Guid artifactId, CancellationToken cancellationToken = default)
            => Task.FromResult<ReadSpectrumOutcome?>(null);
        public Task<IReadOnlyList<SpectrumPointDto>> ReadStagedSpectrumPointsAsync(Guid commitOperationId, string streamId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<SpectrumPointDto>>([]);
        public Task<ArtifactDownloadResult?> ReadArtifactBytesAsync(Guid artifactId, CancellationToken cancellationToken = default)
            => Task.FromResult<ArtifactDownloadResult?>(null);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
