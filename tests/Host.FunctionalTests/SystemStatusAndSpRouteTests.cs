using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using FlowPilot.DeviceHost.Grpc;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Server.DeviceHostAdapter;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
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

        // 3. .sp route standardized solely on /api/acquisitions/{id}/sp; legacy /artifact returns 404.
        var spResp = await client.GetAsync($"/api/acquisitions/{acqId:D}/sp");
        Assert.Equal(HttpStatusCode.OK, spResp.StatusCode);
        var legacyArtifactResp = await client.GetAsync($"/api/acquisitions/{acqId:D}/artifact");
        Assert.Equal(HttpStatusCode.NotFound, legacyArtifactResp.StatusCode);

        using var infoDoc = JsonDocument.Parse(await client.GetStringAsync($"/api/acquisitions/{acqId:D}/artifact-info"));
        Assert.Equal($"/api/acquisitions/{acqId:D}/sp", infoDoc.RootElement.GetProperty("downloadUrl").GetString());
    }

    private sealed class StubInstrumentRuntimeService : IInstrumentRuntimeService
    {
        public InstrumentRuntimeSnapshot? Runtime { get; set; }
        public IReadOnlyList<InstrumentOperationRecord> PendingOperations { get; set; } = [];
        public TechnicalConfirmationSummary? LatestConfirmation { get; set; }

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
            => throw new NotSupportedException();
    }

    private sealed class StubDeviceHostGateway : IDeviceHostGateway
    {
        public required DeviceHostSessionSnapshot Snapshot { get; set; }
        public DeviceHostSessionSnapshot GetSessionSnapshot() => Snapshot;
        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void MarkReconciliationRequired(string reason) => throw new NotSupportedException();
        public void MarkReconciliationCompleted() => throw new NotSupportedException();
        public bool ConfirmRecoveryAndReopenAcceptance(string operatorName, string reason, long? authorityEpoch = null) => throw new NotSupportedException();
    }

    private sealed class StubMeasurementService(Guid acqId) : IMeasurementAcquisitionService
    {
        private readonly Guid _artifactId = Guid.NewGuid();
        private readonly byte[] _spBytes = [1, 2, 3, 4];

        public Task<StartAcquisitionResult> StartAcquisitionAsync(StartAcquisitionRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<StopAcquisitionResult> StopAcquisitionAsync(Guid acquisitionId, string? reason = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<AcquisitionRecord?> GetAcquisitionAsync(Guid acquisitionId, CancellationToken cancellationToken = default)
            => Task.FromResult<AcquisitionRecord?>(new AcquisitionRecord(
                acqId, Guid.NewGuid(), "inst-phoenix-1", Guid.NewGuid(), "Test",
                new PassiveScanMethodSnapshot(600, 500, 1, 7, 101, "PassiveScan", 1, "digest"),
                SpectrumCoverageState.Full, 101, 101, _artifactId, AcquisitionState.Completed,
                null, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        public Task<AcquisitionListResult> ListAcquisitionsAsync(int limit = 50, int offset = 0, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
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
