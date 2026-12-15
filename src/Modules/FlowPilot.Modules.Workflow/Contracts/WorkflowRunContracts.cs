using System.Data.Common;
using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Workflow.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<WorkflowRunStatus>))]
public enum WorkflowRunStatus
{
    WaitingForPreparation,
    WaitingForReview,
    PendingScan,
    ScanNeedsAttention,
    PendingCalculation,
    CalculationNeedsAttention,
    PendingRegistration,
    Completed,
}

public sealed record WorkflowSampleSnapshot(Guid SampleId, string Name);
public sealed record WorkflowPreparationWait(Guid WaitId, string Instruction, WorkflowPreparationReceipt? Receipt = null);

public sealed record WorkflowSampleRow(Guid AnalysisScopeId, Guid RowId, IReadOnlyList<WorkflowNumericVariable> Fields);
public sealed record WorkflowSampleValue(string Name, string? Unit,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] double Value);
public sealed record WorkflowSampleInputSubmission(Guid RowId, IReadOnlyList<WorkflowSampleValue> Fields);
public sealed record WorkflowConfirmedSampleInput(Guid RowId, Guid InputRevisionId, IReadOnlyList<WorkflowSampleValue> Fields);
public sealed record WorkflowSampleInputEvidence(Guid AnalysisScopeId, Guid WaitId, Guid ResponseKey, WorkflowConfirmedSampleInput Input);

public interface IWorkflowSampleInputStore
{
    Task<WorkflowSampleInputEvidence?> ReadAsync(Guid analysisScopeId, DbTransaction? transaction, CancellationToken ct);
    Task<bool> TryAddAsync(WorkflowSampleInputEvidence evidence, DbTransaction transaction, CancellationToken ct);
}

public sealed record WorkflowRunWait(
    Guid WaitId,
    string NodeId,
    string NodeTitle,
    string Role,
    string Instruction,
    WorkflowPreparationReceipt? Receipt = null,
    WorkflowSampleRow? SampleRow = null);

public sealed record WorkflowPreparationReceipt(
    Guid RunId,
    Guid WaitId,
    Guid ResponseKey,
    string OperatorName,
    DateTimeOffset ConfirmedAtUtc,
    string NextNodeId,
    WorkflowConfirmedSampleInput? SampleInput = null);

public enum WorkflowPreparationStatus
{
    Confirmed,
    RunNotFound,
    WaitMismatch,
    ResponseConflict,
    SampleRowMismatch,
    InvalidSampleInput,
}

public sealed record WorkflowPreparationResult(
    WorkflowPreparationStatus Status,
    WorkflowPreparationReceipt? Receipt = null,
    WorkflowScanExecution? ClaimedScan = null,
    string? Reason = null);

[JsonConverter(typeof(JsonStringEnumConverter<WorkflowScanPhase>))]
public enum WorkflowScanPhase
{
    Submitting,
    Acquiring,
    AwaitingArtifact,
    NeedsAttention,
    HandedOff,
}

public sealed record WorkflowScanTarget(string InstrumentId, string? DisplayName, string SerialNumber, bool IsSimulated);

public sealed record WorkflowScanEvidence(
    Guid AcquisitionId,
    Guid RequestId,
    Guid? OperationId,
    string AcquisitionState,
    string CoverageState,
    int ReceivedPointCount,
    int ExpectedPointCount,
    Guid? ArtifactId);

public sealed record WorkflowScanOutput(Guid AcquisitionId, Guid ArtifactId);

public sealed record WorkflowScanExecution(
    string IdempotencyKey,
    WorkflowScanTarget Target,
    WorkflowScan Parameters,
    WorkflowScanPhase Phase,
    DateTimeOffset ClaimedAtUtc,
    WorkflowScanEvidence? Evidence = null,
    WorkflowScanOutput? Output = null,
    string? FailureCode = null,
    string? Reason = null,
    string NodeId = "scan")
{
    public const string SubmissionUncertain = "SubmissionUncertain";
    public const string SpectrumIntegrityError = "SpectrumIntegrityError";
}

