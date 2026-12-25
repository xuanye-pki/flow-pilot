using System.Data.Common;
using FlowPilot.Modules.Instruments.Application;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Domain;

namespace FlowPilot.Modules.Instruments.Tests;

public sealed class AutoZeroPolicyAndServiceTests
{
    private static string FakeDigest(string instrumentId, string modeName) =>
        $"digest:{instrumentId}:{modeName}";

    private static DeviceHostSessionSnapshot ReadySession(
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
        HardwareIdentity: new DeviceHardwareIdentity("SN-1", "GA", "1.0", "1.0"),
        LastGateReason: gateOpen ? null : "Gate closed",
        AccessSessionId: "as-1",
        InstrumentLinkState: InstrumentLinkState.Connected,
        InstrumentState: "Idle",
        CanExecuteNewScan: gateOpen && controlConnected && spectrumConnected && activeOperationId is null,
        PendingSpoolChunks: 0,
        ActiveOperationId: activeOperationId,
        SelectedInstrumentId: selectedInstrumentId);

    [Theory]
    [InlineData(null, true, DeviceAutoZeroMode.Percent100)]
    [InlineData("", true, DeviceAutoZeroMode.Percent100)]
    [InlineData("   ", true, DeviceAutoZeroMode.Percent100)]
    [InlineData("sample", true, DeviceAutoZeroMode.Sample)]
    [InlineData("Percent100", true, DeviceAutoZeroMode.Percent100)]
    [InlineData("PERCENT0", true, DeviceAutoZeroMode.Percent0)]
    [InlineData("Sphere", false, default(DeviceAutoZeroMode))]
    public void TryParseMode_ParsesValidModesAndRejectsUnknown(string? raw, bool expectedOk, DeviceAutoZeroMode expectedMode)
    {
        var ok = AutoZeroPolicy.TryParseMode(raw, out var mode);

        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedMode, mode);
    }

    [Fact]
    public void DeriveIdentifiers_IsDeterministicForSameKeyAndUniqueWithoutKey()
    {
        var first = AutoZeroPolicy.DeriveIdentifiers("key-1");
        var second = AutoZeroPolicy.DeriveIdentifiers("key-1");
        var other = AutoZeroPolicy.DeriveIdentifiers("key-2");
        var randomA = AutoZeroPolicy.DeriveIdentifiers(null);
        var randomB = AutoZeroPolicy.DeriveIdentifiers("   ");

        Assert.Equal(first, second);
        Assert.NotEqual(first.OperationGuid, other.OperationGuid);
        Assert.NotEqual(first.OperationGuid, first.DeviceCommandGuid);
        Assert.NotEqual(randomA.OperationGuid, randomB.OperationGuid);
        Assert.Equal(randomA.OperationGuid, randomA.DeviceCommandGuid);
    }

    [Fact]
    public async Task ExecuteAsync_WhenDispatchThrowsTimeout_MarksUnknownAndPreservesActiveSlot()
    {
        var runtime = new InMemoryRuntime();
        var gateway = new FakeGateway
        {
            Snapshot = ReadySession(),
            OnDispatch = _ => throw new TimeoutException("wire timeout"),
        };
        var service = new InstrumentAutoZeroService(gateway, runtime, options: null);

        var result = await service.ExecuteAsync(new AutoZeroExecutionRequest(
            InstrumentId: null,
            Mode: DeviceAutoZeroMode.Sample,
            IdempotencyKey: "timeout-1",
            UseManagedSelection: true,
            ActiveSelectionInstrumentId: "inst-1",
            ProcessGateOpen: true,
            ProcessGateReason: null,
            ComputeDigest: FakeDigest));

        Assert.Equal(AutoZeroExecutionOutcome.Conflict, result.Outcome);
        Assert.Equal("Unknown", result.Status);
        Assert.Equal(DeviceOperationState.Unknown.ToString(), result.ExecutionState);
        Assert.NotNull(runtime.LastOperation);
        Assert.Equal(InstrumentOperationState.Unknown, runtime.LastOperation!.State);
        Assert.True(runtime.LastOperation.RequiresRecoveryConfirmation);
        Assert.Equal(0, runtime.ReleasedActiveSlotCount);
    }

    [Fact]
    public async Task ExecuteAsync_WhenDeviceHostReturnsUnknown_MarksUnknownAndReleasesActiveSlot()
    {
        var runtime = new InMemoryRuntime();
        var gateway = new FakeGateway
        {
            Snapshot = ReadySession(),
            OnDispatch = req => new DeviceCommandDispatchResult(
                req.OperationId,
                req.DeviceCommandId,
                DeviceCommandStatus.Accepted,
                1,
                1,
                DeviceOperationState.Unknown,
                0,
                "device outcome unknown"),
        };
        var service = new InstrumentAutoZeroService(gateway, runtime, options: null);

        var result = await service.ExecuteAsync(new AutoZeroExecutionRequest(
            InstrumentId: "inst-1",
            Mode: DeviceAutoZeroMode.Percent100,
            IdempotencyKey: "unknown-1",
            UseManagedSelection: true,
            ActiveSelectionInstrumentId: "inst-1",
            ProcessGateOpen: true,
            ProcessGateReason: null,
            ComputeDigest: FakeDigest));

        Assert.Equal(AutoZeroExecutionOutcome.Conflict, result.Outcome);
        Assert.Equal("Unknown", result.Status);
        Assert.Equal(DeviceOperationState.Unknown.ToString(), result.ExecutionState);
        Assert.Equal(1, runtime.ReleasedActiveSlotCount);
    }

    [Fact]
    public async Task ExecuteAsync_WhenExistingCompletedOperationHasDifferentMode_ReturnsSemanticConflict()
    {
        var runtime = new InMemoryRuntime();
        var ids = AutoZeroPolicy.DeriveIdentifiers("conflict-1");
        runtime.SeedCompletedOperation(ids.OperationGuid, ids.DeviceCommandGuid, "inst-1", FakeDigest("inst-1", "Percent100"));

        var gateway = new FakeGateway { Snapshot = ReadySession() };
        var service = new InstrumentAutoZeroService(gateway, runtime, options: null);

        var result = await service.ExecuteAsync(new AutoZeroExecutionRequest(
            InstrumentId: "inst-1",
            Mode: DeviceAutoZeroMode.Percent0,
            IdempotencyKey: "conflict-1",
            UseManagedSelection: true,
            ActiveSelectionInstrumentId: "inst-1",
            ProcessGateOpen: true,
            ProcessGateReason: null,
            ComputeDigest: FakeDigest));

        Assert.Equal(AutoZeroExecutionOutcome.Conflict, result.Outcome);
        Assert.Equal("SemanticConflict", result.Status);
        Assert.Equal(DeviceOperationState.SemanticConflict.ToString(), result.ExecutionState);
        Assert.Equal(0, gateway.DispatchCount);
    }

    [Fact]
    public async Task ExecuteAsync_WhenWorkstationSelectionDiffers_RejectsBeforeDispatch()
    {
        var gateway = new FakeGateway { Snapshot = ReadySession() };
        var service = new InstrumentAutoZeroService(gateway, runtimeService: null, options: null);

        var result = await service.ExecuteAsync(new AutoZeroExecutionRequest(
            InstrumentId: "inst-2",
            Mode: DeviceAutoZeroMode.Percent100,
            IdempotencyKey: null,
            UseManagedSelection: true,
            ActiveSelectionInstrumentId: "inst-1",
            ProcessGateOpen: true,
            ProcessGateReason: null,
            ComputeDigest: FakeDigest));

        Assert.Equal(AutoZeroExecutionOutcome.Conflict, result.Outcome);
        Assert.Equal("InstrumentTargetChanged", result.Status);
        Assert.Equal(0, gateway.DispatchCount);
    }

    [Fact]
    public void InstrumentCompatibilityPolicy_ChecksModelProtocolAndLiveHardwareIdentity()
    {
        var compatible = new RegisteredInstrument("inst-1", "L35", "Lambda 35 Peak", "SN-1", "127.0.0.1", 5000, true, ProtocolModel: "GA");
        var wrongModel = compatible with { Model = "Lambda 365" };
        var wrongProtocol = compatible with { ProtocolModel = "GB" };
        var mismatchedHardware = ReadySession() with
        {
            HardwareIdentity = new DeviceHardwareIdentity("SN-1", "GB", "1.0", "1.0"),
        };

        Assert.True(InstrumentModelCatalog.IsLambda35Compatible(compatible, ReadySession(), "inst-1", "Lambda 35 Peak", out _));
        Assert.False(InstrumentModelCatalog.IsLambda35Compatible(wrongModel, ReadySession(), "inst-1", "Lambda 35 Peak", out var modelErr));
        Assert.Equal("Lambda 365", modelErr);
        Assert.False(InstrumentModelCatalog.IsLambda35Compatible(wrongProtocol, ReadySession(), "inst-1", "Lambda 35 Peak", out var protocolErr));
        Assert.Equal("Lambda 35 Peak", protocolErr);
        Assert.False(InstrumentModelCatalog.IsLambda35Compatible(compatible, mismatchedHardware, "inst-1", "Lambda 35 Peak", out var hwErr));
        Assert.Equal("GB", hwErr);
    }

    private sealed class FakeGateway : IDeviceHostGateway
    {
        public DeviceHostSessionSnapshot Snapshot { get; set; } = ReadySession();
        public int DispatchCount { get; private set; }
        public Func<AutoZeroCommandRequest, DeviceCommandDispatchResult>? OnDispatch { get; set; }

        public DeviceHostSessionSnapshot GetSessionSnapshot() => Snapshot;

        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeviceHostLiveSessionState(
                Reachable: true,
                InstrumentConnected: true,
                PendingSpoolChunks: Snapshot.PendingSpoolChunks,
                ActiveOperationId: Snapshot.ActiveOperationId,
                InstrumentLinkState: Snapshot.InstrumentLinkState,
                CanExecuteNewScan: Snapshot.CanExecuteNewScan,
                InstrumentState: Snapshot.InstrumentState));

        public Task<DeviceCommandDispatchResult> DispatchAutoZeroAsync(
            AutoZeroCommandRequest request,
            CancellationToken cancellationToken = default)
        {
            DispatchCount++;
            var result = OnDispatch is not null
                ? OnDispatch(request)
                : new DeviceCommandDispatchResult(
                    request.OperationId,
                    request.DeviceCommandId,
                    DeviceCommandStatus.Accepted,
                    1,
                    1,
                    DeviceOperationState.Completed,
                    0,
                    "ok");
            return Task.FromResult(result);
        }

        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public void MarkReconciliationRequired(string reason) { }
        public Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(string? reason = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class InMemoryRuntime : IInstrumentRuntimeService
    {
        private readonly Dictionary<Guid, InstrumentOperationRecord> _ops = [];
        public InstrumentOperationRecord? LastOperation { get; private set; }
        public int ReleasedActiveSlotCount { get; private set; }

        public void SeedCompletedOperation(Guid opId, Guid cmdId, string instrumentId, string digest)
        {
            var now = DateTimeOffset.UtcNow;
            var op = new InstrumentOperationRecord(opId, instrumentId, cmdId, "AutoZero", 1, digest, 3, 1, 1,
                InstrumentOperationState.Completed, "done", 2, now, now, "cs-1", "as-1");
            _ops[opId] = op;
            LastOperation = op;
        }

        public Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(string instrumentId, CancellationToken cancellationToken = default) =>
            Task.FromResult<InstrumentRuntimeSnapshot?>(new InstrumentRuntimeSnapshot(
                instrumentId, "host-1", 3, 1, 1, null, InstrumentGateStates.Open, null, false, false, 1, DateTimeOffset.UtcNow));

        public Task<InstrumentOperationRecord?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_ops.GetValueOrDefault(operationId));

        public Task<ArmOperationResult> TryArmOperationAsync(ArmOperationRequest request, CancellationToken cancellationToken = default)
        {
            var now = DateTimeOffset.UtcNow;
            var op = new InstrumentOperationRecord(
                request.OperationId, request.InstrumentId, request.DeviceCommandId, request.ActionType,
                request.ActionVersion, request.SemanticDigest, 3, 1, 1, InstrumentOperationState.Armed,
                null, 1, now, now, request.ConnectionSessionId, request.AccessSessionId);
            _ops[op.OperationId] = op;
            LastOperation = op;
            return Task.FromResult(new ArmOperationResult(ArmOperationStatus.Armed, op, null));
        }

        public Task<AdvanceOperationStateResult> TryAdvanceOperationAsync(AdvanceOperationStateRequest request, CancellationToken cancellationToken = default)
        {
            var existing = _ops[request.OperationId];
            var updated = existing with
            {
                State = request.TargetState,
                StatusDetail = request.StatusDetail,
                RequiresRecoveryConfirmation = existing.RequiresRecoveryConfirmation || request.RequiresRecoveryConfirmation,
                Version = existing.Version + 1,
            };
            _ops[request.OperationId] = updated;
            LastOperation = updated;
            return Task.FromResult(new AdvanceOperationStateResult(AdvanceOperationStatus.Updated, updated));
        }

        public Task<bool> ReleaseActiveOperationSlotAsync(string instrumentId, Guid operationId, CancellationToken cancellationToken = default)
        {
            ReleasedActiveSlotCount++;
            return Task.FromResult(true);
        }

        public Task<InstrumentRuntimeSnapshot> EnsureDefaultInstrumentSeededAsync(bool openGateImmediately = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(string instrumentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(string instrumentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<InstrumentRuntimeSnapshot> UpdateGateStateAsync(string instrumentId, string gateState, string? gateReason, bool requiresOperatorConfirmation, long? hostGeneration = null, long? connectionGeneration = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArmOperationResult> TryArmOperationInTransactionAsync(DbConnection connection, DbTransaction transaction, ArmOperationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TechnicalConfirmationResult> TryApplyTechnicalConfirmationAsync(TechnicalConfirmationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task MarkOperationRequiresRecoveryConfirmationAsync(Guid operationId, string? detail = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
