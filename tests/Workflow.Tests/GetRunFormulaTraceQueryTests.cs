using System.Data.Common;
using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Application.Runs;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace Workflow.Tests;

public sealed class GetRunFormulaTraceQueryTests
{
    private const string CustomWorkflowId = "custom-trace-flow";

    [Fact]
    public async Task GetRevisionTrace_ProjectsFrozenSnapshotAndNormalizesEmptyUnits()
    {
        var revision = CreateRevision(CreateSnapshot());
        var reads = new FakeReadQueries { Revision = revision };
        var query = new GetRunFormulaTraceQuery(reads, new FakeSampleInputStore());

        var result = await query.GetRevisionTraceAsync(CustomWorkflowId, revision.RevisionId, "colour");

        Assert.Equal(WorkflowFormulaTraceStatus.Ok, result.Status);
        Assert.Equal(CustomWorkflowId, reads.LastWorkflowId);
        Assert.NotNull(result.Trace);
        Assert.Equal("colour", result.Trace!.NodeId);
        Assert.Equal("sampleRow", result.Trace.SampleFields[0].Source);
        Assert.Equal("PathLength", result.Trace.SampleFields[0].FieldName);
        Assert.Null(result.Trace.Steps[0].Unit);
        Assert.Equal("Abs", result.Trace.Steps[1].Unit);
    }

    [Fact]
    public async Task GetRevisionTrace_ReturnsNotFoundAndMissingEvidenceBranches()
    {
        var revisionWithoutSnapshot = CreateRevision(snapshot: null);
        var queryMissingRevision = new GetRunFormulaTraceQuery(new FakeReadQueries(), new FakeSampleInputStore());
        Assert.Equal(
            WorkflowFormulaTraceStatus.RevisionNotFound,
            (await queryMissingRevision.GetRevisionTraceAsync(CustomWorkflowId, Guid.NewGuid(), "colour")).Status);

        var queryMissingNode = new GetRunFormulaTraceQuery(new FakeReadQueries { Revision = revisionWithoutSnapshot }, new FakeSampleInputStore());
        Assert.Equal(
            WorkflowFormulaTraceStatus.ProcessingNodeNotFound,
            (await queryMissingNode.GetRevisionTraceAsync(CustomWorkflowId, revisionWithoutSnapshot.RevisionId, "other")).Status);

        Assert.Equal(
            WorkflowFormulaTraceStatus.MissingEvidence,
            (await queryMissingNode.GetRevisionTraceAsync(CustomWorkflowId, revisionWithoutSnapshot.RevisionId, "colour")).Status);
    }

    [Fact]
    public async Task GetRunTrace_ReturnsPendingTraceBeforeCalculationAccepted()
    {
        var revision = CreateRevision(CreateSnapshot());
        var run = CreateRun(revision, nameof(WorkflowRunStatus.PendingCalculation), calculations: []);
        var query = new GetRunFormulaTraceQuery(new FakeReadQueries { Revision = revision, Run = run }, new FakeSampleInputStore());

        var result = await query.GetRunTraceAsync(CustomWorkflowId, run.RunId, "colour", new FakeEvidenceReader());

        Assert.Equal(WorkflowFormulaTraceStatus.Ok, result.Status);
        Assert.NotNull(result.ExecutionTrace);
        Assert.Equal("Pending", result.ExecutionTrace!.Status);
        Assert.Null(result.ExecutionTrace.ActualInputs);
        Assert.Null(result.ExecutionTrace.ExecutedVersions);
    }

    [Fact]
    public async Task GetRunTrace_ReturnsMissingEvidenceWhenCompletedRunLacksCalculation()
    {
        var revision = CreateRevision(CreateSnapshot());
        var run = CreateRun(revision, nameof(WorkflowRunStatus.Completed), calculations: []);
        var query = new GetRunFormulaTraceQuery(new FakeReadQueries { Revision = revision, Run = run }, new FakeSampleInputStore());

        var result = await query.GetRunTraceAsync(CustomWorkflowId, run.RunId, "colour", new FakeEvidenceReader());

        Assert.Equal(WorkflowFormulaTraceStatus.MissingEvidence, result.Status);
    }

