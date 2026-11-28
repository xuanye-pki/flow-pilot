using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Storage;

namespace FlowPilot.Tests.DeviceHost;

public sealed class DeviceHostStoreTests : IDisposable
{
    private readonly string _tempDir;

    public DeviceHostStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-store-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private string NewDbPath(string name = "journal.db") => Path.Combine(_tempDir, name);

    [Fact]
    public async Task OpensSqliteWithWalFullSyncIncrementalAutoVacuumAndCheckpointTruncate()
    {
        var dbPath = NewDbPath();
        await using var store = await DeviceHostStore.OpenAndRecoverAsync(dbPath);

        var pragmas = await store.InspectPragmasAsync();
        Assert.Equal("wal", pragmas.JournalMode, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(2, pragmas.Synchronous); // FULL = 2
        Assert.Equal(2, pragmas.AutoVacuum);  // INCREMENTAL = 2

        var checkpoint = await store.CheckpointTruncateAsync();
        Assert.Equal(0, checkpoint.Busy);
    }

    [Fact]
    public async Task RestartIncrementsHostGenerationAndRejectsStaleGenerationCommands()
    {
        var dbPath = NewDbPath();
        long gen1;
        string session1;
        await using (var store1 = await DeviceHostStore.OpenAndRecoverAsync(dbPath))
        {
            gen1 = store1.HostGeneration;
            session1 = store1.HostSessionId;
            Assert.Equal(1, gen1);
        }

        await using var store2 = await DeviceHostStore.OpenAndRecoverAsync(dbPath);
        Assert.Equal(2, store2.HostGeneration);
        Assert.NotEqual(session1, store2.HostSessionId);

        var staleResult = await store2.TryJournalPreInvokeAsync(
            operationId: "op-stale",
            deviceCommandId: "cmd-stale",
            actionType: "PassiveScan",
            actionVersion: "v1",
            semanticDigest: SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 300, 1, 7),
            expectedHostGeneration: gen1);

        Assert.Equal(PreInvokeJournalOutcome.StaleGeneration, staleResult.Outcome);
    }

