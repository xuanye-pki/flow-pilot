using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Server.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Tests.ServerIntegration;

public sealed class PhoenixSpectrumQuantityConverterTests
{
    [Theory]
    [InlineData(100_000, 100_000, 0.0)]
    [InlineData(10_000, 100_000, 1.0)]
    [InlineData(50_000, 100_000, 0.3010299956639812)]
    [InlineData(1_000, 100_000, 2.0)]
    public void AbsorbanceConvertsValidAdcPairsAccurately(int sampleAdc, int referenceAdc, double expectedAbsorbance)
    {
        var actual = PhoenixSpectrumQuantityConverter.ConvertAdcPair(sampleAdc, referenceAdc, "Absorbance");
        Assert.Equal(expectedAbsorbance, actual, precision: 12);
    }

    [Theory]
    [InlineData(0, 100_000)]
    [InlineData(-1, 100_000)]
    [InlineData(10_000, 0)]
    [InlineData(10_000, -10)]
    public void AbsorbanceReturnsNaNForNonPositiveSampleOrReferenceAdc(int sampleAdc, int referenceAdc)
    {
        var actual = PhoenixSpectrumQuantityConverter.ConvertAdcPair(sampleAdc, referenceAdc, "Absorbance");
        Assert.True(double.IsNaN(actual));
    }

    [Theory]
    [InlineData(100_000, 100_000, 100.0)]
    [InlineData(50_000, 100_000, 50.0)]
    [InlineData(10_000, 100_000, 10.0)]
    [InlineData(0, 100_000, 0.0)]
    [InlineData(125_000, 100_000, 125.0)]
    public void PercentTransmittanceConvertsValidAdcPairsIncludingZeroSampleAdc(
        int sampleAdc,
        int referenceAdc,
        double expectedPercentT)
    {
        var actual = PhoenixSpectrumQuantityConverter.ConvertAdcPair(sampleAdc, referenceAdc, "PercentTransmittance");
        Assert.Equal(expectedPercentT, actual, precision: 12);
    }

    [Theory]
    [InlineData(-1, 100_000)]
    [InlineData(-500, 100_000)]
    [InlineData(10_000, 0)]
    [InlineData(10_000, -10)]
    public void PercentTransmittanceReturnsNaNForNegativeSampleOrNonPositiveReferenceAdc(
        int sampleAdc,
        int referenceAdc)
    {
        var actual = PhoenixSpectrumQuantityConverter.ConvertAdcPair(sampleAdc, referenceAdc, "PercentTransmittance");
        Assert.True(double.IsNaN(actual));
    }

