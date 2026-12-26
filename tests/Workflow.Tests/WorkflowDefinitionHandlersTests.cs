using System.Data;
using System.Data.Common;
using System.Text.Json;
using FlowPilot.Modules.Workflow.Application.Definitions;
using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace Workflow.Tests;

public sealed class WorkflowDefinitionHandlersTests
{
    private const string CustomWorkflowId = "custom-uv-analysis";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task GetDraft_ReturnsExistingDraftWithoutOpeningUnitOfWork()
    {
        var draft = new WorkflowDraft(3, CustomDefinition(CustomWorkflowId), Positions(), null);
        var reads = new FakeReadQueries { Draft = draft };
        var uow = new FakeUnitOfWork();
        var handler = new GetWorkflowDraftHandler(reads, uow);

        var result = await handler.HandleAsync(CustomWorkflowId);

        Assert.Same(draft, result);
        Assert.Equal(0, uow.BeginCalls);
    }

    [Fact]
    public async Task GetDraft_UnknownWorkflowReturnsNullWithoutOpeningUnitOfWork()
    {
        var reads = new FakeReadQueries { Draft = null };
        var uow = new FakeUnitOfWork();
        var handler = new GetWorkflowDraftHandler(reads, uow);

        var result = await handler.HandleAsync("missing-workflow");

        Assert.Null(result);
        Assert.Equal(0, uow.BeginCalls);
    }

    [Fact]
    public async Task GetDraft_MissingChiantiDraftSeedsViaUnitOfWork()
    {
        var tx = new FakeTransaction();
        tx.Definitions.StoredDraft = new(
            ChiantiWorkflow.InitialDraft.Version,
            WorkflowFormulas.FormatVersion,
            ChiantiWorkflow.InitialDraft.Definition,
            ChiantiWorkflow.InitialDraft.Positions);
        var reads = new FakeReadQueries { Draft = null };
        var uow = new FakeUnitOfWork(tx);
        var handler = new GetWorkflowDraftHandler(reads, uow);

        var result = await handler.HandleAsync(ChiantiWorkflow.DefinitionId);

        Assert.NotNull(result);
        Assert.Equal(ChiantiWorkflow.DefinitionId, result!.Definition.DefinitionId);
        Assert.Equal(1, uow.BeginCalls);
        Assert.True(tx.Definitions.EnsuredDraft);
        Assert.True(tx.Committed);
    }

    [Fact]
    public async Task RevisionsService_UsesReadQueriesWithoutUnitOfWork()
    {
        var revision = SampleRevision(ChiantiWorkflow.DefinitionId, 1);
        var reads = new FakeReadQueries
        {
            Revision = revision,
            LatestRevision = revision,
            Revisions = [new(revision.RevisionId, revision.DefinitionId, 1, 1, revision.PublishedAtUtc)],
        };
        var service = new WorkflowRevisionsService(reads);

        Assert.Same(revision, await service.GetRevisionAsync(revision.RevisionId));
        Assert.Same(revision, await service.GetLatestRevisionAsync());
        Assert.Single(await service.ListRevisionsAsync());
        Assert.Equal(ChiantiWorkflow.DefinitionId, reads.LastWorkflowId);
    }

    [Fact]
    public async Task SaveDraft_SupportsArbitraryWorkflowId()
    {
        var definition = CustomDefinition(CustomWorkflowId);
        var tx = new FakeTransaction();
        tx.Definitions.UpdateDraftResult = 2;
        var uow = new FakeUnitOfWork(tx);
        var handler = new SaveWorkflowDraftHandler(uow);

        var result = await handler.HandleAsync(CustomWorkflowId, new(1, definition, Positions()));

        Assert.Null(result.Issues);
        Assert.Null(result.CurrentVersion);
        Assert.NotNull(result.Draft);
        Assert.Equal(2, result.Draft!.Version);
        Assert.Equal(CustomWorkflowId, result.Draft.Definition.DefinitionId);
        Assert.Equal(CustomWorkflowId, tx.Definitions.LastUpdatedWorkflowId);
        Assert.True(tx.Committed);
    }

