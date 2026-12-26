using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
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
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Server.DeviceHostAdapter;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FlowPilot.Tests.Host;

public sealed class SystemStatusAndSpRouteTests : IAsyncLifetime
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"fp-status-sp-{Guid.NewGuid():N}");
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<IDisposable> _disposables = [];

    public SystemStatusAndSpRouteTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public Task InitializeAsync() => Task.CompletedTask;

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

    [Fact]
    public async Task SystemStatusSplitsServerPermitAndDeviceHostReadinessAndMatchesHostSnapshot()
    {
        var acqId = Guid.NewGuid();
        var opId = Guid.NewGuid();
        var confirmationId = Guid.NewGuid();
        var runtime = new InstrumentRuntimeSnapshot(
            InstrumentId: "inst-phoenix-1",
            DeviceHostId: "host-1",
            AuthorityEpoch: 3,
            HostGeneration: 2,
            ConnectionGeneration: 4,
            ActiveOperationId: null,
            GateState: InstrumentGateStates.Open,
            GateReason: null,
            RequiresOperatorConfirmation: false,
            HasUnknownOperation: false,
            Version: 7,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        var latestConfirm = new TechnicalConfirmationSummary(
            confirmationId,
            "inst-phoenix-1",
            "Dr. Lin",
            "Verified chamber empty",
            ExpectedRuntimeVersion: 6,
            ResultingRuntimeVersion: 7,
            ConfirmedAtUtc: DateTimeOffset.UtcNow);

        var pendingOp = new InstrumentOperationRecord(
            opId,
            "inst-phoenix-1",
            Guid.NewGuid(),
            "PassiveScan",
            1,
            "sha256-test",
            2,
            1,
            3,
            InstrumentOperationState.Unknown,
            "Simulated unknown operation",
            3,
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddMinutes(-4));

        var runtimeService = new StubInstrumentRuntimeService
        {
            Runtime = runtime,
            PendingOperations = [pendingOp],
            LatestConfirmation = latestConfirm,
        };

        var gateway = new StubDeviceHostGateway
        {
            Snapshot = new DeviceHostSessionSnapshot(
                DeviceHostId: "host-1",
                HostSessionId: "hs-2",
                HostGeneration: 2,
                ConnectionSessionId: "cs-4",
                ConnectionGeneration: 4,
                AccessGeneration: 5,
                AuthorityEpoch: 3,
                ControlStreamConnected: true,
                SpectrumStreamConnected: true,
                ControlConnectionId: "ctrl-1",
                SpectrumConnectionId: "spec-1",
                CanAcceptNewOrdinaryWork: true,
                RequiresReconciliation: false,
                RequiresOperatorConfirmation: false,
                HardwareIdentity: new DeviceHardwareIdentity("SN-001", "GA", "0.4.5.18", "1.0"),
                LastGateReason: null,
                InstrumentLinkState: InstrumentLinkState.Connected,
                InstrumentState: "Idle",
                InstrumentErrorCode: 0,
                CanExecuteNewScan: true,
                BlockingReasons: [],
                PendingSpoolChunks: 0,
                ActiveOperationId: null),
        };

        var gateState = new RuntimeGateState();
        gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(gateState);
        builder.Services.AddSingleton<IDeviceHostGateway>(gateway);
        builder.Services.AddSingleton<IInstrumentRuntimeService>(runtimeService);
        builder.Services.AddSingleton<IMeasurementAcquisitionService>(new StubMeasurementService(acqId));
        builder.Services.AddSingleton<IManagedSpectrumStorage>(new StubStorage(acqId));

        var app = builder.Build();
        app.MapAcquisitionApi();
        await app.StartAsync();
        _asyncDisposables.Add(app);

        var client = app.GetTestClient();

        // 1. Both Server permit open and DeviceHost ready -> top-level canAcceptNewWork = true.
        using (var doc = JsonDocument.Parse(await client.GetStringAsync("/api/system/status")))
        {
            var root = doc.RootElement;
            Assert.Equal("inst-phoenix-1", root.GetProperty("instrumentId").GetString());
            Assert.True(root.GetProperty("canAcceptNewWork").GetBoolean());

            var permit = root.GetProperty("serverPermit");
            Assert.True(permit.GetProperty("canAcceptNewWork").GetBoolean());
            Assert.False(permit.GetProperty("canSubmitConfirmation").GetBoolean());
            Assert.Equal("Open", permit.GetProperty("gateState").GetString());
            Assert.Equal(confirmationId.ToString("D"), permit.GetProperty("latestConfirmation").GetProperty("confirmationId").GetString());
            Assert.Equal(1, permit.GetProperty("pendingConfirmationOperations").GetArrayLength());

            var readiness = root.GetProperty("deviceHostReadiness");
            Assert.True(readiness.GetProperty("canExecuteNewScan").GetBoolean());
            Assert.Equal("CONNECTED", readiness.GetProperty("instrumentLinkState").GetString());
            Assert.Equal("SN-001", readiness.GetProperty("hardwareIdentity").GetProperty("serialNumber").GetString());
            Assert.Equal(0, readiness.GetProperty("blockingReasons").GetArrayLength());
        }

        // 2. Server permit open/confirmed, but DeviceHost has independent block -> top-level false while serverPermit stays true.
        gateway.Snapshot = gateway.Snapshot with
        {
            InstrumentLinkState = InstrumentLinkState.ReconnectingFast,
            CanExecuteNewScan = false,
            BlockingReasons =
            [
                new HostBlockingReason(
                    HostBlockingReasonCode.InstrumentReconnecting,
                    "Instrument TCP link dropped; DeviceHost is attempting fast reconnect.",
                    "Wait for the 5-second fast reconnect window to finish.")
            ],
        };

        using (var doc = JsonDocument.Parse(await client.GetStringAsync("/api/system/status")))
        {
            var root = doc.RootElement;
            Assert.False(root.GetProperty("canAcceptNewWork").GetBoolean());
            Assert.True(root.GetProperty("serverPermit").GetProperty("canAcceptNewWork").GetBoolean());
            var readiness = root.GetProperty("deviceHostReadiness");
            Assert.False(readiness.GetProperty("canExecuteNewScan").GetBoolean());
            Assert.Equal("RECONNECTING_FAST", readiness.GetProperty("instrumentLinkState").GetString());
            var reasons = readiness.GetProperty("blockingReasons");
            Assert.Equal(1, reasons.GetArrayLength());
            Assert.Equal("INSTRUMENT_RECONNECTING", reasons[0].GetProperty("code").GetString());
        }

        // 2b. Persistence registered but no runtime snapshot for the instrument -> blocked as Unavailable, not "persistence not configured".
        runtimeService.Runtime = null;
        using (var doc = JsonDocument.Parse(await client.GetStringAsync("/api/system/status")))
        {
            var permit = doc.RootElement.GetProperty("serverPermit");
            Assert.True(permit.GetProperty("persistenceConfigured").GetBoolean());
            Assert.False(permit.GetProperty("canAcceptNewWork").GetBoolean());
            Assert.Equal("Unavailable", permit.GetProperty("gateState").GetString());
        }
        runtimeService.Runtime = runtime;

        // 3. .sp route standardized solely on /api/acquisitions/{id}/sp; legacy /artifact returns 404.
        var spResp = await client.GetAsync($"/api/acquisitions/{acqId:D}/sp");
        Assert.Equal(HttpStatusCode.OK, spResp.StatusCode);
        var legacyArtifactResp = await client.GetAsync($"/api/acquisitions/{acqId:D}/artifact");
        Assert.Equal(HttpStatusCode.NotFound, legacyArtifactResp.StatusCode);

        using var infoDoc = JsonDocument.Parse(await client.GetStringAsync($"/api/acquisitions/{acqId:D}/artifact-info"));
        Assert.Equal($"/api/acquisitions/{acqId:D}/sp", infoDoc.RootElement.GetProperty("downloadUrl").GetString());
    }

    [Fact]
    public async Task RebuildInstrumentSessionEndpointValidatesActiveScanAndPublishesStatusChanged()
    {
        var gateway = new StubDeviceHostGateway
        {
            Snapshot = new DeviceHostSessionSnapshot(
                DeviceHostId: "host-1",
                HostSessionId: "hs-1",
                HostGeneration: 1,
                ConnectionSessionId: "cs-1",
                ConnectionGeneration: 1,
                AccessGeneration: 1,
                AuthorityEpoch: 1,
                ControlStreamConnected: true,
                SpectrumStreamConnected: true,
                ControlConnectionId: "c1",
                SpectrumConnectionId: "s1",
                CanAcceptNewOrdinaryWork: true,
                RequiresReconciliation: false,
                RequiresOperatorConfirmation: false,
                HardwareIdentity: new DeviceHardwareIdentity("SN-001", "GA", "0.4.5.18", "1.0"),
                LastGateReason: null,
                InstrumentLinkState: InstrumentLinkState.PollingTimeoutHold,
                InstrumentState: "Idle",
                InstrumentErrorCode: 0,
                CanExecuteNewScan: false,
                BlockingReasons: [],
                PendingSpoolChunks: 0,
                ActiveOperationId: null),
            LiveState = new DeviceHostLiveSessionState(true, true, 0, null, null, InstrumentLinkState.PollingTimeoutHold, false, []),
            RebuildResult = new RebuildInstrumentSessionResult(true, true, "cs-2", 2, InstrumentLinkState.Connected, "Rebuilt"),
        };

        var gateState = new RuntimeGateState();
        gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);
        var publisher = new RecordingEventPublisher();

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(gateState);
        builder.Services.AddSingleton<IDeviceHostGateway>(gateway);
        builder.Services.AddSingleton<IAcquisitionEventPublisher>(publisher);

        var app = builder.Build();
        app.MapAcquisitionApi();
        await app.StartAsync();
        _asyncDisposables.Add(app);

        var client = app.GetTestClient();

        // 1. Success path returns 200 OK and publishes SystemStatusChanged.
        var okResp = await client.PostAsJsonAsync("/api/system/rebuild-instrument-session", new { reason = "Operator check" });
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        using (var doc = JsonDocument.Parse(await okResp.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.GetProperty("succeeded").GetBoolean());
            Assert.Equal("cs-2", doc.RootElement.GetProperty("connectionSessionId").GetString());
            Assert.Equal("CONNECTED", doc.RootElement.GetProperty("instrumentLinkState").GetString());
        }

        Assert.Single(publisher.StatusEvents);

        // 2. Active operation on DeviceHost -> 409 Conflict without calling Rebuild.
        gateway.Snapshot = gateway.Snapshot with { ActiveOperationId = "op-running-1" };
        var activeResp = await client.PostAsJsonAsync("/api/system/rebuild-instrument-session", new { });
        Assert.Equal(HttpStatusCode.Conflict, activeResp.StatusCode);

        // 3. ControlStream disconnected -> 409 Conflict.
        gateway.Snapshot = gateway.Snapshot with { ActiveOperationId = null, ControlStreamConnected = false };
        var discResp = await client.PostAsJsonAsync("/api/system/rebuild-instrument-session", new { });
        Assert.Equal(HttpStatusCode.Conflict, discResp.StatusCode);
    }

    [Fact]
    [Trait("PlatformSensitive", "true")]
    public async Task EndToEndStartupOfflineAutoRecoverPollingTimeoutHoldAndRebuildViaHttpEndpoint()
    {
        var freeInstrumentPort = GetFreeTcpPort();
        var udsPath = Path.Combine(_tempDir, "bridge-r5.sock");
        var dbPath = Path.Combine(_tempDir, "host-r5.db");
        var lockObj = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(dbPath),
            LockDirectory = Path.Combine(_tempDir, "locks"),
        });
        _disposables.Add(lockObj);

        // Start DeviceHost while Phoenix Mainboard TCP port is offline!
        var session = await PhoenixResidentSession.StartStrictAsync(
            lockObj,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = freeInstrumentPort,
                ExpectedSerialNumber = "SIM-L35-E2E",
                ExpectedModel = "GA",
                ConnectTimeout = TimeSpan.FromMilliseconds(150),
                CommandTimeout = TimeSpan.FromMilliseconds(250),
                FastReconnectWindow = TimeSpan.FromMilliseconds(300),
                FastReconnectBackoffs = [TimeSpan.FromMilliseconds(75)],
                OfflineRetryInterval = TimeSpan.FromMilliseconds(100),
                IdleObservationInterval = TimeSpan.FromMilliseconds(80),
            });
        _asyncDisposables.Add(session);

        // Start real Kestrel Server with UDS gRPC bridge + AcquisitionApi.
        var httpPort = GetFreeTcpPort();
        var gateState = new RuntimeGateState();
        gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.ListenLocalhost(httpPort);
            DeviceHostServerTransportConfigurator.ConfigureKestrelListener(
                k,
                new DeviceHostServerTransportOptions
                {
                    Transport = "uds",
                    UdsSocketPath = udsPath,
                });
        });
        builder.Services.AddSingleton(gateState);
        builder.Services.AddServerDeviceHostAdapter(new DeviceHostRegistration("host-1"));

        var app = builder.Build();
        app.MapDeviceHostGrpcBridge();
        app.MapAcquisitionApi();
        await app.StartAsync();
        _asyncDisposables.Add(app);

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "uds",
                UdsSocketPath = udsPath,
            },
            session);
        _asyncDisposables.Add(client);

        var conn = await client.ConnectAsync();
        Assert.True(conn.ControlAccepted && conn.SpectrumAccepted);

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") };

        // 1. Server sees DeviceHost online over gRPC while instrument transitions to OFFLINE_RETRYING.
        await WaitUntilAsync(async () =>
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync("/api/system/status"));
            var readiness = doc.RootElement.GetProperty("deviceHostReadiness");
            return readiness.GetProperty("controlStreamConnected").GetBoolean() &&
                   readiness.GetProperty("instrumentLinkState").GetString() == "OFFLINE_RETRYING";
        }, TimeSpan.FromSeconds(5));

        // 2. Start simulator on the configured port -> DeviceHost auto-connects & reports CONNECTED!
        var faults = new SimulatorFaultController();
        var simOpts = new PhoenixInstrumentOptions
        {
            Port = freeInstrumentPort,
            SerialNumber = "SIM-L35-E2E",
            Model = "GA",
        };
        simOpts.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        var sim = new PhoenixVirtualInstrument(simOpts, faults: faults);
        sim.Start();
        _asyncDisposables.Add(sim);

        string? lastStatusJson = null;
        await WaitUntilAsync(async () =>
        {
            lastStatusJson = await http.GetStringAsync("/api/system/status");
            using var doc = JsonDocument.Parse(lastStatusJson);
            var readiness = doc.RootElement.GetProperty("deviceHostReadiness");
            return readiness.GetProperty("canExecuteNewScan").GetBoolean() &&
                   readiness.GetProperty("instrumentLinkState").GetString() == "CONNECTED";
        }, TimeSpan.FromSeconds(5), () => $"Last status: {lastStatusJson}, session.IsConnected={session.IsConnected}, link={session.CurrentInstrumentLinkState}");

        string? initialConnSessionId;
        using (var doc = JsonDocument.Parse(await http.GetStringAsync("/api/system/status")))
        {
            initialConnSessionId = doc.RootElement.GetProperty("deviceHostReadiness").GetProperty("connectionSessionId").GetString();
        }

        // 3. Put instrument into POLLING_TIMEOUT_HOLD via GetSysState timeout, then rebuild via HTTP POST!
        faults.InjectCommandFault(PhoenixCommandIds.GetSysState, new CommandFaultRule(DropSilently: true, RemainingCount: 100));
        await WaitUntilAsync(async () =>
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync("/api/system/status"));
            var readiness = doc.RootElement.GetProperty("deviceHostReadiness");
            return readiness.GetProperty("instrumentLinkState").GetString() == "POLLING_TIMEOUT_HOLD";
        }, TimeSpan.FromSeconds(5));

        faults.Reset();
        var rebuildResp = await http.PostAsJsonAsync("/api/system/rebuild-instrument-session", new { reason = "E2E HTTP rebuild" });
        Assert.True(rebuildResp.StatusCode == HttpStatusCode.OK,
            $"Rebuild returned {rebuildResp.StatusCode}: {await rebuildResp.Content.ReadAsStringAsync()}");

        using (var doc = JsonDocument.Parse(await http.GetStringAsync("/api/system/status")))
        {
            var readiness = doc.RootElement.GetProperty("deviceHostReadiness");
            Assert.Equal("CONNECTED", readiness.GetProperty("instrumentLinkState").GetString());
            Assert.True(readiness.GetProperty("canExecuteNewScan").GetBoolean());
            Assert.NotEqual(initialConnSessionId, readiness.GetProperty("connectionSessionId").GetString());
        }
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> predicate, TimeSpan timeout, Func<string>? failureMessage = null)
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

        Assert.True(await predicate(), failureMessage?.Invoke() ?? "Condition was not satisfied within timeout.");
    }

    private sealed class RecordingEventPublisher : IAcquisitionEventPublisher
    {
        public List<(string InstrumentId, string GateState, string? Reason)> StatusEvents { get; } = [];
        public ValueTask PublishAcquisitionUpdatedAsync(AcquisitionRecord acquisition, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask PublishSpectrumChunkStagedAsync(Guid acquisitionId, int startIndex, IReadOnlyList<SpectrumPointDto> points, int totalReceivedPoints, string? yUnit = null, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask PublishSystemStatusChangedAsync(string instrumentId, string gateState, string? reason, CancellationToken cancellationToken = default)
        {
            StatusEvents.Add((instrumentId, gateState, reason));
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task SystemStatusAllowsConfirmationForUnknownOnlyWhenConnectedIdleAndConfirmRecoveryEnforcesPreGatesAndExactOpSet()
    {
        var acqId = Guid.NewGuid();
        var pendingOpId = Guid.NewGuid();
        var confirmationId = Guid.NewGuid();
        var confirmedAt = DateTimeOffset.UtcNow;

        var runtime = new InstrumentRuntimeSnapshot(
            InstrumentId: "inst-phoenix-1",
            DeviceHostId: "host-1",
            AuthorityEpoch: 4,
            HostGeneration: 2,
            ConnectionGeneration: 4,
            ActiveOperationId: null,
            GateState: InstrumentGateStates.BlockedUnknownOperation,
            GateReason: "Operation outcome unknown after communication drop.",
            RequiresOperatorConfirmation: true,
            HasUnknownOperation: true,
            Version: 8,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        var pendingOp = new InstrumentOperationRecord(
            pendingOpId,
            "inst-phoenix-1",
            Guid.NewGuid(),
            "PassiveScan",
            1,
            "sha256-unknown",
            4,
            2,
            4,
            InstrumentOperationState.Unknown,
            "Socket write interrupted",
            3,
            DateTimeOffset.UtcNow.AddMinutes(-3),
            DateTimeOffset.UtcNow.AddMinutes(-2),
            RequiresRecoveryConfirmation: true);

        var runtimeService = new StubInstrumentRuntimeService
        {
            Runtime = runtime,
            PendingOperations = [pendingOp],
            ConfirmHandler = req =>
            {
                var ids = req.ConfirmedOperationIds ?? [];
                if (ids.Count != 1 || ids[0] != pendingOpId)
                {
                    return new TechnicalConfirmationResult(
                        TechnicalConfirmationStatus.RejectedOperationSetMismatch,
                        null,
                        runtime,
                        "ConfirmedOperationIds mismatch.");
                }

                var updated = runtime with
                {
                    GateState = InstrumentGateStates.BlockedReconciling,
                    GateReason = "Confirmation saved; waiting for DeviceHost synchronization.",
                    RequiresOperatorConfirmation = false,
                    HasUnknownOperation = false,
                    AuthorityEpoch = runtime.AuthorityEpoch + 1,
                    Version = runtime.Version + 1,
                };
                return new TechnicalConfirmationResult(
                    TechnicalConfirmationStatus.Confirmed,
                    confirmationId,
                    updated,
                    ConfirmedOperationIds: [pendingOpId],
                    ConfirmedAtUtc: confirmedAt);
            },
        };

        var gateway = new StubDeviceHostGateway
        {
            Snapshot = new DeviceHostSessionSnapshot(
                DeviceHostId: "host-1",
                HostSessionId: "hs-2",
                HostGeneration: 2,
                ConnectionSessionId: "cs-4",
                ConnectionGeneration: 4,
                AccessGeneration: 5,
                AuthorityEpoch: 4,
                ControlStreamConnected: true,
                SpectrumStreamConnected: true,
                ControlConnectionId: "ctrl-1",
                SpectrumConnectionId: "spec-1",
                CanAcceptNewOrdinaryWork: false,
                RequiresReconciliation: false,
                RequiresOperatorConfirmation: true,
                HardwareIdentity: new DeviceHardwareIdentity("SN-001", "GA", "0.4.5.18", "1.0"),
                LastGateReason: "Unknown op settled",
                InstrumentLinkState: InstrumentLinkState.Connected,
                InstrumentState: "Idle",
                InstrumentErrorCode: 0,
                CanExecuteNewScan: false,
                BlockingReasons: [],
                PendingSpoolChunks: 0,
                ActiveOperationId: null),
            LiveState = new DeviceHostLiveSessionState(
                Reachable: true,
                InstrumentConnected: true,
                PendingSpoolChunks: 0,
                ActiveOperationId: null,
                InstrumentLinkState: InstrumentLinkState.Connected,
                CanExecuteNewScan: false,
                BlockingReasons: [],
                InstrumentState: "Idle"),
        };

        var gateState = new RuntimeGateState();
        gateState.MarkStartupReconciled(requiresOperatorConfirmation: true);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(gateState);
        builder.Services.AddSingleton<IDeviceHostGateway>(gateway);
        builder.Services.AddSingleton<IInstrumentRuntimeService>(runtimeService);
        builder.Services.AddSingleton<IMeasurementAcquisitionService>(new StubMeasurementService(acqId, pendingOpId));
        builder.Services.AddSingleton<IManagedSpectrumStorage>(new StubStorage(acqId));

        var app = builder.Build();
        app.MapAcquisitionApi();
        await app.StartAsync();
        _asyncDisposables.Add(app);

        var client = app.GetTestClient();

        // 1. Unknown settled + CONNECTED + Idle + PendingSpoolChunks=0 -> canSubmitConfirmation MUST be true & pending op includes coverage!
        using (var doc = JsonDocument.Parse(await client.GetStringAsync("/api/system/status")))
        {
            var permit = doc.RootElement.GetProperty("serverPermit");
            Assert.True(permit.GetProperty("canSubmitConfirmation").GetBoolean());
            Assert.True(permit.GetProperty("hasUnknownOperation").GetBoolean());
            var ops = permit.GetProperty("pendingConfirmationOperations");
            Assert.Equal(1, ops.GetArrayLength());
            Assert.Equal(pendingOpId.ToString("D"), ops[0].GetProperty("operationId").GetString());
            Assert.Equal("Partial", ops[0].GetProperty("coverageState").GetString());
            Assert.Equal(12, ops[0].GetProperty("receivedPointCount").GetInt32());
        }

        // 2. When InstrumentState is Busy (not Idle) -> canSubmitConfirmation=false AND POST /confirm-recovery returns 409 Conflict!
        gateway.Snapshot = gateway.Snapshot with { InstrumentState = "Busy" };
        gateway.LiveState = gateway.LiveState with { InstrumentState = "Busy" };
        using (var doc = JsonDocument.Parse(await client.GetStringAsync("/api/system/status")))
        {
            Assert.False(doc.RootElement.GetProperty("serverPermit").GetProperty("canSubmitConfirmation").GetBoolean());
        }

        var notIdleConfirm = await client.PostAsync("/api/system/confirm-recovery", new StringContent(JsonSerializer.Serialize(new
        {
            operatorName = "Dr. Lin",
            reason = "Try while busy",
            expectedRuntimeVersion = 8,
            confirmedOperationIds = new[] { pendingOpId },
        }), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Conflict, notIdleConfirm.StatusCode);

        // 3. When InstrumentLinkState is not CONNECTED -> 409 Conflict!
        gateway.Snapshot = gateway.Snapshot with { InstrumentState = "Idle", InstrumentLinkState = InstrumentLinkState.PollingTimeoutHold };
        gateway.LiveState = gateway.LiveState with { InstrumentState = "Idle", InstrumentLinkState = InstrumentLinkState.PollingTimeoutHold };
        var notConnectedConfirm = await client.PostAsync("/api/system/confirm-recovery", new StringContent(JsonSerializer.Serialize(new
        {
            operatorName = "Dr. Lin",
            reason = "Try while polling timeout hold",
            expectedRuntimeVersion = 8,
            confirmedOperationIds = new[] { pendingOpId },
        }), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Conflict, notConnectedConfirm.StatusCode);

        // 4. Restore CONNECTED & Idle -> blind-sign (empty confirmedOperationIds) MUST return 409 Conflict!
        gateway.Snapshot = gateway.Snapshot with { InstrumentState = "Idle", InstrumentLinkState = InstrumentLinkState.Connected };
        gateway.LiveState = gateway.LiveState with { InstrumentState = "Idle", InstrumentLinkState = InstrumentLinkState.Connected };
        var blindSignConfirm = await client.PostAsync("/api/system/confirm-recovery", new StringContent(JsonSerializer.Serialize(new
        {
            operatorName = "Dr. Lin",
            reason = "Blind sign without ops",
            expectedRuntimeVersion = 8,
            confirmedOperationIds = Array.Empty<Guid>(),
        }), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Conflict, blindSignConfirm.StatusCode);

        // 5. Exact operation identities are acknowledged by HTTP while reconciliation remains pending.
        var validConfirm = await client.PostAsync("/api/system/confirm-recovery", new StringContent(JsonSerializer.Serialize(new
        {
            operatorName = "Dr. Lin",
            reason = "Verified partial spectrum and empty chamber",
            expectedRuntimeVersion = 8,
            confirmedOperationIds = new[] { pendingOpId },
        }), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, validConfirm.StatusCode);
        using var confirmation = JsonDocument.Parse(await validConfirm.Content.ReadAsStringAsync());
        Assert.Equal(confirmationId, confirmation.RootElement.GetProperty("confirmationId").GetGuid());
        Assert.Equal(pendingOpId, confirmation.RootElement.GetProperty("confirmedOperationIds")[0].GetGuid());
        Assert.False(confirmation.RootElement.GetProperty("runtime").GetProperty("canAcceptNewWork").GetBoolean());
    }

    [Fact]
    public void InstrumentRuntimeSnapshotCanSubmitConfirmationEnforcesDomainAndHostPreconditions()
    {
        var now = DateTimeOffset.UtcNow;
        var blockedUnknownRuntime = new InstrumentRuntimeSnapshot(
            "inst-phoenix-1", "host-1", 4, 2, 3, null,
            InstrumentGateStates.BlockedUnknownOperation, "Unknown", true, true, 10, now);

        var connectedIdleHost = new DeviceHostSessionSnapshot(
            "host-1", "hs-1", 2, "cs-1", 3, 1, 4,
            ControlStreamConnected: true,
            SpectrumStreamConnected: true,
            "c1", "s1",
            CanAcceptNewOrdinaryWork: false,
            RequiresReconciliation: false,
            RequiresOperatorConfirmation: true,
            HardwareIdentity: null,
            LastGateReason: null,
            InstrumentLinkState: InstrumentLinkState.Connected,
            InstrumentState: "Idle",
            PendingSpoolChunks: 0,
            ActiveOperationId: null);

        Assert.True(blockedUnknownRuntime.CanSubmitConfirmation(connectedIdleHost));
        Assert.False(blockedUnknownRuntime.CanSubmitConfirmation(connectedIdleHost with { InstrumentState = "Busy" }));
        Assert.False(blockedUnknownRuntime.CanSubmitConfirmation(connectedIdleHost with { PendingSpoolChunks = 1 }));
        Assert.False(blockedUnknownRuntime.CanSubmitConfirmation(connectedIdleHost with { RequiresReconciliation = true }));
        Assert.False((blockedUnknownRuntime with { GateState = InstrumentGateStates.BlockedCommunication }).CanSubmitConfirmation(connectedIdleHost));
        Assert.False((blockedUnknownRuntime with { GateState = InstrumentGateStates.BlockedReconciling }).CanSubmitConfirmation(connectedIdleHost));

        var openRuntime = blockedUnknownRuntime with
        {
            GateState = InstrumentGateStates.Open,
            RequiresOperatorConfirmation = false,
            HasUnknownOperation = false,
        };
        Assert.False(openRuntime.CanSubmitConfirmation(connectedIdleHost with { RequiresOperatorConfirmation = false }));
        Assert.True(openRuntime.CanSubmitConfirmation(connectedIdleHost with { RequiresOperatorConfirmation = false }, processRequiresOperatorConfirmation: true));
    }

    [Fact]
    public void InstrumentRuntimeAndDeviceHostGatewayResolveWithoutCircularDependency()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
        {
            ConnectionString = "Host=127.0.0.1;Port=55432;Database=unused;Username=unused",
            DefaultDeviceHostId = "host-1",
            DefaultInstrumentId = "inst-phoenix-1",
        });
        services.AddServerDeviceHostAdapter(new DeviceHostRegistration("host-1"));

        using var provider = services.BuildServiceProvider(validateScopes: true);
        var runtimeService = provider.GetRequiredService<IInstrumentRuntimeService>();
        var gateway = provider.GetRequiredService<IDeviceHostGateway>();

        Assert.NotNull(runtimeService);
        Assert.NotNull(gateway);
    }

    private sealed class StubInstrumentRuntimeService : IInstrumentRuntimeService
    {
        public InstrumentRuntimeSnapshot? Runtime { get; set; }
        public IReadOnlyList<InstrumentOperationRecord> PendingOperations { get; set; } = [];
        public TechnicalConfirmationSummary? LatestConfirmation { get; set; }
        public Func<TechnicalConfirmationRequest, TechnicalConfirmationResult>? ConfirmHandler { get; set; }

        public Task<InstrumentRuntimeSnapshot> EnsureDefaultInstrumentSeededAsync(bool openGateImmediately = false, CancellationToken cancellationToken = default)
            => Task.FromResult(Runtime!);
        public Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(string instrumentId, CancellationToken cancellationToken = default)
            => Task.FromResult(Runtime);
        public Task<InstrumentOperationRecord?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
            => Task.FromResult<InstrumentOperationRecord?>(null);
        public Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(string instrumentId, CancellationToken cancellationToken = default)
            => Task.FromResult(PendingOperations);
        public Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(string instrumentId, CancellationToken cancellationToken = default)
            => Task.FromResult(LatestConfirmation);
        public Task<InstrumentRuntimeSnapshot> UpdateGateStateAsync(string instrumentId, string gateState, string? gateReason, bool requiresOperatorConfirmation, long? hostGeneration = null, long? connectionGeneration = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<ArmOperationResult> TryArmOperationAsync(ArmOperationRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<ArmOperationResult> TryArmOperationInTransactionAsync(System.Data.Common.DbConnection connection, System.Data.Common.DbTransaction transaction, ArmOperationRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<AdvanceOperationStateResult> TryAdvanceOperationAsync(AdvanceOperationStateRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<TechnicalConfirmationResult> TryApplyTechnicalConfirmationAsync(TechnicalConfirmationRequest request, CancellationToken cancellationToken = default)
            => ConfirmHandler is not null ? Task.FromResult(ConfirmHandler(request)) : throw new NotSupportedException();
        public Task<bool> ReleaseActiveOperationSlotAsync(string instrumentId, Guid operationId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task MarkOperationRequiresRecoveryConfirmationAsync(Guid operationId, string? detail = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class StubDeviceHostGateway : IDeviceHostGateway
    {
        public required DeviceHostSessionSnapshot Snapshot { get; set; }
        public DeviceHostLiveSessionState? LiveState { get; set; } = new(true, true, 0, null);
        public RebuildInstrumentSessionResult RebuildResult { get; set; } = new(true, true, "cs-2", 2, InstrumentLinkState.Connected, "Rebuilt");
        public DeviceHostSessionSnapshot GetSessionSnapshot() => Snapshot;
        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default)
            => LiveState is not null ? Task.FromResult(LiveState) : throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchAutoZeroAsync(AutoZeroCommandRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void MarkReconciliationRequired(string reason) => throw new NotSupportedException();
        public Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(string? reason = null, CancellationToken cancellationToken = default) => Task.FromResult(RebuildResult);
    }

    [Fact]
    public async Task ConfirmRecoveryWithMissingRequiredFieldsReturnsStructuredInvalidConfirmationBadRequest()
    {
        var gateState = new RuntimeGateState();
        gateState.MarkStartupReconciled(requiresOperatorConfirmation: true);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(gateState);
        builder.Services.AddSingleton<IDeviceHostGateway>(new StubDeviceHostGateway
        {
            Snapshot = new DeviceHostSessionSnapshot(
                DeviceHostId: "host-1",
                HostSessionId: "hs-1",
                HostGeneration: 1,
                ConnectionSessionId: "cs-1",
                ConnectionGeneration: 1,
                AccessGeneration: 1,
                AuthorityEpoch: 1,
                ControlStreamConnected: true,
                SpectrumStreamConnected: true,
                ControlConnectionId: "c1",
                SpectrumConnectionId: "s1",
                CanAcceptNewOrdinaryWork: false,
                RequiresReconciliation: false,
                RequiresOperatorConfirmation: true,
                HardwareIdentity: null,
                LastGateReason: null,
                InstrumentLinkState: InstrumentLinkState.Connected,
                InstrumentState: "Idle"),
        });
        builder.Services.AddSingleton<IInstrumentRuntimeService>(new StubInstrumentRuntimeService());

        await using var app = builder.Build();
        app.MapAcquisitionApi();
        await app.StartAsync();
        try
        {
            using var client = app.GetTestClient();
            using var resp = await client.PostAsync(
                "/api/system/confirm-recovery",
                new StringContent("{\"operatorName\":\"Dr. Lin\",\"expectedRuntimeVersion\":8}", System.Text.Encoding.UTF8, "application/json"));

            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("InvalidConfirmation", doc.RootElement.GetProperty("code").GetString());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task GetAcquisitionByIdempotencyKeyReturnsRecordNotFoundAndBadRequest()
    {
        var acqId = Guid.NewGuid();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IMeasurementAcquisitionService>(new StubMeasurementService(acqId, knownIdempotencyKey: "key-known-1"));

        await using var app = builder.Build();
        app.MapAcquisitionApi();
        await app.StartAsync();
        try
        {
            using var client = app.GetTestClient();

            using var okResp = await client.GetAsync("/api/acquisitions/by-idempotency-key?idempotencyKey=key-known-1");
            var okBody = await okResp.Content.ReadAsStringAsync();
            Assert.True(okResp.StatusCode == HttpStatusCode.OK, $"Expected 200 OK but got {(int)okResp.StatusCode}: {okBody}");
            using (var doc = JsonDocument.Parse(okBody))
            {
                Assert.Equal(acqId.ToString("D"), doc.RootElement.GetProperty("acquisitionId").GetString());
            }

            using var notFoundResp = await client.GetAsync("/api/acquisitions/by-idempotency-key?idempotencyKey=key-missing");
            Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);
            using (var doc = JsonDocument.Parse(await notFoundResp.Content.ReadAsStringAsync()))
            {
                Assert.Equal("NotFound", doc.RootElement.GetProperty("code").GetString());
            }

            using var badResp = await client.GetAsync("/api/acquisitions/by-idempotency-key?idempotencyKey=%20");
            Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);
            using (var doc = JsonDocument.Parse(await badResp.Content.ReadAsStringAsync()))
            {
                Assert.Equal("InvalidIdempotencyKey", doc.RootElement.GetProperty("code").GetString());
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private sealed class StubMeasurementService(Guid acqId, Guid? opId = null, string? knownIdempotencyKey = null) : IMeasurementAcquisitionService
    {
        private readonly Guid _artifactId = Guid.NewGuid();
        private readonly byte[] _spBytes = [1, 2, 3, 4];

        public Task<StartAcquisitionResult> StartAcquisitionAsync(StartAcquisitionRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<StopAcquisitionResult> StopAcquisitionAsync(Guid acquisitionId, string? reason = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<AcquisitionRecord?> GetAcquisitionAsync(Guid acquisitionId, CancellationToken cancellationToken = default)
            => Task.FromResult<AcquisitionRecord?>(new AcquisitionRecord(
                acqId, Guid.NewGuid(), "inst-phoenix-1", opId ?? Guid.NewGuid(), "Test",
                new PassiveScanMethodSnapshot(600, 500, 1, 7, 101, "PassiveScan", 1, "digest"),
                SpectrumCoverageState.Full, 101, 101, _artifactId, AcquisitionState.Completed,
                null, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        public Task<AcquisitionRecord?> GetAcquisitionByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
            => knownIdempotencyKey is not null && string.Equals(idempotencyKey, knownIdempotencyKey, StringComparison.Ordinal)
                ? GetAcquisitionAsync(acqId, cancellationToken)
                : Task.FromResult<AcquisitionRecord?>(null);
        public Task<AcquisitionListResult> ListAcquisitionsAsync(int limit = 50, int offset = 0, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, AcquisitionRecord>> GetAcquisitionsByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default)
        {
            var dict = new Dictionary<Guid, AcquisitionRecord>();
            if (opId.HasValue && operationIds.Contains(opId.Value))
            {
                dict[opId.Value] = new AcquisitionRecord(
                    acqId, Guid.NewGuid(), "inst-phoenix-1", opId.Value, "Unknown-Sample",
                    new PassiveScanMethodSnapshot(600, 500, 1, 7, 101, "PassiveScan", 1, "digest"),
                    SpectrumCoverageState.Partial, 12, 101, _artifactId, AcquisitionState.Unknown,
                    "Socket write interrupted", 3, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            }

            return Task.FromResult<IReadOnlyDictionary<Guid, AcquisitionRecord>>(dict);
        }
        public Task<AcquisitionSpectrumResult?> GetSpectrumAsync(Guid acquisitionId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<ArtifactDownloadResult?> GetArtifactDownloadAsync(Guid acquisitionId, CancellationToken cancellationToken = default)
            => Task.FromResult<ArtifactDownloadResult?>(new ArtifactDownloadResult(
                _artifactId, $"{_artifactId:D}.sp", Convert.ToHexStringLower(SHA256.HashData(_spBytes)), _spBytes));
        public Task<int> AdvancePendingAcquisitionsOnceAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class StubStorage(Guid acqId) : IManagedSpectrumStorage
    {
        public Task<CommitOperationSnapshot> EnsureCommitOperationAsync(BeginCommitOperationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ChunkReceiveResult> ReceiveChunkAsync(ReceiveSpectrumChunkRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SealAndPublishResult> SealAndPublishAsync(SealAndPublishRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CommitOperationSnapshot?> GetCommitOperationAsync(Guid commitOperationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArtifactRecord?> GetArtifactByCommitOperationAsync(Guid commitOperationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArtifactRecord?> GetArtifactAsync(Guid artifactId, CancellationToken cancellationToken = default)
            => Task.FromResult<ArtifactRecord?>(new ArtifactRecord(
                artifactId, acqId, "Pki.Matchar.DSet.IDSet2D.v1", "2026/11/test.sp",
                "abc123", 4, false, 101, DateTimeOffset.UtcNow));
        public Task<SpSpectrumDocument> ReadArtifactSpectrumAsync(Guid artifactId, SpDecodeOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<(ArtifactRecord Artifact, byte[] Content)?> ReadArtifactBytesAsync(Guid artifactId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SpectrumChunkPoint>> ReadStagedSpectrumPointsAsync(Guid commitOperationId, string streamId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CloseFailedResult> CloseFailedAsync(CloseFailedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ReconciliationSummary> ReconcilePendingOperationsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StagingCleanupResult> CleanupStagingAsync(StagingCleanupRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
