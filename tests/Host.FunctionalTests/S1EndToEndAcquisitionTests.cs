using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Dapper;
using FlowPilot.DeviceHost.Grpc;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.InstrumentSimulator.Spectra;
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
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit.Abstractions;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
public sealed class S1EndToEndAcquisitionTests(ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _tempDir = CreateTempDir();
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<IDisposable> _disposables = [];

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"fp-s1-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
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
                DROP SCHEMA IF EXISTS workflow CASCADE;
                DROP SCHEMA IF EXISTS samples CASCADE;
                DROP SCHEMA IF EXISTS scientific_processing CASCADE;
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

    private sealed class TestServerHarness
    {
        public required WebApplication App { get; init; }
        public required HttpClient HttpClient { get; init; }
        public required PhoenixVirtualInstrument Simulator { get; init; }
        public required SimulatorFaultController Faults { get; init; }
        public required PhoenixResidentSession DeviceSession { get; init; }
        public required DeviceHostDualStreamClient DualStreamClient { get; init; }
        public required DeviceHostBridgeCoordinator Coordinator { get; init; }
        public required RuntimeGateState GateState { get; init; }
        public required IInstrumentRuntimeService InstrumentRuntime { get; init; }
        public required IMeasurementAcquisitionService AcquisitionService { get; init; }
        public required ISpSpectrumCodec SpCodec { get; init; }
    }

    private async Task<TestServerHarness> StartFullStackAsync(
        string connectionString,
        TimeSpan? rescanInterval = null,
        ISignalDispatcher? customSignalDispatcher = null,
        bool connectDeviceHost = true,
        bool enableBackgroundWorker = true,
        ISpectrumSource? spectrumSource = null,
        bool managedSelection = false)
    {
        var lockDir = Path.Combine(_tempDir, "locks");
        var storageRoot = Path.Combine(_tempDir, "storage");
        var udsPath = Path.Combine(_tempDir, "devicehost.sock");
        Directory.CreateDirectory(lockDir);
        Directory.CreateDirectory(storageRoot);

        await ResetAndMigrateDatabaseAsync(connectionString, Path.Combine(_tempDir, "mig-lock"));

        // 1. Start PhoenixVirtualInstrument with Lambda35Peak_0_4_5_18 profile.
        var simOptions = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = spectrumSource is null ? "SIM-L35-E2E-001" : ChiantiReplayEndpoints.SimulatorSerialNumber,
            Model = "GA",
        };
        simOptions.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        if (spectrumSource is not null)
        {
            simOptions.IgnoreScanSpeed = true;
            simOptions.JitterMode = SignalJitterMode.None;
        }
        var faults = new SimulatorFaultController();
        var simulator = new PhoenixVirtualInstrument(simOptions, spectrumSource, faults);
        simulator.Start();
        _asyncDisposables.Add(simulator);

        // 2. Start FlowPilot.Server (Kestrel HTTP + gRPC UDS bridge + PG + ManagedStorage + AdvancementWorker).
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
            DefaultInstrumentSerialNumber = simOptions.SerialNumber,
            UseManagedInstrumentSelection = managedSelection,
            TransportMode = "uds",
        });

        builder.Services.AddSingleton<IWindowsDurabilityProbe, TestVerifiedWindowsDurabilityProbe>();
        builder.Services.AddScientificDataManagedStorage(new ManagedStorageOptions
        {
            ConnectionString = connectionString,
            StorageRoot = storageRoot,
        });

        if (customSignalDispatcher is not null)
        {
            builder.Services.AddSingleton(customSignalDispatcher);
        }

        builder.Services.AddMeasurementRuntime(
            new MeasurementPersistenceOptions
            {
                ConnectionString = connectionString,
                DefaultInstrumentId = "inst-phoenix-1",
            },
            new MeasurementAdvancementOptions
            {
                RescanInterval = rescanInterval ?? TimeSpan.FromSeconds(2),
                PageLimit = 50,
                ActivePollDelay = TimeSpan.FromMilliseconds(30),
                EnableBackgroundWorker = enableBackgroundWorker,
            });

        builder.Services.AddServerDeviceHostAdapter(new DeviceHostRegistration("host-1"));
        builder.Services.AddServerIntegration();
        if (spectrumSource is not null)
        {
            builder.Services.AddChiantiReplay(connectionString, "inst-phoenix-1");
        }

        var app = builder.Build();
        var instrumentRuntime = app.Services.GetRequiredService<IInstrumentRuntimeService>();
        if (managedSelection)
        {
            await app.Services.GetRequiredService<IWorkstationInstrumentService>().InitializeAsync(CancellationToken.None);
        }
        else
        {
            await instrumentRuntime.EnsureDefaultInstrumentSeededAsync(openGateImmediately: false);
        }

        app.MapHealthChecks("/health/live");
        app.MapDeviceHostGrpcBridge();
        app.MapAcquisitionApi();
        app.MapInstrumentApi();
        if (spectrumSource is not null)
        {
            app.MapChiantiReplay();
        }

        await app.StartAsync();
        _asyncDisposables.Add(app);

        // 3. Start DeviceHost PhoenixResidentSession + DualStreamClient.
        var hostDbPath = Path.Combine(_tempDir, "devicehost-journal.db");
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
                Port = simulator.Port,
                AwaitSelectedInstrument = managedSelection,
                CommandTimeout = TimeSpan.FromSeconds(5),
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

        if (connectDeviceHost)
        {
            var connectResult = await dualClient.ConnectAsync();
            Assert.True(connectResult.ControlAccepted, connectResult.ControlRejectReason);
            Assert.True(connectResult.SpectrumAccepted, connectResult.SpectrumRejectReason);

            if (!managedSelection)
            {
                // Wait for DB runtime gate to sync to Open.
                await WaitUntilAsync(async () =>
                {
                    if (!enableBackgroundWorker)
                    {
                        await app.Services.GetRequiredService<IMeasurementAcquisitionService>().AdvancePendingAcquisitionsOnceAsync();
                    }

                    var rt = await instrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
                    return rt is { CanAcceptNewWork: true } &&
                        app.Services.GetRequiredService<IDeviceHostGateway>().GetSessionSnapshot().CanAcceptNewOrdinaryWork;
                }, TimeSpan.FromSeconds(5));
            }
        }

        var httpClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") };
        _disposables.Add(httpClient);

        return new TestServerHarness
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
            SpCodec = app.Services.GetRequiredService<ISpSpectrumCodec>(),
        };
    }

    private sealed class PostgresRequiredFactAttribute : FactAttribute
    {
        public PostgresRequiredFactAttribute()
        {
            Skip = string.IsNullOrWhiteSpace(GetPostgresConnectionString()) ? "FLOWPILOT_TEST_POSTGRES is required." : null;
        }
    }

    [PostgresRequiredFact]
    public async Task InstrumentRegistrationPersistsAndLegacyRegistrationCanBeCompletedInPlace()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString);
        var original = await StartInstrumentScanAsync(harness.HttpClient, "inst-phoenix-1");
        await WaitForDownloadedSpectrumAsync(harness.HttpClient, original);
        var spectrumUrl = $"/api/acquisitions/{original.AcquisitionId:D}/sp";
        var originalSpectrum = await harness.HttpClient.GetByteArrayAsync(spectrumUrl);
        await PostgresMigrationTests.RemoveInstrumentManagementSchemaAsync(connectionString);

        using (var migrationLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = Path.Combine(_tempDir, "mig-lock"),
        }))
        {
            var upgrade = await DatabaseMigrationRunner.MigrateAsync(migrationLock, connectionString);
            Assert.Equal("0006_instrument_registration.sql", Assert.Single(upgrade.AppliedVersions));
        }

        using var before = await GetInstrumentListAsync(harness.HttpClient);
        var legacy = Assert.Single(before.RootElement.EnumerateArray());
        Assert.Equal("inst-phoenix-1", legacy.GetProperty("instrumentId").GetString());
        Assert.False(legacy.GetProperty("canConnect").GetBoolean());

        var details = new { displayName = "Instrument A", host = "127.0.0.1", port = 7001 };
        using var completed = await harness.HttpClient.PutAsJsonAsync("/api/instruments/inst-phoenix-1", details);
        completed.EnsureSuccessStatusCode();
        using var registered = await harness.HttpClient.PostAsJsonAsync("/api/instruments", new
        {
            displayName = "Instrument B", model = "GA", serialNumber = "SIM-REGISTRY-B", host = "127.0.0.1", port = 7002,
        });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);

        using var after = await GetInstrumentListAsync(harness.HttpClient);
        var instruments = after.RootElement.EnumerateArray().ToDictionary(i => i.GetProperty("displayName").GetString()!);
        Assert.Equal(2, instruments.Count);
        Assert.Equal("inst-phoenix-1", instruments["Instrument A"].GetProperty("instrumentId").GetString());
        Assert.Equal("SIM-L35-E2E-001", instruments["Instrument A"].GetProperty("serialNumber").GetString());
        Assert.Equal(7002, instruments["Instrument B"].GetProperty("port").GetInt32());
        Assert.All(instruments.Values, instrument => Assert.True(instrument.GetProperty("canConnect").GetBoolean()));
        var preserved = await harness.HttpClient.GetFromJsonAsync<AcquisitionRecord>(
            $"/api/acquisitions/{original.AcquisitionId:D}", JsonOptions);
        Assert.Equal(original.InstrumentId, preserved!.InstrumentId);
        Assert.Equal(originalSpectrum, await harness.HttpClient.GetByteArrayAsync(spectrumUrl));
    }

    private static async Task<JsonDocument> GetInstrumentListAsync(HttpClient client) =>
        JsonDocument.Parse(await client.GetStringAsync("/api/instruments"));

    [PostgresRequiredFact]
    public async Task ManagedSelectionFencesTheOldSessionWhenTheLogoutReplyIsLost()
    {
        var harness = await StartFullStackAsync(GetPostgresConnectionString()!, managedSelection: true);
        var client = harness.HttpClient;
        var instrumentId = await RegisterInstrumentAsync(client, "A", "SIM-L35-E2E-001", harness.Simulator.Port);
        using (var select = await SelectInstrumentAsync(client, instrumentId))
        {
            Assert.True(select.IsSuccessStatusCode, await select.Content.ReadAsStringAsync());
        }
        await WaitForInstrumentAsync(client, instrumentId);
        var originalController = harness.Simulator.State.GetActiveController();
        using var before = await ReadStatusAsync(client);
        var oldSession = before.RootElement.GetProperty("deviceHostReadiness").GetProperty("connectionSessionId").GetString();

        var other = await RegisterInstrumentAsync(client, "B", "SIM-OTHER", GetFreeTcpPort());
        harness.Faults.InjectFrameInterference(PhoenixCommandIds.UserLogin,
            new FrameInterferenceRule(ResponseDelay: TimeSpan.FromSeconds(6)));
        using (var release = await SelectInstrumentAsync(client, other))
        {
            Assert.Equal(HttpStatusCode.Conflict, release.StatusCode);
            Assert.Contains("release could not be verified", await release.Content.ReadAsStringAsync());
        }

        using (var failed = await ReadStatusAsync(client))
        {
            Assert.Equal(instrumentId, failed.RootElement.GetProperty("instrumentId").GetString());
            if (failed.RootElement.GetProperty("canAcceptNewWork").GetBoolean())
            {
                Assert.NotEqual(oldSession,
                    failed.RootElement.GetProperty("deviceHostReadiness").GetProperty("connectionSessionId").GetString());
            }
        }
        await WaitForInstrumentAsync(client, instrumentId);
        using var after = await ReadStatusAsync(client);
        Assert.NotEqual(oldSession, after.RootElement.GetProperty("deviceHostReadiness").GetProperty("connectionSessionId").GetString());
        var newController = harness.Simulator.State.GetActiveController();
        Assert.NotNull(newController);
        Assert.NotEqual(originalController!.ConnectionId, newController.ConnectionId);
    }

    [PostgresRequiredFact]
    public async Task ManagedSelectionScansBBAAndRejectsBusySwitchAndStaleBrowserWithoutDeviceCommands()
    {
        var harness = await StartFullStackAsync(GetPostgresConnectionString()!, managedSelection: true);
        var (simulatorA, client) = (harness.Simulator, harness.HttpClient);
        var optionsB = new PhoenixInstrumentOptions { Port = 0, Model = "GA", SerialNumber = "SIM-MANAGED-B" };
        optionsB.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        var simulatorB = new PhoenixVirtualInstrument(optionsB);
        simulatorB.Start();
        _asyncDisposables.Add(simulatorB);

        var commandsA = new ConcurrentQueue<PhoenixCommandId>();
        var commandsB = new ConcurrentQueue<PhoenixCommandId>();
        simulatorA.CommandReceived += commandsA.Enqueue;
        simulatorB.CommandReceived += commandsB.Enqueue;

        using (var status = await ReadStatusAsync(client))
        {
            Assert.False(status.RootElement.GetProperty("canAcceptNewWork").GetBoolean());
            Assert.True(status.RootElement.GetProperty("deviceHostReadiness").GetProperty("controlStreamConnected").GetBoolean());
            Assert.True(status.RootElement.GetProperty("deviceHostReadiness").GetProperty("spectrumStreamConnected").GetBoolean());
        }
        Assert.Null(simulatorA.State.GetActiveController());
        Assert.Null(simulatorB.State.GetActiveController());
        var a = await RegisterInstrumentAsync(client, "A", "SIM-L35-E2E-001", simulatorA.Port);
        var b = await RegisterInstrumentAsync(client, "B", optionsB.SerialNumber, simulatorB.Port);

        using (var connect = await SelectInstrumentAsync(client, b))
        {
            Assert.True(connect.IsSuccessStatusCode, await connect.Content.ReadAsStringAsync());
        }
        await WaitForInstrumentAsync(client, b);
        Assert.Null(simulatorA.State.GetActiveController());
        Assert.NotNull(simulatorB.State.GetActiveController());

        var barrier = simulatorB.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
        AcquisitionRecord first;
        try
        {
            first = await StartInstrumentScanAsync(client, b);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await barrier.WaitUntilReachedAsync(timeout.Token);
            using var switchWhileBusy = await SelectInstrumentAsync(client, a);
            using var releaseWhileBusy = await client.DeleteAsync("/api/instruments/selection");
            Assert.Equal(HttpStatusCode.Conflict, switchWhileBusy.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, releaseWhileBusy.StatusCode);
            Assert.Contains(first.OperationId!.Value.ToString("D"), await switchWhileBusy.Content.ReadAsStringAsync());
            Assert.NotNull(simulatorB.State.GetActiveController());
            Assert.DoesNotContain(PhoenixCommandIds.CancelStop, commandsB);
        }
        finally
        {
            barrier.Release();
        }

        await WaitForDownloadedSpectrumAsync(client, first);
        await WaitForInstrumentAsync(client, b);
        var second = await StartInstrumentScanAsync(client, b);
        await WaitForDownloadedSpectrumAsync(client, second);
        await WaitForInstrumentAsync(client, b);

        using (var rename = await client.PutAsJsonAsync($"/api/instruments/{b}", new { displayName = "Renamed B" }))
        {
            rename.EnsureSuccessStatusCode();
        }
        using (var address = await client.PutAsJsonAsync($"/api/instruments/{b}", new { port = simulatorA.Port }))
        using (var disable = await client.PutAsJsonAsync($"/api/instruments/{b}", new { isEnabled = false }))
        {
            Assert.Equal(HttpStatusCode.Conflict, address.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, disable.StatusCode);
        }

        using (var change = await SelectInstrumentAsync(client, a))
        {
            Assert.True(change.IsSuccessStatusCode, await change.Content.ReadAsStringAsync());
        }
        await WaitForInstrumentAsync(client, a);
        Assert.NotNull(simulatorA.State.GetActiveController());
        Assert.Null(simulatorB.State.GetActiveController());

        using (var stale = await PostInstrumentScanAsync(client, b))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Contains("CurrentInstrumentChanged", await stale.Content.ReadAsStringAsync());
        }
        Assert.DoesNotContain(PhoenixCommandIds.ScanPassive, commandsA);
        Assert.Equal(2, commandsB.Count(command => command == PhoenixCommandIds.ScanPassive));
        var third = await StartInstrumentScanAsync(client, a);
        await WaitForDownloadedSpectrumAsync(client, third);
        await WaitForInstrumentAsync(client, a);
        Assert.Equal(1, commandsA.Count(command => command == PhoenixCommandIds.ScanPassive));
        Assert.Equal(2, commandsB.Count(command => command == PhoenixCommandIds.ScanPassive));

        using (var disable = await client.PutAsJsonAsync($"/api/instruments/{b}", new { isEnabled = false }))
        {
            disable.EnsureSuccessStatusCode();
        }
        var history = await client.GetFromJsonAsync<AcquisitionListResult>("/api/acquisitions", JsonOptions);
        Assert.Equal([a, b, b], history!.Items.Select(item => item.InstrumentId).ToArray());
        using (var selectDisabled = await SelectInstrumentAsync(client, b))
        {
            Assert.Equal(HttpStatusCode.Conflict, selectDisabled.StatusCode);
        }

        var wrong = await RegisterInstrumentAsync(client, "Wrong identity", "MISMATCH", simulatorB.Port);
        using (var failedSwitch = await SelectInstrumentAsync(client, wrong))
        {
            Assert.Equal(HttpStatusCode.Conflict, failedSwitch.StatusCode);
            Assert.Contains("serial number mismatch", await failedSwitch.Content.ReadAsStringAsync());
        }
        Assert.Null(simulatorA.State.GetActiveController());
        using (var status = await ReadStatusAsync(client))
        {
            Assert.False(status.RootElement.GetProperty("canAcceptNewWork").GetBoolean());
            Assert.Equal(JsonValueKind.Null, status.RootElement.GetProperty("instrumentSelection").GetProperty("activeInstrumentId").ValueKind);
        }
        var offline = await RegisterInstrumentAsync(client, "Offline", "SIM-OFFLINE", GetFreeTcpPort());
        using (var unreachable = await SelectInstrumentAsync(client, offline))
        {
            Assert.Equal(HttpStatusCode.Conflict, unreachable.StatusCode);
            Assert.Contains("Could not connect", await unreachable.Content.ReadAsStringAsync());
        }

        Assert.True(simulatorA.State.TryLogin("other", "other", 1));
        try
        {
            using var occupied = await SelectInstrumentAsync(client, a);
            Assert.Equal(HttpStatusCode.Conflict, occupied.StatusCode);
            Assert.Contains("Exclusive Controller login failed", await occupied.Content.ReadAsStringAsync());
        }
        finally
        {
            simulatorA.State.ReleaseControllerIfOwned("other");
        }

        using (var retry = await SelectInstrumentAsync(client, a))
        {
            Assert.True(retry.IsSuccessStatusCode, await retry.Content.ReadAsStringAsync());
        }
        await WaitForInstrumentAsync(client, a);

        using (var enable = await client.PutAsJsonAsync($"/api/instruments/{b}", new { isEnabled = true }))
        {
            enable.EnsureSuccessStatusCode();
        }
        var readyToRace = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var switchTask = Task.Run(async () =>
        {
            await readyToRace.Task;
            return await SelectInstrumentAsync(client, b);
        });
        var startTask = Task.Run(async () =>
        {
            await readyToRace.Task;
            return await PostInstrumentScanAsync(client, a);
        });
        readyToRace.SetResult();
        await Task.WhenAll(switchTask, startTask);
        using var racingSwitch = await switchTask;
        using var racingScan = await startTask;
        if (racingScan.StatusCode == HttpStatusCode.Accepted)
        {
            var measured = (await racingScan.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!;
            Assert.Equal(a, measured.InstrumentId);
            await WaitForDownloadedSpectrumAsync(client, measured);
            Assert.Equal(2, commandsA.Count(command => command == PhoenixCommandIds.ScanPassive));
        }
        else
        {
            Assert.Equal(HttpStatusCode.Conflict, racingScan.StatusCode);
            Assert.True(racingSwitch.IsSuccessStatusCode, await racingSwitch.Content.ReadAsStringAsync());
            Assert.Equal(1, commandsA.Count(command => command == PhoenixCommandIds.ScanPassive));
        }
        Assert.Equal(2, commandsB.Count(command => command == PhoenixCommandIds.ScanPassive));
        if (!racingSwitch.IsSuccessStatusCode)
        {
            Assert.Equal(HttpStatusCode.Conflict, racingSwitch.StatusCode);
        }
        await WaitForInstrumentAsync(client, racingSwitch.IsSuccessStatusCode ? b : a);
        using var disconnected = await client.DeleteAsync("/api/instruments/selection");
        disconnected.EnsureSuccessStatusCode();
        Assert.Null(simulatorA.State.GetActiveController());
        Assert.Null(simulatorB.State.GetActiveController());
    }

    private static async Task<string> RegisterInstrumentAsync(HttpClient client, string name, string serial, int port)
    {
        using var response = await client.PostAsJsonAsync("/api/instruments",
            new { displayName = name, model = "GA", serialNumber = serial, host = "127.0.0.1", port });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var registration = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return registration.RootElement.GetProperty("instrumentId").GetString()!;
    }

    private static Task<HttpResponseMessage> SelectInstrumentAsync(HttpClient client, string instrumentId) =>
        client.PutAsJsonAsync("/api/instruments/selection", new { instrumentId });

    private static async Task<JsonDocument> ReadStatusAsync(HttpClient client) =>
        JsonDocument.Parse(await client.GetStringAsync("/api/system/status"));

    private static Task WaitForInstrumentAsync(HttpClient client, string instrumentId) =>
        WaitUntilAsync(async () =>
        {
            using var status = await ReadStatusAsync(client);
            return status.RootElement.GetProperty("instrumentId").GetString() == instrumentId &&
                status.RootElement.GetProperty("canAcceptNewWork").GetBoolean();
        }, TimeSpan.FromSeconds(12), () => client.GetStringAsync("/api/system/status").GetAwaiter().GetResult());

    private static Task<HttpResponseMessage> PostInstrumentScanAsync(HttpClient client, string instrumentId) =>
        client.PostAsJsonAsync("/api/acquisitions", new
        {
            instrumentId, startWavelengthNm = 400, endWavelengthNm = 420, intervalNm = 1,
        });

    private static async Task<AcquisitionRecord> StartInstrumentScanAsync(HttpClient client, string instrumentId)
    {
        using var response = await PostInstrumentScanAsync(client, instrumentId);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!;
    }

    private static async Task WaitForDownloadedSpectrumAsync(HttpClient client, AcquisitionRecord acquisition)
    {
        await WaitUntilAsync(async () =>
        {
            var measurement = await client.GetFromJsonAsync<AcquisitionRecord>(
                $"/api/acquisitions/{acquisition.AcquisitionId:D}", JsonOptions);
            Assert.Equal(acquisition.InstrumentId, measurement!.InstrumentId);
            return measurement.State == AcquisitionState.Completed;
        }, TimeSpan.FromSeconds(12));
        var spectrum = await client.GetByteArrayAsync($"/api/acquisitions/{acquisition.AcquisitionId:D}/sp");
        Assert.NotEmpty(spectrum);
    }

    [PostgresRequiredFact]
    public async Task ChiantiReplayPublishesRunsAndRegistersOneResultFromTheDownloadedSpectrum()
    {
        var connectionString = GetPostgresConnectionString();
        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "FlowPilot.sln")))
        {
            root = root.Parent ?? throw new DirectoryNotFoundException("FlowPilot.sln");
        }
        var fixture = Path.Combine(root.FullName, "tests", "fixtures", "wine-analysis", "samples", "chianti-1.csv");
        var source = new InMemorySpectrumSource(InMemorySpectrumSource.LoadFromCsv(fixture));
        var harness = await StartFullStackAsync(connectionString!, spectrumSource: source);
        var client = harness.HttpClient;
        const string api = "/api/chianti-replay";

        async Task<JsonElement> PostAsync(string path, object body)
        {
            using var response = await client.PostAsJsonAsync(api + path, body);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        var draft = await client.GetFromJsonAsync<JsonElement>(api + "/definition");
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("published").ValueKind);
        Assert.Equal(new[] { "preparation", "visible-scan", "colour-intensity", "register-result" },
            draft.GetProperty("draft").GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("id").GetString()));
        var published = await PostAsync("/publish", new { });
        var versionId = published.GetProperty("versionId").GetGuid();
        Assert.Equal("visible-scan", published.GetProperty("plan").GetProperty("binding").GetProperty("spectrumStepId").GetString());
        var publishedDefinition = await client.GetFromJsonAsync<JsonElement>(api + "/definition");
        Assert.Equal(versionId, publishedDefinition.GetProperty("published").GetProperty("versionId").GetGuid());

        var sample = await PostAsync("/samples", new { number = "W-001", name = "Chianti 1" });
        var sampleId = sample.GetProperty("sampleId").GetGuid();
        var samples = await client.GetFromJsonAsync<JsonElement>(api + "/samples");
        Assert.Contains(samples.EnumerateArray(), row => row.GetProperty("sampleId").GetGuid() == sampleId);
        var run = await PostAsync("/runs", new { sampleId, versionId });
        var runId = run.GetProperty("runId").GetGuid();
        var wait = run.GetProperty("preparation");
        Assert.Equal("AwaitingPreparation", run.GetProperty("state").GetString());
        Assert.False(string.IsNullOrWhiteSpace(wait.GetProperty("reason").GetString()));
        Assert.Equal(JsonValueKind.Null, wait.GetProperty("confirmedAtUtc").ValueKind);
        var storedWait = await client.GetFromJsonAsync<JsonElement>(api + $"/runs/{runId:D}");
        Assert.Equal(wait.GetProperty("waitId").GetGuid(), storedWait.GetProperty("preparation").GetProperty("waitId").GetGuid());
        var acquisitionsBeforeConfirmation = await client.GetFromJsonAsync<JsonElement>("/api/acquisitions");
        Assert.Equal(0, acquisitionsBeforeConfirmation.GetProperty("totalCount").GetInt32());
        var confirmation = await PostAsync($"/runs/{runId:D}/confirm-preparation", new { operatorName = "Replay operator" });
        Assert.Equal("Scanning", confirmation.GetProperty("state").GetString());
        Assert.Equal("Replay operator", confirmation.GetProperty("preparation").GetProperty("operatorName").GetString());
        var storedConfirmation = await client.GetFromJsonAsync<JsonElement>(api + $"/runs/{runId:D}");
        Assert.Equal(confirmation.GetProperty("preparation").GetProperty("confirmedAtUtc").GetDateTimeOffset(),
            storedConfirmation.GetProperty("preparation").GetProperty("confirmedAtUtc").GetDateTimeOffset());

        JsonElement settled = default;
        await WaitUntilAsync(async () =>
        {
            settled = await client.GetFromJsonAsync<JsonElement>(api + $"/runs/{runId:D}");
            return settled.GetProperty("state").GetString() is "Completed" or "Failed";
        }, TimeSpan.FromSeconds(30));
        Assert.True(settled.GetProperty("state").GetString() == "Completed", settled.ToString());
        var scanOutput = settled.GetProperty("scanOutput");
        Assert.Equal("visible-scan", scanOutput.GetProperty("stepId").GetString());
        Assert.Equal("stored-absorbance-spectrum", scanOutput.GetProperty("port").GetString());
        Assert.Equal("chianti-1:absorbance_reconstructed", scanOutput.GetProperty("simulatorSource").GetString());
        var savedSpectrum = scanOutput.GetProperty("spectrum");
        Assert.Equal(401, savedSpectrum.GetProperty("pointCount").GetInt32());
        var scanAcquisitionId = savedSpectrum.GetProperty("acquisitionId").GetGuid();
        var scanArtifactId = savedSpectrum.GetProperty("artifactId").GetGuid();

        var history = await client.GetFromJsonAsync<JsonElement>(api + "/results");
        var resultId = Assert.Single(history.EnumerateArray()).GetProperty("resultId").GetGuid();
        var result = await client.GetFromJsonAsync<JsonElement>(api + $"/results/{resultId:D}");
        Assert.Equal(runId, result.GetProperty("runId").GetGuid());
        Assert.Equal(sampleId, result.GetProperty("sample").GetProperty("sampleId").GetGuid());
        Assert.Equal("W-001", result.GetProperty("sample").GetProperty("number").GetString());
        Assert.Equal("Chianti 1", result.GetProperty("sample").GetProperty("name").GetString());
        Assert.Equal(versionId, result.GetProperty("workflow").GetProperty("versionId").GetGuid());
        Assert.All(result.GetProperty("steps").EnumerateArray(),
            step => Assert.Equal("Completed", step.GetProperty("state").GetString()));
        Assert.Equal(wait.GetProperty("waitId").GetGuid(), result.GetProperty("preparation").GetProperty("waitId").GetGuid());
        Assert.Equal("Replay operator", result.GetProperty("preparation").GetProperty("operatorName").GetString());

        var calculation = result.GetProperty("result");
        Assert.NotEqual(Guid.Empty, calculation.GetProperty("calculationId").GetGuid());
        Assert.Equal("chianti-1:absorbance_reconstructed", calculation.GetProperty("simulatorSource").GetString());
        Assert.Equal("wine-colour-intensity/v1", calculation.GetProperty("algorithmVersion").GetString());
        var acquisitionId = calculation.GetProperty("acquisitionId").GetGuid();
        Assert.Equal(scanAcquisitionId, acquisitionId);
        Assert.Equal(scanArtifactId, calculation.GetProperty("artifactId").GetGuid());
        var acquisition = await client.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{acquisitionId:D}", JsonOptions);
        Assert.NotNull(acquisition);
        Assert.Equal(AcquisitionState.Completed, acquisition.State);
        Assert.Equal(calculation.GetProperty("artifactId").GetGuid(), acquisition.ArtifactId);
        Assert.NotNull(acquisition.OperationId);

        using var download = await client.GetAsync($"/api/acquisitions/{acquisitionId:D}/sp");
        download.EnsureSuccessStatusCode();
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal($"{scanArtifactId:D}.sp", download.Content.Headers.ContentDisposition?.FileNameStar);
        var bytes = await download.Content.ReadAsByteArrayAsync();
        Assert.Equal(calculation.GetProperty("contentSha256").GetString(), harness.SpCodec.ComputeSha256Hex(bytes));
        var spectrum = harness.SpCodec.Decode(bytes).DSets["Spectrum"];
        Assert.Equal(401, spectrum.PointCount);
        Assert.Equal(Enumerable.Range(380, 401).Reverse().Select(wavelength => (double)wavelength), spectrum.X.Values);
        var pathLengthMm = calculation.GetProperty("pathLengthMm").GetDouble();
        Assert.Equal(2, pathLengthMm);
        var recomputed = (spectrum.Y.Values[360] + spectrum.Y.Values[260] + spectrum.Y.Values[160]) * 10 / pathLengthMm;
        var registered = calculation.GetProperty("colourIntensity").GetDouble();
        Assert.InRange(Math.Abs(registered - 7.7), 0, 1e-5);
        Assert.InRange(Math.Abs(recomputed - 7.7), 0, 1e-5);
        Assert.InRange(Math.Abs(registered - recomputed), 0, 1e-5);
        output.WriteLine($"PostgreSQL Chianti replay executed. Registered={registered:R}, recomputed={recomputed:R}, points={spectrum.PointCount}.");
    }

    [Fact]
    public async Task EndToEndPassiveScanCompletesViaHttpApiAndPreservesDiscreteWavelengthsInJsonAndSpArtifact()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr))
        {
            return;
        }

        var harness = await StartFullStackAsync(connStr);

        // 1. Check GET /api/system/status reports open gate and split readiness.
        var statusResp = await harness.HttpClient.GetAsync("/api/system/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        using (var statusDoc = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync()))
        {
            Assert.True(statusDoc.RootElement.GetProperty("canAcceptNewWork").GetBoolean());
            Assert.True(statusDoc.RootElement.GetProperty("serverPermit").GetProperty("canAcceptNewWork").GetBoolean());
            Assert.True(statusDoc.RootElement.GetProperty("deviceHostReadiness").GetProperty("canExecuteNewScan").GetBoolean());
        }

        // 2. Start independent wavelength Passive Scan via POST /api/acquisitions.
        // Use non-integer fractional step (0.3 nm) to prove real discrete float wavelengths are preserved verbatim!
        var startPayload = new
        {
            idempotencyKey = "e2e-scan-001",
            startWavelengthNm = 400.0,
            endWavelengthNm = 406.0,
            intervalNm = 0.3,
            scanSpeedCode = 7,
            sampleLabel = "Wine-Chianti-E2E",
        };
        var postResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", startPayload);
        Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
        var created = await postResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        Assert.NotNull(created);
        Assert.Equal("Wine-Chianti-E2E", created!.SampleLabel);
        Assert.Equal(400.0, created.MethodSnapshot.StartWavelengthNm);
        Assert.Equal(406.0, created.MethodSnapshot.EndWavelengthNm);
        Assert.Equal(0.3, created.MethodSnapshot.IntervalNm);
        Assert.NotNull(created.OperationId);

        // 3. Idempotent replay with same key returns same AcquisitionId.
        var replayResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", startPayload);
        Assert.Equal(HttpStatusCode.Accepted, replayResp.StatusCode);
        var replayed = await replayResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        Assert.Equal(created.AcquisitionId, replayed!.AcquisitionId);

        // 4. Wait for background advancement loop to complete Spool Durable ACK, .sp publish, and settlement.
        AcquisitionRecord? settled = null;
        await WaitUntilAsync(async () =>
        {
            settled = await harness.HttpClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{created.AcquisitionId:D}", JsonOptions);
            return settled is { State: AcquisitionState.Completed };
        }, TimeSpan.FromSeconds(15));

        Assert.NotNull(settled);
        Assert.Equal(AcquisitionState.Completed, settled!.State);
        Assert.Equal(SpectrumCoverageState.Full, settled.CoverageState);
        Assert.Equal(created.ExpectedPointCount, settled.ReceivedPointCount);
        Assert.NotNull(settled.ArtifactId);

        // 5. Verify GET /api/acquisitions lists the completed acquisition.
        var listResp = await harness.HttpClient.GetFromJsonAsync<AcquisitionListResult>("/api/acquisitions?limit=10&offset=0", JsonOptions);
        Assert.NotNull(listResp);
        Assert.Equal(1, listResp!.TotalCount);
        Assert.Equal(created.AcquisitionId, listResp.Items[0].AcquisitionId);

        // 6. Verify GET /api/acquisitions/{id}/spectrum returns exact discrete wavelengths.
        var spectrum = await harness.HttpClient.GetFromJsonAsync<AcquisitionSpectrumResult>(
            $"/api/acquisitions/{created.AcquisitionId:D}/spectrum", JsonOptions);
        Assert.NotNull(spectrum);
        Assert.False(spectrum!.IsPartial);
        Assert.Equal(settled.ExpectedPointCount, spectrum.PointCount);
        Assert.Equal(settled.ArtifactId, spectrum.ArtifactId);

        // 7. Download immutable .sp via GET /api/acquisitions/{id}/sp and decode with ISpSpectrumCodec.
        var downloadResp = await harness.HttpClient.GetAsync($"/api/acquisitions/{created.AcquisitionId:D}/sp");
        Assert.Equal(HttpStatusCode.OK, downloadResp.StatusCode);
        var shaHeader = downloadResp.Headers.GetValues("X-Content-Sha256").Single();
        var spBytes = await downloadResp.Content.ReadAsByteArrayAsync();
        Assert.Equal(shaHeader, harness.SpCodec.ComputeSha256Hex(spBytes));

        var decodedSp = harness.SpCodec.Decode(spBytes);
        Assert.True(decodedSp.DSets.TryGetValue("Spectrum", out var dset));
        Assert.Equal(spectrum.PointCount, dset!.PointCount);

        // Verify .sp artifact carries complete frozen MethodSnapshotJson and original acquisition timestamp.
        Assert.NotNull(decodedSp.AcquisitionMetadata);
        Assert.False(string.IsNullOrWhiteSpace(decodedSp.AcquisitionMetadata!.MethodSnapshotJson));
        var decodedSnapshot = JsonSerializer.Deserialize<PassiveScanMethodSnapshot>(
            decodedSp.AcquisitionMetadata.MethodSnapshotJson!,
            JsonOptions);
        Assert.Equal(created.MethodSnapshot, decodedSnapshot);
        Assert.NotNull(decodedSp.AcquisitionMetadata.AcquiredAtUtc);
        Assert.True(
            Math.Abs((decodedSp.AcquisitionMetadata.AcquiredAtUtc!.Value - created.CreatedAtUtc).TotalSeconds) < 1.0,
            $"Expected AcquiredAtUtc ({decodedSp.AcquisitionMetadata.AcquiredAtUtc}) to match acquisition CreatedAtUtc ({created.CreatedAtUtc}).");

        // Exact discrete float-precision wavelength preservation (JSON points == .sp X coordinates == instrument float values).
        for (var i = 0; i < dset.PointCount; i++)
        {
            var expectedFloatWl = (double)(float)(400.0m + (i * 0.3m));
            Assert.Equal(expectedFloatWl, spectrum.Points[i].WavelengthNm);
            Assert.Equal(expectedFloatWl, dset.X.Values[i]);
            Assert.Equal(spectrum.Points[i].SignalValue, dset.Y.Values[i], precision: 12);
        }

        // 8. Verify DeviceHost Spool was durably ACKed and cleaned (0 unacked chunks remaining).
        var hostQuery = await harness.Coordinator.QueryOperationAsync(created.OperationId!.Value.ToString("D"));
        Assert.Equal(0u, hostQuery.UnackedChunkCount);
    }

    [Fact]
    public async Task ActiveStopMidScanPreservesPartialSpectrumAndSettlesAsInterrupted()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr))
        {
            return;
        }

        var harness = await StartFullStackAsync(connStr);

        // Pause simulator at point index 25 so we can deterministically issue POST /api/acquisitions/{id}/stop mid-scan.
        var barrier = harness.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 25);

        var postResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "e2e-stop-001",
            startWavelengthNm = 300.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "Stop-Partial-Test",
        });
        Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
        var created = await postResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        Assert.NotNull(created);

        // Wait until simulator reaches the barrier (scan is mid-flight).
        using var barrierCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(barrierCts.Token);

        // Issue active stop via HTTP API.
        var stopResp = await harness.HttpClient.PostAsJsonAsync(
            $"/api/acquisitions/{created!.AcquisitionId:D}/stop",
            new { reason = "Operator aborted mid-scan" });
        Assert.Equal(HttpStatusCode.OK, stopResp.StatusCode);

        barrier.Release();

        // Wait for settlement to Interrupted with Partial coverage.
        AcquisitionRecord? settled = null;
        await WaitUntilAsync(async () =>
        {
            settled = await harness.HttpClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{created.AcquisitionId:D}", JsonOptions);
            return settled is { State: AcquisitionState.Interrupted };
        }, TimeSpan.FromSeconds(15));

        Assert.NotNull(settled);
        Assert.Equal(AcquisitionState.Interrupted, settled!.State);
        Assert.True(settled.CoverageState is SpectrumCoverageState.Partial or SpectrumCoverageState.None);
        if (settled.ReceivedPointCount > 0)
        {
            Assert.NotNull(settled.ArtifactId);
            Assert.Equal(SpectrumCoverageState.Partial, settled.CoverageState);
            var spDownload = await harness.HttpClient.GetAsync($"/api/acquisitions/{created.AcquisitionId:D}/sp");
            Assert.Equal(HttpStatusCode.OK, spDownload.StatusCode);
        }
    }

    [Fact]
    public async Task FT01_DroppedWakeupSignalIsRediscoveredByPeriodicTimerWithoutDuplicateScanAndMeasuresLatencyUnderLoad()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr))
        {
            return;
        }

        // Seam A: deterministically drop ALL in-memory wakeup signals!
        var droppingDispatcher = new DroppingSignalDispatcher();
        var rescanInterval = TimeSpan.FromMilliseconds(400);
        var harness = await StartFullStackAsync(
            connStr,
            rescanInterval: rescanInterval,
            customSignalDispatcher: droppingDispatcher);

        // Create explicit concurrent read load (16 concurrent HTTP readers polling /api/acquisitions & /api/system/status).
        using var loadCts = new CancellationTokenSource();
        var concurrentReaderCount = 16;
        var readerTasks = Enumerable.Range(0, concurrentReaderCount).Select(_ => Task.Run(async () =>
        {
            while (!loadCts.IsCancellationRequested)
            {
                try
                {
                    await harness.HttpClient.GetAsync("/api/acquisitions?limit=50", loadCts.Token);
                    await harness.HttpClient.GetAsync("/api/system/status", loadCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        })).ToArray();

        const int trials = 3;
        var maxRediscoveryLatency = TimeSpan.Zero;

        try
        {
            for (var trial = 0; trial < trials; trial++)
            {
                var sw = Stopwatch.StartNew();
                var postResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
                {
                    idempotencyKey = $"ft01-trial-{trial}",
                    startWavelengthNm = 500.0,
                    endWavelengthNm = 505.0,
                    intervalNm = 1.0,
                    scanSpeedCode = 7,
                    sampleLabel = $"FT01-Trial-{trial}",
                });
                Assert.Equal(HttpStatusCode.Accepted, postResp.StatusCode);
                var created = await postResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
                Assert.NotNull(created);

                // Wait until PeriodicTimer rediscovers the Armed acquisition (moves past Armed).
                await WaitUntilAsync(async () =>
                {
                    var current = await harness.AcquisitionService.GetAcquisitionAsync(created!.AcquisitionId);
                    return current is not null && current.State != AcquisitionState.Armed;
                }, TimeSpan.FromSeconds(10));

                var rediscoveryLatency = sw.Elapsed;
                if (rediscoveryLatency > maxRediscoveryLatency)
                {
                    maxRediscoveryLatency = rediscoveryLatency;
                }

                // Wait for full settlement without restarting Server.
                AcquisitionRecord? settled = null;
                await WaitUntilAsync(async () =>
                {
                    settled = await harness.AcquisitionService.GetAcquisitionAsync(created!.AcquisitionId);
                    return settled is { State: AcquisitionState.Completed or AcquisitionState.Failed or AcquisitionState.Interrupted or AcquisitionState.Unknown };
                }, TimeSpan.FromSeconds(15), () => $"trial={trial}, state={settled?.State}, received={settled?.ReceivedPointCount}/{settled?.ExpectedPointCount}, failure={settled?.FailureReason}");

                Assert.True(
                    settled!.State == AcquisitionState.Completed,
                    $"trial={trial}: Expected Completed, got {settled.State} (received={settled.ReceivedPointCount}/{settled.ExpectedPointCount}, failure={settled.FailureReason})");
                Assert.NotNull(settled.ArtifactId);

                // Verify NO duplicate scan was executed: exactly 1 operation record in PostgreSQL for this acquisition.
                await using var conn = new NpgsqlConnection(connStr);
                await conn.OpenAsync();
                var opCount = await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM instruments.instrument_operations WHERE operation_id = @OpId;",
                    new { OpId = created!.OperationId });
                Assert.Equal(1, opCount);
            }
        }
        finally
        {
            await loadCts.CancelAsync();
            await Task.WhenAll(readerTasks);
        }

        Assert.True(droppingDispatcher.DroppedCount >= trials, $"Expected >= {trials} dropped signals, got {droppingDispatcher.DroppedCount}.");
        output.WriteLine(
            $"FT-01 Measured Max Rediscovery Latency under {concurrentReaderCount} concurrent HTTP readers " +
            $"(RescanInterval={rescanInterval.TotalMilliseconds:F0}ms, {trials} trials, {droppingDispatcher.DroppedCount} dropped signals): " +
            $"{maxRediscoveryLatency.TotalMilliseconds:F1} ms");
        // Rediscovery must occur within a bounded multiple of RescanInterval (never stuck).
        Assert.True(maxRediscoveryLatency < TimeSpan.FromSeconds(5), $"Rediscovery latency too high: {maxRediscoveryLatency}");
    }

    [Fact]
    public async Task SpectrumHandoffRecoversWithNoWakeupsOrOperatorConfirmation()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr)) return;

        var droppingDispatcher = new DroppingSignalDispatcher();
        var harness = await StartFullStackAsync(connStr, rescanInterval: TimeSpan.FromMilliseconds(400),
            customSignalDispatcher: droppingDispatcher);
        var barrier = harness.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);
        var response = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "handoff-without-wakeups",
            startWavelengthNm = 400.0,
            endWavelengthNm = 410.0,
            intervalNm = 1.0,
        });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var original = (await response.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions))!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await barrier.WaitUntilReachedAsync(deadline.Token);

        await harness.DualStreamClient.DisconnectSpectrumStreamAsync();
        await WaitUntilAsync(() => Task.FromResult(!harness.Coordinator.GetSessionSnapshot().SpectrumStreamConnected),
            TimeSpan.FromSeconds(5));
        barrier.Release();

        var operationId = original.OperationId!.Value.ToString("D");
        await WaitUntilAsync(async () =>
        {
            var report = await harness.Coordinator.QueryHostSessionStateAsync();
            return report.InstrumentState == "Idle" && report.PendingSpoolChunks > 0 &&
                string.IsNullOrEmpty(report.ActiveOperationId);
        }, TimeSpan.FromSeconds(10));

        var blocked = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "blocked-before-final-durable-ack",
            startWavelengthNm = 400.0,
            endWavelengthNm = 410.0,
            intervalNm = 1.0,
        });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.True(await harness.DeviceSession.Spool.CountUnackedSpoolChunksForOperationAsync(operationId) > 0);

        var beforeReconnect = droppingDispatcher.DroppedCount;
        Assert.True((await harness.DualStreamClient.ReconnectRawSpectrumStreamOnlyAsync()).Accepted);
        await WaitUntilAsync(async () =>
        {
            using var status = JsonDocument.Parse(await harness.HttpClient.GetStringAsync("/api/system/status"));
            return status.RootElement.GetProperty("canAcceptNewWork").GetBoolean();
        }, TimeSpan.FromSeconds(10));
        Assert.True(droppingDispatcher.DroppedCount > beforeReconnect);
        Assert.Equal(0u, await harness.DeviceSession.Spool.CountUnackedSpoolChunksForOperationAsync(operationId));
        Assert.Null(await harness.InstrumentRuntime.GetLatestConfirmationAsync("inst-phoenix-1"));

        var history = await harness.HttpClient.GetFromJsonAsync<AcquisitionListResult>("/api/acquisitions", JsonOptions);
        var recovered = Assert.Single(history!.Items);
        Assert.Equal(1, history.TotalCount);
        Assert.Equal(original.AcquisitionId, recovered.AcquisitionId);
        Assert.Equal(AcquisitionState.Completed, recovered.State);
        Assert.NotNull(recovered.ArtifactId);
        Assert.Equal(1, harness.Faults.ObservedPassiveScanCommands);
    }

    [Fact]
    public async Task FT04_StaleVersionAndStaleEpochControlCommitsAndLateReceiptsAreRejectedWhilePreservingEvidence()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr))
        {
            return;
        }

        var harness = await StartFullStackAsync(connStr, connectDeviceHost: false);
        await harness.InstrumentRuntime.UpdateGateStateAsync(
            "inst-phoenix-1",
            InstrumentGateStates.Open,
            gateReason: null,
            requiresOperatorConfirmation: false);

        var opId = Guid.NewGuid();
        var armResult = await harness.InstrumentRuntime.TryArmOperationAsync(new ArmOperationRequest(
            opId,
            "inst-phoenix-1",
            Guid.NewGuid(),
            "PassiveScan",
            1,
            "sha256:ft04-digest"));

        Assert.Equal(ArmOperationStatus.Armed, armResult.Status);
        var armedOp = armResult.Operation!;
        Assert.Equal(1L, armedOp.Version);

        // Advance Armed (v1) -> Running (v2).
        var toRunning = await harness.InstrumentRuntime.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            opId,
            InstrumentOperationState.Running,
            ExpectedVersion: 1,
            ExpectedAuthorityEpoch: armedOp.AuthorityEpoch,
            StatusDetail: "Dispatched"));
        Assert.Equal(AdvanceOperationStatus.Updated, toRunning.Status);
        Assert.Equal(2L, toRunning.Operation!.Version);

        // 1. Stale version (expected v1 when current is v2) MUST be rejected!
        var staleVersion = await harness.InstrumentRuntime.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            opId,
            InstrumentOperationState.Failed,
            ExpectedVersion: 1,
            ExpectedAuthorityEpoch: armedOp.AuthorityEpoch,
            StatusDetail: "Late stale-version failure"));
        Assert.Equal(AdvanceOperationStatus.RejectedStaleVersion, staleVersion.Status);

        // 2. Stale authority epoch MUST be rejected!
        var staleEpoch = await harness.InstrumentRuntime.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            opId,
            InstrumentOperationState.Failed,
            ExpectedVersion: 2,
            ExpectedAuthorityEpoch: armedOp.AuthorityEpoch + 99,
            StatusDetail: "Stale epoch receipt"));
        Assert.Equal(AdvanceOperationStatus.RejectedStaleEpoch, staleEpoch.Status);

        // 3. Legitimate completion Running (v2) -> Completed (v3).
        var toCompleted = await harness.InstrumentRuntime.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            opId,
            InstrumentOperationState.Completed,
            ExpectedVersion: 2,
            ExpectedAuthorityEpoch: armedOp.AuthorityEpoch,
            StatusDetail: "Credible natural completion"));
        Assert.Equal(AdvanceOperationStatus.Updated, toCompleted.Status);
        Assert.Equal(3L, toCompleted.Operation!.Version);

        // 4. Late receipt after terminal state (even with matching version v3) MUST be rejected!
        var lateReceipt = await harness.InstrumentRuntime.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            opId,
            InstrumentOperationState.Interrupted,
            ExpectedVersion: 3,
            ExpectedAuthorityEpoch: armedOp.AuthorityEpoch,
            StatusDetail: "Late stop receipt after completion"));
        Assert.Equal(AdvanceOperationStatus.RejectedTerminalState, lateReceipt.Status);

        // Verify original credible evidence is completely preserved.
        var persisted = await harness.InstrumentRuntime.GetOperationAsync(opId);
        Assert.NotNull(persisted);
        Assert.Equal(InstrumentOperationState.Completed, persisted!.State);
        Assert.Equal(3L, persisted.Version);
        Assert.Equal("Credible natural completion", persisted.StatusDetail);
    }

    [Fact]
    public async Task FT07_ConcurrentAcquisitionRequestsAndGateCloseRaceSerializeCleanlyWithAtMostOneArmedScan()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr))
        {
            return;
        }

        // Disable background worker so Armed operations stay Armed while we inspect serialization invariants.
        var harness = await StartFullStackAsync(connStr, enableBackgroundWorker: false);

        // Part A: 8 concurrent POST /api/acquisitions with distinct idempotency keys.
        var concurrentTasks = Enumerable.Range(0, 8).Select(i => harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = $"ft07-concurrent-{i}",
            startWavelengthNm = 350.0,
            endWavelengthNm = 360.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = $"FT07-{i}",
        })).ToArray();

        var responses = await Task.WhenAll(concurrentTasks);
        var acceptedCount = responses.Count(r => r.StatusCode == HttpStatusCode.Accepted);
        var conflictCount = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict);

        Assert.Equal(1, acceptedCount);
        Assert.Equal(7, conflictCount);

        // Verify DB has exactly 1 Armed operation and 1 acquisition.
        await using (var conn = new NpgsqlConnection(connStr))
        {
            await conn.OpenAsync();
            var armedOps = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM instruments.instrument_operations WHERE state = 'Armed';");
            var acqCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM measurement.acquisitions;");
            Assert.Equal(1, armedOps);
            Assert.Equal(1, acqCount);
        }

        // Part B: Race between new acquisition acceptance and gate-close!
        // First clear the previous armed op by completing it.
        var runtime = await harness.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        var op = await harness.InstrumentRuntime.GetOperationAsync(runtime!.ActiveOperationId!.Value);
        await harness.InstrumentRuntime.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            op!.OperationId,
            InstrumentOperationState.Completed,
            op.Version,
            op.AuthorityEpoch));

        var raceStartTasks = Enumerable.Range(0, 6).Select(i => harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = $"ft07-race-{i}",
            startWavelengthNm = 350.0,
            endWavelengthNm = 360.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
        })).ToArray();

        var gateCloseTask = harness.InstrumentRuntime.UpdateGateStateAsync(
            "inst-phoenix-1",
            InstrumentGateStates.BlockedCommunication,
            "Simulated disconnect during acceptance race",
            requiresOperatorConfirmation: true);

        await Task.WhenAll(raceStartTasks.Cast<Task>().Append(gateCloseTask));
        var raceAccepted = raceStartTasks.Count(t => t.Result.StatusCode == HttpStatusCode.Accepted);
        Assert.InRange(raceAccepted, 0, 1);

        // After gate is closed, any subsequent request MUST be rejected with 409 Conflict.
        var afterClose = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "ft07-after-close",
            startWavelengthNm = 350.0,
            endWavelengthNm = 360.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
        });
        Assert.Equal(HttpStatusCode.Conflict, afterClose.StatusCode);
    }

    [Fact]
    public async Task PreSecurityTechnicalConfirmationClearsRecoveryGateRejectsStaleVersionAndNeverBypassesUnknown()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr))
        {
            return;
        }

        var harness = await StartFullStackAsync(connStr, enableBackgroundWorker: false);

        // Put gate into BlockedOperatorConfirmation (simulating post-reconciliation recovery state).
        var blocked = await harness.InstrumentRuntime.UpdateGateStateAsync(
            "inst-phoenix-1",
            InstrumentGateStates.BlockedOperatorConfirmation,
            "Reconciliation complete; operator confirmation required.",
            requiresOperatorConfirmation: true);

        // 1. New acquisition MUST be rejected while recovery gate is closed.
        var blockedScan = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "confirm-blocked-1",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
        });
        Assert.Equal(HttpStatusCode.Conflict, blockedScan.StatusCode);

        using var pageBeforeVersionChange = JsonDocument.Parse(await harness.HttpClient.GetStringAsync("/api/system/status"));
        var displayedVersion = pageBeforeVersionChange.RootElement.GetProperty("serverPermit").GetProperty("runtimeVersion").GetInt64();
        Assert.Equal(blocked.Version, displayedVersion);
        blocked = await harness.InstrumentRuntime.UpdateGateStateAsync(
            "inst-phoenix-1", InstrumentGateStates.BlockedOperatorConfirmation,
            "Recovery evidence updated while the operator reviewed the page.", requiresOperatorConfirmation: true);
        Assert.True(blocked.Version > displayedVersion);

        var staleConfirm = await harness.HttpClient.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            operatorName = "Dr. Alice",
            reason = "Verified instrument cavity empty",
            expectedRuntimeVersion = displayedVersion,
        });
        Assert.Equal(HttpStatusCode.Conflict, staleConfirm.StatusCode);
        Assert.Contains("RejectedStaleVersion", await staleConfirm.Content.ReadAsStringAsync());

        using var refreshedVersionPage = JsonDocument.Parse(await harness.HttpClient.GetStringAsync("/api/system/status"));
        var refreshedVersion = refreshedVersionPage.RootElement.GetProperty("serverPermit").GetProperty("runtimeVersion").GetInt64();
        Assert.Equal(blocked.Version, refreshedVersion);

        // 3. The confirmation is durable while the worker is paused and the gate remains closed.
        var validConfirm = await harness.HttpClient.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            operatorName = "Dr. Alice",
            reason = "Verified instrument cavity empty",
            expectedRuntimeVersion = refreshedVersion,
        });
        Assert.Equal(HttpStatusCode.OK, validConfirm.StatusCode);

        var saved = await harness.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        Assert.NotNull(saved);
        Assert.False(saved!.CanAcceptNewWork);
        Assert.Equal(blocked.Version + 1, saved.Version);
        Assert.Equal(blocked.AuthorityEpoch + 1, saved.AuthorityEpoch);

        using (var status = JsonDocument.Parse(await harness.HttpClient.GetStringAsync("/api/system/status")))
        {
            Assert.False(status.RootElement.GetProperty("canAcceptNewWork").GetBoolean());
            var permit = status.RootElement.GetProperty("serverPermit");
            Assert.False(permit.GetProperty("canSubmitConfirmation").GetBoolean());
            Assert.Contains("Confirmation saved", permit.GetProperty("gateReason").GetString());
        }

        await WaitUntilAsync(async () =>
        {
            await harness.AcquisitionService.AdvancePendingAcquisitionsOnceAsync();
            using var status = JsonDocument.Parse(await harness.HttpClient.GetStringAsync("/api/system/status"));
            return status.RootElement.GetProperty("canAcceptNewWork").GetBoolean();
        }, TimeSpan.FromSeconds(5));

        var additionalOpId = Guid.NewGuid();
        var additionalArm = await harness.InstrumentRuntime.TryArmOperationAsync(new ArmOperationRequest(
            additionalOpId, "inst-phoenix-1", Guid.NewGuid(), "PassiveScan", 1, "sha256:additional-confirmation"));
        Assert.Equal(ArmOperationStatus.Armed, additionalArm.Status);
        var completed = await harness.InstrumentRuntime.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            additionalOpId, InstrumentOperationState.Completed,
            additionalArm.Operation!.Version, additionalArm.Operation.AuthorityEpoch));
        Assert.Equal(AdvanceOperationStatus.Updated, completed.Status);

        // 4. Unknown operation requires active slot release (after .sp settlement) and exact confirmedOperationIds!
        var unknownOpId = Guid.NewGuid();
        var armed = await harness.InstrumentRuntime.TryArmOperationAsync(new ArmOperationRequest(
            unknownOpId,
            "inst-phoenix-1",
            Guid.NewGuid(),
            "PassiveScan",
            1,
            "sha256:unknown-test"));
        Assert.Equal(ArmOperationStatus.Armed, armed.Status);

        var toUnknown = await harness.InstrumentRuntime.TryAdvanceOperationAsync(new AdvanceOperationStateRequest(
            unknownOpId,
            InstrumentOperationState.Unknown,
            ExpectedVersion: 1,
            ExpectedAuthorityEpoch: armed.Operation!.AuthorityEpoch,
            StatusDetail: "Disconnected during invoke window"));
        Assert.Equal(AdvanceOperationStatus.Updated, toUnknown.Status);

        var runtimeWithUnknown = await harness.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        Assert.True(runtimeWithUnknown!.HasUnknownOperation);
        Assert.False(runtimeWithUnknown.CanAcceptNewWork);

        // Before active slot is released (simulating pre-.sp settlement), confirmation MUST be rejected.
        var prematureConfirm = await harness.HttpClient.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            operatorName = "Dr. Bob",
            reason = "Premature confirm before slot release",
            expectedRuntimeVersion = runtimeWithUnknown.Version,
            confirmedOperationIds = new[] { unknownOpId },
        });
        Assert.Equal(HttpStatusCode.Conflict, prematureConfirm.StatusCode);

        // Release active slot (as MeasurementAcquisitionService does once .sp / terminal Unknown settles).
        Assert.True(await harness.InstrumentRuntime.ReleaseActiveOperationSlotAsync("inst-phoenix-1", unknownOpId));
        var runtimeSlotReleased = await harness.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        Assert.Null(runtimeSlotReleased!.ActiveOperationId);

        using var pageBeforeSetChange = JsonDocument.Parse(await harness.HttpClient.GetStringAsync("/api/system/status"));
        var originalPermit = pageBeforeSetChange.RootElement.GetProperty("serverPermit");
        Assert.True(originalPermit.GetProperty("canSubmitConfirmation").GetBoolean());
        var originalVersion = originalPermit.GetProperty("runtimeVersion").GetInt64();
        var originalOperationIds = originalPermit.GetProperty("pendingConfirmationOperations").EnumerateArray()
            .Select(item => item.GetProperty("operationId").GetGuid()).ToArray();
        Assert.Equal(unknownOpId, Assert.Single(originalOperationIds));

        await harness.InstrumentRuntime.MarkOperationRequiresRecoveryConfirmationAsync(
            additionalOpId, "An additional recovery item was discovered while the operator reviewed the page.");
        Assert.Equal(originalVersion, (await harness.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1"))!.Version);

        var staleSet = await harness.HttpClient.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            operatorName = "Dr. Bob",
            reason = "Review the items shown on the original page",
            expectedRuntimeVersion = originalVersion,
            confirmedOperationIds = originalOperationIds,
        });
        Assert.Equal(HttpStatusCode.Conflict, staleSet.StatusCode);
        Assert.Contains("RejectedOperationSetMismatch", await staleSet.Content.ReadAsStringAsync());

        using var refreshedSetPage = JsonDocument.Parse(await harness.HttpClient.GetStringAsync("/api/system/status"));
        var refreshedPermit = refreshedSetPage.RootElement.GetProperty("serverPermit");
        Assert.True(refreshedPermit.GetProperty("canSubmitConfirmation").GetBoolean());
        var refreshedOperationIds = refreshedPermit.GetProperty("pendingConfirmationOperations").EnumerateArray()
            .Select(item => item.GetProperty("operationId").GetGuid()).ToArray();
        Assert.Equal(new[] { unknownOpId, additionalOpId }.Order(), refreshedOperationIds.Order());

        // New scan MUST still be blocked until confirmed!
        var scanWhileUnknown = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "confirm-while-unknown",
            startWavelengthNm = 400.0,
            endWavelengthNm = 405.0,
            intervalNm = 1.0,
        });
        Assert.Equal(HttpStatusCode.Conflict, scanWhileUnknown.StatusCode);

        // Exact confirmedOperationIds match succeeds once, reopens acceptance, and preserves Unknown state permanently!
        var confirmUnknownValid = await harness.HttpClient.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            operatorName = "Dr. Bob",
            reason = "Verified physical safety and partial spectrum",
            expectedRuntimeVersion = refreshedPermit.GetProperty("runtimeVersion").GetInt64(),
            confirmedOperationIds = refreshedOperationIds,
        });
        Assert.Equal(HttpStatusCode.OK, confirmUnknownValid.StatusCode);
        using var confirmed = JsonDocument.Parse(await confirmUnknownValid.Content.ReadAsStringAsync());
        Assert.Equal(refreshedOperationIds.Order(), confirmed.RootElement.GetProperty("confirmedOperationIds")
            .EnumerateArray().Select(item => item.GetGuid()).Order());

        var opAfterConfirm = await harness.InstrumentRuntime.GetOperationAsync(unknownOpId);
        Assert.NotNull(opAfterConfirm);
        Assert.Equal(InstrumentOperationState.Unknown, opAfterConfirm!.State);

        var runtimeAfterConfirm = await harness.InstrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        Assert.False(runtimeAfterConfirm!.CanAcceptNewWork);
        Assert.False(runtimeAfterConfirm.HasUnknownOperation);
        await WaitUntilAsync(async () =>
        {
            await harness.AcquisitionService.AdvancePendingAcquisitionsOnceAsync();
            using var status = JsonDocument.Parse(await harness.HttpClient.GetStringAsync("/api/system/status"));
            return status.RootElement.GetProperty("canAcceptNewWork").GetBoolean();
        }, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ExtremeStepIntervalReturnsBadRequestAndNonFiniteSpectrumSerializesAsNullWithoutHttp500()
    {
        var connStr = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connStr))
        {
            return;
        }

        var harness = await StartFullStackAsync(connStr);

        // 1. Extreme tiny step size (190 -> 1100 nm, step 1e-9) MUST be rejected with 400 Bad Request, never overflow!
        var overflowAttempt = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "extreme-step-overflow",
            startWavelengthNm = 190.0,
            endWavelengthNm = 1100.0,
            intervalNm = 1e-9,
            scanSpeedCode = 7,
        });
        Assert.Equal(HttpStatusCode.BadRequest, overflowAttempt.StatusCode);
        var overflowBody = await overflowAttempt.Content.ReadAsStringAsync();
        Assert.Contains("InvalidParameters", overflowBody);

        // 2. Non-positive ADC produces double.NaN in .sp, and GET /api/acquisitions/{id}/spectrum serializes NaN as JSON null (HTTP 200).
        harness.Faults.InjectPassiveReadValueMutation(new FlowPilot.InstrumentSimulator.Faults.PassiveReadValueMutationRule(
            ReadOrdinal: 1,
            PointOffsetInBatch: 1,
            SampleAdcDelta: -200_000_000,
            RemainingCount: 1));

        var startResp = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "nan-spectrum-http-json",
            startWavelengthNm = 400.0,
            endWavelengthNm = 404.0,
            intervalNm = 1.0,
            scanSpeedCode = 7,
            sampleLabel = "NonPositive-ADC-Test",
        });
        Assert.Equal(HttpStatusCode.Accepted, startResp.StatusCode);
        var created = await startResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        Assert.NotNull(created);

        AcquisitionRecord? settled = null;
        await WaitUntilAsync(async () =>
        {
            settled = await harness.HttpClient.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{created!.AcquisitionId:D}", JsonOptions);
            return settled is { State: AcquisitionState.Completed };
        }, TimeSpan.FromSeconds(15));

        var spectrumResp = await harness.HttpClient.GetAsync($"/api/acquisitions/{created!.AcquisitionId:D}/spectrum");
        Assert.Equal(HttpStatusCode.OK, spectrumResp.StatusCode);
        var rawJson = await spectrumResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(rawJson);
        var pointsArray = doc.RootElement.GetProperty("points");
        Assert.Equal(5, pointsArray.GetArrayLength());
        Assert.Equal(JsonValueKind.Null, pointsArray[1].GetProperty("signalValue").ValueKind);
        Assert.Equal(JsonValueKind.Number, pointsArray[0].GetProperty("signalValue").ValueKind);

        // Binary .sp file still preserves IEEE-754 double.NaN losslessly!
        var spBytes = await harness.HttpClient.GetByteArrayAsync($"/api/acquisitions/{created.AcquisitionId:D}/sp");
        var decoded = harness.SpCodec.Decode(spBytes);
        Assert.True(double.IsNaN(decoded.DSets["Spectrum"].Y.Values[1]));

        // 3. Same IdempotencyKey with distinct sub-1e-4 intervals (0.01001 vs 0.01004) MUST be rejected as semantic conflict (409)!
        var fineKey = "g17-interval-conflict";
        var firstFine = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = fineKey,
            startWavelengthNm = 500.0,
            endWavelengthNm = 500.05,
            intervalNm = 0.01001,
            scanSpeedCode = 7,
        });
        Assert.Equal(HttpStatusCode.Accepted, firstFine.StatusCode);

        var secondFineDifferent = await harness.HttpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = fineKey,
            startWavelengthNm = 500.0,
            endWavelengthNm = 500.05,
            intervalNm = 0.01004,
            scanSpeedCode = 7,
        });
        Assert.Equal(HttpStatusCode.Conflict, secondFineDifferent.StatusCode);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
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

            await Task.Delay(25);
        }

        var extra = diagnostic is not null ? $" ({diagnostic()})" : string.Empty;
        Assert.Fail($"Condition was not met within {timeout.TotalSeconds:F1}s.{extra}");
    }

    private sealed class DroppingSignalDispatcher : ISignalDispatcher
    {
        private int _droppedCount;
        public int DroppedCount => Volatile.Read(ref _droppedCount);

        public ValueTask SignalWorkAvailableAsync(string reason, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _droppedCount);
            return ValueTask.CompletedTask;
        }
    }


}
