using System.Data;
using System.Data.Common;
using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Application.Runs;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace Workflow.Tests;

public sealed class WorkflowRunHandlersTests
{
    private const string CustomWorkflowId = "custom-colour-flow";

    [Fact]
    public async Task GetRun_PreservesStoredDefinitionIdWithoutOpeningUnitOfWork()
    {
        var run = CreateStoredRun(CustomWorkflowId, WorkflowRunStatus.PendingScan, "scan");
        var reads = new FakeReadQueries { Run = run };
        var sampleInputs = new FakeSampleInputStore();
        var handler = new GetWorkflowRunHandler(reads, sampleInputs);

        var result = await handler.HandleAsync(CustomWorkflowId, run.RunId);

        Assert.NotNull(result);
        Assert.Equal(CustomWorkflowId, result!.Revision.DefinitionId);
        Assert.Equal(CustomWorkflowId, reads.LastWorkflowId);
        Assert.Equal(0, sampleInputs.ReadCalls);
    }

    [Fact]
    public async Task ConfirmPreparation_SharesWorkflowDbTransactionWithSampleInputStore()
    {
        var run = CreateStoredRun(
            CustomWorkflowId,
            WorkflowRunStatus.WaitingForPreparation,
            "prepare",
            sampleFields: [new("PathLength", "number", "mm")],
            sampleRowId: Guid.NewGuid());
        var waitId = run.Waits[0].WaitId;
        var responseKey = Guid.NewGuid();
        var sharedTx = new StubDbTransaction();
        var tx = new FakeTransaction(sharedTx)
        {
            RunForUpdate = run,
            WaitById = run.Waits[0],
        };
        var uow = new FakeUnitOfWork(tx);
        var sampleInputs = new FakeSampleInputStore { TryAddResult = true };
        var handler = new ConfirmWorkflowPreparationHandler(uow, sampleInputs);

        var result = await handler.HandleAsync(
            CustomWorkflowId,
            run.RunId,
            waitId,
            responseKey,
            "operator",
            sampleInput: new(run.SampleRowId!.Value, [new("PathLength", "mm", 10.0)]));

        Assert.Equal(WorkflowPreparationStatus.Confirmed, result.Status);
        Assert.NotNull(result.Receipt?.SampleInput);
        Assert.True(uow.LastDurableCommit);
        Assert.Same(sharedTx, sampleInputs.LastWriteTransaction);
        Assert.True(tx.Committed);
    }

    [Fact]
    public async Task ConfirmPreparation_RollsBackWhenSampleInputStoreReportsConflict()
    {
        var run = CreateStoredRun(
            CustomWorkflowId,
            WorkflowRunStatus.WaitingForPreparation,
            "prepare",
            sampleFields: [new("PathLength", "number", "mm")],
            sampleRowId: Guid.NewGuid());
        var sharedTx = new StubDbTransaction();
        var tx = new FakeTransaction(sharedTx)
        {
            RunForUpdate = run,
            WaitById = run.Waits[0],
        };
        var uow = new FakeUnitOfWork(tx);
        var sampleInputs = new FakeSampleInputStore { TryAddResult = false };
        var handler = new ConfirmWorkflowPreparationHandler(uow, sampleInputs);

        var result = await handler.HandleAsync(
            CustomWorkflowId,
            run.RunId,
            run.Waits[0].WaitId,
            Guid.NewGuid(),
            "operator",
            sampleInput: new(run.SampleRowId!.Value, [new("PathLength", "mm", 10.0)]));

        Assert.Equal(WorkflowPreparationStatus.ResponseConflict, result.Status);
        Assert.Same(sharedTx, sampleInputs.LastWriteTransaction);
        Assert.False(tx.Committed);
        Assert.True(tx.Disposed);
    }

    [Fact]
    public async Task SaveCalculationOutcome_AdvancesToReviewAndInsertsWaitViaUnitOfWork()
    {
        var reviewStep = new WorkflowPlanStep("review", "Review", WorkflowNodeTypes.ManualConfirm, ChiantiWorkflow.NodeVersion,
            ManualConfirmation: new("Verify result", WorkflowStepRoles.Review));
        var calcStep = new WorkflowPlanStep("calc", "Calc", WorkflowNodeTypes.ProcessingScientific, ChiantiWorkflow.NodeVersion,
            Processing: new("cfg", "Calc", "rev1", "Abs"));
        var run = CreateStoredRun(CustomWorkflowId, WorkflowRunStatus.PendingCalculation, "calc",
            customSteps: [calcStep, reviewStep]);
        var work = new WorkflowResultWork(
            run.RunId,
            calcStep,
            reviewStep,
            ProcessingInput: new(
                "calc",
                "Calc",
                "cfg",
                10,
                "scan",
                new("inst-1", "Lambda", "SN-1", true),
                new(Guid.NewGuid(), Guid.NewGuid()),
                new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Completed", "Full", 10, 10, Guid.NewGuid()),
                null));
        var tx = new FakeTransaction(new StubDbTransaction()) { SaveCalculationResult = true };
        var reads = new FakeReadQueries { Run = run };
        var uow = new FakeUnitOfWork(tx);
        var handler = new WorkflowResultHandlers(reads, uow);

        await handler.SaveCalculationOutcomeAsync(
            CustomWorkflowId,
            work,
            "calc",
            new WorkflowResultExecution(Guid.NewGuid()));

        Assert.True(uow.LastDurableCommit);
        Assert.Equal(WorkflowRunStatus.WaitingForReview, tx.LastCalculationNewStatus);
        Assert.Equal("review", tx.LastCalculationNewNodeId);
        Assert.Single(tx.InsertedWaits);
        Assert.Equal("review", tx.InsertedWaits[0].Id);
        Assert.True(tx.Committed);
    }