    [Fact]
    public async Task DuplicateDeviceCommandIdHandlesIdempotentReplayAndPersistsSemanticConflict()
    {
        var dbPath = NewDbPath();
        var digestA = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 300, 1, 7);
        var digestB = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 350, 1, 7);

        await using (var store = await DeviceHostStore.OpenAndRecoverAsync(dbPath))
        {
            var first = await store.TryJournalPreInvokeAsync(
                "op-1", "cmd-1", "PassiveScan", "v1", digestA, store.HostGeneration);
            Assert.Equal(PreInvokeJournalOutcome.Journaled, first.Outcome);
            Assert.Equal(JournalExecutionState.PreInvokeJournaled, first.Record!.State);

            await store.TransitionOperationStateAsync(
                "op-1", JournalExecutionState.Completed, observedPoints: 101, evidenceGap: false, detail: "done");

            // Same DeviceCommandId + same SemanticDigest -> idempotent replay returning original observation.
            var replay = await store.TryJournalPreInvokeAsync(
                "op-1", "cmd-1", "PassiveScan", "v1", digestA, store.HostGeneration);
            Assert.Equal(PreInvokeJournalOutcome.IdempotentReplay, replay.Outcome);
            Assert.Equal(JournalExecutionState.Completed, replay.Record!.State);
            Assert.Equal(101u, replay.Record.ObservedPoints);

            // Same DeviceCommandId + DIFFERENT SemanticDigest -> rejected and SemanticConflict persisted.
            var conflict = await store.TryJournalPreInvokeAsync(
                "op-1", "cmd-1", "PassiveScan", "v1", digestB, store.HostGeneration);
            Assert.Equal(PreInvokeJournalOutcome.SemanticConflict, conflict.Outcome);
        }

        // Reopen and verify SemanticConflict was durably persisted.
        await using var reopened = await DeviceHostStore.OpenAndRecoverAsync(dbPath);
        var conflicts = await reopened.GetSemanticConflictsAsync("cmd-1");
        Assert.Single(conflicts);
        Assert.Equal(digestA, conflicts[0].ExistingDigest);
        Assert.Equal(digestB, conflicts[0].ConflictingDigest);
    }

    [Fact]
    public async Task RestartTransitionsUnsettledPreInvokeOrInFlightOperationsToUnknown()
    {
        var dbPath = NewDbPath();
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 300, 1, 7);

        await using (var store = await DeviceHostStore.OpenAndRecoverAsync(dbPath))
        {
            await store.TryJournalPreInvokeAsync("op-crash", "cmd-crash", "PassiveScan", "v1", digest, store.HostGeneration);
            await store.TransitionOperationStateAsync("op-crash", JournalExecutionState.InFlight, observedPoints: 12);
        }

        await using var recovered = await DeviceHostStore.OpenAndRecoverAsync(dbPath);
        Assert.True(recovered.HasUnreconciledState);
        Assert.Contains("op-crash", recovered.RecoveredUnknownOperationIds);

        var op = await recovered.GetOperationAsync("op-crash");
        Assert.NotNull(op);
        Assert.Equal(JournalExecutionState.Unknown, op.State);
        Assert.Equal(12u, op.ObservedPoints);
    }

    [Fact]
    public async Task SpoolBatchFetchEnforcesBoth64ChunksAnd1MiBLimitsAndExactRangeAckDeletesOnlyAcked()
    {
        var dbPath = NewDbPath();
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 300, 1, 7);

        await using var store = await DeviceHostStore.OpenAndRecoverAsync(dbPath);
        await store.TryJournalPreInvokeAsync("op-spool", "cmd-spool", "PassiveScan", "v1", digest, store.HostGeneration);

        // Insert 70 small chunks (each 100 bytes) -> chunk-count limit (64) must cap batch.
        for (uint i = 0; i < 70; i++)
        {
            var payload = new byte[100];
            payload[0] = (byte)i;
            await store.AppendSpoolChunkAsync(
                "op-spool", "primary", i, i * 10, 10, payload, ChunkDigestCalculator.ComputeSha256Hex(payload), i == 69);
        }

        var batchByCount = await store.FetchSpoolChunksAsync("op-spool", "primary", 0, maxChunks: 200, maxBytes: 10 * 1024 * 1024);
        Assert.Equal(DeviceHostProtocolLimits.MaxBatchChunks, batchByCount.Chunks.Count);
        Assert.True(batchByCount.HasMore);
        Assert.Equal(70u, batchByCount.TotalUnackedRemaining);

        // Ack exact range [0..9] -> deletes ONLY 10 chunks, leaves 60.
        var deleted = await store.AckSpoolRangeAsync("op-spool", "primary", 0, 9);
        Assert.Equal(10u, deleted);

        var remaining = await store.FetchSpoolChunksAsync("op-spool", "primary", 0, maxChunks: 64, maxBytes: 1024 * 1024);
        Assert.Equal(60, remaining.Chunks.Count);
        Assert.Equal(10u, remaining.Chunks[0].ChunkIndex);
        Assert.False(remaining.HasMore);

        // Now test 1 MiB byte cap with 200 KiB chunks: 6 chunks = 1.2 MiB, so batch must stop at 5 chunks (<= 1 MiB).
        for (uint i = 0; i < 6; i++)
        {
            var bigPayload = new byte[200 * 1024];
            bigPayload[0] = (byte)(i + 1);
            await store.AppendSpoolChunkAsync(
                "op-big", "primary", i, i * 100, 100, bigPayload, ChunkDigestCalculator.ComputeSha256Hex(bigPayload), i == 5);
        }

        var batchByBytes = await store.FetchSpoolChunksAsync("op-big", "primary", 0, maxChunks: 64, maxBytes: 10 * 1024 * 1024);
        Assert.Equal(5, batchByBytes.Chunks.Count);
        Assert.True(batchByBytes.Chunks.Sum(c => c.Payload.Length) <= DeviceHostProtocolLimits.MaxBatchBytes);
        Assert.True(batchByBytes.HasMore);
    }

    [Fact]
    public async Task PurgeSettledHistoryNeverDeletesUnsettledUnknownOrUnackedRecords()
    {
        var dbPath = NewDbPath();
        var d1 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 250, 1, 7);
        var d2 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 250, 300, 1, 7);
        var d3 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 300, 350, 1, 7);
        var d4 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 350, 400, 1, 7);

        await using var store = await DeviceHostStore.OpenAndRecoverAsync(dbPath);

        // 1. Settled and fully ACKed (0 spool chunks) -> eligible for purge.
        await store.TryJournalPreInvokeAsync("op-settled-clean", "cmd-1", "PassiveScan", "v1", d1, store.HostGeneration);
        await store.TransitionOperationStateAsync("op-settled-clean", JournalExecutionState.Completed, observedPoints: 50);

        // 2. Settled but still has unacked spool chunk -> MUST NOT purge.
        await store.TryJournalPreInvokeAsync("op-settled-unacked", "cmd-2", "PassiveScan", "v1", d2, store.HostGeneration);
        await store.TransitionOperationStateAsync("op-settled-unacked", JournalExecutionState.Completed, observedPoints: 50);
        await store.AppendSpoolChunkAsync("op-settled-unacked", "primary", 0, 0, 50, [1, 2, 3], ChunkDigestCalculator.ComputeSha256Hex([1, 2, 3]), true);

        // 3. Unknown -> MUST NOT purge.
        await store.TryJournalPreInvokeAsync("op-unknown", "cmd-3", "PassiveScan", "v1", d3, store.HostGeneration);
        await store.TransitionOperationStateAsync("op-unknown", JournalExecutionState.Unknown, observedPoints: 5);

        // 4. InFlight -> MUST NOT purge.
        await store.TryJournalPreInvokeAsync("op-inflight", "cmd-4", "PassiveScan", "v1", d4, store.HostGeneration);
        await store.TransitionOperationStateAsync("op-inflight", JournalExecutionState.InFlight, observedPoints: 2);

        var purged = await store.PurgeSettledHistoryAsync(olderThanUtc: DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Equal(1, purged);

        Assert.Null(await store.GetOperationAsync("op-settled-clean"));
        Assert.NotNull(await store.GetOperationAsync("op-settled-unacked"));
        Assert.NotNull(await store.GetOperationAsync("op-unknown"));
        Assert.NotNull(await store.GetOperationAsync("op-inflight"));
    }

    [Fact]
    public async Task ConfirmedRecoveryOperationsPersistAcrossRestartWithoutMutatingCommandJournalUnknown()
    {
        var dbPath = NewDbPath();
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 300, 1, 7);

        await using (var store = await DeviceHostStore.OpenAndRecoverAsync(dbPath))
        {
            await store.TryJournalPreInvokeAsync("op-unk-1", "cmd-unk-1", "PassiveScan", "v1", digest, store.HostGeneration);
            await store.TransitionOperationStateAsync("op-unk-1", JournalExecutionState.InFlight, observedPoints: 4);
        }

        var confirmedAt = DateTimeOffset.UtcNow;
        await using (var recovered = await DeviceHostStore.OpenAndRecoverAsync(dbPath))
        {
            Assert.Contains("op-unk-1", recovered.RecoveredUnknownOperationIds);
            Assert.True(recovered.HasUnreconciledState);

            await recovered.MarkRequiresRecoveryConfirmationAsync("Disconnected during scan");
            await recovered.AppendSpoolChunkAsync(
                "op-unk-1", "primary", 0, 0, 4, [1, 2, 3, 4], ChunkDigestCalculator.ComputeSha256Hex([1, 2, 3, 4]), true);

            // Recording confirmation while spool chunk remains MUST persist confirmed_recovery_operations
            // WITHOUT prematurely clearing recovery_flags!
            await recovered.RecordConfirmedRecoveryOperationsAsync(["op-unk-1"], "conf-abc", confirmedAt);
            Assert.Empty(recovered.RecoveredUnknownOperationIds);
            Assert.True(recovered.RequiresRecoveryConfirmationFlag);
            Assert.True(recovered.HasUnreconciledState);

            var opAfterConfirm = await recovered.GetOperationAsync("op-unk-1");
            Assert.NotNull(opAfterConfirm);
            Assert.Equal(JournalExecutionState.Unknown, opAfterConfirm!.State);

            // Once spool chunk is ACKed and ClearRecoveryConfirmationAsync runs, recovery_flags clears cleanly.
            await recovered.AckSpoolRangeAsync("op-unk-1", "primary", 0, 0);
            await recovered.ClearRecoveryConfirmationAsync();
            Assert.False(recovered.RequiresRecoveryConfirmationFlag);
            Assert.False(recovered.HasUnreconciledState);
        }

        // Restart again: confirmed Unknown MUST remain Unknown in command_journal, yet NOT block startup!
        await using var restarted = await DeviceHostStore.OpenAndRecoverAsync(dbPath);
        Assert.Empty(restarted.RecoveredUnknownOperationIds);
        Assert.False(restarted.RequiresRecoveryConfirmationFlag);
        Assert.False(restarted.HasUnreconciledState);

        var opAfterRestart = await restarted.GetOperationAsync("op-unk-1");
        Assert.NotNull(opAfterRestart);
        Assert.Equal(JournalExecutionState.Unknown, opAfterRestart!.State);

        var confirmedRows = await restarted.GetConfirmedRecoveryOperationsAsync();
        var record = Assert.Single(confirmedRows);
        Assert.Equal("op-unk-1", record.OperationId);
        Assert.Equal("conf-abc", record.ConfirmationId);
    }

    [Fact]
    public async Task CommandJournalTracksRequiresRecoveryConfirmationPerOperation()
    {
        var dbPath = Path.Combine(_tempDir, "journal-recovery-flag.db");
        await using var store = await DeviceHostStore.OpenAndRecoverAsync(dbPath);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 210, 1, 7);

        await store.TryJournalPreInvokeAsync("op-normal", "cmd-normal", "PassiveScan", "v1", digest);
        await store.TransitionOperationStateAsync("op-normal", JournalExecutionState.Completed, observedPoints: 11);

        await store.TryJournalPreInvokeAsync("op-local-stop", "cmd-local-stop", "PassiveScan", "v1", digest);
        await store.TransitionOperationStateAsync(
            "op-local-stop",
            JournalExecutionState.Interrupted,
            observedPoints: 4,
            detail: "Stopped cleanly.",
            requiresRecoveryConfirmation: true);

        await store.TryJournalPreInvokeAsync("op-unknown", "cmd-unknown", "PassiveScan", "v1", digest);
        await store.TransitionOperationStateAsync("op-unknown", JournalExecutionState.Unknown, evidenceGap: true);

        var normal = await store.GetOperationAsync("op-normal");
        var localStop = await store.GetOperationAsync("op-local-stop");
        var unknown = await store.GetOperationAsync("op-unknown");

        Assert.NotNull(normal);
        Assert.False(normal!.RequiresRecoveryConfirmation);

        Assert.NotNull(localStop);
        Assert.True(localStop!.RequiresRecoveryConfirmation);

        Assert.NotNull(unknown);
        Assert.True(unknown!.RequiresRecoveryConfirmation);
    }
}
