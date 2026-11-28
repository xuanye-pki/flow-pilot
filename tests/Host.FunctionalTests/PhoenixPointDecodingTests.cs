using System.Buffers.Binary;
using System.Security.Cryptography;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Server.Integration;

namespace FlowPilot.Tests.Host;

public sealed class PhoenixPointDecodingTests
{
    private static byte[] EncodeRawPoints(params (float WavelengthNm, int SampleAdc, int ReferenceAdc)[] points)
    {
        var buffer = new byte[points.Length * 12];
        var span = buffer.AsSpan();
        for (var i = 0; i < points.Length; i++)
        {
            var offset = i * 12;
            BinaryPrimitives.WriteSingleLittleEndian(span.Slice(offset, 4), points[i].WavelengthNm);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(offset + 4, 4), points[i].SampleAdc);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(offset + 8, 4), points[i].ReferenceAdc);
        }

        return buffer;
    }

    [Fact]
    public async Task FetchSpoolChunksAsyncRejectsSameLengthCorruptedPayloadWhenChunkDigestMismatches()
    {
        var validPayload = EncodeRawPoints((400.0f, 10_000, 100_000));
        var validDigest = Convert.ToHexStringLower(SHA256.HashData(validPayload));

        // Flip 1 bit inside SampleAdc preserving exact 12-byte length.
        var tamperedPayload = (byte[])validPayload.Clone();
        tamperedPayload[4] ^= 0x01;

        var opId = Guid.NewGuid();
        var stubGateway = new SingleChunkGateway(new DeviceSpoolBatchResult(
            opId.ToString("D"),
            "primary",
            [new DeviceSpoolChunk(opId.ToString("D"), "primary", 0, 0, 1, tamperedPayload, validDigest, true)],
            HasMore: false,
            TotalUnackedRemaining: 1));

        var adapter = new InstrumentAcquisitionPortAdapter(new StubRuntimeService(), stubGateway);
        var batch = await adapter.FetchSpoolChunksAsync(opId, "primary", 0);

        Assert.False(batch.Reachable);
        Assert.Empty(batch.Chunks);
        Assert.Contains("digest mismatch", batch.Detail, StringComparison.OrdinalIgnoreCase);

        // Valid payload with matching digest succeeds.
        stubGateway.NextBatch = new DeviceSpoolBatchResult(
            opId.ToString("D"),
            "primary",
            [new DeviceSpoolChunk(opId.ToString("D"), "primary", 0, 0, 1, validPayload, validDigest, true)],
            HasMore: false,
            TotalUnackedRemaining: 1);
        var okBatch = await adapter.FetchSpoolChunksAsync(opId, "primary", 0);
        Assert.True(okBatch.Reachable);
        Assert.Single(okBatch.Chunks);
    }

    [Fact]
    public async Task DispatchScanAsyncForwardsFrozenTripletAndMapsStalePermitToRejectedNotExecuted()
    {
        var opId = Guid.NewGuid();
        var cmdId = Guid.NewGuid();
        var gateway = new CapturingDispatchGateway(new DeviceCommandDispatchResult(
            opId.ToString("D"),
            cmdId.ToString("D"),
            DeviceCommandStatus.StalePermit,
            HostGeneration: 2,
            ConnectionGeneration: 3,
            DeviceOperationState.NotExecuted,
            ObservedPoints: 0,
            Detail: "Stale permit triplet"));

        var adapter = new InstrumentAcquisitionPortAdapter(new StubRuntimeService(), gateway);
        var outcome = await adapter.DispatchScanAsync(new DispatchInstrumentScanCommand(
            opId,
            cmdId,
            "PassiveScan",
            1,
            "sha256:test",
            400,
            405,
            1,
            7,
            ExpectedConnectionSessionId: "conn-frozen-1",
            ExpectedAccessSessionId: "access-frozen-1",
            AuthorityEpoch: 42));

        Assert.Equal(PortDispatchStatus.RejectedNotExecuted, outcome.Status);
        Assert.NotNull(gateway.LastRequest);
        Assert.Equal("conn-frozen-1", gateway.LastRequest!.ExpectedConnectionSessionId);
        Assert.Equal("access-frozen-1", gateway.LastRequest.ExpectedAccessSessionId);
        Assert.Equal(42L, gateway.LastRequest.AuthorityEpoch);
    }

    private sealed class CapturingDispatchGateway(DeviceCommandDispatchResult resultToReturn) : IDeviceHostGateway
    {
        public PassiveScanCommandRequest? LastRequest { get; private set; }
        public DeviceHostSessionSnapshot GetSessionSnapshot() => throw new NotSupportedException();
        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(resultToReturn);
        }
        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void MarkReconciliationRequired(string reason) => throw new NotSupportedException();
        public void MarkReconciliationCompleted() => throw new NotSupportedException();
        public bool ConfirmRecoveryAndReopenAcceptance(string operatorName, string reason, long? authorityEpoch = null, IReadOnlyList<Guid>? confirmedOperationIds = null, Guid? confirmationId = null, DateTimeOffset? confirmedAtUtc = null) => throw new NotSupportedException();
        public Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(string? reason = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class SingleChunkGateway(DeviceSpoolBatchResult initialBatch) : IDeviceHostGateway
    {
        public DeviceSpoolBatchResult NextBatch { get; set; } = initialBatch;
        public DeviceHostSessionSnapshot GetSessionSnapshot() => throw new NotSupportedException();
        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, CancellationToken cancellationToken = default)
            => Task.FromResult(NextBatch);
        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void MarkReconciliationRequired(string reason) => throw new NotSupportedException();
        public void MarkReconciliationCompleted() => throw new NotSupportedException();
        public bool ConfirmRecoveryAndReopenAcceptance(string operatorName, string reason, long? authorityEpoch = null, IReadOnlyList<Guid>? confirmedOperationIds = null, Guid? confirmationId = null, DateTimeOffset? confirmedAtUtc = null) => throw new NotSupportedException();
        public Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(string? reason = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubRuntimeService : IInstrumentRuntimeService
    {
        public Task<InstrumentRuntimeSnapshot> EnsureDefaultInstrumentSeededAsync(bool openGateImmediately = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(string instrumentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<InstrumentOperationRecord?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(string instrumentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(string instrumentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<InstrumentRuntimeSnapshot> UpdateGateStateAsync(string instrumentId, string gateState, string? gateReason, bool requiresOperatorConfirmation, long? hostGeneration = null, long? connectionGeneration = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArmOperationResult> TryArmOperationAsync(ArmOperationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArmOperationResult> TryArmOperationInTransactionAsync(System.Data.Common.DbConnection connection, System.Data.Common.DbTransaction transaction, ArmOperationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AdvanceOperationStateResult> TryAdvanceOperationAsync(AdvanceOperationStateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TechnicalConfirmationResult> TryApplyTechnicalConfirmationAsync(TechnicalConfirmationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ReleaseActiveOperationSlotAsync(string instrumentId, Guid operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task MarkOperationRequiresRecoveryConfirmationAsync(Guid operationId, string? detail = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public void DecodeRawPhoenixPointsRejectsByteCountMismatchInsteadOfSilentlyTruncating()
    {
        var twoPoints = EncodeRawPoints((400.0f, 1000, 10000), (401.0f, 2000, 10000));

        // Too few bytes for expectedPointCount = 3
        Assert.Throws<InvalidDataException>(() => InstrumentAcquisitionPortAdapter.DecodeRawPhoenixPoints(twoPoints, expectedPointCount: 3));

        // Extra trailing bytes for expectedPointCount = 1
        Assert.Throws<InvalidDataException>(() => InstrumentAcquisitionPortAdapter.DecodeRawPhoenixPoints(twoPoints, expectedPointCount: 1));

        // Non-multiple of 12 bytes
        var corrupted = new byte[15];
        Assert.Throws<InvalidDataException>(() => InstrumentAcquisitionPortAdapter.DecodeRawPhoenixPoints(corrupted, expectedPointCount: 1));
    }

    [Fact]
    public void DecodeRawPhoenixPointsPreservesNaNForNonPositiveAdcInsteadOfFabricatingZero()
    {
        var payload = EncodeRawPoints(
            (400.0f, 10_000, 100_000), // valid positive ADC -> -log10(0.1) = 1.0
            (401.0f, 0, 100_000),      // zero sample ADC -> MUST be NaN, NOT 0.0
            (402.0f, -50, 100_000),    // negative sample ADC -> MUST be NaN, NOT 0.0
            (403.0f, 10_000, 0),       // zero reference ADC -> MUST be NaN, NOT 0.0
            (404.0f, 10_000, -10));    // negative reference ADC -> MUST be NaN, NOT 0.0

        var decoded = InstrumentAcquisitionPortAdapter.DecodeRawPhoenixPoints(payload, expectedPointCount: 5);

        Assert.Equal(5, decoded.Count);
        Assert.Equal(400.0, decoded[0].WavelengthNm, precision: 4);
        Assert.Equal(1.0, decoded[0].SignalValue, precision: 6);

        Assert.True(double.IsNaN(decoded[1].SignalValue), "Zero sample ADC must yield NaN, not fabricated 0.0.");
        Assert.True(double.IsNaN(decoded[2].SignalValue), "Negative sample ADC must yield NaN, not fabricated 0.0.");
        Assert.True(double.IsNaN(decoded[3].SignalValue), "Zero reference ADC must yield NaN, not fabricated 0.0.");
        Assert.True(double.IsNaN(decoded[4].SignalValue), "Negative reference ADC must yield NaN, not fabricated 0.0.");
    }
}
