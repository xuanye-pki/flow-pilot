using System.Data;
using System.Text.Json;
using FlowPilot.Modules.Methods.Application;
using FlowPilot.Modules.Methods.Application.Lifecycle;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;

namespace Methods.Tests;

public sealed class TransitionMethodLifecycleHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 7, 0, 0, TimeSpan.Zero);

    private static MethodHeadState CreateHead(
        Guid methodId,
        string status = "draft",
        int methodVersion = 1,
        long draftVersion = 2,
        DateTimeOffset? archivedAt = null)
    {
        var config = new ScanMethodConfiguration(
            1,
            "Lambda 35 Peak",
            new MpWavelengthScanParameters(600, 400, 1, 7, "Absorbance", 1, true, true, 340));
        return new MethodHeadState(
            MethodId: methodId,
            MethodCode: methodId.ToString(),
            Name: "Test Method",
            Description: null,
            AcquisitionType: WavelengthScanMethodConstants.MpAcquisitionType,
            MethodType: WavelengthScanMethodConstants.DefaultMethodType,
            DraftVersion: draftVersion,
            LibraryVersion: 1,
            LifecycleStatus: status,
            MethodVersion: methodVersion,
            HasDraft: true,
            Configuration: config,
            DraftConfigurationJson: JsonSerializer.Serialize<MethodConfiguration>(config, MethodCommandDigest.JsonOptions),
            LatestPublishedRevisionId: null,
            LatestPublishedRevisionNumber: null,
            LatestPublishedDraftVersion: null,
            LatestPublishedAtUtc: null,
            CreatedAtUtc: Now,
            UpdatedAtUtc: Now,
            FolderId: null,
            UpdatedBy: "operator",
            Origin: null,
            ArchivedAtUtc: archivedAt);
    }

    private static byte[] ComputeDigest(
        Guid methodId,
        string action,
        int expectedMethodVersion,
        long expectedDraftVersion,
        string actorName,
        string authMode,
        string reason,
        MethodVerifiedPrincipal? principal = null) =>
        MethodCommandDigest.Compute(JsonSerializer.SerializeToElement(new
        {
            methodId,
            action,
            ExpectedMethodVersion = expectedMethodVersion,
            ExpectedDraftVersion = expectedDraftVersion,
            actorName,
            authMode,
            issuer = principal?.Issuer,
            subject = principal?.Subject,
            reason,
        }, MethodCommandDigest.JsonOptions));

    [Fact]
    public async Task ValidationFailure_ReturnsIssuesWithoutOpeningTransaction()
    {
        var tx = new FakeTransaction();
        var uow = new FakeUnitOfWork(tx);
        var handler = new TransitionMethodLifecycleHandler(uow);

        var result = await handler.TransitionLifecycleAsync(
            Guid.NewGuid(),
            new("invalid", 0, 0, "", ""));

        Assert.NotEmpty(result.Issues!);
        Assert.Equal(0, uow.BeginCalls);
    }

    [Fact]
    public async Task IdempotentReplay_ReadsMethodAndRevisionsInTransactionAndCommits()
    {
        var methodId = Guid.NewGuid();
        var reqId = Guid.NewGuid();
        var digest = ComputeDigest(methodId, "lock", 1, 2, "Alice", MethodLifecycleConstants.PreSecurityAuthMode, "Ready");
        var existingEvent = new MethodLifecycleEvent(
            Guid.NewGuid(), methodId, "lock", "draft", "locked", 1, 1, 2, null,
            "Alice", MethodLifecycleConstants.PreSecurityAuthMode, "Ready", reqId, Now);
        var tx = new FakeTransaction
        {
            Head = CreateHead(methodId, status: "locked", methodVersion: 1, draftVersion: 2),
            ExistingReceipt = new(existingEvent, digest),
            Revisions =
            [
                new WavelengthScanMethodRevisionSummary(
                    Guid.NewGuid(), methodId, methodId.ToString(), "Test Method",
                    WavelengthScanMethodConstants.MpAcquisitionType, 1, 1, null, 340, 201, 480, "A", Now),
            ],
        };
        var uow = new FakeUnitOfWork(tx);
        var handler = new TransitionMethodLifecycleHandler(uow);

        var result = await handler.TransitionLifecycleAsync(
            methodId,
            new("lock", 1, 2, "Ready", "Alice", reqId));

        Assert.Equal([$"methods.lifecycle:{reqId:D}"], tx.AcquiredLocks);
        Assert.Equal(1, tx.InTxGetHeadCalls);
        Assert.Equal(1, tx.InTxListRevisionsCalls);
        Assert.True(tx.Committed);
        Assert.False(tx.RolledBack);
        Assert.Equal(existingEvent, result.Event);
        Assert.Equal("locked", result.Method!.LifecycleStatus);
        Assert.Single(result.Method.Revisions);
    }

    [Fact]
    public async Task RequestConflict_OnDigestMismatchOrDifferentMethod_RollsBack()
    {
        var methodId = Guid.NewGuid();
        var reqId = Guid.NewGuid();
        var existingEvent = new MethodLifecycleEvent(
            Guid.NewGuid(), methodId, "lock", "draft", "locked", 1, 1, 2, null,
            "Alice", MethodLifecycleConstants.PreSecurityAuthMode, "Ready", reqId, Now);
        var tx = new FakeTransaction
        {
            ExistingReceipt = new(existingEvent, [1, 2, 3]),
        };
        var handler = new TransitionMethodLifecycleHandler(new FakeUnitOfWork(tx));

        var result = await handler.TransitionLifecycleAsync(
            methodId,
            new("lock", 1, 2, "Ready", "Alice", reqId));

        Assert.True(result.RequestConflict);
        Assert.True(tx.RolledBack);
        Assert.False(tx.Committed);

        var wrongMethodTx = new FakeTransaction
        {
            ExistingReceipt = new(existingEvent with { MethodId = Guid.NewGuid() },
                ComputeDigest(methodId, "lock", 1, 2, "Alice", MethodLifecycleConstants.PreSecurityAuthMode, "Ready")),
        };
        var wrongMethodResult = await new TransitionMethodLifecycleHandler(new FakeUnitOfWork(wrongMethodTx))
            .TransitionLifecycleAsync(methodId, new("lock", 1, 2, "Ready", "Alice", reqId));
        Assert.True(wrongMethodResult.RequestConflict);
        Assert.True(wrongMethodTx.RolledBack);
    }

    [Fact]
    public async Task NotFoundAndArchived_RollBackTransaction()
    {
        var methodId = Guid.NewGuid();
        var missingTx = new FakeTransaction { Head = null };
        var missingResult = await new TransitionMethodLifecycleHandler(new FakeUnitOfWork(missingTx))
            .TransitionLifecycleAsync(methodId, new("lock", 1, 2, "Ready", "Alice"));
        Assert.True(missingResult.NotFound);
        Assert.True(missingTx.RolledBack);

        var archivedTx = new FakeTransaction { Head = CreateHead(methodId, archivedAt: Now) };
        var archivedResult = await new TransitionMethodLifecycleHandler(new FakeUnitOfWork(archivedTx))
            .TransitionLifecycleAsync(methodId, new("lock", 1, 2, "Ready", "Alice"));
        Assert.True(archivedResult.Archived);
        Assert.True(archivedTx.RolledBack);
    }

    [Fact]
    public async Task VersionConflictAndInvalidTransition_ReturnCurrentMethodWithInTxRevisions()
    {
        var methodId = Guid.NewGuid();
        var staleTx = new FakeTransaction { Head = CreateHead(methodId, status: "draft", methodVersion: 2, draftVersion: 3) };
        var staleResult = await new TransitionMethodLifecycleHandler(new FakeUnitOfWork(staleTx))
            .TransitionLifecycleAsync(methodId, new("lock", 1, 3, "Ready", "Alice"));
        Assert.True(staleResult.VersionConflict);
        Assert.Equal(2, staleResult.CurrentMethod!.MethodVersion);
        Assert.Equal(1, staleTx.InTxListRevisionsCalls);
        Assert.True(staleTx.Committed);

        var invalidTx = new FakeTransaction { Head = CreateHead(methodId, status: "draft", methodVersion: 1, draftVersion: 2) };
        var invalidResult = await new TransitionMethodLifecycleHandler(new FakeUnitOfWork(invalidTx))
            .TransitionLifecycleAsync(methodId, new("approve", 1, 2, "Skip lock", "Alice"));
        Assert.True(invalidResult.InvalidTransition);
        Assert.Equal("draft", invalidResult.CurrentMethod!.LifecycleStatus);
        Assert.Equal(1, invalidTx.InTxListRevisionsCalls);
        Assert.True(invalidTx.Committed);
    }

    [Fact]
    public async Task ValidUnlockTransition_IncrementsVersionPersistsEventAndCommits()
    {
        var methodId = Guid.NewGuid();
        var tx = new FakeTransaction { Head = CreateHead(methodId, status: "approved", methodVersion: 3, draftVersion: 5) };
        var handler = new TransitionMethodLifecycleHandler(new FakeUnitOfWork(tx));

        var result = await handler.TransitionLifecycleAsync(
            methodId,
            new("unlock", 3, 5, "Re-open for edits", "Alice"));

        Assert.NotNull(result.Method);
        Assert.NotNull(result.Event);
        Assert.Equal("unlocked", result.Method!.LifecycleStatus);
        Assert.Equal(4, result.Method.MethodVersion);
        Assert.Equal("approved", result.Event!.FromStatus);
        Assert.Equal("unlocked", result.Event.ToStatus);
        Assert.Equal(3, result.Event.FromVersion);
        Assert.Equal(4, result.Event.ToVersion);
        Assert.Equal(1, tx.InTxListRevisionsCalls);
        Assert.True(tx.Committed);
        Assert.False(tx.RolledBack);
    }

    private sealed class FakeUnitOfWork(FakeTransaction tx) : IMethodsUnitOfWork
    {
        public int BeginCalls { get; private set; }

        public Task<IMethodsTransaction> BeginAsync(IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken ct = default)
        {
            BeginCalls++;
            return Task.FromResult<IMethodsTransaction>(tx);
        }
    }

    private sealed class FakeTransaction : IMethodsTransaction, IMethodRepository, IMethodReceiptRepository
    {
        public MethodHeadState? Head { get; set; }
        public MethodLifecycleEventRecord? ExistingReceipt { get; set; }
        public IReadOnlyList<WavelengthScanMethodRevisionSummary> Revisions { get; set; } = [];
        public List<string> AcquiredLocks { get; } = [];
        public int InTxGetHeadCalls { get; private set; }
        public int InTxListRevisionsCalls { get; private set; }
        public bool Committed { get; private set; }
        public bool RolledBack { get; private set; }

        public IMethodRepository Methods => this;
        public IMethodFolderRepository Folders => throw new NotSupportedException();
        public IMethodReceiptRepository Receipts => this;

        public Task AcquireAdvisoryLockAsync(string lockKey, CancellationToken ct = default)
        {
            AcquiredLocks.Add(lockKey);
            return Task.CompletedTask;
        }

        public Task CommitAsync(CancellationToken ct = default)
        {
            Committed = true;
            return Task.CompletedTask;
        }

        public Task RollbackAsync(CancellationToken ct = default)
        {
            RolledBack = true;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<MethodLifecycleEventRecord?> ReadLifecycleEventByRequestIdAsync(Guid requestId, CancellationToken ct = default) =>
            Task.FromResult(ExistingReceipt);

        public Task<MethodHeadState?> GetHeadAsync(Guid methodId, CancellationToken ct = default)
        {
            InTxGetHeadCalls++;
            return Task.FromResult(Head);
        }

        public Task<MethodHeadState?> LockForUpdateAndGetHeadAsync(Guid methodId, CancellationToken ct = default) =>
            Task.FromResult(Head);

        public Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListRevisionSummariesAsync(Guid methodId, CancellationToken ct = default)
        {
            InTxListRevisionsCalls++;
            return Task.FromResult(Revisions);
        }

        public Task<MethodHeadState> UpdateLifecycleStateAsync(Guid methodId, string toStatus, int toVersion, string actorName, CancellationToken ct = default)
        {
            Head = Head! with { LifecycleStatus = toStatus, MethodVersion = toVersion, UpdatedBy = actorName };
            return Task.FromResult(Head);
        }

        public Task<MethodLifecycleEvent> AppendLifecycleEventAsync(AppendLifecycleEventRecord record, CancellationToken ct = default) =>
            Task.FromResult(new MethodLifecycleEvent(
                record.EventId, record.MethodId, record.Action, record.FromStatus, record.ToStatus,
                record.FromVersion, record.ToVersion, record.DraftVersion, record.RevisionId,
                record.ActorName, record.AuthMode, record.Reason, record.RequestId, Now));

        public Task<DateTime> GetCurrentUtcTimestampAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState?> LockForNoKeyUpdateAndGetHeadAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState?> LockForShareAndGetHeadAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> LockActiveForShareAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WavelengthScanMethodRevision> GetRevisionRequiredAsync(Guid revisionId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryInsertMethodAsync(InsertMethodRecord record, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpsertDraftAsync(UpsertMethodDraftRecord record, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState?> UpdateDraftHeadAsync(UpdateMethodDraftHeadRecord record, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WavelengthScanMethodRevision> PublishRevisionAsync(PublishMethodRevisionRecord record, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DateTimeOffset?> TryArchiveAsync(Guid methodId, MethodArchiveVersion expected, string actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryRestoreAsync(Guid methodId, long expectedLibraryVersion, string name, Guid? folderId, string actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryDeleteUnpublishedAsync(Guid methodId, long expectedLibraryVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState> UpdateFolderAsync(Guid methodId, Guid? folderId, string? updatedBy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryMoveWithVersionAsync(Guid methodId, long expectedLibraryVersion, Guid? folderId, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryReplaceDraftAsync(Guid methodId, long expectedLibraryVersion, long? expectedDraftVersion, Guid? revisionId, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetFavoriteAsync(Guid methodId, MethodVerifiedPrincipal owner, bool isFavorite, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodCreateReceiptRecord?> ReadCreateReceiptAsync(Guid requestId, MethodVerifiedPrincipal? principal, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasConflictingCreateReceiptAsync(Guid requestId, bool isLegacy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task InsertCreateReceiptAsync(Guid requestId, string requestJson, string responseJson, MethodVerifiedPrincipal? principal, byte[]? digest, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodPublishReceiptRecord?> ReadPublishReceiptAsync(Guid requestId, string actorKey, MethodVerifiedPrincipal? principal, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasConflictingPublishReceiptAsync(Guid requestId, bool isLegacy, string anonymousActorKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task InsertPublishReceiptAsync(string actorKey, Guid requestId, long? expectedLibraryVersion, Guid methodId, long draftVersion, Guid revisionId, MethodVerifiedPrincipal? principal, byte[]? digest, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