    [Fact]
    public void UnknownMeasurementModeThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            PhoenixSpectrumQuantityConverter.ConvertAdcPair(50_000, 100_000, "PercentReflectance"));
    }

    [Fact]
    public async Task FetchSpoolChunksAsyncDecodesPercentTransmittanceUsingModeParameter()
    {
        var payload = EncodeRawPoints(
            (420.1f, 50_000, 100_000),
            (499.0f, 0, 100_000),
            (498.0f, 10_000, 0));
        var digest = Convert.ToHexStringLower(SHA256.HashData(payload));
        var opId = Guid.NewGuid();

        var gateway = new SingleChunkGateway(new DeviceSpoolBatchResult(
            opId.ToString("D"),
            "primary",
            [new DeviceSpoolChunk(opId.ToString("D"), "primary", 0, 0, 3, payload, digest, true)],
            HasMore: false,
            TotalUnackedRemaining: 1));

        var adapter = new InstrumentAcquisitionPortAdapter(new StubRuntimeService(), gateway);
        var batch = await adapter.FetchSpoolChunksAsync(
            opId,
            "primary",
            0,
            measurementMode: "PercentTransmittance");

        Assert.True(batch.Reachable);
        var chunk = Assert.Single(batch.Chunks);
        Assert.Equal(3, chunk.Points.Count);
        Assert.Equal(420.1000061035156, chunk.Points[0].WavelengthNm);
        Assert.Equal(50.0, chunk.Points[0].SignalValue, precision: 6);
        Assert.Equal(0.0, chunk.Points[1].SignalValue, precision: 6);
        Assert.True(double.IsNaN(chunk.Points[2].SignalValue));
    }

    [Fact]
    public async Task ScientificDataAcquisitionPortAdapterSealsAndReadsBackPercentTransmittanceSpArtifact()
    {
        var services = new ServiceCollection();
        services.AddScientificDataModule();
        await using var sp = services.BuildServiceProvider();
        var codec = sp.GetRequiredService<ISpSpectrumCodec>();

        var fakeStorage = new InMemorySpStorage(codec);
        var adapter = new ScientificDataAcquisitionPortAdapter(fakeStorage, new ReadyFilePublisher());

        var acqId = Guid.NewGuid();
        var opId = Guid.NewGuid();
        var snapshot = new PassiveScanMethodSnapshot(
            StartWavelengthNm: 420.2,
            EndWavelengthNm: 420,
            IntervalNm: 0.1,
            ScanSpeedCode: 5,
            ExpectedPointCount: 3,
            ActionType: "PassiveScan",
            ActionVersion: 1,
            SemanticDigest: "digest-pct-t",
            SourceKind: "PublishedMethod",
            MethodId: Guid.NewGuid(),
            MethodCode: "M-072",
            MethodName: "透射率方法",
            MethodRevisionId: Guid.NewGuid(),
            MethodRevisionNumber: 1,
            ScanSpeedNmPerMin: 480,
            MeasurementMode: "PercentTransmittance",
            ResultUnit: "%T",
            SlitBandwidthNm: 2.0,
            SlitPositionIndex: 2,
            UvLampEnabled: false,
            VisibleLampEnabled: true,
            LampSwitchWavelengthNm: null,
            EffectiveLampSwitchWavelengthNm: null);

        await adapter.StageChunkAsync(new StageChunkCommand(
            opId,
            opId,
            "primary",
            ChunkIndex: 0,
            StartIndex: 0,
            Points:
            [
                new SpectrumPointDto((double)420.2f, 50.0),
                new SpectrumPointDto((double)420.1f, 25.0),
                new SpectrumPointDto(420, 12.5),
            ]));

        var published = await adapter.SealAndPublishAsync(new PublishArtifactCommand(
            CommitOperationId: opId,
            AcquisitionId: acqId,
            OperationId: opId,
            InstrumentId: "inst-phoenix-1",
            StreamId: "primary",
            IsPartial: false,
            SampleLabel: "PctT-Unit-Sample",
            MethodSnapshot: snapshot,
            AcquiredAtUtc: DateTimeOffset.UtcNow));

        Assert.True(published.Committed);
        Assert.NotNull(published.ArtifactId);

        var decodedSp = codec.Decode(fakeStorage.LastEncodedBytes!);
        Assert.Equal(SpAcquisitionMetadata.PhoenixBinary32WavelengthEncoding, decodedSp.AcquisitionMetadata!.WavelengthEncoding);
        Assert.Equal(420.1000061035156, decodedSp.DSets[SpDSetNames.Spectrum].X.Values[1]);
        Assert.Equal("Transmittance", decodedSp.DSets[SpDSetNames.Spectrum].Y.Name);
        Assert.Equal(SpUnitType.PercentTransmittance, decodedSp.DSets[SpDSetNames.Spectrum].Y.UnitType);
        Assert.Equal([50.0, 25.0, 12.5], decodedSp.DSets[SpDSetNames.Spectrum].Y.Values.ToArray());

        var readBack = await adapter.ReadArtifactSpectrumAsync(published.ArtifactId!.Value);
        Assert.NotNull(readBack);
        Assert.Equal("nm", readBack.XUnit);
        Assert.Equal("%T", readBack.YUnit);
        Assert.Equal(3, readBack.Points.Count);
        Assert.Equal(50.0, readBack.Points[0].SignalValue, precision: 6);
    }

    [Fact]
    public async Task DispatchScanAsyncThrowsExplicitlyWhenOpticalSetupFieldsAreIncomplete()
    {
        var gateway = new CapturingDispatchGateway();
        var adapter = new InstrumentAcquisitionPortAdapter(new StubRuntimeService(), gateway);

        var incompleteCommand = new DispatchInstrumentScanCommand(
            OperationId: Guid.NewGuid(),
            DeviceCommandId: Guid.NewGuid(),
            ActionType: "PassiveScan",
            ActionVersion: 1,
            SemanticDigest: "digest-incomplete",
            StartWavelengthNm: 600,
            EndWavelengthNm: 400,
            IntervalNm: 1,
            ScanSpeedCode: 7,
            SlitPositionIndex: 2,
            SlitBandwidthNm: null,
            UvLampEnabled: null,
            VisibleLampEnabled: null,
            LampSwitchWavelengthNm: null,
            MeasurementMode: null);

        await Assert.ThrowsAsync<ArgumentException>(() => adapter.DispatchScanAsync(incompleteCommand));
        Assert.Equal(0, gateway.DispatchCallCount);

        var dualLampMissingSwitch = incompleteCommand with
        {
            SlitBandwidthNm = 2.0,
            UvLampEnabled = true,
            VisibleLampEnabled = true,
            LampSwitchWavelengthNm = null,
            MeasurementMode = "Absorbance",
        };
        await Assert.ThrowsAsync<ArgumentException>(() => adapter.DispatchScanAsync(dualLampMissingSwitch));
        Assert.Equal(0, gateway.DispatchCallCount);
    }

    [Fact]
    public async Task ReadArtifactSpectrumAsyncDoesNotSilentlyCoerceCorruptOrUnknownSnapshotToAbsorbance()
    {
        var adapterWithCorruptJson = new ScientificDataAcquisitionPortAdapter(
            new EmptyDSetStorage(methodSnapshotJson: "{not-valid-json"),
            new ReadyFilePublisher());
        await Assert.ThrowsAnyAsync<Exception>(() => adapterWithCorruptJson.ReadArtifactSpectrumAsync(Guid.NewGuid()));

        var unknownModeSnapshotJson = System.Text.Json.JsonSerializer.Serialize(new PassiveScanMethodSnapshot(
            StartWavelengthNm: 600,
            EndWavelengthNm: 400,
            IntervalNm: 1,
            ScanSpeedCode: 7,
            ExpectedPointCount: 201,
            ActionType: "PassiveScan",
            ActionVersion: 1,
            SemanticDigest: "digest",
            SourceKind: "PublishedMethod",
            MeasurementMode: "PercentReflectance",
            ResultUnit: ""));
        var adapterWithUnknownMode = new ScientificDataAcquisitionPortAdapter(
            new EmptyDSetStorage(methodSnapshotJson: unknownModeSnapshotJson),
            new ReadyFilePublisher());
        await Assert.ThrowsAnyAsync<Exception>(() => adapterWithUnknownMode.ReadArtifactSpectrumAsync(Guid.NewGuid()));
    }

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

    private sealed class ReadyFilePublisher : IDurableFilePublisher
    {
        public DurablePublishCapabilities Capabilities { get; } = new(true, true, false, "test");
        public ValueTask EnsureDirectoryDurableAsync(string directoryPath, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask EnsureFileCreatedDurableAsync(string filePath, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask WriteAtOffsetDurableAsync(string filePath, long byteOffset, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask<DurablePublishOutcome> PublishNoReplaceAsync(string tempFilePath, string finalFilePath, CancellationToken cancellationToken = default) => ValueTask.FromResult(DurablePublishOutcome.Published);
        public ValueTask SyncDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class InMemorySpStorage(ISpSpectrumCodec codec) : IManagedSpectrumStorage
    {
        private readonly List<SpectrumChunkPoint> _staged = [];
        private ArtifactRecord? _artifact;
        public byte[]? LastEncodedBytes { get; private set; }

        public Task<CommitOperationSnapshot> EnsureCommitOperationAsync(BeginCommitOperationRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new CommitOperationSnapshot(request.CommitOperationId, request.OperationId, "2026/12", CommitOperationState.Staging, null, null, "stub", 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

        public Task<ChunkReceiveResult> ReceiveChunkAsync(ReceiveSpectrumChunkRequest request, CancellationToken cancellationToken = default)
        {
            _staged.AddRange(request.Points);
            return Task.FromResult(new ChunkReceiveResult(
                ChunkReceiveStatus.Accepted,
                new DurableChunkAck(request.CommitOperationId, request.StreamId, request.ChunkIndex, request.StartIndex, request.Points.Count, "sha", 0, 0, ChunkAckLevel.StagingDurable)));
        }

        public Task<SealAndPublishResult> SealAndPublishAsync(SealAndPublishRequest request, CancellationToken cancellationToken = default)
        {
            var doc = new SpSpectrumDocument
            {
                Id = request.Metadata.SpectrumId,
                Alias = request.Metadata.Alias,
                Technique = request.Metadata.Technique,
                IsCopyrighted = request.Metadata.IsCopyrighted,
                SavePermission = request.Metadata.SavePermission,
                IncludeEsChecksum = request.Metadata.IncludeEsChecksum,
                AcquisitionMetadata = request.Metadata.AcquisitionMetadata,
                DSets = new Dictionary<string, SpDSet2D>
                {
                    [SpDSetNames.Spectrum] = new SpDSet2D(
                        new SpDimensionData(request.Metadata.XDimensionName, request.Metadata.XUnitType, _staged.Select(p => p.WavelengthNm).ToImmutableArray()),
                        new SpDimensionData(request.Metadata.YDimensionName, request.Metadata.YUnitType, _staged.Select(p => p.SignalValue).ToImmutableArray())),
                },
            };
            LastEncodedBytes = codec.Encode(doc);
            var artifactId = Guid.NewGuid();
            _artifact = new ArtifactRecord(
                artifactId,
                request.CommitOperationId,
                ManagedStorageOptions.DefaultArtifactFormatId,
                "stub.sp",
                Convert.ToHexStringLower(SHA256.HashData(LastEncodedBytes)),
                LastEncodedBytes.LongLength,
                request.IsPartial,
                _staged.Count,
                DateTimeOffset.UtcNow);
            return Task.FromResult(new SealAndPublishResult(SealAndPublishStatus.Committed, new ArtifactCommitReceipt(_artifact, 2, false)));
        }

        public Task<CommitOperationSnapshot?> GetCommitOperationAsync(Guid commitOperationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArtifactRecord?> GetArtifactByCommitOperationAsync(Guid commitOperationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArtifactRecord?> GetArtifactAsync(Guid artifactId, CancellationToken cancellationToken = default)
            => Task.FromResult(_artifact?.ArtifactId == artifactId ? _artifact : null);
        public Task<SpSpectrumDocument> ReadArtifactSpectrumAsync(Guid artifactId, SpDecodeOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(codec.Decode(LastEncodedBytes!));
        public Task<(ArtifactRecord Artifact, byte[] Content)?> ReadArtifactBytesAsync(Guid artifactId, CancellationToken cancellationToken = default)
            => Task.FromResult(_artifact?.ArtifactId == artifactId && LastEncodedBytes is not null ? (_artifact, LastEncodedBytes) : ((ArtifactRecord, byte[])?)null);
        public Task<IReadOnlyList<SpectrumChunkPoint>> ReadStagedSpectrumPointsAsync(Guid commitOperationId, string streamId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<SpectrumChunkPoint>>(_staged);
        public Task<CloseFailedResult> CloseFailedAsync(CloseFailedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ReconciliationSummary> ReconcilePendingOperationsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StagingCleanupResult> CleanupStagingAsync(StagingCleanupRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class SingleChunkGateway(DeviceSpoolBatchResult batch) : IDeviceHostGateway
    {
        public DeviceHostSessionSnapshot GetSessionSnapshot() => throw new NotSupportedException();
        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchAutoZeroAsync(AutoZeroCommandRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, CancellationToken cancellationToken = default)
            => Task.FromResult(batch);
        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void MarkReconciliationRequired(string reason) => throw new NotSupportedException();
        public Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(string? reason = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class CapturingDispatchGateway : IDeviceHostGateway
    {
        public int DispatchCallCount { get; private set; }
        public PassiveScanCommandRequest? LastRequest { get; private set; }
        public DeviceHostSessionSnapshot GetSessionSnapshot() => throw new NotSupportedException();
        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default)
        {
            DispatchCallCount++;
            LastRequest = request;
            return Task.FromResult(new DeviceCommandDispatchResult(
                request.OperationId,
                request.DeviceCommandId,
                DeviceCommandStatus.Accepted,
                HostGeneration: 1,
                ConnectionGeneration: 1,
                ExecutionState: DeviceOperationState.InFlight,
                ObservedPoints: 0,
                Detail: "ok"));
        }
        public Task<DeviceCommandDispatchResult> DispatchAutoZeroAsync(AutoZeroCommandRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void MarkReconciliationRequired(string reason) => throw new NotSupportedException();
        public Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(string? reason = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class EmptyDSetStorage(string? methodSnapshotJson) : IManagedSpectrumStorage
    {
        public Task<ArtifactRecord?> GetArtifactAsync(Guid artifactId, CancellationToken cancellationToken = default)
            => Task.FromResult<ArtifactRecord?>(new ArtifactRecord(
                artifactId,
                Guid.NewGuid(),
                ManagedStorageOptions.DefaultArtifactFormatId,
                "empty.sp",
                "sha",
                128,
                true,
                0,
                DateTimeOffset.UtcNow));

        public Task<SpSpectrumDocument> ReadArtifactSpectrumAsync(Guid artifactId, SpDecodeOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new SpSpectrumDocument
            {
                Id = artifactId.ToString("D"),
                Alias = "empty",
                Technique = SpTechnique.UV,
                AcquisitionMetadata = new SpAcquisitionMetadata
                {
                    MethodSnapshotJson = methodSnapshotJson,
                },
                DSets = new Dictionary<string, SpDSet2D>(),
            });

        public Task<CommitOperationSnapshot> EnsureCommitOperationAsync(BeginCommitOperationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ChunkReceiveResult> ReceiveChunkAsync(ReceiveSpectrumChunkRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SealAndPublishResult> SealAndPublishAsync(SealAndPublishRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CommitOperationSnapshot?> GetCommitOperationAsync(Guid commitOperationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArtifactRecord?> GetArtifactByCommitOperationAsync(Guid commitOperationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<(ArtifactRecord Artifact, byte[] Content)?> ReadArtifactBytesAsync(Guid artifactId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SpectrumChunkPoint>> ReadStagedSpectrumPointsAsync(Guid commitOperationId, string streamId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CloseFailedResult> CloseFailedAsync(CloseFailedRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ReconciliationSummary> ReconcilePendingOperationsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StagingCleanupResult> CleanupStagingAsync(StagingCleanupRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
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
}
