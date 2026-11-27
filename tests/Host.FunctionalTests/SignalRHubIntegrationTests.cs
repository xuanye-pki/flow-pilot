using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using FlowPilot.DeviceHost.Grpc;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Server.DeviceHostAdapter;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Hubs;
using FlowPilot.Server.Integration;
using FlowPilot.Server.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
public sealed class SignalRHubIntegrationTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _tempDir = CreateTempDir();
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<IDisposable> _disposables = [];

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"fp-signalr-{Guid.NewGuid():N}");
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

    [Fact]
    public async Task WebSocketSignalR_DeliversAcquisitionUpdatesSpectrumChunksAndGateChanges()
    {
        var connectionString = GetPostgresConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        var lockDir = Path.Combine(_tempDir, "locks");
        var storageRoot = Path.Combine(_tempDir, "storage");
        var udsPath = Path.Combine(_tempDir, "devicehost.sock");
        Directory.CreateDirectory(lockDir);
        Directory.CreateDirectory(storageRoot);

        await ResetAndMigrateDatabaseAsync(connectionString, Path.Combine(_tempDir, "mig-lock"));

        var simOptions = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "SIM-L35-SIGNALR-001",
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
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<IAcquisitionEventPublisher, SignalRAcquisitionEventPublisher>();
        builder.Services.AddSingleton(gateState);
        builder.Services.AddSingleton<IExclusivityLossProvider>(new TestExclusivityLossAdapter(gateState));
        builder.Services.AddSingleton<IDeviceHostGateObserver>(sp => new TestGateObserver(gateState, "inst-phoenix-1", sp));

        builder.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
        {
            ConnectionString = connectionString,
            DefaultDeviceHostId = "host-1",
            DefaultInstrumentId = "inst-phoenix-1",
            DefaultInstrumentModel = "GA",
            DefaultInstrumentSerialNumber = "SIM-L35-SIGNALR-001",
            TransportMode = "uds",
        });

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
                RescanInterval = TimeSpan.FromSeconds(2),
                PageLimit = 50,
                ActivePollDelay = TimeSpan.FromMilliseconds(30),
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
        app.MapHub<AcquisitionHub>("/hubs/acquisitions");

        await app.StartAsync();
        _asyncDisposables.Add(app);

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

        var connectResult = await dualClient.ConnectAsync();
        Assert.True(connectResult.ControlAccepted, connectResult.ControlRejectReason);
        Assert.True(connectResult.SpectrumAccepted, connectResult.SpectrumRejectReason);

        await WaitUntilAsync(async () =>
        {
            var rt = await instrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
            return rt is { CanAcceptNewWork: true };
        }, TimeSpan.FromSeconds(5));

        var baseUri = new Uri($"http://127.0.0.1:{httpPort}");
        using var httpClient = new HttpClient { BaseAddress = baseUri };

        // Connect a real WebSocket SignalR client.
        var acquisitionEvents = new ConcurrentQueue<AcquisitionUpdatedHubEvent>();
        var chunkEvents = new ConcurrentQueue<SpectrumChunkStagedHubEvent>();
        var statusEvents = new ConcurrentQueue<SystemStatusChangedHubEvent>();

        var hubConnection = new HubConnectionBuilder()
            .WithUrl(new Uri(baseUri, "/hubs/acquisitions"), options =>
            {
                options.Transports = HttpTransportType.WebSockets;
            })
            .Build();
        _asyncDisposables.Add(hubConnection);

        hubConnection.On<AcquisitionUpdatedHubEvent>(AcquisitionHubEvents.AcquisitionUpdated, e => acquisitionEvents.Enqueue(e));
        hubConnection.On<SpectrumChunkStagedHubEvent>(AcquisitionHubEvents.SpectrumChunkStaged, e => chunkEvents.Enqueue(e));
        hubConnection.On<SystemStatusChangedHubEvent>(AcquisitionHubEvents.SystemStatusChanged, e => statusEvents.Enqueue(e));

        await hubConnection.StartAsync();
        await hubConnection.InvokeAsync(nameof(AcquisitionHub.SubscribeInstrument), "inst-phoenix-1");

        // 1. Trigger a gate change + PreSecurityTechnicalConfirmation and verify SystemStatusChanged over WebSocket.
        await instrumentRuntime.UpdateGateStateAsync(
            "inst-phoenix-1",
            InstrumentGateStates.BlockedOperatorConfirmation,
            "Simulated recovery gate for SignalR test",
            requiresOperatorConfirmation: true);

        var blockedRuntime = await instrumentRuntime.GetRuntimeAsync("inst-phoenix-1");
        Assert.NotNull(blockedRuntime);

        var confirmResp = await httpClient.PostAsJsonAsync("/api/system/confirm-recovery", new
        {
            instrumentId = "inst-phoenix-1",
            operatorName = "SignalR Tester",
            reason = "Verify WebSocket SystemStatusChanged push",
            expectedRuntimeVersion = blockedRuntime.Version,
        });
        Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);

        await WaitUntilAsync(
            () => Task.FromResult(statusEvents.Any(e => e.InstrumentId == "inst-phoenix-1" && e.GateState == InstrumentGateStates.Open)),
            TimeSpan.FromSeconds(5));

        // 2. Start a Passive Scan (pausing briefly at point 5 so we can deterministically subscribe to the acquisition group).
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 5);

        var startResp = await httpClient.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = $"signalr-scan-{Guid.NewGuid():N}",
            instrumentId = "inst-phoenix-1",
            startWavelengthNm = 600.0,
            endWavelengthNm = 550.0,
            intervalNm = 2.0,
            scanSpeedCode = 7u,
            sampleLabel = "SignalR-WebSocket-Test",
        });
        Assert.Equal(HttpStatusCode.Accepted, startResp.StatusCode);
        var created = await startResp.Content.ReadFromJsonAsync<AcquisitionRecord>(JsonOptions);
        Assert.NotNull(created);

        await hubConnection.InvokeAsync(nameof(AcquisitionHub.SubscribeAcquisition), created.AcquisitionId);

        using (var barrierCts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            await barrier.WaitUntilReachedAsync(barrierCts.Token);
        }

        // Release simulator pause so remaining chunks stage and publish.
        barrier.Release();

        await WaitUntilAsync(
            () => Task.FromResult(acquisitionEvents.Any(e =>
                e.AcquisitionId == created.AcquisitionId &&
                e.State == AcquisitionState.Completed &&
                e.ArtifactId is not null)),
            TimeSpan.FromSeconds(15));

        await WaitUntilAsync(
            () => Task.FromResult(chunkEvents.Any(e => e.AcquisitionId == created.AcquisitionId && e.Points.Count > 0)),
            TimeSpan.FromSeconds(5));

        var receivedChunkPoints = chunkEvents
            .Where(e => e.AcquisitionId == created.AcquisitionId)
            .SelectMany(e => e.Points)
            .ToArray();
        Assert.NotEmpty(receivedChunkPoints);

        // 3. Verify GET /api/acquisitions/{id}/artifact-info returns SHA-256 matching downloaded .sp bytes.
        var infoResp = await httpClient.GetAsync($"/api/acquisitions/{created.AcquisitionId:D}/artifact-info");
        Assert.Equal(HttpStatusCode.OK, infoResp.StatusCode);
        var artifactInfo = await infoResp.Content.ReadFromJsonAsync<ArtifactInfoDto>(JsonOptions);
        Assert.NotNull(artifactInfo);
        Assert.False(string.IsNullOrWhiteSpace(artifactInfo.ContentSha256));
        Assert.True(artifactInfo.ByteLength > 0);
        Assert.Equal($"/api/acquisitions/{created.AcquisitionId:D}/sp", artifactInfo.DownloadUrl);

        var spResp = await httpClient.GetAsync(artifactInfo.DownloadUrl);
        Assert.Equal(HttpStatusCode.OK, spResp.StatusCode);
        var spBytes = await spResp.Content.ReadAsByteArrayAsync();
        var actualSha = Convert.ToHexStringLower(SHA256.HashData(spBytes));
        Assert.Equal(actualSha, artifactInfo.ContentSha256);
    }

    [Fact]
    public async Task SignalRPublisher_SwallowsDeliveryErrorsWithoutThrowing()
    {
        var throwingHub = new ThrowingHubContext();
        var publisher = new SignalRAcquisitionEventPublisher(
            throwingHub,
            NullLogger<SignalRAcquisitionEventPublisher>.Instance);

        var acq = new AcquisitionRecord(
            AcquisitionId: Guid.NewGuid(),
            RequestId: Guid.NewGuid(),
            InstrumentId: "inst-phoenix-1",
            OperationId: Guid.NewGuid(),
            SampleLabel: "FaultIsolation",
            MethodSnapshot: new PassiveScanMethodSnapshot(600, 500, 1, 7, 101, "PassiveScan", 1, "digest"),
            CoverageState: SpectrumCoverageState.Partial,
            ReceivedPointCount: 10,
            ExpectedPointCount: 101,
            ArtifactId: null,
            State: AcquisitionState.Running,
            FailureReason: null,
            Version: 2,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        // None of these should throw even though IHubClients throws; non-finite signal points also project safely to null.
        await publisher.PublishAcquisitionUpdatedAsync(acq);
        await publisher.PublishSpectrumChunkStagedAsync(acq.AcquisitionId, 0, [new SpectrumPointDto(600.0, 0.123), new SpectrumPointDto(601.0, double.NaN)], 2);
        await publisher.PublishSystemStatusChangedAsync("inst-phoenix-1", InstrumentGateStates.Open, null);

        // Verify JSON serialization of SpectrumChunkStagedHubEvent with NaN projected to null never throws.
        var safeJson = JsonSerializer.Serialize(
            new SpectrumChunkStagedHubEvent(
                acq.AcquisitionId,
                0,
                [new SpectrumPointJsonDto(600.0, 0.123), new SpectrumPointJsonDto(601.0, null)],
                2),
            JsonOptions);
        Assert.Contains("\"signalValue\":null", safeJson);
    }

    private sealed record ArtifactInfoDto(
        Guid ArtifactId,
        string FormatId,
        string ContentSha256,
        long ByteLength,
        bool IsPartial,
        int PointCount,
        string FileName,
        string DownloadUrl,
        DateTimeOffset CreatedAtUtc);

    private sealed class ThrowingHubContext : IHubContext<AcquisitionHub>
    {
        public IHubClients Clients => new ThrowingHubClients();

        public IGroupManager Groups => throw new NotImplementedException();
    }

    private sealed class ThrowingHubClients : IHubClients
    {
        public IClientProxy All => new ThrowingClientProxy();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => new ThrowingClientProxy();
        public IClientProxy Client(string connectionId) => new ThrowingClientProxy();
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => new ThrowingClientProxy();
        public IClientProxy Group(string groupName) => new ThrowingClientProxy();
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => new ThrowingClientProxy();
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => new ThrowingClientProxy();
        public IClientProxy User(string userId) => new ThrowingClientProxy();
        public IClientProxy Users(IReadOnlyList<string> userIds) => new ThrowingClientProxy();
    }

    private sealed class ThrowingClientProxy : IClientProxy
    {
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) =>
            Task.FromException(new InvalidOperationException("Simulated SignalR transport failure"));
    }

    private sealed class TestExclusivityLossAdapter(RuntimeGateState gateState) : IExclusivityLossProvider
    {
        public bool IsExclusivityLost => gateState.IsExclusivityLost;
        public string? ExclusivityLossReason => gateState.ExclusivityLossReason;
    }

    private sealed class TestGateObserver(
        RuntimeGateState gateState,
        string defaultInstrumentId,
        IServiceProvider serviceProvider) : IDeviceHostGateObserver
    {
        public void OnCommunicationDisconnected(string reason)
        {
            gateState.TripCommunicationGate(reason);
            _ = SyncAsync(InstrumentGateStates.BlockedCommunication, reason, true, null, null);
        }

        public void OnCommunicationReconnected(string deviceHostId, bool hasUnreconciledState)
        {
            gateState.NotifyCommunicationRecovered();
            var gateway = serviceProvider.GetService<IDeviceHostGateway>();
            var session = gateway?.GetSessionSnapshot();
            var needsConfirm = hasUnreconciledState || gateState.RequiresOperatorConfirmation;
            var nextState = needsConfirm ? InstrumentGateStates.BlockedOperatorConfirmation : InstrumentGateStates.Open;
            var nextReason = needsConfirm ? "DeviceHost reconnected; confirmation required." : null;
            _ = SyncAsync(nextState, nextReason, needsConfirm, session?.HostGeneration, session?.ConnectionGeneration);
        }

        private async Task SyncAsync(string state, string? reason, bool requiresConfirm, long? hostGen, long? connGen)
        {
            var runtime = serviceProvider.GetService<IInstrumentRuntimeService>();
            if (runtime is null)
            {
                return;
            }

            try
            {
                await runtime.UpdateGateStateAsync(defaultInstrumentId, state, reason, requiresConfirm, hostGen, connGen);
                var publisher = serviceProvider.GetService<IAcquisitionEventPublisher>();
                if (publisher is not null)
                {
                    await publisher.PublishSystemStatusChangedAsync(defaultInstrumentId, state, reason);
                }
            }
            catch
            {
                // Best-effort sync.
            }
        }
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

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> predicate, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (await predicate())
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail($"Condition was not satisfied within {timeout.TotalSeconds:F1}s.");
    }
}
