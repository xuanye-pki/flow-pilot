using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FlowPilot.Tests.Host;

public sealed class AutoZeroEndpointTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static DeviceHostSessionSnapshot ReadySnapshot(
        string? selectedInstrumentId = "inst-1",
        bool controlConnected = true,
        bool spectrumConnected = true,
        bool gateOpen = true,
        bool requiresReconciliation = false,
        string? activeOperationId = null) => new(
        DeviceHostId: "host-1",
        HostSessionId: "hs-1",
        HostGeneration: 1,
        ConnectionSessionId: "cs-1",
        ConnectionGeneration: 1,
        AccessGeneration: 1,
        AuthorityEpoch: 3,
        ControlStreamConnected: controlConnected,
        SpectrumStreamConnected: spectrumConnected,
        ControlConnectionId: controlConnected ? "ctrl-1" : null,
        SpectrumConnectionId: spectrumConnected ? "spec-1" : null,
        CanAcceptNewOrdinaryWork: gateOpen,
        RequiresReconciliation: requiresReconciliation,
        RequiresOperatorConfirmation: false,
        HardwareIdentity: new DeviceHardwareIdentity("SN-1", "GA", "0.4.5.18", "1.0"),
        LastGateReason: gateOpen ? null : "Gate closed in test",
        AccessSessionId: "as-1",
        InstrumentLinkState: InstrumentLinkState.Connected,
        InstrumentState: "Idle",
        CanExecuteNewScan: gateOpen && controlConnected && spectrumConnected && activeOperationId is null,
        PendingSpoolChunks: 0,
        ActiveOperationId: activeOperationId,
        SelectedInstrumentId: selectedInstrumentId);

    private static async Task<WebApplication> BuildAppAsync(
        StubAutoZeroGateway gateway,
        RuntimeGateState? runtimeGate = null,
        IInstrumentRuntimeService? runtimeService = null,
        IWorkstationInstrumentService? workstation = null)
    {
        var gate = runtimeGate ?? new RuntimeGateState();
        if (runtimeGate is null)
        {
            gate.MarkStartupReconciled(requiresOperatorConfirmation: false);
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(gate);
        builder.Services.AddInstrumentsModule();
        builder.Services.AddSingleton<IDeviceHostGateway>(gateway);
        builder.Services.AddSingleton<IInstrumentRegistrationService>(new StubRegistrationService());
        if (runtimeService is not null)
        {
            builder.Services.AddSingleton(runtimeService);
        }

        if (workstation is not null)
        {
            builder.Services.AddSingleton(workstation);
        }

        var app = builder.Build();
        app.MapInstrumentApi();
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task AutoZeroDefaultsToPercent100AndReturnsCompletedWithOperationId()
    {
        var gateway = new StubAutoZeroGateway { Snapshot = ReadySnapshot() };
        await using var app = await BuildAppAsync(gateway, workstation: new StubWorkstationService("inst-1"));
        using var client = app.GetTestClient();

        using var response = await client.PostAsync("/api/instruments/autozero", content: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("Percent100", body.GetProperty("mode").GetString());
        Assert.Equal("Completed", body.GetProperty("status").GetString());
        Assert.Equal("Completed", body.GetProperty("executionState").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("operationId").GetString()));
        Assert.Equal(gateway.LastRequest?.OperationId, body.GetProperty("operationId").GetString());
        Assert.Equal(DeviceAutoZeroMode.Percent100, gateway.LastRequest?.Mode);
    }

    [Fact]
    public async Task AutoZeroMapsDeterministicIdentifiersFromIdempotencyKeyAndRequestId()
    {
        var gateway = new StubAutoZeroGateway { Snapshot = ReadySnapshot() };
        await using var app = await BuildAppAsync(gateway, workstation: new StubWorkstationService("inst-1"));
        using var client = app.GetTestClient();

        using var firstResp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "Percent0",
            idempotencyKey = "key-123",
        });
        Assert.Equal(HttpStatusCode.OK, firstResp.StatusCode);
        var first = await firstResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);

        using var secondResp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "percent0",
            requestId = "key-123",
        });
        Assert.Equal(HttpStatusCode.OK, secondResp.StatusCode);
        var second = await secondResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);

        Assert.Equal(first.GetProperty("operationId").GetString(), second.GetProperty("operationId").GetString());
        Assert.Equal(first.GetProperty("deviceCommandId").GetString(), second.GetProperty("deviceCommandId").GetString());
        Assert.Equal("Percent0", second.GetProperty("mode").GetString());
        Assert.Equal(DeviceAutoZeroMode.Percent0, gateway.LastRequest?.Mode);
    }

    [Fact]
    public async Task AutoZeroRejectsInvalidModeAndMalformedJsonWithBadRequest()
    {
        var gateway = new StubAutoZeroGateway { Snapshot = ReadySnapshot() };
        await using var app = await BuildAppAsync(gateway);
        using var client = app.GetTestClient();

        using var badMode = await client.PostAsJsonAsync("/api/instruments/autozero", new { mode = "Sphere" });
        Assert.Equal(HttpStatusCode.BadRequest, badMode.StatusCode);
        var badModeBody = await badMode.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("InvalidAutoZeroMode", badModeBody.GetProperty("code").GetString());
        Assert.Equal(0, gateway.DispatchCount);

        using var badJson = await client.PostAsync(
            "/api/instruments/autozero",
            new StringContent("{invalid", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);
        Assert.Equal(0, gateway.DispatchCount);
    }

    [Fact]
    public async Task AutoZeroRejectsWhenDisconnectedOrGateClosedOrWrongInstrumentOrBusy()
    {
        // Disconnected spectrum stream
        var disconnectedGateway = new StubAutoZeroGateway { Snapshot = ReadySnapshot(spectrumConnected: false) };
        await using (var app = await BuildAppAsync(disconnectedGateway, workstation: new StubWorkstationService("inst-1")))
        {
            using var client = app.GetTestClient();
            using var resp = await client.PostAsync("/api/instruments/autozero", content: null);
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            var body = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("DeviceHostDisconnected", body.GetProperty("status").GetString());
            Assert.Equal(0, disconnectedGateway.DispatchCount);
        }

        // Closed process runtime gate
        var closedProcessGate = new RuntimeGateState();
        var closedGateGateway = new StubAutoZeroGateway { Snapshot = ReadySnapshot() };
        await using (var app = await BuildAppAsync(closedGateGateway, runtimeGate: closedProcessGate, workstation: new StubWorkstationService("inst-1")))
        {
            using var client = app.GetTestClient();
            using var resp = await client.PostAsync("/api/instruments/autozero", content: null);
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            var body = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("GateClosed", body.GetProperty("status").GetString());
            Assert.Equal(0, closedGateGateway.DispatchCount);
        }

        // Wrong instrument id
        var wrongInstGateway = new StubAutoZeroGateway { Snapshot = ReadySnapshot(selectedInstrumentId: "inst-1") };
        await using (var app = await BuildAppAsync(wrongInstGateway, workstation: new StubWorkstationService("inst-1")))
        {
            using var client = app.GetTestClient();
            using var resp = await client.PostAsJsonAsync("/api/instruments/autozero", new { instrumentId = "inst-2" });
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            var body = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("InstrumentTargetChanged", body.GetProperty("status").GetString());
            Assert.Equal(0, wrongInstGateway.DispatchCount);
        }

        // Active operation in progress
        var busyGateway = new StubAutoZeroGateway { Snapshot = ReadySnapshot(activeOperationId: "op-running") };
        await using (var app = await BuildAppAsync(busyGateway, workstation: new StubWorkstationService("inst-1")))
        {
            using var client = app.GetTestClient();
            using var resp = await client.PostAsync("/api/instruments/autozero", content: null);
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            var body = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("ActiveOperationInProgress", body.GetProperty("status").GetString());
            Assert.Equal(0, busyGateway.DispatchCount);
        }

        // Live state not Idle
        var notIdleGateway = new StubAutoZeroGateway
        {
            Snapshot = ReadySnapshot(),
            LiveState = new DeviceHostLiveSessionState(true, true, 0, null, InstrumentLinkState: InstrumentLinkState.Connected, InstrumentState: "Busy"),
        };
        await using (var app = await BuildAppAsync(notIdleGateway, workstation: new StubWorkstationService("inst-1")))
        {
            using var client = app.GetTestClient();
            using var resp = await client.PostAsync("/api/instruments/autozero", content: null);
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            var body = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.Equal("InstrumentNotConnectedOrIdle", body.GetProperty("status").GetString());
            Assert.Equal(0, notIdleGateway.DispatchCount);
        }
    }

    [Fact]
    public async Task AutoZeroReturnsUnknownConflictWithOperationIdWhenGatewayThrowsTimeout()
    {
        var gateway = new StubAutoZeroGateway
        {
            Snapshot = ReadySnapshot(),
            ThrowOnDispatch = new TimeoutException("ControlStream response timed out."),
        };
        await using var app = await BuildAppAsync(gateway, workstation: new StubWorkstationService("inst-1"));
        using var client = app.GetTestClient();

        using var resp = await client.PostAsJsonAsync("/api/instruments/autozero", new { mode = "Sample", idempotencyKey = "timeout-1" });
        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("Unknown", body.GetProperty("status").GetString());
        Assert.Equal("Unknown", body.GetProperty("executionState").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("operationId").GetString()));
    }

    [Fact]
    public async Task AutoZeroReturnsConflictOnSemanticConflictAndPreservesOperationId()
    {
        var gateway = new StubAutoZeroGateway
        {
            Snapshot = ReadySnapshot(),
            DispatchResultFactory = req => new DeviceCommandDispatchResult(
                req.OperationId,
                req.DeviceCommandId,
                DeviceCommandStatus.SemanticConflict,
                1,
                1,
                DeviceOperationState.SemanticConflict,
                0,
                "Digest mismatch"),
        };
        await using var app = await BuildAppAsync(gateway, workstation: new StubWorkstationService("inst-1"));
        using var client = app.GetTestClient();

        using var resp = await client.PostAsJsonAsync("/api/instruments/autozero", new { mode = "Percent0", idempotencyKey = "conflict-1" });
        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("SemanticConflict", body.GetProperty("status").GetString());
        Assert.Equal(gateway.LastRequest?.OperationId, body.GetProperty("operationId").GetString());
    }

    [Fact]
    public async Task AutoZeroReadsBodyWithoutContentLengthOrTransferEncoding()
    {
        var gateway = new StubAutoZeroGateway { Snapshot = ReadySnapshot(selectedInstrumentId: "inst-1") };
        await using var app = await BuildAppAsync(gateway, workstation: new StubWorkstationService("inst-1"));
        using var client = app.GetTestClient();

        // Simulate HTTP/2 request body where neither Content-Length nor Transfer-Encoding is present.
        using var content = new UnknownLengthJsonContent("{\"mode\":\"Percent0\",\"instrumentId\":\"inst-1\",\"idempotencyKey\":\"h2-key-1\"}");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/instruments/autozero")
        {
            Content = content,
        };
        Assert.Null(req.Content.Headers.ContentLength);
        Assert.Empty(req.Headers.TransferEncoding);

        using var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("Percent0", body.GetProperty("mode").GetString());
        Assert.Equal(DeviceAutoZeroMode.Percent0, gateway.LastRequest?.Mode);
        Assert.Equal(
            SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", "inst-1", "Percent0"),
            gateway.LastRequest?.SemanticDigest);

        // Unknown-length invalid JSON -> 400, no dispatch.
        using var badContent = new UnknownLengthJsonContent("{bad-json");
        using var badReq = new HttpRequestMessage(HttpMethod.Post, "/api/instruments/autozero") { Content = badContent };
        using var badResp = await client.SendAsync(badReq);
        Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);
        Assert.Equal(1, gateway.DispatchCount);

        // Unknown-length target mismatch -> 409, no dispatch.
        using var mismatchContent = new UnknownLengthJsonContent("{\"mode\":\"Sample\",\"instrumentId\":\"inst-2\"}");
        using var mismatchReq = new HttpRequestMessage(HttpMethod.Post, "/api/instruments/autozero") { Content = mismatchContent };
        using var mismatchResp = await client.SendAsync(mismatchReq);
        Assert.Equal(HttpStatusCode.Conflict, mismatchResp.StatusCode);
        var mismatchBody = await mismatchResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("InstrumentTargetChanged", mismatchBody.GetProperty("status").GetString());
        Assert.Equal(1, gateway.DispatchCount);
    }

    [Fact]
    public async Task AutoZeroPersistsAdmissionReconcilesAfterInterruptionAndRejectsConflicts()
    {
        var runtimeStore = new InMemoryInstrumentRuntimeService("inst-1", "inst-2");
        var gateway = new StubAutoZeroGateway
        {
            Snapshot = ReadySnapshot(selectedInstrumentId: "inst-1"),
            ThrowOnDispatch = new TimeoutException("HTTP/gRPC response lost after send."),
        };
        var workstation = new StubWorkstationService("inst-1");
        await using var app = await BuildAppAsync(gateway, runtimeService: runtimeStore, workstation: workstation);
        using var client = app.GetTestClient();

        // 1. Dispatch throws timeout -> Server persists Unknown and blocks new ordinary work while preserving original operationId.
        using var firstResp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "Sample",
            idempotencyKey = "dur-1",
        });
        Assert.Equal(HttpStatusCode.Conflict, firstResp.StatusCode);
        var first = await firstResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var originalOpId = first.GetProperty("operationId").GetString()!;
        Assert.Equal("Unknown", first.GetProperty("status").GetString());
        Assert.Equal(1, gateway.DispatchCount);

        var persisted = await runtimeStore.GetOperationAsync(Guid.Parse(originalOpId));
        Assert.NotNull(persisted);
        Assert.Equal(InstrumentOperationState.Unknown, persisted!.State);
        Assert.True(persisted.RequiresRecoveryConfirmation);

        // 2. Different idempotency key is blocked while Unknown operation is unresolved.
        using var secondKeyResp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "Percent100",
            idempotencyKey = "dur-2",
        });
        Assert.Equal(HttpStatusCode.Conflict, secondKeyResp.StatusCode);
        Assert.Equal(1, gateway.DispatchCount);

        // 3. Replaying original idempotency key does NOT re-dispatch; returns original Unknown opId.
        using var replayUnknownResp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "Sample",
            idempotencyKey = "dur-1",
        });
        Assert.Equal(HttpStatusCode.Conflict, replayUnknownResp.StatusCode);
        var replayUnknown = await replayUnknownResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal(originalOpId, replayUnknown.GetProperty("operationId").GetString());
        Assert.Equal("Unknown", replayUnknown.GetProperty("status").GetString());
        Assert.Equal(1, gateway.DispatchCount);

        // 4. Same idempotency key with different mode -> SemanticConflict without dispatch.
        using var modeConflictResp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "Percent0",
            idempotencyKey = "dur-1",
        });
        Assert.Equal(HttpStatusCode.Conflict, modeConflictResp.StatusCode);
        var modeConflict = await modeConflictResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("SemanticConflict", modeConflict.GetProperty("status").GetString());
        Assert.Equal(originalOpId, modeConflict.GetProperty("operationId").GetString());
        Assert.Equal(1, gateway.DispatchCount);

        // 5. Switch active instrument to inst-2 and reuse same idempotency key -> SemanticConflict without dispatch.
        workstation.SetActive("inst-2");
        gateway.Snapshot = ReadySnapshot(selectedInstrumentId: "inst-2");
        using var targetConflictResp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "Sample",
            instrumentId = "inst-2",
            idempotencyKey = "dur-1",
        });
        Assert.Equal(HttpStatusCode.Conflict, targetConflictResp.StatusCode);
        var targetConflict = await targetConflictResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("SemanticConflict", targetConflict.GetProperty("status").GetString());
        Assert.Equal(originalOpId, targetConflict.GetProperty("operationId").GetString());
        Assert.Equal(1, gateway.DispatchCount);
    }

    [Fact]
    public async Task AutoZeroReconcilesArmedOperationByQueryWithoutRedispatching()
    {
        var runtimeStore = new InMemoryInstrumentRuntimeService("inst-1");
        var opDigest = SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", "inst-1", "Percent100");
        var opKey = "reconcile-key";
        var armedGateway = new StubAutoZeroGateway
        {
            Snapshot = ReadySnapshot(selectedInstrumentId: "inst-1"),
            DispatchResultFactory = req => new DeviceCommandDispatchResult(
                req.OperationId,
                req.DeviceCommandId,
                DeviceCommandStatus.Accepted,
                1,
                1,
                DeviceOperationState.InFlight,
                0,
                "In progress"),
        };

        await using var app = await BuildAppAsync(armedGateway, runtimeService: runtimeStore, workstation: new StubWorkstationService("inst-1"));
        using var client = app.GetTestClient();

        using var startResp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "Percent100",
            idempotencyKey = opKey,
        });
        Assert.Equal(HttpStatusCode.Accepted, startResp.StatusCode);
        var startBody = await startResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        var opId = startBody.GetProperty("operationId").GetString()!;
        Assert.Equal(1, armedGateway.DispatchCount);

        // DeviceHost finishes execution; replay reconciles via QueryOperationAsync with zero duplicate dispatch.
        armedGateway.QueryResultFactory = id => new DeviceOperationQueryResult(
            id,
            Found: true,
            startBody.GetProperty("deviceCommandId").GetString(),
            opDigest,
            1,
            1,
            DeviceOperationState.Completed,
            0,
            0,
            false,
            "AutoZero mode 'Percent100' applied.");

        using var replayResp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "Percent100",
            idempotencyKey = opKey,
        });
        Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
        var replayBody = await replayResp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("IdempotentReplay", replayBody.GetProperty("status").GetString());
        Assert.Equal("Completed", replayBody.GetProperty("executionState").GetString());
        Assert.Equal(opId, replayBody.GetProperty("operationId").GetString());
        Assert.Equal(1, armedGateway.DispatchCount);
        Assert.Equal(1, armedGateway.QueryCount);

        var settled = await runtimeStore.GetOperationAsync(Guid.Parse(opId));
        Assert.Equal(InstrumentOperationState.Completed, settled?.State);
        Assert.Null((await runtimeStore.GetRuntimeAsync("inst-1"))?.ActiveOperationId);
    }

    [Fact]
    public async Task AutoZeroReturnsSemanticConflictWhenArmReportsIdempotencyConflictWithoutExistingOperation()
    {
        var gateway = new StubAutoZeroGateway { Snapshot = ReadySnapshot() };
        var runtimeStore = new InMemoryInstrumentRuntimeService("inst-1")
        {
            ArmResultOverride = new ArmOperationResult(
                ArmOperationStatus.IdempotencyConflict,
                null,
                null,
                "Operation idempotency key conflicted with an existing operation."),
        };

        await using var app = await BuildAppAsync(gateway, runtimeService: runtimeStore, workstation: new StubWorkstationService("inst-1"));
        using var client = app.GetTestClient();

        using var resp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "Percent100",
            idempotencyKey = "az-race-missing",
        });

        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("SemanticConflict", body.GetProperty("status").GetString());
        Assert.Equal("SemanticConflict", body.GetProperty("executionState").GetString());
        Assert.Equal("AutoZero idempotency key conflicted with an existing operation.", body.GetProperty("detail").GetString());
        Assert.Equal(0, gateway.DispatchCount);
    }

    [Fact]
    public async Task AutoZeroReconcilesWhenArmReportsIdempotencyConflictWithRacedOperation()
    {
        var gateway = new StubAutoZeroGateway { Snapshot = ReadySnapshot() };
        var runtimeStore = new InMemoryInstrumentRuntimeService("inst-1");
        runtimeStore.SeedRacedOperationOnArm = true;

        await using var app = await BuildAppAsync(gateway, runtimeService: runtimeStore, workstation: new StubWorkstationService("inst-1"));
        using var client = app.GetTestClient();

        using var resp = await client.PostAsJsonAsync("/api/instruments/autozero", new
        {
            mode = "Percent100",
            idempotencyKey = "az-race-existing",
        });

        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.Equal("SemanticConflict", body.GetProperty("status").GetString());
        Assert.Equal("SemanticConflict", body.GetProperty("executionState").GetString());
        Assert.Equal("Idempotency key was already used with a different action, instrument target, or AutoZero mode.", body.GetProperty("detail").GetString());
        Assert.Equal(0, gateway.DispatchCount);
    }

    private sealed class UnknownLengthJsonContent(string json) : HttpContent
    {
        private readonly byte[] _bytes = Encoding.UTF8.GetBytes(json);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(_bytes, 0, _bytes.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class InMemoryInstrumentRuntimeService : IInstrumentRuntimeService
    {
        private readonly Dictionary<string, InstrumentRuntimeSnapshot> _runtimes = new(StringComparer.Ordinal);
        private readonly Dictionary<Guid, InstrumentOperationRecord> _operations = new();

        public InMemoryInstrumentRuntimeService(params string[] instrumentIds)
        {
            foreach (var id in instrumentIds)
            {
                _runtimes[id] = new InstrumentRuntimeSnapshot(
                    id, "host-1", 1, 1, 1, null, InstrumentGateStates.Open, null, false, false, 1, DateTimeOffset.UtcNow);
            }
        }

        public Task<InstrumentRuntimeSnapshot> EnsureDefaultInstrumentSeededAsync(bool openGateImmediately = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(_runtimes.Values.First());

        public Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(string instrumentId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_runtimes.GetValueOrDefault(instrumentId));

        public Task<InstrumentOperationRecord?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_operations.GetValueOrDefault(operationId));

        public Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(string instrumentId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<InstrumentOperationRecord>>(_operations.Values.Where(o => o.InstrumentId == instrumentId && (o.State == InstrumentOperationState.Unknown || o.RequiresRecoveryConfirmation)).ToArray());

        public Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(string instrumentId, CancellationToken cancellationToken = default) =>
            Task.FromResult<TechnicalConfirmationSummary?>(null);

        public Task<InstrumentRuntimeSnapshot> UpdateGateStateAsync(string instrumentId, string gateState, string? gateReason, bool requiresOperatorConfirmation, long? hostGeneration = null, long? connectionGeneration = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ArmOperationResult? ArmResultOverride { get; set; }

        public bool SeedRacedOperationOnArm { get; set; }

        public Task<ArmOperationResult> TryArmOperationAsync(ArmOperationRequest request, CancellationToken cancellationToken = default)
        {
            if (SeedRacedOperationOnArm)
            {
                _operations[request.OperationId] = new InstrumentOperationRecord(
                    request.OperationId,
                    request.InstrumentId,
                    request.DeviceCommandId,
                    request.ActionType,
                    request.ActionVersion,
                    "different-digest",
                    1,
                    1,
                    1,
                    InstrumentOperationState.Completed,
                    "Completed by racing caller",
                    1,
                    DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow,
                    request.ConnectionSessionId,
                    request.AccessSessionId);
                return Task.FromResult(new ArmOperationResult(
                    ArmOperationStatus.IdempotencyConflict,
                    null,
                    null,
                    "Operation idempotency key conflicted with an existing operation."));
            }

            if (ArmResultOverride is not null)
            {
                return Task.FromResult(ArmResultOverride);
            }

            if (!_runtimes.TryGetValue(request.InstrumentId, out var runtime))
            {
                return Task.FromResult(new ArmOperationResult(ArmOperationStatus.InstrumentNotFound, null, null, "Not found"));
            }

            if (runtime.HasUnknownOperation)
            {
                return Task.FromResult(new ArmOperationResult(ArmOperationStatus.UnknownOperationBlocking, null, runtime, "Unknown op blocking"));
            }

            if (!runtime.CanAcceptNewWork)
            {
                return Task.FromResult(new ArmOperationResult(
                    runtime.ActiveOperationId is not null ? ArmOperationStatus.InstrumentBusy : ArmOperationStatus.GateClosed,
                    null,
                    runtime,
                    "Gate closed or busy"));
            }

            var op = new InstrumentOperationRecord(
                request.OperationId,
                request.InstrumentId,
                request.DeviceCommandId,
                request.ActionType,
                request.ActionVersion,
                request.SemanticDigest,
                runtime.AuthorityEpoch,
                runtime.HostGeneration,
                runtime.ConnectionGeneration,
                InstrumentOperationState.Armed,
                "Armed for dispatch",
                1,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                request.ConnectionSessionId,
                request.AccessSessionId);
            _operations[op.OperationId] = op;
            var updatedRuntime = runtime with { ActiveOperationId = op.OperationId, Version = runtime.Version + 1, UpdatedAtUtc = DateTimeOffset.UtcNow };
            _runtimes[request.InstrumentId] = updatedRuntime;
            return Task.FromResult(new ArmOperationResult(ArmOperationStatus.Armed, op, updatedRuntime));
        }

        public Task<ArmOperationResult> TryArmOperationInTransactionAsync(DbConnection connection, DbTransaction transaction, ArmOperationRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AdvanceOperationStateResult> TryAdvanceOperationAsync(AdvanceOperationStateRequest request, CancellationToken cancellationToken = default)
        {
            if (!_operations.TryGetValue(request.OperationId, out var op))
            {
                return Task.FromResult(new AdvanceOperationStateResult(AdvanceOperationStatus.NotFound, null));
            }

            var updatedOp = op with
            {
                State = request.TargetState,
                StatusDetail = request.StatusDetail ?? op.StatusDetail,
                RequiresRecoveryConfirmation = op.RequiresRecoveryConfirmation || request.RequiresRecoveryConfirmation || request.TargetState == InstrumentOperationState.Unknown,
                Version = op.Version + 1,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            };
            _operations[op.OperationId] = updatedOp;

            var runtime = _runtimes[op.InstrumentId];
            if (request.TargetState == InstrumentOperationState.Unknown)
            {
                _runtimes[op.InstrumentId] = runtime with
                {
                    GateState = InstrumentGateStates.BlockedUnknownOperation,
                    HasUnknownOperation = true,
                    RequiresOperatorConfirmation = true,
                    AuthorityEpoch = runtime.AuthorityEpoch + 1,
                    Version = runtime.Version + 1,
                };
            }
            else if (request.TargetState is InstrumentOperationState.Completed or InstrumentOperationState.Failed or InstrumentOperationState.Interrupted)
            {
                _runtimes[op.InstrumentId] = runtime with
                {
                    ActiveOperationId = runtime.ActiveOperationId == op.OperationId ? null : runtime.ActiveOperationId,
                    Version = runtime.Version + 1,
                };
            }

            return Task.FromResult(new AdvanceOperationStateResult(AdvanceOperationStatus.Updated, updatedOp));
        }

        public Task<TechnicalConfirmationResult> TryApplyTechnicalConfirmationAsync(TechnicalConfirmationRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> ReleaseActiveOperationSlotAsync(string instrumentId, Guid operationId, CancellationToken cancellationToken = default)
        {
            if (!_runtimes.TryGetValue(instrumentId, out var runtime) || runtime.ActiveOperationId != operationId)
            {
                return Task.FromResult(false);
            }

            _runtimes[instrumentId] = runtime with { ActiveOperationId = null, Version = runtime.Version + 1 };
            return Task.FromResult(true);
        }

        public Task MarkOperationRequiresRecoveryConfirmationAsync(Guid operationId, string? detail = null, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubAutoZeroGateway : IDeviceHostGateway
    {
        public required DeviceHostSessionSnapshot Snapshot { get; set; }
        public DeviceHostLiveSessionState LiveState { get; set; } = new(
            Reachable: true,
            InstrumentConnected: true,
            PendingSpoolChunks: 0,
            ActiveOperationId: null,
            InstrumentLinkState: InstrumentLinkState.Connected,
            CanExecuteNewScan: true,
            InstrumentState: "Idle");
        public Exception? ThrowOnDispatch { get; set; }
        public Func<AutoZeroCommandRequest, DeviceCommandDispatchResult>? DispatchResultFactory { get; set; }
        public Func<string, DeviceOperationQueryResult>? QueryResultFactory { get; set; }
        public int DispatchCount { get; private set; }
        public int QueryCount { get; private set; }
        public AutoZeroCommandRequest? LastRequest { get; private set; }

        public DeviceHostSessionSnapshot GetSessionSnapshot() => Snapshot;
        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) => Task.FromResult(LiveState);
        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<DeviceCommandDispatchResult> DispatchAutoZeroAsync(AutoZeroCommandRequest request, CancellationToken cancellationToken = default)
        {
            DispatchCount++;
            LastRequest = request;
            if (ThrowOnDispatch is not null)
            {
                throw ThrowOnDispatch;
            }

            var result = DispatchResultFactory is not null
                ? DispatchResultFactory(request)
                : new DeviceCommandDispatchResult(
                    request.OperationId,
                    request.DeviceCommandId,
                    DeviceCommandStatus.Accepted,
                    1,
                    1,
                    DeviceOperationState.Completed,
                    0,
                    $"AutoZero mode '{request.Mode}' applied.");
            return Task.FromResult(result);
        }

        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default)
        {
            QueryCount++;
            if (QueryResultFactory is not null)
            {
                return Task.FromResult(QueryResultFactory(operationId));
            }

            return Task.FromResult(new DeviceOperationQueryResult(
                operationId, false, null, null, 1, 1, DeviceOperationState.Unspecified, 0, 0, false, null));
        }
        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void MarkReconciliationRequired(string reason) => throw new NotSupportedException();
        public Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(string? reason = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubRegistrationService : IInstrumentRegistrationService
    {
        public Task<IReadOnlyList<RegisteredInstrument>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RegisteredInstrument>>([]);
        public Task<RegisteredInstrument?> FindAsync(string instrumentId, CancellationToken cancellationToken = default) =>
            Task.FromResult<RegisteredInstrument?>(null);
        public Task<InstrumentRegistrationResult> RegisterAsync(RegisterInstrument input, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<InstrumentRegistrationResult> UpdateAsync(string instrumentId, UpdateInstrument input, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubWorkstationService(string? activeInstrumentId) : IWorkstationInstrumentService
    {
        public WorkstationInstrumentSelection Selection { get; private set; } = new(activeInstrumentId, activeInstrumentId, activeInstrumentId);
        public void SetActive(string? instrumentId) => Selection = new(instrumentId, instrumentId, instrumentId);
        public Task InitializeAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SynchronizeHostAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<InstrumentSelectionResult> SelectAsync(string? instrumentId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<InstrumentSelectionResult> SetDefaultAsync(string instrumentId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<InstrumentSelectionResult> ArchiveRegistrationAsync(string instrumentId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<InstrumentConnectionTestResult> TestConnectionAsync(InstrumentConnectionTest input, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<InstrumentRegistrationResult> RegisterAsync(RegisterInstrument input, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<InstrumentRegistrationResult> UpdateRegistrationAsync(string instrumentId, UpdateInstrument input, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<TResult> WithSelectionAsync<TResult>(Func<WorkstationInstrumentSelection, Task<TResult>> action, CancellationToken cancellationToken) => action(Selection);
    }
}
