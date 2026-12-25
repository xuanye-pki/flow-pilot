namespace FlowPilot.Modules.Workflow.Contracts;

public enum WorkflowArtifactCheckStatus
{
    Readable,
    Unreadable,
    IntegrityFailed,
}

public sealed record WorkflowScanObservation(
    Guid AcquisitionId,
    Guid RequestId,
    Guid? OperationId,
    string InstrumentId,
    Guid? MethodRevisionId,
    double StartWavelengthNm,
    double EndWavelengthNm,
    double IntervalNm,
    int ScanSpeedCode,
    string AcquisitionState,
    string CoverageState,
    int ReceivedPointCount,
    int ExpectedPointCount,
    Guid? ArtifactId,
    string? FailureReason);

public sealed record WorkflowScanObservationDecision(
    WorkflowScanExecution Updated,
    bool RequiresArtifactCheck,
    bool IsFullArtifactCheck);

public interface IWorkflowScanTransitions
{
    TimeSpan SubmissionObservationWindow { get; }

    bool ShouldMarkSubmissionUncertain(WorkflowScanExecution scan, DateTimeOffset nowUtc);

    WorkflowScanExecution MarkSubmissionUncertain(WorkflowScanExecution scan);

    WorkflowScanObservationDecision EvaluateObservation(
        WorkflowScanExecution previous,
        WorkflowScanObservation observation);

    WorkflowScanExecution ApplyArtifactCheck(
        WorkflowScanObservationDecision decision,
        WorkflowScanObservation observation,
        WorkflowArtifactCheckStatus artifactStatus);
}

public sealed record WorkflowCalculationObservation(
    Guid CalculationId,
    string Status,
    string? RecoveryState,
    string? RecoveryCode,
    string? RecoveryMessage,
    string? DiagnosticCode,
    string? DiagnosticMessage,
    bool HasResult,
    string? ArtifactState);

public sealed record WorkflowCalculationDecision(
    bool ShouldWait,
    WorkflowResultExecution? Outcome,
    bool ShouldContinue);

public sealed record WorkflowRegistrationObservation(
    Guid CalculationId,
    string Status,
    bool MatchesFrozenInput,
    bool MatchesConfirmedSampleInput,
    bool HasResult,
    string? ArtifactState);

public interface IWorkflowResultTransitions
{
    WorkflowCalculationDecision EvaluateCalculationOutcome(WorkflowCalculationObservation observation);

    bool ShouldSaveCalculationOutcome(WorkflowCalculationExecution? existing, WorkflowResultExecution outcome);

    WorkflowResultExecution? EvaluateArtifactIssue(Guid calculationId, bool hasResult, string? artifactState);

    WorkflowResultExecution? EvaluateRegistrationInput(
        WorkflowBoundCalculationInput input,
        WorkflowRegistrationObservation? observation);
}