    [Fact]
    public async Task SaveDraft_RejectsMismatchedDefinitionIdWithoutOpeningUnitOfWork()
    {
        var uow = new FakeUnitOfWork();
        var handler = new SaveWorkflowDraftHandler(uow);

        var result = await handler.HandleAsync(
            CustomWorkflowId,
            new(1, CustomDefinition("other-workflow"), Positions()));

        Assert.NotNull(result.Issues);
        Assert.Contains(result.Issues!, issue => issue.Code == "InvalidDefinition");
        Assert.Equal(0, uow.BeginCalls);
    }

    [Fact]
    public async Task Publish_SupportsArbitraryWorkflowIdAcquiresBindingLockAndCommits()
    {
        var definition = CustomDefinition(CustomWorkflowId);
        var tx = new FakeTransaction();
        tx.Definitions.StoredDraft = new(4, WorkflowFormulas.FormatVersion, definition, Positions());
        var uow = new FakeUnitOfWork(tx);
        var handler = new PublishWorkflowHandler(uow, new FakeDependencies(), new FakeFormulaValidator());

        var result = await handler.HandleAsync(CustomWorkflowId, expectedVersion: 4, publishedBy: "alice");

        Assert.Null(result.Issues);
        Assert.Null(result.CurrentVersion);
        Assert.NotNull(result.Revision);
        Assert.Equal(CustomWorkflowId, result.Revision!.DefinitionId);
        Assert.Equal(4, result.Revision.DraftVersion);
        Assert.Equal("alice", result.Revision.PublishedBy);
        Assert.Equal(["methods.binding"], tx.AcquiredSharedLocks);
        Assert.True(tx.Committed);
    }

    [Fact]
    public async Task Publish_ReplaysExistingRevisionIdempotently()
    {
        var existing = SampleRevision(CustomWorkflowId, draftVersion: 4);
        var tx = new FakeTransaction();
        tx.Definitions.ExistingRevisionByDraft = existing;
        var uow = new FakeUnitOfWork(tx);
        var handler = new PublishWorkflowHandler(uow, new FakeDependencies(), new FakeFormulaValidator());

        var result = await handler.HandleAsync(CustomWorkflowId, expectedVersion: 4);

        Assert.Same(existing, result.Revision);
        Assert.Empty(tx.AcquiredSharedLocks);
        Assert.False(tx.Definitions.InsertedRevision);
        Assert.True(tx.Committed);
    }

    [Fact]
    public async Task Publish_ReturnsCurrentVersionOnConflictWithoutCommitting()
    {
        var tx = new FakeTransaction();
        tx.Definitions.StoredDraft = new(7, WorkflowFormulas.FormatVersion, CustomDefinition(CustomWorkflowId), Positions());
        var uow = new FakeUnitOfWork(tx);
        var handler = new PublishWorkflowHandler(uow, new FakeDependencies(), new FakeFormulaValidator());

        var result = await handler.HandleAsync(CustomWorkflowId, expectedVersion: 4);

        Assert.Equal(7, result.CurrentVersion);
        Assert.Null(result.Revision);
        Assert.False(tx.Committed);
        Assert.True(tx.Disposed);
    }

