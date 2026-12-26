using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Application.Ports;

internal sealed record WorkflowStoredDraft(
    long Version,
    int? FormatVersion,
    WorkflowDefinition Definition,
    IReadOnlyDictionary<string, WorkflowPosition> Positions);

internal sealed record WorkflowStoredWait(
    Guid WaitId,
    Guid RunId,
    string NodeId,
    string NodeTitle,
    string Role,
    string Instruction,
    Guid? ResponseKey,
    string? OperatorName,
    DateTime? ConfirmedAtUtc,
    string? NextNodeId);

internal sealed record WorkflowStoredRun(
    Guid RunId,
    string DefinitionId,
    Guid SampleId,
    string SampleName,
    string Status,
    DateTime StartedAtUtc,
    Guid RevisionId,
    int RevisionNumber,
    long DraftVersion,
    DateTime PublishedAtUtc,
    string? PublishedBy,
    WorkflowExecutionPlan Plan,
    string CurrentNodeId,
    Guid? SampleRowId,
    IReadOnlyList<WorkflowStoredWait> Waits,
    IReadOnlyList<WorkflowScanExecution> Scans,
    WorkflowResultExecution? Result,
    IReadOnlyList<WorkflowCalculationExecution> Calculations,
    WorkflowRegistrationExecution? Registration);