    [Fact]
    public async Task RegisterResult_RollsBackWhenOptimisticUpdateLosesRace()
    {
        var regStep = new WorkflowPlanStep("register", "Register", WorkflowNodeTypes.ResultRegister, ChiantiWorkflow.NodeVersion);
        var run = CreateStoredRun(CustomWorkflowId, WorkflowRunStatus.PendingRegistration, "register", customSteps: [regStep]);
        var work = new WorkflowResultWork(run.RunId, regStep, null);
        var tx = new FakeTransaction(new StubDbTransaction()) { RegisterResult = false };
        var reads = new FakeReadQueries { Run = run };
        var uow = new FakeUnitOfWork(tx);
        var handler = new WorkflowResultHandlers(reads, uow);

        await handler.RegisterResultAsync(CustomWorkflowId, work, [Guid.NewGuid()], null);

        Assert.True(tx.RolledBack);
        Assert.False(tx.Committed);
    }

    private static WorkflowStoredRun CreateStoredRun(
        string workflowId,
        WorkflowRunStatus status,
        string currentNodeId,
        IReadOnlyList<WorkflowNumericVariable>? sampleFields = null,
        Guid? sampleRowId = null,
        IReadOnlyList<WorkflowPlanStep>? customSteps = null)
    {
        var runId = Guid.NewGuid();
        var steps = customSteps ??
        [
            new WorkflowPlanStep("prepare", "Prepare", WorkflowNodeTypes.ManualConfirm, ChiantiWorkflow.NodeVersion,
                ManualConfirmation: new("Prep", WorkflowStepRoles.Preparation)),
            new WorkflowPlanStep("scan", "Scan", WorkflowNodeTypes.MeasurementScan, ChiantiWorkflow.NodeVersion,
                Scan: new(Guid.NewGuid(), Guid.NewGuid(), "M1", "Method", 1, 400, 700, 1, 1, "Abs", "Abs", 301)),
            new WorkflowPlanStep("register", "Register", WorkflowNodeTypes.ResultRegister, ChiantiWorkflow.NodeVersion),
        ];
        var plan = new WorkflowExecutionPlan("Plan", steps, [], WorkflowFormulas.FormatVersion, sampleFields ?? []);
        var waits = new[]
        {
            new WorkflowStoredWait(Guid.NewGuid(), runId, "prepare", "Prepare", WorkflowStepRoles.Preparation, "Prep", null, null, null, null),
        };
        return new(
            runId,
            workflowId,
            Guid.NewGuid(),
            "Sample A",
            status.ToString(),
            DateTime.UtcNow,
            Guid.NewGuid(),
            1,
            2,
            DateTime.UtcNow,
            "alice",
            plan,
            currentNodeId,
            sampleRowId,
            waits,
            [],
            null,
            [],
            null);
    }

    private sealed class FakeReadQueries : IWorkflowReadQueries
    {
        public string? LastWorkflowId { get; private set; }
        public WorkflowStoredRun? Run { get; set; }

        public Task<WorkflowStoredRun?> GetRunAsync(string workflowId, Guid runId, CancellationToken ct = default)
        {
            LastWorkflowId = workflowId;
            return Task.FromResult(Run);
        }

