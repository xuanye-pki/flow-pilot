using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure;

internal sealed partial class PostgresWorkflowRuns
{
    private const string FrozenVersionUnavailable = "FrozenVersionUnavailable";

    public async Task<IReadOnlyList<Guid>> ListPendingResultRunIdsAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var ids = await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT run_id FROM runs WHERE status IN (@PendingCalculation, @PendingRegistration)
                OR (status = @NeedsAttention AND result_execution->>'failureCode' = @FrozenVersionUnavailable)
            ORDER BY started_at_utc, run_id;
            """, new
        {
            PendingCalculation = nameof(WorkflowRunStatus.PendingCalculation),
            PendingRegistration = nameof(WorkflowRunStatus.PendingRegistration),
            NeedsAttention = nameof(WorkflowRunStatus.CalculationNeedsAttention),
            FrozenVersionUnavailable,
        }, cancellationToken: ct));
        return ids.ToArray();
    }

    public async Task<WorkflowResultWork?> GetPendingResultWorkAsync(Guid runId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await ReadRunAsync(connection, runId, ct);
        if (row is null)
        {
            return null;
        }
        var result = ReadResult(row);
        if (row.Status is not (nameof(WorkflowRunStatus.PendingCalculation) or nameof(WorkflowRunStatus.PendingRegistration)) &&
            !(row.Status == nameof(WorkflowRunStatus.CalculationNeedsAttention) && result?.FailureCode == FrozenVersionUnavailable))
        {
            return null;
        }

        var plan = ReadPlan(row);
        var calculation = plan.Steps.Single(step => step.TypeId == ChiantiWorkflow.ColourIntensity);
        var register = plan.Steps.Single(step => step.TypeId == ChiantiWorkflow.Register);
        var spectrum = plan.Bindings.Single(binding => binding.To == new WorkflowPortReference(calculation.Id, "spectrum"));
        var value = plan.Bindings.Single(binding => binding.To == new WorkflowPortReference(register.Id, "colourIntensity"));
        var scanNode = plan.Steps.Single(step => step.TypeId == ChiantiWorkflow.Scan);
        var scan = ReadScan(row);
        var expectedNode = row.Status == nameof(WorkflowRunStatus.PendingRegistration) ? register.Id : calculation.Id;
        if (spectrum.From != new WorkflowPortReference(scanNode.Id, "spectrum") ||
            value.From != new WorkflowPortReference(calculation.Id, "colourIntensity") ||
            row.CurrentNodeId != expectedNode || scan is not
            { Phase: WorkflowScanPhase.HandedOff, Output: { } output, Evidence: { } evidence } ||
            evidence.AcquisitionId != output.AcquisitionId || evidence.ArtifactId != output.ArtifactId)
        {
            throw new InvalidDataException("The stored workflow result binding does not match the formal scan handoff.");
        }

        return new(runId, calculation.Id, register.Id, calculation.ColourIntensity!.PathlengthMm,
            scan.Target, output, evidence, result);
    }

    public async Task SaveCalculationOutcomeAsync(WorkflowResultWork work, WorkflowResultExecution result, CancellationToken ct = default)
    {
        var previousStatus = work.Result switch
        {
            null => WorkflowRunStatus.PendingCalculation,
            { FailureCode: null } => WorkflowRunStatus.PendingRegistration,
            _ => WorkflowRunStatus.CalculationNeedsAttention,
        };
        var previousNode = previousStatus == WorkflowRunStatus.PendingRegistration ? work.RegistrationNodeId : work.CalculationNodeId;
        var readyToRegister = result is { CalculationId: not null, FailureCode: null };
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await BeginDurableUpdateAsync(connection, ct);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET result_execution = CAST(@Result AS jsonb), status = @NewStatus, current_node_id = @NewNodeId
            WHERE run_id = @RunId AND status = @ExpectedStatus AND current_node_id = @ExpectedNodeId
                AND result_execution->>'calculationId' IS NOT DISTINCT FROM CAST(@ExpectedCalculationId AS text)
                AND result_execution->>'failureCode' IS NOT DISTINCT FROM CAST(@ExpectedFailureCode AS text);
            """, new
        {
            work.RunId,
            NewNodeId = readyToRegister ? work.RegistrationNodeId : previousNode,
            ExpectedNodeId = previousNode,
            ExpectedStatus = previousStatus.ToString(),
            ExpectedCalculationId = work.Result?.CalculationId?.ToString(),
            ExpectedFailureCode = work.Result?.FailureCode,
            NewStatus = readyToRegister ? nameof(WorkflowRunStatus.PendingRegistration) : nameof(WorkflowRunStatus.CalculationNeedsAttention),
            Result = JsonSerializer.Serialize(result, JsonOptions),
        }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
    }

    public async Task RegisterResultAsync(WorkflowResultWork work, Guid calculationId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await BeginDurableUpdateAsync(connection, ct);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs SET status = @Completed
            WHERE run_id = @RunId AND status = @PendingRegistration AND current_node_id = @RegistrationNodeId
                AND result_execution->>'calculationId' = @CalculationId;
            """, new
        {
            work.RunId,
            work.RegistrationNodeId,
            Completed = nameof(WorkflowRunStatus.Completed),
            PendingRegistration = nameof(WorkflowRunStatus.PendingRegistration),
            CalculationId = calculationId.ToString(),
        }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
    }

    private static WorkflowScanExecution? ReadScan(RunRow row) =>
        row.ScanExecution is null ? null : JsonSerializer.Deserialize<WorkflowScanExecution>(row.ScanExecution, JsonOptions);

    private static WorkflowResultExecution? ReadResult(RunRow row) =>
        row.ResultExecution is null ? null : JsonSerializer.Deserialize<WorkflowResultExecution>(row.ResultExecution, JsonOptions);
}
