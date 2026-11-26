using FlowPilot.Modules.ScientificData.Contracts.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Tests.ScientificData;

[Collection("ScientificDataPostgres")]
public sealed class ManagedSpectrumStoragePhaseCTests
{
    [Fact]
    public async Task CleanupRefusesBeforeGateClosedOrWhileRawDataRetentionObligationRemains()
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
        await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", 0, 0, [new(200.0, 0.10), new(201.0, 0.20)]));

        var stagingFile = Path.Combine(host.StorageRoot, "staging", commitId.ToString("D"), "chunks.bin");
        Assert.True(File.Exists(stagingFile));

        // 1. Even with RetentionObligationSatisfied=true, Staging state blocks cleanup.
        var blockedByState = await storage.CleanupStagingAsync(new StagingCleanupRequest(
            commitId,
            new RawDataRetentionDecision(RetentionObligationSatisfied: true, Reason: "premature")));
        Assert.Equal(StagingCleanupStatus.BlockedByOperationState, blockedByState.Status);
        Assert.True(File.Exists(stagingFile));

        // 2. Commit via Phase B.
        var published = await storage.SealAndPublishAsync(new SealAndPublishRequest(
            commitId, "primary", IsPartial: false, new SealSpectrumMetadata { SpectrumId = "spec-c1" }));
        Assert.Equal(SealAndPublishStatus.Committed, published.Status);
        var artifact = published.Receipt!.Artifact;
        var finalPath = Path.Combine(host.StorageRoot, artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar));

        // 3. RetentionObligationSatisfied=false blocks cleanup even after Committed.
        var blockedByRetention = await storage.CleanupStagingAsync(new StagingCleanupRequest(
            commitId,
            new RawDataRetentionDecision(RetentionObligationSatisfied: false, Reason: "downstream not settled")));
        Assert.Equal(StagingCleanupStatus.BlockedByRetentionObligation, blockedByRetention.Status);
        Assert.True(File.Exists(stagingFile));

        // 4. CloseFailed on Committed operation is rejected by CAS/Fence.
        var closeAfterCommit = await storage.CloseFailedAsync(new CloseFailedRequest(commitId, Reason: "late abort"));
        Assert.Equal(CloseFailedStatus.RejectedAlreadyCommitted, closeAfterCommit.Status);

        // 5. Once Committed AND RetentionObligationSatisfied=true, staging is cleaned while final .sp stays intact.
        var cleaned = await storage.CleanupStagingAsync(new StagingCleanupRequest(
            commitId,
            new RawDataRetentionDecision(RetentionObligationSatisfied: true, Reason: "settled")));
        Assert.Equal(StagingCleanupStatus.Cleaned, cleaned.Status);
        Assert.False(File.Exists(stagingFile));
        Assert.True(File.Exists(finalPath));
    }

    [Fact]
    public async Task CloseFailedAllowsStagingCleanupAndRejectsLatePublish()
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
        await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", 0, 0, [new(200.0, 0.10)]));

        var stagingFile = Path.Combine(host.StorageRoot, "staging", commitId.ToString("D"), "chunks.bin");
        Assert.True(File.Exists(stagingFile));

        var closed = await storage.CloseFailedAsync(new CloseFailedRequest(commitId, Reason: "aborted"));
        Assert.Equal(CloseFailedStatus.ClosedFailed, closed.Status);
        Assert.Equal(CommitOperationState.ClosedFailed, closed.Operation!.State);

        // Late publish is rejected.
        var latePublish = await storage.SealAndPublishAsync(new SealAndPublishRequest(
            commitId, "primary", IsPartial: true, new SealSpectrumMetadata { SpectrumId = "spec-late" }));
        Assert.Equal(SealAndPublishStatus.RejectedClosedFailed, latePublish.Status);
        Assert.Null(latePublish.Receipt);

        // Cleanup succeeds after ClosedFailed + retention confirmed.
        var cleaned = await storage.CleanupStagingAsync(new StagingCleanupRequest(
            commitId,
            new RawDataRetentionDecision(RetentionObligationSatisfied: true, Reason: "failed op closed")));
        Assert.Equal(StagingCleanupStatus.Cleaned, cleaned.Status);
        Assert.False(File.Exists(stagingFile));
    }

    [Fact]
    public async Task PublishedFileWithUnknownDbCommitEntersReconciliationAndIsNeverDeletedAsOrphan()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        // Inject crash right after renameat2 and before PostgreSQL commit (Crash Window 4).
        var crashAfterRename = new CrashAtRenameObserver();
        using (var sp1 = host.BuildServiceProvider(observer: crashAfterRename))
        {
            var storage1 = sp1.GetRequiredService<IManagedSpectrumStorage>();
            await storage1.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
                commitId, opId, "primary", 0, 0, [new(200.012, 0.11), new(201.000, 0.22)]));

            await Assert.ThrowsAsync<SimulatedCrashException>(() =>
                storage1.SealAndPublishAsync(new SealAndPublishRequest(
                    commitId, "primary", IsPartial: false, new SealSpectrumMetadata { SpectrumId = "spec-orphan-guard" })));
        }

        Assert.NotNull(crashAfterRename.ObservedFinalPath);
        Assert.True(File.Exists(crashAfterRename.ObservedFinalPath!));

        // Fresh instance after restart:
        using var sp2 = host.BuildServiceProvider();
        var storage2 = sp2.GetRequiredService<IManagedSpectrumStorage>();

        // 1. CloseFailed MUST NOT close or delete the published .sp file!
        var closeAttempt = await storage2.CloseFailedAsync(new CloseFailedRequest(commitId, Reason: "cleanup sweep"));
        Assert.Equal(CloseFailedStatus.RequiresReconciliationPublishedFileExists, closeAttempt.Status);
        Assert.True(File.Exists(crashAfterRename.ObservedFinalPath!));

        // 2. Also drop an unknown .sp file in artifacts/2026/11 to prove orphan sweep never deletes unknown .sp files.
        var unknownSpPath = Path.Combine(host.StorageRoot, "artifacts", "2026", "11", $"{Guid.NewGuid():D}.sp");
        await File.WriteAllBytesAsync(unknownSpPath, [0x01, 0x02, 0x03]);

        // 3. ReconcilePendingOperationsAsync commits the published file using original CommitOperationId & ArtifactId.
        var summary = await storage2.ReconcilePendingOperationsAsync();
        Assert.Contains(summary.Entries, e => e.CommitOperationId == commitId && e.Outcome == "ReconciledCommitted");
        Assert.Contains(summary.UncommittedPublishedFiles, p => p.EndsWith(Path.GetFileName(unknownSpPath), StringComparison.Ordinal));
        Assert.True(File.Exists(unknownSpPath));
        Assert.True(File.Exists(crashAfterRename.ObservedFinalPath!));

        var artifact = await storage2.GetArtifactByCommitOperationAsync(commitId);
        Assert.NotNull(artifact);
        Assert.Equal(crashAfterRename.ObservedArtifactId, artifact!.ArtifactId);
        Assert.Equal(2, artifact.PointCount);
    }

    private sealed class SimulatedCrashException() : Exception("Simulated crash");

    private sealed class CrashAtRenameObserver : IScientificDataCommitObserver
    {
        public string? ObservedFinalPath { get; private set; }
        public Guid? ObservedArtifactId { get; private set; }

        public ValueTask OnAfterChunkFileFlushedBeforeDbCommitAsync(CommitStageContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask OnAfterChunkDbCommittedBeforeAckAsync(CommitStageContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask OnAfterTmpFlushedBeforeRenameAsync(CommitStageContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask OnAfterArtifactDbCommittedBeforeReceiptAsync(CommitStageContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask OnBeforePublishDbCommitAsync(CommitStageContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask OnAfterRenameBeforeDbCommitAsync(CommitStageContext context, CancellationToken cancellationToken = default)
        {
            ObservedFinalPath = context.FinalFilePath;
            ObservedArtifactId = context.ArtifactId;
            throw new SimulatedCrashException();
        }
    }
}
