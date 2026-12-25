using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Application.Ports;

internal interface IWorkflowRunRepository
{
    Task InsertRunAsync(
        Guid runId,
        Guid revisionId,
        WorkflowSampleSnapshot sample,
        WorkflowRunStatus status,
        string currentNodeId,
        Guid? preparationWaitId,
        CancellationToken ct = default);
    Task InsertWaitAsync(Guid runId, Guid waitId, WorkflowPlanStep step, CancellationToken ct = default);
    Task<WorkflowStoredRun?> GetRunForUpdateAsync(string workflowId, Guid runId, CancellationToken ct = default);
    Task<IReadOnlyList<WorkflowStoredWait>> ReadWaitsAsync(Guid runId, CancellationToken ct = default);
    Task<WorkflowStoredWait?> GetWaitByIdAsync(Guid runId, Guid waitId, CancellationToken ct = default);
    Task<DateTime?> TryConfirmWaitAsync(
        Guid runId,
        Guid waitId,
        Guid responseKey,
        string operatorName,
        string nextNodeId,
        CancellationToken ct = default);
    Task<bool> TryUpdateRunAfterWaitConfirmationAsync(
        Guid runId,
        string waitNodeId,
        string expectedStatus,
        bool isPreparation,
        Guid responseKey,
        string operatorName,
        DateTime confirmedAtUtc,
        WorkflowRunStatus nextStatus,
        string nextNodeId,
        WorkflowScanExecution? newScan,
        IReadOnlyList<WorkflowScanExecution> updatedScans,
        CancellationToken ct = default);
    Task<bool> TryClaimScanAsync(
        Guid runId,
        string currentNodeId,
        IReadOnlyList<WorkflowScanExecution> previousScans,
        WorkflowScanExecution scan,
        IReadOnlyList<WorkflowScanExecution> updatedScans,
        CancellationToken ct = default);
    Task<bool> TryRejectScanSubmissionAsync(
        Guid runId,
        IReadOnlyList<WorkflowScanExecution> previousScans,
        WorkflowScanExecution rejected,
        IReadOnlyList<WorkflowScanExecution> updatedScans,
        CancellationToken ct = default);
    Task<bool> TrySaveScanProgressAsync(
        Guid runId,
        IReadOnlyList<WorkflowScanExecution> previousScans,
        WorkflowScanExecution current,
        IReadOnlyList<WorkflowScanExecution> updatedScans,
        WorkflowRunStatus status,
        string nextNodeId,
        CancellationToken ct = default);
    Task<bool> TrySaveCalculationOutcomeAsync(
        Guid runId,
        string expectedStatus,
        string expectedNodeId,
        IReadOnlyList<WorkflowCalculationExecution> previousCalcs,
        WorkflowResultExecution result,
        IReadOnlyList<WorkflowCalculationExecution> updatedCalcs,
        WorkflowRunStatus newStatus,
        string newNodeId,
        CancellationToken ct = default);
    Task<bool> TryRegisterResultAsync(
        Guid runId,
        string registrationNodeId,
        WorkflowRegistrationExecution registration,
        CancellationToken ct = default);
}