        public Task<WorkflowDraft?> GetDraftAsync(string workflowId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkflowRevision?> GetRevisionAsync(string workflowId, Guid revisionId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkflowRevision?> GetLatestRevisionAsync(string workflowId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkflowRevisionSummary?> GetLatestRevisionSummaryAsync(string workflowId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkflowRevisionSummary>> ListRevisionsAsync(string workflowId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkflowMethodReferences> FindMethodReferencesAsync(Guid methodId, Guid[] methodRevisionIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkflowRunSummary>> ListRunsAsync(string workflowId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListUnsettledScanRunIdsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListPendingResultRunIdsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeSampleInputStore : IWorkflowSampleInputStore
    {
        public int ReadCalls { get; private set; }
        public bool TryAddResult { get; set; } = true;
        public DbTransaction? LastWriteTransaction { get; private set; }

        public Task<WorkflowSampleInputEvidence?> ReadAsync(Guid analysisScopeId, DbTransaction? transaction, CancellationToken ct)
        {
            ReadCalls++;
            return Task.FromResult<WorkflowSampleInputEvidence?>(null);
        }

        public Task<bool> TryAddAsync(WorkflowSampleInputEvidence evidence, DbTransaction transaction, CancellationToken ct)
        {
            LastWriteTransaction = transaction;
            return Task.FromResult(TryAddResult);
        }
    }

    private sealed class FakeUnitOfWork(FakeTransaction tx) : IWorkflowUnitOfWork
    {
        public bool LastDurableCommit { get; private set; }

        public Task<IWorkflowTransaction> BeginAsync(
            IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
            bool durableCommit = false,
            CancellationToken ct = default)
        {
            LastDurableCommit = durableCommit;
            return Task.FromResult<IWorkflowTransaction>(tx);
        }
    }

    private sealed class FakeTransaction(DbTransaction dbTx) : IWorkflowTransaction, IWorkflowRunRepository
    {
        public WorkflowStoredRun? RunForUpdate { get; set; }
        public WorkflowStoredWait? WaitById { get; set; }
        public bool SaveCalculationResult { get; set; }
        public bool RegisterResult { get; set; }
        public WorkflowRunStatus? LastCalculationNewStatus { get; private set; }
        public string? LastCalculationNewNodeId { get; private set; }
        public List<WorkflowPlanStep> InsertedWaits { get; } = [];
        public bool Committed { get; private set; }
        public bool RolledBack { get; private set; }
        public bool Disposed { get; private set; }

        public DbTransaction DbTransaction { get; } = dbTx;
        public IWorkflowDefinitionRepository Definitions => throw new NotSupportedException();
        public IWorkflowRunRepository Runs => this;

        public Task AcquireAdvisoryLockSharedAsync(string lockKey, CancellationToken ct = default) => Task.CompletedTask;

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

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        public Task InsertRunAsync(Guid runId, Guid revisionId, WorkflowSampleSnapshot sample, WorkflowRunStatus status, string currentNodeId, Guid? preparationWaitId, CancellationToken ct = default) => Task.CompletedTask;

        public Task InsertWaitAsync(Guid runId, Guid waitId, WorkflowPlanStep step, CancellationToken ct = default)
        {
            InsertedWaits.Add(step);
            return Task.CompletedTask;
        }

        public Task<WorkflowStoredRun?> GetRunForUpdateAsync(string workflowId, Guid runId, CancellationToken ct = default) => Task.FromResult(RunForUpdate);
        public Task<IReadOnlyList<WorkflowStoredWait>> ReadWaitsAsync(Guid runId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WorkflowStoredWait>>([]);
        public Task<WorkflowStoredWait?> GetWaitByIdAsync(Guid runId, Guid waitId, CancellationToken ct = default) => Task.FromResult(WaitById);

        public Task<DateTime?> TryConfirmWaitAsync(Guid runId, Guid waitId, Guid responseKey, string operatorName, string nextNodeId, CancellationToken ct = default) =>
            Task.FromResult<DateTime?>(DateTime.UtcNow);

        public Task<bool> TryUpdateRunAfterWaitConfirmationAsync(Guid runId, string waitNodeId, string expectedStatus, bool isPreparation, Guid responseKey, string operatorName, DateTime confirmedAtUtc, WorkflowRunStatus nextStatus, string nextNodeId, WorkflowScanExecution? newScan, IReadOnlyList<WorkflowScanExecution> updatedScans, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<bool> TryClaimScanAsync(Guid runId, string currentNodeId, IReadOnlyList<WorkflowScanExecution> previousScans, WorkflowScanExecution scan, IReadOnlyList<WorkflowScanExecution> updatedScans, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> TryRejectScanSubmissionAsync(Guid runId, IReadOnlyList<WorkflowScanExecution> previousScans, WorkflowScanExecution rejected, IReadOnlyList<WorkflowScanExecution> updatedScans, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> TrySaveScanProgressAsync(Guid runId, IReadOnlyList<WorkflowScanExecution> previousScans, WorkflowScanExecution current, IReadOnlyList<WorkflowScanExecution> updatedScans, WorkflowRunStatus status, string nextNodeId, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> TrySaveCalculationOutcomeAsync(Guid runId, string expectedStatus, string expectedNodeId, IReadOnlyList<WorkflowCalculationExecution> previousCalcs, WorkflowResultExecution result, IReadOnlyList<WorkflowCalculationExecution> updatedCalcs, WorkflowRunStatus newStatus, string newNodeId, CancellationToken ct = default)
        {
            LastCalculationNewStatus = newStatus;
            LastCalculationNewNodeId = newNodeId;
            return Task.FromResult(SaveCalculationResult);
        }

        public Task<bool> TryRegisterResultAsync(Guid runId, string registrationNodeId, WorkflowRegistrationExecution registration, CancellationToken ct = default) =>
            Task.FromResult(RegisterResult);
    }

    private sealed class StubDbTransaction : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection? DbConnection => null;
        public override void Commit() => throw new NotSupportedException();
        public override void Rollback() => throw new NotSupportedException();
    }
}
