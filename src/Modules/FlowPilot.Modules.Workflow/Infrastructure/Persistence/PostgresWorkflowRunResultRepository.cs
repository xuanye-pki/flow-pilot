using Dapper;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Infrastructure.Persistence;

internal sealed partial class PostgresWorkflowRunRepository
{
    public async Task<bool> TrySaveCalculationOutcomeAsync(
        Guid runId,
        string expectedStatus,
        string expectedNodeId,
        IReadOnlyList<WorkflowCalculationExecution> previousCalcs,
        WorkflowResultExecution result,
        IReadOnlyList<WorkflowCalculationExecution> updatedCalcs,
        WorkflowRunStatus newStatus,
        string newNodeId,
        CancellationToken ct = default)
    {
        var rows = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET result_execution = CAST(@Result AS jsonb),
                calculation_executions = CAST(@UpdatedCalcs AS jsonb),
                status = @NewStatus,
                current_node_id = @NewNodeId
            WHERE run_id = @RunId
                AND status = @ExpectedStatus
                AND current_node_id = @ExpectedNodeId
                AND calculation_executions = CAST(@PreviousCalcs AS jsonb);
            """, new
        {
            RunId = runId,
            Result = WorkflowRowMappings.Serialize(result),
            UpdatedCalcs = WorkflowRowMappings.Serialize(updatedCalcs),
            PreviousCalcs = WorkflowRowMappings.Serialize(previousCalcs),
            NewStatus = newStatus.ToString(),
            NewNodeId = newNodeId,
            ExpectedStatus = expectedStatus,
            ExpectedNodeId = expectedNodeId,
        }, transaction, cancellationToken: ct));
        return rows == 1;
    }

    public async Task<bool> TryRegisterResultAsync(
        Guid runId,
        string registrationNodeId,
        WorkflowRegistrationExecution registration,
        CancellationToken ct = default)
    {
        var rows = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET status = @Completed,
                registration_execution = CAST(@Registration AS jsonb)
            WHERE run_id = @RunId
                AND status = @PendingRegistration
                AND current_node_id = @RegistrationNodeId;
            """, new
        {
            RunId = runId,
            RegistrationNodeId = registrationNodeId,
            Completed = nameof(WorkflowRunStatus.Completed),
            PendingRegistration = nameof(WorkflowRunStatus.PendingRegistration),
            Registration = WorkflowRowMappings.Serialize(registration),
        }, transaction, cancellationToken: ct));
        return rows == 1;
    }
}