    private static WorkflowDefinition CustomDefinition(string workflowId) =>
        new(
            1,
            workflowId,
            "Custom UV Workflow",
            [
                new("prepare", "Prepare", WorkflowNodeTypes.ManualConfirm, ChiantiWorkflow.NodeVersion,
                    JsonSerializer.SerializeToElement(new { instruction = "Ready", role = WorkflowStepRoles.Preparation }, WebJson)),
                new("scan", "Scan", WorkflowNodeTypes.MeasurementScan, ChiantiWorkflow.NodeVersion,
                    JsonSerializer.SerializeToElement(new { methodRevisionId = Guid.NewGuid().ToString("D") }, WebJson)),
                new("calc", "Calc", WorkflowNodeTypes.ProcessingScientific, ChiantiWorkflow.NodeVersion,
                    JsonSerializer.SerializeToElement(new WorkflowFormula([], [new("Peak", "YVal(420)", true, "Abs")]), WebJson)),
                new("register", "Register", WorkflowNodeTypes.ResultRegister, ChiantiWorkflow.NodeVersion,
                    JsonSerializer.SerializeToElement(new { }, WebJson)),
            ],
            [
                new("e1", "prepare", "scan"),
                new("e2", "scan", "calc"),
                new("e3", "calc", "register"),
            ],
            [
                new(new("scan", "spectrum"), new("calc", "spectrum")),
                new(new("calc", "result"), new("register", "results")),
            ]);

    private static Dictionary<string, WorkflowPosition> Positions() => new(StringComparer.Ordinal)
    {
        ["prepare"] = new(0, 0),
        ["scan"] = new(100, 0),
        ["calc"] = new(200, 0),
        ["register"] = new(300, 0),
    };

    private static WorkflowRevision SampleRevision(string workflowId, long draftVersion) =>
        new(
            Guid.NewGuid(),
            workflowId,
            1,
            draftVersion,
            DateTimeOffset.UtcNow,
            new WorkflowExecutionPlan("Plan", [], [], WorkflowFormulas.FormatVersion, []),
            "tester");

    private sealed class FakeDependencies : IWorkflowDependencyLookup
    {
        public Task<WorkflowMethodLookupResult> LookupMethodRevisionAsync(Guid methodRevisionId, CancellationToken ct = default) =>
            Task.FromResult(new WorkflowMethodLookupResult(
                WorkflowMethodLookupStatus.Published,
                new WorkflowScan(methodRevisionId, Guid.NewGuid(), "M1", "Scan Method", 1, 400, 700, 1, 1, "Abs", "Abs", 301)));

        public Task<WorkflowProcessingConfigSummary?> LookupProcessingConfigAsync(string configId, CancellationToken ct = default) =>
            Task.FromResult<WorkflowProcessingConfigSummary?>(null);
    }

    private sealed class FakeFormulaValidator : IWorkflowFormulaValidator
    {
        public WorkflowFormulaAnalysis Analyze(string nodeId, WorkflowFormula formula, WorkflowScan? scan) =>
            new([], scan?.ResultUnit ?? "Abs", "double", "proc", "1", "1", "1", []);

        public void RequireExecutable(WorkflowProcessingConfigSnapshot snapshot)
        {
        }
    }

    private sealed class FakeReadQueries : IWorkflowReadQueries
    {
        public string? LastWorkflowId { get; private set; }
        public WorkflowDraft? Draft { get; set; }
        public WorkflowRevision? Revision { get; set; }
        public WorkflowRevision? LatestRevision { get; set; }
        public IReadOnlyList<WorkflowRevisionSummary> Revisions { get; set; } = [];

        public Task<WorkflowDraft?> GetDraftAsync(string workflowId, CancellationToken ct = default)
        {
            LastWorkflowId = workflowId;
            return Task.FromResult(Draft);
        }

        public Task<WorkflowRevision?> GetRevisionAsync(string workflowId, Guid revisionId, CancellationToken ct = default)
        {
            LastWorkflowId = workflowId;
            return Task.FromResult(Revision);
        }

        public Task<WorkflowRevision?> GetLatestRevisionAsync(string workflowId, CancellationToken ct = default)
        {
            LastWorkflowId = workflowId;
            return Task.FromResult(LatestRevision);
        }

