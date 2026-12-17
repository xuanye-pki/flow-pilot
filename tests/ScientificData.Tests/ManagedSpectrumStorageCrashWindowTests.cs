using System.Diagnostics;
using Dapper;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificData.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FlowPilot.Tests.ScientificData;

[Collection("ScientificDataPostgres")]
public sealed class ManagedSpectrumStorageCrashWindowTests
{
    private static readonly SpectrumChunkPoint[] HarnessChunk0 =
    [
        new(200.01171875, 0.111),
        new(200.98828125, 0.222),
        new(202.00390625, 0.333),
    ];

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task CrashWindow1_SigkillAfterFileFlushBeforeDbCommit_LeavesNoFalseAckAndRecoversCleanlyOnRetry()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        // Spawn real child process and deliver SIGKILL after chunks.bin Flush(true) and BEFORE PG commit.
        _ = await RunHarnessAndSigkillAtWindowAsync("w1", host, commitId, opId);

        // Verify chunks.bin was flushed to disk, yet PG has NO committed chunk row (no false ACK).
        var chunksBinPath = Path.Combine(host.StorageRoot, "staging", commitId.ToString("D"), "chunks.bin");
        Assert.True(File.Exists(chunksBinPath));
        Assert.Equal(HarnessChunk0.Length * 16, new FileInfo(chunksBinPath).Length);