    [Theory]
    [InlineData("origin-mismatch")]
    [InlineData("config-mismatch")]
    [InlineData("node-calc-mismatch")]
    [InlineData("sample-scope-mismatch")]
    [InlineData("sample-value-non-positive")]
    [InlineData("missing-provenance")]
    [InlineData("version-basis-mismatch")]
    public async Task GetRunTrace_ReturnsMissingEvidenceForInconsistentCalculationEvidence(string fault)
    {
        var revision = CreateRevision(CreateSnapshot());
        var calcId = Guid.NewGuid();
        var run = CreateRun(
            revision,
            nameof(WorkflowRunStatus.PendingRegistration),
            calculations: [new("colour", "Colour", "cfg", 10, "scan", fault == "node-calc-mismatch" ? Guid.NewGuid() : calcId, "Completed")]);
        var evidence = CreateValidEvidence(run.RunId, calcId) with
        {
            OriginRunId = fault == "origin-mismatch" ? Guid.NewGuid() : run.RunId,
            ConfigMatchesExpectedSnapshot = fault != "config-mismatch",
            SampleInput = fault switch
            {
                "sample-scope-mismatch" => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [new("PathLength", "mm", 10)]),
                "sample-value-non-positive" => new(run.RunId, Guid.NewGuid(), Guid.NewGuid(), [new("PathLength", "mm", 0)]),
                _ => CreateValidSampleInput(run.RunId),
            },
            HasProvenance = fault != "missing-provenance",
            VersionBasisMatches = fault != "version-basis-mismatch",
        };
        var query = new GetRunFormulaTraceQuery(new FakeReadQueries { Revision = revision, Run = run }, new FakeSampleInputStore());

        var result = await query.GetRunTraceAsync(
            CustomWorkflowId, run.RunId, "colour", new FakeEvidenceReader { Evidence = evidence });