        public Task<WorkflowRevisionSummary?> GetLatestRevisionSummaryAsync(string workflowId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkflowRevisionSummary>> ListRevisionsAsync(string workflowId, CancellationToken ct = default)
        {
            LastWorkflowId = workflowId;
            return Task.FromResult(Revisions);
        }

        public Task<WorkflowMethodReferences> FindMethodReferencesAsync(Guid methodId, Guid[] methodRevisionIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkflowStoredRun?> GetRunAsync(string workflowId, Guid runId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkflowRunSummary>> ListRunsAsync(string workflowId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListUnsettledScanRunIdsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListPendingResultRunIdsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeUnitOfWork(FakeTransaction? tx = null) : IWorkflowUnitOfWork
    {
        public int BeginCalls { get; private set; }

        public Task<IWorkflowTransaction> BeginAsync(
            IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
            bool durableCommit = false,
            CancellationToken ct = default)
        {
            BeginCalls++;
            return Task.FromResult<IWorkflowTransaction>(tx ?? throw new InvalidOperationException("No transaction configured."));
        }
    }

    private sealed class FakeTransaction : IWorkflowTransaction
    {
        public FakeDefinitionRepository Definitions { get; } = new();
        public List<string> AcquiredSharedLocks { get; } = [];
        public bool Committed { get; private set; }
        public bool Disposed { get; private set; }

        public DbTransaction DbTransaction => throw new NotSupportedException();
        IWorkflowDefinitionRepository IWorkflowTransaction.Definitions => Definitions;
        public IWorkflowRunRepository Runs => throw new NotSupportedException();

        public Task AcquireAdvisoryLockSharedAsync(string lockKey, CancellationToken ct = default)
        {
            AcquiredSharedLocks.Add(lockKey);
            return Task.CompletedTask;
        }

        public Task CommitAsync(CancellationToken ct = default)
        {
            Committed = true;
            return Task.CompletedTask;
        }

        public Task RollbackAsync(CancellationToken ct = default) => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeDefinitionRepository : IWorkflowDefinitionRepository
    {
        public bool EnsuredDraft { get; private set; }
        public bool InsertedRevision { get; private set; }
        public string? LastUpdatedWorkflowId { get; private set; }
        public WorkflowStoredDraft? StoredDraft { get; set; }
        public long? UpdateDraftResult { get; set; }
        public WorkflowRevision? ExistingRevisionByDraft { get; set; }

        public Task EnsureDraftExistsAsync(WorkflowDraft initialDraft, int formatVersion, CancellationToken ct = default)
        {
            EnsuredDraft = true;
            return Task.CompletedTask;
        }

        public Task<WorkflowStoredDraft?> GetDraftAsync(string workflowId, bool forUpdate = false, CancellationToken ct = default) =>
            Task.FromResult(StoredDraft);

        public Task<long?> TryUpdateDraftAsync(
            string workflowId,
            long expectedVersion,
            int formatVersion,
            WorkflowDefinition definition,
            IReadOnlyDictionary<string, WorkflowPosition> positions,
            CancellationToken ct = default)
        {
            LastUpdatedWorkflowId = workflowId;
            return Task.FromResult(UpdateDraftResult);
        }

        public Task<WorkflowRevision?> GetRevisionByDraftVersionAsync(string workflowId, long draftVersion, CancellationToken ct = default) =>
            Task.FromResult(ExistingRevisionByDraft);

        public Task<WorkflowRevisionSummary?> GetLatestRevisionSummaryAsync(string workflowId, CancellationToken ct = default) =>
            Task.FromResult<WorkflowRevisionSummary?>(null);

        public Task<WorkflowRevision> InsertRevisionAsync(
            Guid revisionId,
            string workflowId,
            long draftVersion,
            WorkflowExecutionPlan plan,
            string? publishedBy,
            CancellationToken ct = default)
        {
            InsertedRevision = true;
            return Task.FromResult(new WorkflowRevision(revisionId, workflowId, 1, draftVersion, DateTimeOffset.UtcNow, plan, publishedBy));
        }
    }
}
