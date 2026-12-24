using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FlowPilot.HostRuntime;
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
        public int DispatchCount { get; private set; }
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
        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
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
        public WorkstationInstrumentSelection Selection { get; } = new(activeInstrumentId, activeInstrumentId, activeInstrumentId);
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
