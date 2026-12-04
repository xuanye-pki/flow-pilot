using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Workflow.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<WorkflowRunStatus>))]
public enum WorkflowRunStatus
{
    WaitingForPreparation,
    PendingScan,
}

public sealed record WorkflowSampleSnapshot(Guid SampleId, string Name);
public sealed record WorkflowPreparationWait(Guid WaitId, string Instruction, WorkflowPreparationReceipt? Receipt = null);

public sealed record WorkflowPreparationReceipt(
    Guid RunId,
    Guid WaitId,
    Guid ResponseKey,
    string OperatorName,
    DateTimeOffset ConfirmedAtUtc,
    string NextNodeId);

public enum WorkflowPreparationStatus
{
    Confirmed,
    RunNotFound,
    WaitMismatch,
    ResponseConflict,
}

public sealed record WorkflowPreparationResult(WorkflowPreparationStatus Status, WorkflowPreparationReceipt? Receipt = null);

public sealed record WorkflowRun(
    Guid RunId,
    WorkflowSampleSnapshot Sample,
    WorkflowRevisionSummary Revision,
    string WorkflowTitle,
    WorkflowRunStatus Status,
    WorkflowPlanStep CurrentStep,
    WorkflowPreparationWait Preparation,
    DateTimeOffset StartedAtUtc);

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
        Guid runId, Guid waitId, Guid responseKey, string operatorName, CancellationToken ct = default);
}
