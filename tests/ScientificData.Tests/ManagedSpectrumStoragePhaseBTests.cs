using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Tests.ScientificData;

[Collection("ScientificDataPostgres")]
[Trait("RequiresPostgres", "true")]
public sealed class ManagedSpectrumStoragePhaseBTests
{
    [Fact]
    public async Task PhaseAToPhaseBPublishesImmutableSpArtifactWithLosslessDiscreteWavelengthsAndFrozenCrossMonthPath()
    {
        var endOfNov = new DateTimeOffset(2026, 11, 30, 23, 59, 55, TimeSpan.Zero);
        using var host = await ManagedStorageTestHost.TryCreateAsync(endOfNov);
        if (host is null)
        {
            return;
        }

        using var sp = host.BuildServiceProvider();
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        // Real Lambda 35 Peak discrete grating wavelength deviations (±0.012 nm) must be preserved verbatim.
        SpectrumChunkPoint[] chunk0 =
        [
            new(200.01171875, 0.123456),
            new(200.98828125, 0.234567),
            new(202.00390625, 0.345678),
        ];
        SpectrumChunkPoint[] chunk1 =
        [
            new(202.99609375, 0.456789),
            new(204.01171875, 0.567890),
        ];

        var r0 = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitId, opId, "primary", 0, 0, chunk0));
        var r1 = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitId, opId, "primary", 1, 3, chunk1));
        Assert.Equal(ChunkReceiveStatus.Accepted, r0.Status);
        Assert.Equal(ChunkReceiveStatus.Accepted, r1.Status);

        // Advance clock across month boundary BEFORE Seal & Publish.
        host.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 1, 0, 5, 0, TimeSpan.Zero));

        var sealReq = new SealAndPublishRequest(
            commitId,
            "primary",
            IsPartial: false,
            Metadata: new SealSpectrumMetadata
            {
                SpectrumId = "spec-001",
                Alias = "Wine Sample A",
                AcquisitionMetadata = new SpAcquisitionMetadata
                {
                    IsPartial = false,
                    ReceivedPointCount = 5,
                    ExpectedPointCount = 5,
                    InstrumentId = "inst-lambda35",
                    InstrumentModel = "GA",
                    InstrumentSerialNumber = "SN-001",
                    FirmwareVersion = "0.4.5.18",
                    OperationId = opId.ToString("D"),
                },
            },
            ExpectedChunkCount: 2,
            ExpectedPointCount: 5);

        var publishResult = await storage.SealAndPublishAsync(sealReq);
        Assert.Equal(SealAndPublishStatus.Committed, publishResult.Status);
        Assert.NotNull(publishResult.Receipt);
        Assert.False(publishResult.Receipt!.IsIdempotentReplay);

        var artifact = publishResult.Receipt.Artifact;
        Assert.StartsWith("artifacts/2026/11/", artifact.RelativePath, StringComparison.Ordinal);
        Assert.EndsWith($"{artifact.ArtifactId:D}.sp", artifact.RelativePath, StringComparison.Ordinal);
        Assert.Equal(5, artifact.PointCount);
        Assert.False(artifact.IsPartial);

        // Verify physical layout: final .sp exists in frozen 2026/11 partition and no .tmp remains.
        var finalPath = Path.Combine(host.StorageRoot, artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var tmpPath = Path.Combine(
            host.StorageRoot,
            "artifacts",
            "2026",
            "11",
            $".{artifact.ArtifactId:D}.{commitId:D}.sp.tmp");
        Assert.True(File.Exists(finalPath));
        Assert.False(File.Exists(tmpPath));

        // Verify ReadArtifactSpectrumAsync checks SHA-256 and decodes exact discrete wavelengths.
        var decoded = await storage.ReadArtifactSpectrumAsync(artifact.ArtifactId);
        var spectrum = decoded.DSets[SpDSetNames.Spectrum];
        double[] expectedX = [200.01171875, 200.98828125, 202.00390625, 202.99609375, 204.01171875];
        double[] expectedY = [0.123456, 0.234567, 0.345678, 0.456789, 0.567890];
        Assert.Equal(expectedX, spectrum.X.Values.ToArray());
        Assert.Equal(expectedY, spectrum.Y.Values.ToArray());

        // Replay SealAndPublishAsync returns original receipt idempotently.
        var replay = await storage.SealAndPublishAsync(sealReq);
        Assert.Equal(SealAndPublishStatus.IdempotentReplay, replay.Status);
        Assert.NotNull(replay.Receipt);
        Assert.True(replay.Receipt!.IsIdempotentReplay);
        Assert.Equal(artifact.ArtifactId, replay.Receipt.Artifact.ArtifactId);
        Assert.Equal(artifact.ContentSha256, replay.Receipt.Artifact.ContentSha256);
    }

    [Fact]
    public async Task DiskFullOrWriteFailureReturnsNoFalseAckAndPreservesCommittedHistory()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        // First commit chunk 0 cleanly, then inject ENOSPC on chunk 1 write via Seam A IDurableFilePublisher.
        using var baselineSp = host.BuildServiceProvider();
        var realPublisher = baselineSp.GetRequiredService<IDurableFilePublisher>();
        var failingPublisher = new FaultInjectingDurableFilePublisher(realPublisher);

        using var sp = host.BuildServiceProvider(publisher: failingPublisher);
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();
        SpectrumChunkPoint[] chunk0 = [new(200.0, 0.10), new(201.0, 0.20)];
        SpectrumChunkPoint[] chunk1 = [new(202.0, 0.30), new(203.0, 0.40)];

        var r0 = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitId, opId, "primary", 0, 0, chunk0));
        Assert.Equal(ChunkReceiveStatus.Accepted, r0.Status);

        // Simulate disk full (ENOSPC) on next WriteAtOffsetDurableAsync.
        failingPublisher.FailNextWriteWithDiskFull = true;

        var ioEx = await Assert.ThrowsAsync<IOException>(() =>
            storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitId, opId, "primary", 1, 2, chunk1)));
        Assert.Contains("No space left on device", ioEx.Message, StringComparison.OrdinalIgnoreCase);

        // Chunk 0 must still replay idempotently untouched; chunk 1 was NOT falsely committed in DB.
        var r0Replay = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitId, opId, "primary", 0, 0, chunk0));
        Assert.Equal(ChunkReceiveStatus.IdempotentReplay, r0Replay.Status);
        Assert.Equal(r0.Ack, r0Replay.Ack);

        // After disk space is freed, chunk 1 succeeds and publishes cleanly.
        failingPublisher.FailNextWriteWithDiskFull = false;
        var r1Retry = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitId, opId, "primary", 1, 2, chunk1));
        Assert.Equal(ChunkReceiveStatus.Accepted, r1Retry.Status);

        var published = await storage.SealAndPublishAsync(new SealAndPublishRequest(
            commitId,
            "primary",
            IsPartial: false,
            Metadata: new SealSpectrumMetadata { SpectrumId = "spec-diskfull-recovery" }));
        Assert.Equal(SealAndPublishStatus.Committed, published.Status);
        Assert.Equal(4, published.Receipt!.Artifact.PointCount);
    }

    private sealed class FaultInjectingDurableFilePublisher : IDurableFilePublisher
    {
        private readonly IDurableFilePublisher _inner;

        public FaultInjectingDurableFilePublisher(IDurableFilePublisher inner) => _inner = inner;

        public bool FailNextWriteWithDiskFull { get; set; }

        public DurablePublishCapabilities Capabilities => _inner.Capabilities;

        public ValueTask EnsureDirectoryDurableAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _inner.EnsureDirectoryDurableAsync(directoryPath, cancellationToken);

        public ValueTask EnsureFileCreatedDurableAsync(string filePath, CancellationToken cancellationToken = default) =>
            _inner.EnsureFileCreatedDurableAsync(filePath, cancellationToken);

        public ValueTask WriteAtOffsetDurableAsync(
            string filePath,
            long byteOffset,
            ReadOnlyMemory<byte> payload,
            CancellationToken cancellationToken = default)
        {
            if (FailNextWriteWithDiskFull)
            {
                throw new IOException("No space left on device (simulated ENOSPC).");
            }

            return _inner.WriteAtOffsetDurableAsync(filePath, byteOffset, payload, cancellationToken);
        }

        public ValueTask<DurablePublishOutcome> PublishNoReplaceAsync(
            string tempFilePath,
            string finalFilePath,
            CancellationToken cancellationToken = default) =>
            _inner.PublishNoReplaceAsync(tempFilePath, finalFilePath, cancellationToken);

        public ValueTask SyncDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            _inner.SyncDirectoryAsync(directoryPath, cancellationToken);
    }
}
