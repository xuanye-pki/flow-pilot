using System.Data;
using FlowPilot.Modules.Methods.Application.Archive;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;

namespace Methods.Tests;

public sealed class ArchiveMethodHandlerTests
{
    private static readonly MethodArchiveVersion BaseVersion = new(2, 5, Guid.NewGuid(), Guid.NewGuid());
    private static readonly Guid[] BasePublishedRevs = [Guid.NewGuid()];
    private static readonly MethodWorkflowReferences BaseRefs = new(
        [Guid.NewGuid()],
        [new("wf-main", 1)]);

    [Theory]
    [InlineData(MethodLibraryError.MethodNotFound)]
    [InlineData(MethodLibraryError.MethodArchived)]
    [InlineData(MethodLibraryError.MethodReadOnly)]
    public async Task PreviewArchive_PropagatesSourceErrorsWithoutOpeningUnitOfWork(MethodLibraryError error)
    {
        var uow = new FakeUnitOfWork();
        var reads = new FakeReadQueries { NextArchiveSource = new(Error: error) };
        var workflows = new FakeWorkflowRefs();
        var handler = new PreviewMethodArchiveHandler(reads, workflows);

        var result = await handler.HandleAsync(Guid.NewGuid());

        Assert.Equal(error, result.Error);
        Assert.Equal(0, uow.BeginCalls);
        Assert.Equal(0, workflows.Calls);
    }

    [Fact]
    public async Task PreviewArchive_ReturnsSnapshotAndWorkflowReferencesWithoutUnitOfWork()
    {
        var methodId = Guid.NewGuid();
        var uow = new FakeUnitOfWork();
        var reads = new FakeReadQueries
        {
            NextArchiveSource = new(Value: new(methodId, "Method A", BaseVersion, BasePublishedRevs)),
        };
        var workflows = new FakeWorkflowRefs { NextRefs = BaseRefs };
        var handler = new PreviewMethodArchiveHandler(reads, workflows);

        var result = await handler.HandleAsync(methodId);

        Assert.Null(result.Error);
        Assert.NotNull(result.Value);
        Assert.Equal(methodId, result.Value!.MethodId);
        Assert.Equal("Method A", result.Value.Name);
        Assert.Equal(BaseVersion, result.Value.Version);
        Assert.Same(BaseRefs, result.Value.References);
        Assert.Equal(0, uow.BeginCalls);
        Assert.Equal(1, workflows.Calls);
    }

    [Theory]
    [InlineData(MethodLibraryError.MethodNotFound)]
    [InlineData(MethodLibraryError.MethodArchived)]
    [InlineData(MethodLibraryError.MethodReadOnly)]
    public async Task Archive_PropagatesInitialSourceErrorWithoutOpeningWriteTransaction(MethodLibraryError error)
    {
        var uow = new FakeUnitOfWork();
        var reads = new FakeReadQueries { NextArchiveSource = new(Error: error) };
        var workflows = new FakeWorkflowRefs();
        var handler = new ArchiveMethodHandler(uow, reads, workflows);

        var result = await handler.HandleAsync(Guid.NewGuid(), BaseVersion, BaseRefs, "admin");

        Assert.Equal(error, result.Error);
        Assert.Equal(0, uow.BeginCalls);
        Assert.Equal(0, workflows.Calls);
    }

