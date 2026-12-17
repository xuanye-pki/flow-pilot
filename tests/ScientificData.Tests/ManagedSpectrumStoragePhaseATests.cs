using FlowPilot.Modules.ScientificData.Contracts.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Tests.ScientificData;

[Collection("ScientificDataPostgres")]
[Trait("RequiresPostgres", "true")]
public sealed class ManagedSpectrumStoragePhaseATests
{
    [Fact]
    public async Task DuplicateChunkSameKeySameContentReturnsOriginalDurableAckIdempotently()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        using var sp = host.BuildServiceProvider();
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();
        SpectrumChunkPoint[] chunk0 =
        [
            new(200.012, 0.105),
            new(201.000, 0.210),
            new(201.988, 0.315),
        ];

        var first = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 0, StartIndex: 0, Points: chunk0));

        Assert.Equal(ChunkReceiveStatus.Accepted, first.Status);
        Assert.NotNull(first.Ack);
        Assert.Equal(ChunkAckLevel.StagingDurable, first.Ack!.AckLevel);
        Assert.Equal(0, first.Ack.ChunkIndex);
        Assert.Equal(0, first.Ack.StartIndex);
        Assert.Equal(3, first.Ack.PointCount);
        Assert.Equal(0, first.Ack.ByteOffset);
        Assert.Equal(3 * 16, first.Ack.ByteLength);

        var replay = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 0, StartIndex: 0, Points: chunk0));

        Assert.Equal(ChunkReceiveStatus.IdempotentReplay, replay.Status);
        Assert.Equal(first.Ack, replay.Ack);
    }

    [Fact]
    public async Task DuplicateChunkSameKeyDifferentContentQuarantinesConflictWithoutAck()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        using var sp = host.BuildServiceProvider();
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();
        SpectrumChunkPoint[] original = [new(200.0, 0.10), new(201.0, 0.20)];
        SpectrumChunkPoint[] mutated = [new(200.0, 0.10), new(201.0, 0.99)];

        var first = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 0, StartIndex: 0, Points: original));
        Assert.Equal(ChunkReceiveStatus.Accepted, first.Status);

        var conflict = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 0, StartIndex: 0, Points: mutated));

        Assert.Equal(ChunkReceiveStatus.ConflictQuarantined, conflict.Status);
        Assert.Null(conflict.Ack);

        // Original chunk bytes in chunks.bin remain intact and untouched.
        var chunksBinPath = Path.Combine(host.StorageRoot, "staging", commitId.ToString("D"), "chunks.bin");
        Assert.True(File.Exists(chunksBinPath));
        Assert.Equal(2 * 16, new FileInfo(chunksBinPath).Length);
    }

    [Fact]
    public async Task OutOfOrderAndConcurrentWritesNeverOverwriteCommittedChunkBytes()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        using var sp = host.BuildServiceProvider();
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        // Out-of-order chunk 1 before chunk 0 must be rejected without ACK.
        var rejected = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 1, StartIndex: 2, Points: [new(202.0, 0.30)]));
        Assert.Equal(ChunkReceiveStatus.RejectedContinuityViolation, rejected.Status);
        Assert.Null(rejected.Ack);

        // Accept chunk 0, then fire concurrent chunk 1 (valid) and chunk 2 (out-of-order) + duplicate chunk 0.
        var ack0 = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 0, StartIndex: 0, Points: [new(200.0, 0.10), new(201.0, 0.20)]));
        Assert.Equal(ChunkReceiveStatus.Accepted, ack0.Status);

        var t1 = storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 1, StartIndex: 2, Points: [new(202.0, 0.30), new(203.0, 0.40)]));
        var t2 = storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 1, StartIndex: 2, Points: [new(202.0, 0.30), new(203.0, 0.40)]));
        var t3 = storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 5, StartIndex: 10, Points: [new(210.0, 0.90)]));

        var results = await Task.WhenAll(t1, t2, t3);
        Assert.Contains(results, r => r.Status == ChunkReceiveStatus.Accepted && r.Ack?.ChunkIndex == 1);
        Assert.Contains(results, r => r.Status == ChunkReceiveStatus.IdempotentReplay && r.Ack?.ChunkIndex == 1);
        Assert.Contains(results, r => r.Status == ChunkReceiveStatus.RejectedContinuityViolation && r.Ack is null);

        var ack1 = results.First(r => r.Ack?.ChunkIndex == 1).Ack!;
        Assert.Equal(ack0.Ack!.ByteOffset + ack0.Ack.ByteLength, ack1.ByteOffset);
    }

    [Fact]
    public async Task FrozenDatePartitionDoesNotChangeAcrossMonthBoundaryRetries()
    {
        var endOfNov = new DateTimeOffset(2026, 11, 30, 23, 59, 50, TimeSpan.Zero);
        using var host = await ManagedStorageTestHost.TryCreateAsync(endOfNov);
        if (host is null)
        {
            return;
        }

        using var sp = host.BuildServiceProvider();
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();
        var created = await storage.EnsureCommitOperationAsync(new BeginCommitOperationRequest(commitId, opId));
        Assert.Equal("2026/11", created.ArtifactDatePartition);

        // Advance clock across month boundary into December.
        host.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 1, 0, 0, 10, TimeSpan.Zero));

        var retried = await storage.EnsureCommitOperationAsync(new BeginCommitOperationRequest(commitId, opId));
        Assert.Equal("2026/11", retried.ArtifactDatePartition);
        Assert.Equal(created.StagingRelativePath, retried.StagingRelativePath);
    }
}
