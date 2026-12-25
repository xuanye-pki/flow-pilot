using FlowPilot.Modules.Workflow;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Tests.Host;

public sealed class WorkflowTransitionRulesTests
{
    private static (IWorkflowScanTransitions Scan, IWorkflowResultTransitions Result) CreateTransitions()
    {
        var services = new ServiceCollection();
        services.AddWorkflowModule();
        using var provider = services.BuildServiceProvider();
        return (
            provider.GetRequiredService<IWorkflowScanTransitions>(),
            provider.GetRequiredService<IWorkflowResultTransitions>());
    }

    private static WorkflowScanExecution CreateScan(
        WorkflowScanPhase phase = WorkflowScanPhase.Submitting,
        DateTimeOffset? claimedAtUtc = null,
        WorkflowScanEvidence? evidence = null)
    {
        return new WorkflowScanExecution(
            IdempotencyKey: "wf-scan-key-1",
            Target: new WorkflowScanTarget("inst-1", "Lambda 35 Peak", "SN-001", IsSimulated: false),
            Parameters: new WorkflowScan(
                MethodRevisionId: Guid.Parse("11111111-1111-1111-1111-111111111111"),
                MethodId: Guid.Parse("22222222-2222-2222-2222-222222222222"),
                MethodCode: "M-01",
                MethodName: "Scan",
                MethodRevisionNumber: 1,
                StartNm: 400,
                EndNm: 700,
                IntervalNm: 1,
                SpeedCode: 2,
                MeasurementMode: "Absorbance",
                ResultUnit: "Abs",
                ExpectedPointCount: 301),
            Phase: phase,
            ClaimedAtUtc: claimedAtUtc ?? new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero),
            Evidence: evidence);
    }

    private static WorkflowScanObservation CreateObservation(
        WorkflowScanExecution scan,
        string state = "Running",
        string coverage = "None",
        int receivedPoints = 0,
        int expectedPoints = 301,
        Guid? artifactId = null,
        string? failureReason = null,
        Guid? acquisitionId = null,
        Guid? requestId = null,
        Guid? operationId = null,
        string? instrumentId = null,
        Guid? methodRevisionId = null,
        double? startNm = null,
        double? endNm = null,
        double? intervalNm = null,
        int? speedCode = null) =>
        new(
            AcquisitionId: acquisitionId ?? Guid.Parse("33333333-3333-3333-3333-333333333333"),
            RequestId: requestId ?? Guid.Parse("44444444-4444-4444-4444-444444444444"),
            OperationId: operationId ?? Guid.Parse("55555555-5555-5555-5555-555555555555"),
            InstrumentId: instrumentId ?? scan.Target.InstrumentId,
            MethodRevisionId: methodRevisionId ?? scan.Parameters.MethodRevisionId,
            StartWavelengthNm: startNm ?? scan.Parameters.StartNm,
            EndWavelengthNm: endNm ?? scan.Parameters.EndNm,
            IntervalNm: intervalNm ?? scan.Parameters.IntervalNm,
            ScanSpeedCode: speedCode ?? scan.Parameters.SpeedCode,
            AcquisitionState: state,
            CoverageState: coverage,
            ReceivedPointCount: receivedPoints,
            ExpectedPointCount: expectedPoints,
            ArtifactId: artifactId,
            FailureReason: failureReason);

    [Fact]
    public void ScanTransitions_SubmissionObservationWindow_IsTenSecondsAndOnlyAppliesWhileSubmitting()
    {
        var (scanTransitions, _) = CreateTransitions();
        var claimedAt = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
        var submitting = CreateScan(WorkflowScanPhase.Submitting, claimedAt);
        var acquiring = CreateScan(WorkflowScanPhase.Acquiring, claimedAt);

        Assert.Equal(TimeSpan.FromSeconds(10), scanTransitions.SubmissionObservationWindow);
        Assert.False(scanTransitions.ShouldMarkSubmissionUncertain(submitting, claimedAt.AddSeconds(9.999)));
        Assert.True(scanTransitions.ShouldMarkSubmissionUncertain(submitting, claimedAt.AddSeconds(10)));
        Assert.False(scanTransitions.ShouldMarkSubmissionUncertain(acquiring, claimedAt.AddSeconds(30)));

        var uncertain = scanTransitions.MarkSubmissionUncertain(submitting);
        Assert.Equal(WorkflowScanPhase.NeedsAttention, uncertain.Phase);
        Assert.Equal(WorkflowScanExecution.SubmissionUncertain, uncertain.FailureCode);
        Assert.Equal("扫描受理尚未核实，正在查询原请求。", uncertain.Reason);
    }

    [Fact]
    public void ScanTransitions_EvaluateObservation_DetectsEvidenceMismatch()
    {
        var (scanTransitions, _) = CreateTransitions();
        var previous = CreateScan(WorkflowScanPhase.Acquiring, evidence: new WorkflowScanEvidence(
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Guid.Parse("44444444-4444-4444-4444-444444444444"),
            Guid.Parse("55555555-5555-5555-5555-555555555555"),
            "Running",
            "None",
            10,
            301,
            null));

        var mismatch = CreateObservation(previous, instrumentId: "inst-other");
        var decision = scanTransitions.EvaluateObservation(previous, mismatch);

        Assert.Equal(WorkflowScanPhase.NeedsAttention, decision.Updated.Phase);
        Assert.Equal("ScanEvidenceMismatch", decision.Updated.FailureCode);
        Assert.False(decision.RequiresArtifactCheck);
    }

    [Theory]
    [InlineData("Accepted", WorkflowScanPhase.Acquiring)]
    [InlineData("Armed", WorkflowScanPhase.Acquiring)]
    [InlineData("Running", WorkflowScanPhase.Acquiring)]
    [InlineData("Completing", WorkflowScanPhase.AwaitingArtifact)]
    public void ScanTransitions_EvaluateObservation_MapsActiveAndCompletingStates(
        string acquisitionState,
        WorkflowScanPhase expectedPhase)
    {
        var (scanTransitions, _) = CreateTransitions();
        var previous = CreateScan(WorkflowScanPhase.Submitting);
        var decision = scanTransitions.EvaluateObservation(previous, CreateObservation(previous, state: acquisitionState));

        Assert.Equal(expectedPhase, decision.Updated.Phase);
        Assert.Null(decision.Updated.FailureCode);
        Assert.False(decision.RequiresArtifactCheck);
    }

    [Fact]
    public void ScanTransitions_CompletedFullWithArtifact_TransitionsOnArtifactCheck()
    {
        var (scanTransitions, _) = CreateTransitions();
        var previous = CreateScan(WorkflowScanPhase.AwaitingArtifact);
        var artifactId = Guid.Parse("66666666-6666-6666-6666-666666666666");
        var obs = CreateObservation(previous, state: "Completed", coverage: "Full", receivedPoints: 301, expectedPoints: 301, artifactId: artifactId);

        var decision = scanTransitions.EvaluateObservation(previous, obs);
        Assert.True(decision.RequiresArtifactCheck);
        Assert.True(decision.IsFullArtifactCheck);

        var handedOff = scanTransitions.ApplyArtifactCheck(decision, obs, WorkflowArtifactCheckStatus.Readable);
        Assert.Equal(WorkflowScanPhase.HandedOff, handedOff.Phase);
        Assert.Equal(new WorkflowScanOutput(obs.AcquisitionId, artifactId), handedOff.Output);

        var awaiting = scanTransitions.ApplyArtifactCheck(decision, obs, WorkflowArtifactCheckStatus.Unreadable);
        Assert.Equal(WorkflowScanPhase.AwaitingArtifact, awaiting.Phase);

        var corrupt = scanTransitions.ApplyArtifactCheck(decision, obs, WorkflowArtifactCheckStatus.IntegrityFailed);
        Assert.Equal(WorkflowScanPhase.NeedsAttention, corrupt.Phase);
        Assert.Equal(WorkflowScanExecution.SpectrumIntegrityError, corrupt.FailureCode);
        Assert.Equal("正式原谱的完整性校验失败。", corrupt.Reason);
    }

    [Fact]
    public void ScanTransitions_PartialSpectrum_HidesUnverifiedArtifactUntilReadableAndReportsIntegrityFailure()
    {
        var (scanTransitions, _) = CreateTransitions();
        var previous = CreateScan(WorkflowScanPhase.Acquiring);
        var artifactId = Guid.Parse("77777777-7777-7777-7777-777777777777");
        var obs = CreateObservation(previous, state: "Completed", coverage: "Partial", receivedPoints: 120, expectedPoints: 301, artifactId: artifactId);

        var decision = scanTransitions.EvaluateObservation(previous, obs);
        Assert.Equal(WorkflowScanPhase.NeedsAttention, decision.Updated.Phase);
        Assert.Equal("IncompleteSpectrum", decision.Updated.FailureCode);
        Assert.Null(decision.Updated.Evidence!.ArtifactId);
        Assert.True(decision.RequiresArtifactCheck);
        Assert.False(decision.IsFullArtifactCheck);

        var readable = scanTransitions.ApplyArtifactCheck(decision, obs, WorkflowArtifactCheckStatus.Readable);
        Assert.Equal(artifactId, readable.Evidence!.ArtifactId);
        Assert.Equal(WorkflowScanPhase.NeedsAttention, readable.Phase);

        var unreadable = scanTransitions.ApplyArtifactCheck(decision, obs, WorkflowArtifactCheckStatus.Unreadable);
        Assert.Null(unreadable.Evidence!.ArtifactId);

        var corrupt = scanTransitions.ApplyArtifactCheck(decision, obs, WorkflowArtifactCheckStatus.IntegrityFailed);
        Assert.Equal(WorkflowScanExecution.SpectrumIntegrityError, corrupt.FailureCode);
        Assert.Contains("正式部分谱的完整性校验失败。", corrupt.Reason);
    }

    [Fact]
    public void ResultTransitions_EvaluateCalculationOutcome_HandlesRecoveryDiagnosticsAndArtifacts()
    {
        var (_, resultTransitions) = CreateTransitions();
        var calcId = Guid.Parse("88888888-8888-8888-8888-888888888888");

        var wait = resultTransitions.EvaluateCalculationOutcome(new WorkflowCalculationObservation(
            calcId, "Accepted", RecoveryState: "Pending", RecoveryCode: null, RecoveryMessage: null,
            DiagnosticCode: null, DiagnosticMessage: null, HasResult: false, ArtifactState: null));
        Assert.True(wait.ShouldWait);
        Assert.False(wait.ShouldContinue);

        var recoveryAttention = resultTransitions.EvaluateCalculationOutcome(new WorkflowCalculationObservation(
            calcId, "Accepted", RecoveryState: "Attention", RecoveryCode: "CalcRecoveryNeeded", RecoveryMessage: "需要人工检查",
            DiagnosticCode: null, DiagnosticMessage: null, HasResult: false, ArtifactState: null));
        Assert.False(recoveryAttention.ShouldWait);
        Assert.False(recoveryAttention.ShouldContinue);
        Assert.Equal(new WorkflowResultExecution(calcId, "CalcRecoveryNeeded", "需要人工检查"), recoveryAttention.Outcome);

        var diagnostic = resultTransitions.EvaluateCalculationOutcome(new WorkflowCalculationObservation(
            calcId, "Failed", null, null, null, "FormulaError", "表达式错误", HasResult: false, ArtifactState: null));
        Assert.False(diagnostic.ShouldContinue);
        Assert.Equal(new WorkflowResultExecution(calcId, "FormulaError", "表达式错误"), diagnostic.Outcome);

        var completed = resultTransitions.EvaluateCalculationOutcome(new WorkflowCalculationObservation(
            calcId, "Completed", null, null, null, null, null, HasResult: true, ArtifactState: "Committed"));
        Assert.True(completed.ShouldContinue);
        Assert.Equal(new WorkflowResultExecution(calcId), completed.Outcome);

        Assert.Equal("CalculationArtifactMissing", resultTransitions.EvaluateArtifactIssue(calcId, false, "Missing")?.FailureCode);
        Assert.Equal("CalculationArtifactCorrupt", resultTransitions.EvaluateArtifactIssue(calcId, false, "Corrupt")?.FailureCode);
        Assert.Equal("CalculationArtifactNotFound", resultTransitions.EvaluateArtifactIssue(calcId, false, "None")?.FailureCode);
        Assert.Null(resultTransitions.EvaluateArtifactIssue(calcId, true, "Missing"));
    }

    [Fact]
    public void ResultTransitions_ShouldSaveCalculationOutcome_SuppressesIdenticalFailureOnly()
    {
        var (_, resultTransitions) = CreateTransitions();
        var calcId = Guid.Parse("99999999-9999-9999-9999-999999999999");
        var existingFailure = new WorkflowCalculationExecution("n1", "Calc", "cfg", null, "scan", calcId, "Failed", "Err", "msg");

        Assert.False(resultTransitions.ShouldSaveCalculationOutcome(existingFailure, new WorkflowResultExecution(calcId, "Err", "msg")));
        Assert.True(resultTransitions.ShouldSaveCalculationOutcome(existingFailure, new WorkflowResultExecution(calcId, "Err", "new-msg")));
        Assert.True(resultTransitions.ShouldSaveCalculationOutcome(existingFailure, new WorkflowResultExecution(calcId, null, null)));
        Assert.True(resultTransitions.ShouldSaveCalculationOutcome(null, new WorkflowResultExecution(calcId, "Err", "msg")));
    }

    [Fact]
    public void ResultTransitions_EvaluateRegistrationInput_RejectsUnfinishedOrMismatchedCalculations()
    {
        var (_, resultTransitions) = CreateTransitions();
        var calcId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var target = new WorkflowScanTarget("inst-1", "Lambda", "SN", false);
        var output = new WorkflowScanOutput(Guid.NewGuid(), Guid.NewGuid());
        var evidence = new WorkflowScanEvidence(output.AcquisitionId, Guid.NewGuid(), Guid.NewGuid(), "Completed", "Full", 10, 10, output.ArtifactId);

        var incompleteInput = new WorkflowBoundCalculationInput("n1", "Calc", "cfg", null, "scan", target, output, evidence,
            new WorkflowCalculationExecution("n1", "Calc", "cfg", null, "scan", calcId, "Failed", "Err", "msg"));
        Assert.Equal("CalculationRegistrationInputMismatch",
            resultTransitions.EvaluateRegistrationInput(incompleteInput, null)?.FailureCode);

        var completedInput = incompleteInput with
        {
            Execution = new WorkflowCalculationExecution("n1", "Calc", "cfg", null, "scan", calcId, "Completed"),
        };
        Assert.Equal("CalculationRegistrationInputMismatch",
            resultTransitions.EvaluateRegistrationInput(completedInput,
                new WorkflowRegistrationObservation(calcId, "Completed", MatchesFrozenInput: false, MatchesConfirmedSampleInput: true, HasResult: true, "Committed"))?.FailureCode);

        Assert.Equal("CalculationArtifactCorrupt",
            resultTransitions.EvaluateRegistrationInput(completedInput,
                new WorkflowRegistrationObservation(calcId, "Completed", MatchesFrozenInput: true, MatchesConfirmedSampleInput: true, HasResult: false, "Corrupt"))?.FailureCode);

        Assert.Null(
            resultTransitions.EvaluateRegistrationInput(completedInput,
                new WorkflowRegistrationObservation(calcId, "Completed", MatchesFrozenInput: true, MatchesConfirmedSampleInput: true, HasResult: true, "Committed")));
    }
}