        await using (var conn = new NpgsqlConnection(host.ConnectionString))
        {
            await conn.OpenAsync();
            var chunkCount = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM scientific_data.staging_chunks WHERE commit_operation_id = @Id;",
                new { Id = commitId });
            Assert.Equal(0, chunkCount);
        }

        // After restart, retrying chunk 0 writes at deterministic offset 0, commits to PG, and returns Accepted ACK.
        using var sp = host.BuildServiceProvider();
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();
        var retry = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 0, StartIndex: 0, Points: HarnessChunk0));
        Assert.Equal(ChunkReceiveStatus.Accepted, retry.Status);
        Assert.NotNull(retry.Ack);
        Assert.Equal(0, retry.Ack!.ByteOffset);
    }

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task CrashWindow2_SigkillAfterDbChunkCommitBeforeAck_ReplaysOriginalDurableAckIdempotently()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        // SIGKILL child process AFTER PG staging_chunks commit and BEFORE ACK is returned.
        _ = await RunHarnessAndSigkillAtWindowAsync("w2", host, commitId, opId);

        using var sp = host.BuildServiceProvider();
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

        // Retry with same logical key + same content replays the original Durable ACK.
        var replay = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", ChunkIndex: 0, StartIndex: 0, Points: HarnessChunk0));
        Assert.Equal(ChunkReceiveStatus.IdempotentReplay, replay.Status);
        Assert.NotNull(replay.Ack);
        Assert.Equal(ChunkAckLevel.StagingDurable, replay.Ack!.AckLevel);
        Assert.Equal(0, replay.Ack.ByteOffset);
        Assert.Equal(3, replay.Ack.PointCount);
    }

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task CrashWindow3_SigkillAfterTmpFlushBeforeRename_ResumesAndPublishesUnderOriginalCommitOperation()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        // SIGKILL child process AFTER same-dir .tmp Flush(true) and BEFORE renameat2(RENAME_NOREPLACE).
        Guid? frozenArtifactId = await RunHarnessAndSigkillAtWindowAsync("w3", host, commitId, opId);
        Assert.NotNull(frozenArtifactId);

        using var sp = host.BuildServiceProvider();
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

        var opBeforeResume = await storage.GetCommitOperationAsync(commitId);
        Assert.NotNull(opBeforeResume);
        Assert.Equal(CommitOperationState.Sealing, opBeforeResume!.State);
        Assert.Equal(frozenArtifactId, opBeforeResume.ArtifactId);

        // Resume SealAndPublishAsync on original CommitOperationId completes publication with the SAME frozen ArtifactId.
        var resumed = await storage.SealAndPublishAsync(new SealAndPublishRequest(
            commitId,
            "primary",
            IsPartial: false,
            Metadata: new SealSpectrumMetadata { SpectrumId = "sigkill-w3-resumed" },
            ExpectedChunkCount: 1,
            ExpectedPointCount: 3));

        Assert.Equal(SealAndPublishStatus.Committed, resumed.Status);
        Assert.NotNull(resumed.Receipt);
        Assert.Equal(frozenArtifactId, resumed.Receipt!.Artifact.ArtifactId);

        var decoded = await storage.ReadArtifactSpectrumAsync(frozenArtifactId!.Value);
        Assert.Equal(3, decoded.DSets[SpDSetNames.Spectrum].PointCount);
    }

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task CrashWindow4_SigkillAfterRenameBeforeDbCommit_ReconcilesWithoutDeletingFileOrCreatingSecondArtifact()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        // SIGKILL child process AFTER renameat2(RENAME_NOREPLACE) + dir fsync and BEFORE PG artifacts commit.
        Guid? frozenArtifactId = await RunHarnessAndSigkillAtWindowAsync("w4", host, commitId, opId);
        Assert.NotNull(frozenArtifactId);

        using var sp = host.BuildServiceProvider();
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

        var opBeforeReconcile = await storage.GetCommitOperationAsync(commitId);
        Assert.NotNull(opBeforeReconcile);
        Assert.Equal(CommitOperationState.Sealing, opBeforeReconcile!.State);
        Assert.Null(await storage.GetArtifactByCommitOperationAsync(commitId));

        // Restart reconciliation verifies published .sp and completes DB commit under original CommitOperationId.
        var summary = await storage.ReconcilePendingOperationsAsync();
        Assert.Contains(summary.Entries, e =>
            e.CommitOperationId == commitId &&
            e.ArtifactId == frozenArtifactId &&
            e.Outcome == "ReconciledCommitted");

        var artifact = await storage.GetArtifactByCommitOperationAsync(commitId);
        Assert.NotNull(artifact);
        Assert.Equal(frozenArtifactId, artifact!.ArtifactId);

        // Subsequent SealAndPublishAsync replay returns original artifact and NEVER creates a second artifact.
        var replay = await storage.SealAndPublishAsync(new SealAndPublishRequest(
            commitId,
            "primary",
            IsPartial: false,
            Metadata: new SealSpectrumMetadata { SpectrumId = "sigkill-w4-replay" },
            ExpectedChunkCount: 1,
            ExpectedPointCount: 3));
        Assert.Equal(SealAndPublishStatus.IdempotentReplay, replay.Status);
        Assert.Equal(frozenArtifactId, replay.Receipt!.Artifact.ArtifactId);

        await using var conn = new NpgsqlConnection(host.ConnectionString);
        await conn.OpenAsync();
        var artifactCount = await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM scientific_data.artifacts WHERE commit_operation_id = @Id;",
            new { Id = commitId });
        Assert.Equal(1, artifactCount);
    }

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task CrashWindow1And4Recovery_AlwaysEnforceParentDirectorySyncBarrier()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        // 1. Crash Window 1 recovery: chunks.bin already exists on disk with 0 DB chunks.
        // EnsureFileCreatedDurableAsync MUST still fsync the parent directory instead of early-returning!
        var commit1 = Guid.NewGuid();
        var op1 = Guid.NewGuid();
        _ = await RunHarnessAndSigkillAtWindowAsync("w1", host, commit1, op1);

        using var baselineSp = host.BuildServiceProvider();
        var spyPublisher = new SpySyncPublisher(baselineSp.GetRequiredService<IDurableFilePublisher>());
        using (var sp1 = host.BuildServiceProvider(publisher: spyPublisher))
        {
            var storage1 = sp1.GetRequiredService<IManagedSpectrumStorage>();
            var retry = await storage1.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
                commit1, op1, "primary", ChunkIndex: 0, StartIndex: 0, Points: HarnessChunk0));
            Assert.Equal(ChunkReceiveStatus.Accepted, retry.Status);
            Assert.True(spyPublisher.EnsureFileCreatedCalls >= 1,
                "Recovery of chunk 0 when chunks.bin exists on disk must still invoke directory fsync barrier.");
        }

        // 2. Crash Window 4 recovery: final .sp already exists on disk before PG commit.
        // Reconcile / SealAndPublish recovery MUST invoke SyncDirectoryAsync(artifactDir) before DB commit!
        var commit4 = Guid.NewGuid();
        var op4 = Guid.NewGuid();
        _ = await RunHarnessAndSigkillAtWindowAsync("w4", host, commit4, op4);

        spyPublisher.SyncDirectoryPaths.Clear();
        using (var sp4 = host.BuildServiceProvider(publisher: spyPublisher))
        {
            var storage4 = sp4.GetRequiredService<IManagedSpectrumStorage>();
            var summary = await storage4.ReconcilePendingOperationsAsync();
            Assert.Contains(summary.Entries, e => e.CommitOperationId == commit4 && e.Outcome == "ReconciledCommitted");
            Assert.NotEmpty(spyPublisher.SyncDirectoryPaths);
        }
    }

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task CrashWindow5_SigkillAfterDbCommitBeforeReceipt_ReturnsOriginalArtifactOnCommitOperationQueryOrReplay()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        // SIGKILL child process AFTER PG artifacts + commit_operations commit and BEFORE receipt is returned.
        Guid? frozenArtifactId = await RunHarnessAndSigkillAtWindowAsync("w5", host, commitId, opId);
        Assert.NotNull(frozenArtifactId);

        using var sp = host.BuildServiceProvider();
        var storage = sp.GetRequiredService<IManagedSpectrumStorage>();

        var artifact = await storage.GetArtifactByCommitOperationAsync(commitId);
        Assert.NotNull(artifact);
        Assert.Equal(frozenArtifactId, artifact!.ArtifactId);

        var replay = await storage.SealAndPublishAsync(new SealAndPublishRequest(
            commitId,
            "primary",
            IsPartial: false,
            Metadata: new SealSpectrumMetadata { SpectrumId = "sigkill-w5-replay" },
            ExpectedChunkCount: 1,
            ExpectedPointCount: 3));
        Assert.Equal(SealAndPublishStatus.IdempotentReplay, replay.Status);
        Assert.True(replay.Receipt!.IsIdempotentReplay);
        Assert.Equal(frozenArtifactId, replay.Receipt.Artifact.ArtifactId);
        Assert.Equal(artifact.ContentSha256, replay.Receipt.Artifact.ContentSha256);
    }

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task CrashWindow6_Ft18_CleanupAndLatePublisherRaceIsLinearizedByCasFenceWithNoDualWin()
    {
        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        var commitId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        var pauseBeforeRename = new SynchronizedBarrierObserver();
        using var spPublisher = host.BuildServiceProvider(observer: pauseBeforeRename);
        using var spCleaner = host.BuildServiceProvider();

        var publisherStorage = spPublisher.GetRequiredService<IManagedSpectrumStorage>();
        var cleanerStorage = spCleaner.GetRequiredService<IManagedSpectrumStorage>();

        await publisherStorage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(
            commitId, opId, "primary", 0, 0, HarnessChunk0));

        // Start late publisher; it will pause right after .tmp Flush(true) and BEFORE renameat2.
        var publishTask = publisherStorage.SealAndPublishAsync(new SealAndPublishRequest(
            commitId,
            "primary",
            IsPartial: false,
            Metadata: new SealSpectrumMetadata { SpectrumId = "ft18-race" },
            ExpectedChunkCount: 1,
            ExpectedPointCount: 3));

        await pauseBeforeRename.WaitUntilPausedAsync(TimeSpan.FromSeconds(10));

        // While late publisher is paused before rename, cleaner wins the CAS/Fence -> ClosedFailed.
        var closeResult = await cleanerStorage.CloseFailedAsync(new CloseFailedRequest(commitId, Reason: "FT-18 race close"));
        Assert.Equal(CloseFailedStatus.ClosedFailed, closeResult.Status);

        // Release late publisher — even if it proceeds to rename/commit, DB CAS/Fence MUST reject it!
        pauseBeforeRename.Release();
        var publishResult = await publishTask;

        Assert.Equal(SealAndPublishStatus.RejectedClosedFailed, publishResult.Status);
        Assert.Null(publishResult.Receipt);

        // Verify strict single winner in PostgreSQL: ClosedFailed, zero artifacts!
        var finalOp = await cleanerStorage.GetCommitOperationAsync(commitId);
        Assert.Equal(CommitOperationState.ClosedFailed, finalOp!.State);
        Assert.Null(await cleanerStorage.GetArtifactByCommitOperationAsync(commitId));
    }

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task LinuxDurableFilePublisherRenameNoReplaceNeverOverwritesExistingArtifact()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var host = await ManagedStorageTestHost.TryCreateAsync();
        if (host is null)
        {
            return;
        }

        using var sp = host.BuildServiceProvider();
        var publisher = sp.GetRequiredService<IDurableFilePublisher>();
        Assert.True(publisher.Capabilities.SupportsNativeNoReplaceRename);
        Assert.True(publisher.Capabilities.SupportsDirectoryMetadataFsync);

        var dir = Path.Combine(host.StorageRoot, "artifacts", "2026", "11");
        await publisher.EnsureDirectoryDurableAsync(dir);

        var tmp1 = Path.Combine(dir, ".a.1.sp.tmp");
        var tmp2 = Path.Combine(dir, ".a.2.sp.tmp");
        var finalFile = Path.Combine(dir, "a.sp");

        await publisher.WriteAtOffsetDurableAsync(tmp1, 0, "ORIGINAL-IMMUTABLE"u8.ToArray());
        var first = await publisher.PublishNoReplaceAsync(tmp1, finalFile);
        Assert.Equal(DurablePublishOutcome.Published, first);

        await publisher.WriteAtOffsetDurableAsync(tmp2, 0, "OVERWRITE-ATTEMPT"u8.ToArray());
        var second = await publisher.PublishNoReplaceAsync(tmp2, finalFile);
        Assert.Equal(DurablePublishOutcome.AlreadyExists, second);

        var content = await File.ReadAllTextAsync(finalFile);
        Assert.Equal("ORIGINAL-IMMUTABLE", content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinuxDurableFilePublisherSyncsStorageRootAndAncestorsOnInitialization(bool precreated)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var testDir = Path.Combine(Path.GetTempPath(), $"fp-ancestor-fsync-{Guid.NewGuid():N}");
        var storageParent = Path.Combine(testDir, "installation", "data");
        var storageRoot = Path.Combine(storageParent, "storage");

        try
        {
            if (precreated)
            {
                Directory.CreateDirectory(storageRoot);
            }

            var syncedDirs = new List<string>();
            var publisher = new LinuxDurableFilePublisher(syncedDirs.Add);

            await publisher.EnsureDirectoryDurableAsync(storageRoot);

            Assert.True(Directory.Exists(storageRoot));
            Assert.Equal("/", syncedDirs[0]);
            Assert.Equal(
                [testDir, Path.Combine(testDir, "installation"), storageParent, storageRoot],
                syncedDirs.TakeLast(4));

            var stagingDir = Path.Combine(storageRoot, "staging");
            var opDir = Path.Combine(stagingDir, Guid.NewGuid().ToString("D"));
            var chunksFile = Path.Combine(opDir, "chunks.bin");
            Directory.CreateDirectory(opDir);
            await File.WriteAllBytesAsync(chunksFile, [1, 2, 3, 4]);
            syncedDirs.Clear();
            await publisher.EnsureFileCreatedDurableAsync(chunksFile);

            Assert.Equal(
                [storageParent, storageRoot, stagingDir, opDir, opDir],
                syncedDirs.TakeLast(5));
        }
        finally
        {
            if (Directory.Exists(testDir))
            {
                Directory.Delete(testDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LinuxDurableFilePublisherDoesNotCreateStagingFileWhenAncestorSyncFails()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var testDir = Path.Combine(Path.GetTempPath(), $"fp-failed-ancestor-fsync-{Guid.NewGuid():N}");
        var storageRoot = Path.Combine(testDir, "data", "storage");
        var chunksFile = Path.Combine(storageRoot, "staging", "chunks.bin");
        var unavailable = true;
        var failure = new IOException("Injected ancestor fsync failure");
        Action<string> syncDirectory = LinuxStorageInterop.FsyncDirectory;
        IDurableFilePublisher publisher = new LinuxDurableFilePublisher(dir =>
        {
            if (unavailable && dir == testDir)
            {
                throw failure;
            }

            syncDirectory(dir);
        });

        try
        {
            Assert.Same(failure, await Assert.ThrowsAsync<IOException>(
                () => publisher.EnsureFileCreatedDurableAsync(chunksFile).AsTask()));
            Assert.False(File.Exists(chunksFile));

            unavailable = false;
            await publisher.EnsureFileCreatedDurableAsync(chunksFile);
            Assert.True(File.Exists(chunksFile));
        }
        finally
        {
            if (Directory.Exists(testDir))
            {
                Directory.Delete(testDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LinuxDurableFilePublisherRejectsSymlinkAncestorsBeforeCreatingStorageRoot()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var testDir = Directory.CreateTempSubdirectory("fp-symlink-ancestor-");
        try
        {
            var dataDir = testDir.CreateSubdirectory("data");
            var link = Path.Combine(testDir.FullName, "link");
            Directory.CreateSymbolicLink(link, dataDir.FullName);
            IDurableFilePublisher publisher = new LinuxDurableFilePublisher();

            var error = await Assert.ThrowsAsync<IOException>(
                () => publisher.EnsureDirectoryDurableAsync(Path.Combine(link, "storage")).AsTask());

            Assert.Contains(link, error.Message);
            Assert.False(Directory.Exists(Path.Combine(dataDir.FullName, "storage")));
        }
        finally
        {
            testDir.Delete(recursive: true);
        }
    }

    private static async Task<Guid?> RunHarnessAndSigkillAtWindowAsync(
        string window,
        ManagedStorageTestHost host,
        Guid commitId,
        Guid operationId)
    {
        string harnessDll = ResolveCrashHarnessDllPath();
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(harnessDll);
        psi.ArgumentList.Add(window);
        psi.ArgumentList.Add(host.ConnectionString);
        psi.ArgumentList.Add(host.StorageRoot);
        psi.ArgumentList.Add(commitId.ToString("D"));
        psi.ArgumentList.Add(operationId.ToString("D"));

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start crash harness '{harnessDll}'.");

        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            string? readyLine = await process.StandardOutput.ReadLineAsync(timeoutCts.Token);
            if (readyLine is null || !readyLine.StartsWith($"READY:{window}:", StringComparison.Ordinal))
            {
                string stderr = await process.StandardError.ReadToEndAsync(timeoutCts.Token);
                throw new InvalidOperationException(
                    $"Crash harness did not reach READY:{window}. Got '{readyLine}'. STDERR: {stderr}");
            }

            // Deliver real OS SIGKILL while child process is parked at the exact crash boundary.
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(timeoutCts.Token);

            string artifactToken = readyLine.Split(':')[2];
            return string.Equals(artifactToken, "none", StringComparison.Ordinal)
                ? null
                : Guid.Parse(artifactToken);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
    }

    private static string ResolveCrashHarnessDllPath()
    {
        var tfmDir = new DirectoryInfo(AppContext.BaseDirectory);
        var configDir = tfmDir.Parent ?? throw new InvalidOperationException("Cannot determine build configuration.");
        var binDir = configDir.Parent ?? throw new InvalidOperationException("Cannot determine bin dir.");
        var testProjDir = binDir.Parent ?? throw new InvalidOperationException("Cannot determine test project dir.");
        var testsDir = testProjDir.Parent ?? throw new InvalidOperationException("Cannot determine tests dir.");

        var dllPath = Path.Combine(
            testsDir.FullName,
            "ScientificData.CrashHarness",
            "bin",
            configDir.Name,
            tfmDir.Name,
            "ScientificData.CrashHarness.dll");

        if (!File.Exists(dllPath))
        {
            throw new FileNotFoundException($"Crash harness assembly not found at '{dllPath}'.", dllPath);
        }

        return dllPath;
    }

    private sealed class SynchronizedBarrierObserver : IScientificDataCommitObserver
    {
        private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task WaitUntilPausedAsync(TimeSpan timeout)
        {
            var completed = await Task.WhenAny(_paused.Task, Task.Delay(timeout));
            if (completed != _paused.Task)
            {
                throw new TimeoutException("Publisher did not reach the Seam A barrier in time.");
            }
        }

        public void Release() => _release.TrySetResult();

        public ValueTask OnAfterChunkFileFlushedBeforeDbCommitAsync(CommitStageContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask OnAfterChunkDbCommittedBeforeAckAsync(CommitStageContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask OnAfterRenameBeforeDbCommitAsync(CommitStageContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask OnAfterArtifactDbCommittedBeforeReceiptAsync(CommitStageContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public ValueTask OnBeforePublishDbCommitAsync(CommitStageContext context, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public async ValueTask OnAfterTmpFlushedBeforeRenameAsync(CommitStageContext context, CancellationToken cancellationToken = default)
        {
            _paused.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class SpySyncPublisher(IDurableFilePublisher inner) : IDurableFilePublisher
    {
        public int EnsureFileCreatedCalls { get; private set; }
        public List<string> SyncDirectoryPaths { get; } = [];

        public DurablePublishCapabilities Capabilities => inner.Capabilities;

        public ValueTask EnsureDirectoryDurableAsync(string directoryPath, CancellationToken cancellationToken = default) =>
            inner.EnsureDirectoryDurableAsync(directoryPath, cancellationToken);

        public ValueTask EnsureFileCreatedDurableAsync(string filePath, CancellationToken cancellationToken = default)
        {
            EnsureFileCreatedCalls++;
            return inner.EnsureFileCreatedDurableAsync(filePath, cancellationToken);
        }

        public ValueTask WriteAtOffsetDurableAsync(string filePath, long byteOffset, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default) =>
            inner.WriteAtOffsetDurableAsync(filePath, byteOffset, payload, cancellationToken);

        public ValueTask<DurablePublishOutcome> PublishNoReplaceAsync(string tempFilePath, string finalFilePath, CancellationToken cancellationToken = default) =>
            inner.PublishNoReplaceAsync(tempFilePath, finalFilePath, cancellationToken);

        public ValueTask SyncDirectoryAsync(string directoryPath, CancellationToken cancellationToken = default)
        {
            SyncDirectoryPaths.Add(directoryPath);
            return inner.SyncDirectoryAsync(directoryPath, cancellationToken);
        }
    }
}