    [Fact]
    public async Task Archive_RejectsPreviewVersionMismatch()
    {
        var methodId = Guid.NewGuid();
        var uow = new FakeUnitOfWork();
        var reads = new FakeReadQueries
        {
            NextArchiveSource = new(Value: new(methodId, "Method A", BaseVersion with { LibraryVersion = 99 }, BasePublishedRevs)),
        };
        var workflows = new FakeWorkflowRefs();
        var handler = new ArchiveMethodHandler(uow, reads, workflows);

        var result = await handler.HandleAsync(methodId, BaseVersion, BaseRefs, "admin");

        Assert.Equal(MethodLibraryError.MethodArchiveVersionChanged, result.Error);
        Assert.Equal(0, workflows.Calls);
        Assert.Equal(0, uow.BeginCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Archive_RejectsWorkflowReferenceMismatch(bool changePublished)
    {
        var methodId = Guid.NewGuid();
        var uow = new FakeUnitOfWork();
        var reads = new FakeReadQueries
        {
            NextArchiveSource = new(Value: new(methodId, "Method A", BaseVersion, BasePublishedRevs)),
        };
        var changed = changePublished
            ? new MethodWorkflowReferences([Guid.NewGuid()], BaseRefs.Drafts)
            : new MethodWorkflowReferences(BaseRefs.PublishedWorkflowRevisionIds, [new("wf-main", 2)]);
        var workflows = new FakeWorkflowRefs { NextRefs = changed };
        var handler = new ArchiveMethodHandler(uow, reads, workflows);

        var result = await handler.HandleAsync(methodId, BaseVersion, BaseRefs, "admin");

        Assert.Equal(MethodLibraryError.MethodArchiveReferencesChanged, result.Error);
        Assert.Equal(0, uow.BeginCalls);
    }

    [Theory]
    [InlineData(MethodLibraryError.MethodNotFound, MethodLibraryError.MethodNotFound)]
    [InlineData(MethodLibraryError.MethodArchived, MethodLibraryError.MethodArchived)]
    [InlineData(MethodLibraryError.MethodReadOnly, MethodLibraryError.MethodReadOnly)]
    [InlineData(null, MethodLibraryError.MethodArchiveVersionChanged)]
    public async Task Archive_ClassifiesCasFailureViaPostCommitReRead(
        MethodLibraryError? reReadError,
        MethodLibraryError expectedError)
    {
        var methodId = Guid.NewGuid();
        var tx = new FakeTransaction(tryArchiveResult: null);
        var uow = new FakeUnitOfWork(tx);
        var reads = new FakeReadQueries();
        reads.ArchiveSources.Enqueue(new(Value: new(methodId, "Method A", BaseVersion, BasePublishedRevs)));
        reads.ArchiveSources.Enqueue(reReadError is { } err
            ? new(Error: err)
            : new(Value: new(methodId, "Method A", BaseVersion with { LibraryVersion = BaseVersion.LibraryVersion + 1 }, BasePublishedRevs)));
        var workflows = new FakeWorkflowRefs { NextRefs = BaseRefs };
        var handler = new ArchiveMethodHandler(uow, reads, workflows);

        var result = await handler.HandleAsync(methodId, BaseVersion, BaseRefs, "admin");

        Assert.Equal(expectedError, result.Error);
        Assert.Equal(1, uow.BeginCalls);
        Assert.Equal(["methods.binding"], tx.AcquiredLocks);
        Assert.True(tx.Committed);
        Assert.Equal(2, reads.ArchiveSourceCalls);
    }

    [Fact]
    public async Task Archive_SucceedsWithBindingLockAndReturnsReceipt()
    {
        var methodId = Guid.NewGuid();
        var archivedAt = new DateTimeOffset(2026, 12, 25, 7, 0, 0, TimeSpan.Zero);
        var tx = new FakeTransaction(tryArchiveResult: archivedAt);
        var uow = new FakeUnitOfWork(tx);
        var reads = new FakeReadQueries
        {
            NextArchiveSource = new(Value: new(methodId, "Method A", BaseVersion, BasePublishedRevs)),
        };
        var workflows = new FakeWorkflowRefs { NextRefs = BaseRefs };
        var handler = new ArchiveMethodHandler(uow, reads, workflows);

        var result = await handler.HandleAsync(methodId, BaseVersion, BaseRefs, "operator");

        Assert.Null(result.Error);
        Assert.Equal(new MethodArchiveReceipt(methodId, archivedAt, "operator"), result.Value);
        Assert.Equal(["methods.binding"], tx.AcquiredLocks);
        Assert.True(tx.Committed);
        Assert.Equal(1, reads.ArchiveSourceCalls);
    }

    private sealed class FakeWorkflowRefs : IWorkflowMethodReferenceReader
    {
        public int Calls { get; private set; }
        public MethodWorkflowReferences NextRefs { get; set; } = new([], []);

        public Task<MethodWorkflowReferences> FindMethodReferencesAsync(
            Guid methodId,
            Guid[] publishedMethodRevisionIds,
            CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(NextRefs);
        }
    }

    private sealed class FakeReadQueries : IMethodReadQueries
    {
        public int ArchiveSourceCalls { get; private set; }
        public Queue<MethodLibraryResult<MethodArchiveSource>> ArchiveSources { get; } = new();
        public MethodLibraryResult<MethodArchiveSource>? NextArchiveSource { get; set; }

        public Task<MethodLibraryResult<MethodArchiveSource>> GetArchiveSourceAsync(Guid methodId, CancellationToken ct = default)
        {
            ArchiveSourceCalls++;
            if (ArchiveSources.Count > 0)
            {
                return Task.FromResult(ArchiveSources.Dequeue());
            }

            return Task.FromResult(NextArchiveSource ?? new(Error: MethodLibraryError.MethodNotFound));
        }

        public Task<IReadOnlyList<WavelengthScanMethodSummary>> ListAsync(string? query = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodLibraryPage> BrowseLibraryAsync(MethodLibraryQuery query, MethodVerifiedPrincipal? owner, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WavelengthScanMethodDetail?> GetMethodAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState?> GetMethodHeadAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MethodFolderSummary>> ListFoldersAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodLibraryResult<MethodFolderDeleteImpact>> GetFolderDeleteImpactAsync(Guid folderId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListPublishedRevisionsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WavelengthScanMethodRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodProcessingRevision?> GetProcessingRevisionAsync(Guid methodId, string revision, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MethodLifecycleEvent>?> ListLifecycleEventsAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WavelengthScanMethodDetail?> ReadCreateReceiptAsync(Guid requestId, MethodVerifiedPrincipal principal, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WavelengthScanMethodRevision?> ReadPublishReceiptAsync(Guid requestId, MethodVerifiedPrincipal principal, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> IsMethodArchivedAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeUnitOfWork(FakeTransaction? tx = null) : IMethodsUnitOfWork
    {
        public int BeginCalls { get; private set; }

        public Task<IMethodsTransaction> BeginAsync(IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken ct = default)
        {
            BeginCalls++;
            return Task.FromResult<IMethodsTransaction>(tx ?? throw new InvalidOperationException("No transaction configured."));
        }
    }

    private sealed class FakeTransaction(DateTimeOffset? tryArchiveResult) : IMethodsTransaction, IMethodRepository
    {
        public List<string> AcquiredLocks { get; } = [];
        public bool Committed { get; private set; }
        public IMethodRepository Methods => this;
        public IMethodFolderRepository Folders => throw new NotSupportedException();
        public IMethodReceiptRepository Receipts => throw new NotSupportedException();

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

        public Task RollbackAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<DateTimeOffset?> TryArchiveAsync(Guid methodId, MethodArchiveVersion expected, string actor, CancellationToken ct = default) =>
            Task.FromResult(tryArchiveResult);

        public Task<DateTime> GetCurrentUtcTimestampAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState?> GetHeadAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState?> LockForUpdateAndGetHeadAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState?> LockForNoKeyUpdateAndGetHeadAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState?> LockForShareAndGetHeadAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> LockActiveForShareAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListRevisionSummariesAsync(Guid methodId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WavelengthScanMethodRevision> GetRevisionRequiredAsync(Guid revisionId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryInsertMethodAsync(InsertMethodRecord record, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpsertDraftAsync(UpsertMethodDraftRecord record, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState?> UpdateDraftHeadAsync(UpdateMethodDraftHeadRecord record, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WavelengthScanMethodRevision> PublishRevisionAsync(PublishMethodRevisionRecord record, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryRestoreAsync(Guid methodId, long expectedLibraryVersion, string name, Guid? folderId, string actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryDeleteUnpublishedAsync(Guid methodId, long expectedLibraryVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState> UpdateFolderAsync(Guid methodId, Guid? folderId, string? updatedBy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryMoveWithVersionAsync(Guid methodId, long expectedLibraryVersion, Guid? folderId, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryReplaceDraftAsync(Guid methodId, long expectedLibraryVersion, long? expectedDraftVersion, Guid? revisionId, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetFavoriteAsync(Guid methodId, MethodVerifiedPrincipal owner, bool isFavorite, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodHeadState> UpdateLifecycleStateAsync(Guid methodId, string toStatus, int toVersion, string actorName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MethodLifecycleEvent> AppendLifecycleEventAsync(AppendLifecycleEventRecord record, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