public sealed record WorkflowCalculationExecution(
    string NodeId,
    string NodeTitle,
    string ConfigId,
    double? PathLengthMm,
    string SourceNodeId,
    Guid? CalculationId,
    string Status,
    string? FailureCode = null,
    string? Reason = null);

public sealed record WorkflowRegistrationExecution(
    string NodeId,
    DateTimeOffset RegisteredAtUtc,
    IReadOnlyList<Guid> CalculationIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorkflowRegisteredStep>? Steps = null);

public sealed record WorkflowRegisteredStep(Guid CalculationId, string CalculationNodeId, int StepNumber, string VariableName);

public sealed record WorkflowRun(
    Guid RunId,
    WorkflowSampleSnapshot Sample,
    WorkflowRevisionSummary Revision,
    string WorkflowTitle,
    WorkflowRunStatus Status,
    WorkflowPlanStep CurrentStep,
    WorkflowPreparationWait? Preparation,
    DateTimeOffset StartedAtUtc,
    WorkflowScanExecution? Scan = null,
    WorkflowResultExecution? Result = null,
    WorkflowRunWait? CurrentWait = null,
    IReadOnlyList<WorkflowRunWait>? Waits = null,
    IReadOnlyList<WorkflowScanExecution>? Scans = null,
    IReadOnlyList<WorkflowCalculationExecution>? Calculations = null,
    WorkflowRegistrationExecution? Registration = null);

public sealed record WorkflowResultExecution(Guid? CalculationId, string? FailureCode = null, string? Reason = null);

public sealed record WorkflowBoundCalculationInput(
    string CalculationNodeId,
    string CalculationNodeTitle,
    string ConfigId,
    double? PathLengthMm,
    string SourceNodeId,
    WorkflowScanTarget Target,
    WorkflowScanOutput ScanOutput,
    WorkflowScanEvidence ScanEvidence,
    WorkflowCalculationExecution? Execution,
    WorkflowProcessingConfigSnapshot? Snapshot = null);

public sealed record WorkflowResultWork(
    Guid RunId,
    WorkflowPlanStep CurrentStep,
    WorkflowPlanStep? NextStep,
    WorkflowBoundCalculationInput? ProcessingInput = null,
    IReadOnlyList<WorkflowBoundCalculationInput>? RegistrationInputs = null);

public sealed record WorkflowRunSummary(
    Guid RunId,
    WorkflowSampleSnapshot Sample,
    int RevisionNumber,
    WorkflowRunStatus Status,
    DateTimeOffset StartedAtUtc);

public interface IWorkflowRuns
{
    Task<WorkflowRun?> StartRunAsync(WorkflowSampleSnapshot sample, Guid revisionId, CancellationToken ct = default);
    Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken ct = default);
    Task<IReadOnlyList<WorkflowRunSummary>> ListRunsAsync(CancellationToken ct = default);
    Task<WorkflowPreparationResult> ConfirmPreparationAsync(
        Guid runId, Guid waitId, Guid responseKey, string operatorName, CancellationToken ct = default,
        WorkflowScanTarget? target = null, WorkflowSampleInputSubmission? sampleInput = null);
    Task<WorkflowScanExecution?> TryClaimScanAsync(Guid runId, WorkflowScanTarget target, CancellationToken ct = default);
    Task RejectScanSubmissionAsync(Guid runId, string idempotencyKey, string failureCode, string reason,
        CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ListUnsettledScanRunIdsAsync(CancellationToken ct = default);
    Task SaveScanProgressAsync(Guid runId, WorkflowScanExecution previous, WorkflowScanExecution current,
        CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ListPendingResultRunIdsAsync(CancellationToken ct = default);
    Task<WorkflowResultWork?> GetPendingResultWorkAsync(Guid runId, CancellationToken ct = default);
    Task SaveCalculationOutcomeAsync(WorkflowResultWork work, string calculationNodeId, WorkflowResultExecution result,
        CancellationToken ct = default);
    Task RegisterResultAsync(WorkflowResultWork work, IReadOnlyList<Guid> calculationIds,
        IReadOnlyList<WorkflowRegisteredStep>? steps, CancellationToken ct = default);
}