        Assert.Equal(WorkflowFormulaTraceStatus.MissingEvidence, result.Status);
    }

    [Fact]
    public async Task GetRunTrace_ReturnsActualInputsAndExecutedVersionsWhenEvidenceMatches()
    {
        var revision = CreateRevision(CreateSnapshot());
        var calcId = Guid.NewGuid();
        var run = CreateRun(
            revision,
            nameof(WorkflowRunStatus.Completed),
            calculations: [new("colour", "Colour", "cfg", 10, "scan", calcId, "Completed")]);
        var evidence = CreateValidEvidence(run.RunId, calcId);
        var query = new GetRunFormulaTraceQuery(new FakeReadQueries { Revision = revision, Run = run }, new FakeSampleInputStore());

        var result = await query.GetRunTraceAsync(
            CustomWorkflowId, run.RunId, "colour", new FakeEvidenceReader { Evidence = evidence });

        Assert.Equal(WorkflowFormulaTraceStatus.Ok, result.Status);
        var execution = Assert.IsType<WorkflowExecutionFormulaTraceData>(result.ExecutionTrace);
        Assert.Equal("Completed", execution.Status);
        Assert.Equal([new WorkflowFormulaTraceActualInput("PathLength", "mm", 10)], execution.ActualInputs);
        Assert.Single(execution.ExecutedVersions!);
    }

    [Fact]
    public async Task GetRegisteredResultTrace_EnforcesRegistrationAndStepRules()
    {
        var revision = CreateRevision(CreateSnapshot());
        var calcId = Guid.NewGuid();

        var uncompletedRun = CreateRun(revision, nameof(WorkflowRunStatus.PendingRegistration), calculations: []);
        var queryUncompleted = new GetRunFormulaTraceQuery(new FakeReadQueries { Revision = revision, Run = uncompletedRun }, new FakeSampleInputStore());
        Assert.Equal(
            WorkflowFormulaTraceStatus.RegisteredStepNotFound,
            (await queryUncompleted.GetRegisteredResultTraceAsync(CustomWorkflowId, uncompletedRun.RunId, calcId, 2, new FakeEvidenceReader())).Status);

        var runMissingRegWithCalc = CreateRun(
            revision,
            nameof(WorkflowRunStatus.Completed),
            calculations: [new("colour", "Colour", "cfg", 10, "scan", calcId, "Completed")],
            registration: null);
        Assert.Equal(
            WorkflowFormulaTraceStatus.MissingEvidence,
            (await new GetRunFormulaTraceQuery(new FakeReadQueries { Revision = revision, Run = runMissingRegWithCalc }, new FakeSampleInputStore())
                .GetRegisteredResultTraceAsync(CustomWorkflowId, runMissingRegWithCalc.RunId, calcId, 2, new FakeEvidenceReader())).Status);

        var runWithNonRegisterableStep = CreateRun(
            revision,
            nameof(WorkflowRunStatus.Completed),
            calculations: [new("colour", "Colour", "cfg", 10, "scan", calcId, "Completed")],
            registration: new("register", DateTimeOffset.UtcNow, [calcId], [new(calcId, "colour", 1, "Factor")]));
        Assert.Equal(
            WorkflowFormulaTraceStatus.MissingEvidence,
            (await new GetRunFormulaTraceQuery(new FakeReadQueries { Revision = revision, Run = runWithNonRegisterableStep }, new FakeSampleInputStore())
                .GetRegisteredResultTraceAsync(CustomWorkflowId, runWithNonRegisterableStep.RunId, calcId, 1, new FakeEvidenceReader { Evidence = CreateValidEvidence(runWithNonRegisterableStep.RunId, calcId) })).Status);

        var validRun = CreateRun(
            revision,
            nameof(WorkflowRunStatus.Completed),
            calculations: [new("colour", "Colour", "cfg", 10, "scan", calcId, "Completed")],
            registration: new("register", DateTimeOffset.UtcNow, [calcId], [new(calcId, "colour", 2, "ColourIntensity")]));
        var validResult = await new GetRunFormulaTraceQuery(new FakeReadQueries { Revision = revision, Run = validRun }, new FakeSampleInputStore())
            .GetRegisteredResultTraceAsync(CustomWorkflowId, validRun.RunId, calcId, 2, new FakeEvidenceReader { Evidence = CreateValidEvidence(validRun.RunId, calcId) });

        Assert.Equal(WorkflowFormulaTraceStatus.Ok, validResult.Status);
        Assert.Equal("colour", validResult.ExecutionTrace!.Trace.NodeId);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("row-mismatch")]
    [InlineData("wait-mismatch")]
    [InlineData("response-mismatch")]
    [InlineData("scope-mismatch")]
    [InlineData("unit-mismatch")]
    [InlineData("value-invalid")]
    public async Task GetRunAndRegisteredResultTrace_RejectMissingOrMismatchedSamplePreparationEvidence(string fault)
    {
        var revision = CreateRevisionWithPreparation(CreateSnapshot());
        var calcId = Guid.NewGuid();
        var waitId = Guid.NewGuid();
        var responseKey = Guid.NewGuid();
        var sampleRowId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var run = CreateRun(
            revision,
            nameof(WorkflowRunStatus.Completed),
            calculations: [new("colour", "Colour", "cfg", 10, "scan", calcId, "Completed")],
            registration: new("register", DateTimeOffset.UtcNow, [calcId], [new(calcId, "colour", 2, "ColourIntensity")]),
            sampleRowId: sampleRowId,
            waits: [new(waitId, runId, "prepare", "Prepare", ChiantiWorkflow.PreparationRole, "Weigh", responseKey, "Operator", DateTime.UtcNow, "colour")],
            runId: runId);

        WorkflowSampleInputEvidence? sampleEvidence = fault == "missing"
            ? null
            : new(
                fault == "scope-mismatch" ? Guid.NewGuid() : run.RunId,
                fault == "wait-mismatch" ? Guid.NewGuid() : waitId,
                fault == "response-mismatch" ? Guid.NewGuid() : responseKey,
                new(
                    fault == "row-mismatch" ? Guid.NewGuid() : sampleRowId,
                    Guid.NewGuid(),
                    [new("PathLength", fault == "unit-mismatch" ? "cm" : "mm", fault == "value-invalid" ? 0 : 10)]));

        var query = new GetRunFormulaTraceQuery(
            new FakeReadQueries { Revision = revision, Run = run },
            new FakeSampleInputStore { Evidence = sampleEvidence });
        var calcEvidence = new FakeEvidenceReader { Evidence = CreateValidEvidence(run.RunId, calcId) };

        var runEx = await Assert.ThrowsAsync<WorkflowCompatibilityException>(() =>
            query.GetRunTraceAsync(CustomWorkflowId, run.RunId, "colour", calcEvidence));
        Assert.Equal("WorkflowSampleInputEvidenceMissing", runEx.Code);

        var resultEx = await Assert.ThrowsAsync<WorkflowCompatibilityException>(() =>
            query.GetRegisteredResultTraceAsync(CustomWorkflowId, run.RunId, calcId, 2, calcEvidence));
        Assert.Equal("WorkflowSampleInputEvidenceMissing", resultEx.Code);
    }

    [Fact]
    public async Task GetRunAndRegisteredResultTrace_SucceedWhenSamplePreparationEvidenceMatches()
    {
        var revision = CreateRevisionWithPreparation(CreateSnapshot());
        var calcId = Guid.NewGuid();
        var waitId = Guid.NewGuid();
        var responseKey = Guid.NewGuid();
        var sampleRowId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var run = CreateRun(
            revision,
            nameof(WorkflowRunStatus.Completed),
            calculations: [new("colour", "Colour", "cfg", 10, "scan", calcId, "Completed")],
            registration: new("register", DateTimeOffset.UtcNow, [calcId], [new(calcId, "colour", 2, "ColourIntensity")]),
            sampleRowId: sampleRowId,
            waits: [new(waitId, runId, "prepare", "Prepare", ChiantiWorkflow.PreparationRole, "Weigh", responseKey, "Operator", DateTime.UtcNow, "colour")],
            runId: runId);
        var sampleEvidence = new WorkflowSampleInputEvidence(
            run.RunId,
            waitId,
            responseKey,
            new(sampleRowId, Guid.NewGuid(), [new("PathLength", "mm", 10)]));

        var query = new GetRunFormulaTraceQuery(
            new FakeReadQueries { Revision = revision, Run = run },
            new FakeSampleInputStore { Evidence = sampleEvidence });
        var calcEvidence = new FakeEvidenceReader { Evidence = CreateValidEvidence(run.RunId, calcId) };

        Assert.Equal(WorkflowFormulaTraceStatus.Ok, (await query.GetRunTraceAsync(CustomWorkflowId, run.RunId, "colour", calcEvidence)).Status);
        Assert.Equal(WorkflowFormulaTraceStatus.Ok, (await query.GetRegisteredResultTraceAsync(CustomWorkflowId, run.RunId, calcId, 2, calcEvidence)).Status);
    }

    private static WorkflowProcessingConfigSnapshot CreateSnapshot() =>
        new(
            FormatVersion: 2,
            ConfigId: "cfg",
            FormulaRevision: "rev1",
            Spectrum: new("Spectrum", "spectrum", "Abs", new("scan", "spectrum")),
            SampleFields: [new("PathLength", "number", "mm")],
            Steps:
            [
                new("Factor", "10 / [PathLength]", false, ""),
                new("ColourIntensity", "YVal(420) * [Factor]", true, "Abs"),
            ],
            NumericPolicy: "double-ieee754",
            ProcessorId: "expr",
            ProcessorVersion: "1",
            ParserVersion: "1",
            ExpressionSemanticsVersion: "1",
            Functions: [new("YVal", 1, "1")]);

    private static WorkflowRevision CreateRevision(WorkflowProcessingConfigSnapshot? snapshot) =>
        new(
            Guid.NewGuid(),
            CustomWorkflowId,
            1,
            1,
            DateTimeOffset.UtcNow,
            new(
                "Test Workflow",
                [new("colour", "Colour", WorkflowNodeTypes.ProcessingScientific, "1", Processing: new("cfg", "Colour", "rev1", "Abs", ProcessingConfigSnapshot: snapshot))],
                [],
                2,
                [new("PathLength", "number", "mm")]));

    private static WorkflowRevision CreateRevisionWithPreparation(WorkflowProcessingConfigSnapshot snapshot) =>
        new(
            Guid.NewGuid(),
            CustomWorkflowId,
            1,
            1,
            DateTimeOffset.UtcNow,
            new(
                "Test Workflow",
                [
                    new("prepare", "Prepare", ChiantiWorkflow.Manual, "1", ManualConfirmation: new("Weigh", ChiantiWorkflow.PreparationRole)),
                    new("colour", "Colour", WorkflowNodeTypes.ProcessingScientific, "1", Processing: new("cfg", "Colour", "rev1", "Abs", ProcessingConfigSnapshot: snapshot)),
                ],
                [],
                2,
                [new("PathLength", "number", "mm")]));

    private static WorkflowStoredRun CreateRun(
        WorkflowRevision revision,
        string status,
        IReadOnlyList<WorkflowCalculationExecution> calculations,
        WorkflowRegistrationExecution? registration = null,
        Guid? sampleRowId = null,
        IReadOnlyList<WorkflowStoredWait>? waits = null,
        Guid? runId = null) =>
        new(
            runId ?? Guid.NewGuid(),
            CustomWorkflowId,
            Guid.NewGuid(),
            "Sample A",
            status,
            DateTime.UtcNow,
            revision.RevisionId,
            revision.RevisionNumber,
            revision.DraftVersion,
            revision.PublishedAtUtc.UtcDateTime,
            null,
            revision.Plan,
            "colour",
            sampleRowId ?? Guid.NewGuid(),
            waits ?? [],
            [],
            null,
            calculations,
            registration);

    private static WorkflowCalculationSampleInputEvidence CreateValidSampleInput(Guid runId) =>
        new(runId, Guid.NewGuid(), Guid.NewGuid(), [new("PathLength", "mm", 10)]);

    private static WorkflowCalculationEvidence CreateValidEvidence(Guid runId, Guid calcId) =>
        new(
            calcId,
            runId,
            "colour",
            "Completed",
            ConfigMatchesExpectedSnapshot: true,
            SampleInput: CreateValidSampleInput(runId),
            HasProvenance: true,
            VersionBasisMatches: true,
            ExecutedVersions: [new("expr", "1", "1", "1", [new("YVal", 1, "1")])]);

    private sealed class FakeReadQueries : IWorkflowReadQueries
    {
        public string? LastWorkflowId { get; private set; }
        public WorkflowRevision? Revision { get; init; }
        public WorkflowStoredRun? Run { get; init; }

        public Task<WorkflowDraft?> GetDraftAsync(string workflowId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<WorkflowRevision?> GetRevisionAsync(string workflowId, Guid revisionId, CancellationToken ct = default)
        {
            LastWorkflowId = workflowId;
            return Task.FromResult(Revision is not null && Revision.RevisionId == revisionId ? Revision : null);
        }

        public Task<WorkflowRevision?> GetLatestRevisionAsync(string workflowId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<WorkflowRevisionSummary?> GetLatestRevisionSummaryAsync(string workflowId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<WorkflowRevisionSummary>> ListRevisionsAsync(string workflowId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<WorkflowMethodReferences> FindMethodReferencesAsync(Guid methodId, Guid[] methodRevisionIds, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<WorkflowStoredRun?> GetRunAsync(string workflowId, Guid runId, CancellationToken ct = default)
        {
            LastWorkflowId = workflowId;
            return Task.FromResult(Run is not null && Run.RunId == runId ? Run : null);
        }

        public Task<IReadOnlyList<WorkflowRunSummary>> ListRunsAsync(string workflowId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListUnsettledScanRunIdsAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListPendingResultRunIdsAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeEvidenceReader : IWorkflowCalculationEvidenceReader
    {
        public WorkflowCalculationEvidence? Evidence { get; init; }

        public Task<WorkflowCalculationEvidence?> FindWorkflowCalculationAsync(
            Guid runId,
            string nodeId,
            WorkflowProcessingConfigSnapshot expectedSnapshot,
            CancellationToken ct = default) =>
            Task.FromResult(Evidence);
    }

    private sealed class FakeSampleInputStore : IWorkflowSampleInputStore
    {
        public WorkflowSampleInputEvidence? Evidence { get; init; }

        public Task<WorkflowSampleInputEvidence?> ReadAsync(Guid analysisScopeId, DbTransaction? transaction, CancellationToken ct) =>
            Task.FromResult(Evidence);

        public Task<bool> TryAddAsync(WorkflowSampleInputEvidence evidence, DbTransaction transaction, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
