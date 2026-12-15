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
            SELECT run_id FROM runs
            WHERE status IN (@PendingCalculation, @PendingRegistration)
                OR (status = @NeedsAttention AND (
                    EXISTS (
                        SELECT 1
                        FROM jsonb_array_elements(calculation_executions) AS calc
                        WHERE calc->>'nodeId' = current_node_id
                            AND calc->>'failureCode' = @FrozenVersionUnavailable
                    )
                    OR (jsonb_array_length(calculation_executions) = 0
                        AND result_execution->>'failureCode' = @FrozenVersionUnavailable)
                ))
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

        var calculations = ReadCalculations(row);
        var currentCalc = calculations.SingleOrDefault(c => c.NodeId == row.CurrentNodeId);
        var result = ReadResult(row);
        if (row.Status is not (nameof(WorkflowRunStatus.PendingCalculation) or nameof(WorkflowRunStatus.PendingRegistration)) &&
            !(row.Status == nameof(WorkflowRunStatus.CalculationNeedsAttention) &&
              (currentCalc?.FailureCode ?? result?.FailureCode) == FrozenVersionUnavailable))
        {
            return null;
        }

        var plan = ReadPlan(row);
        var currentStep = plan.Steps.Single(step => step.Id == row.CurrentNodeId);
        var scans = ReadScans(row);

        if (currentStep.TypeId == ChiantiWorkflow.Processing)
        {
            var input = ResolveProcessingInput(plan, currentStep, scans, calculations);
            return new(runId, currentStep, NextStepAfter(plan, currentStep.Id), ProcessingInput: input);
        }

        if (currentStep.TypeId == ChiantiWorkflow.Register)
        {
            var regBindings = plan.Bindings
                .Where(binding => binding.To == new WorkflowPortReference(currentStep.Id, "results"))
                .ToArray();
            if (regBindings.Length == 0)
            {
                throw new InvalidDataException("The stored registration node has no bound calculation inputs.");
            }

            var inputs = regBindings
                .Select(binding =>
                {
                    var calcStep = plan.Steps.Single(step => step.Id == binding.From.NodeId && step.TypeId == ChiantiWorkflow.Processing);
                    return ResolveProcessingInput(plan, calcStep, scans, calculations);
                })
                .ToArray();

            return new(runId, currentStep, NextStepAfter(plan, currentStep.Id), RegistrationInputs: inputs);
        }

        return null;
    }

    public async Task SaveCalculationOutcomeAsync(
        WorkflowResultWork work,
        string calculationNodeId,
        WorkflowResultExecution result,
        CancellationToken ct = default)
    {
        var input = work.ProcessingInput?.CalculationNodeId == calculationNodeId
            ? work.ProcessingInput
            : work.RegistrationInputs?.FirstOrDefault(i => i.CalculationNodeId == calculationNodeId)
                ?? throw new InvalidDataException($"Calculation node '{calculationNodeId}' is not part of the active workflow work.");

        await using var connection = new NpgsqlConnection(connectionString);
        var row = await ReadRunAsync(connection, work.RunId, ct);
        if (row is null || row.CurrentNodeId != work.CurrentStep.Id || row.Status == nameof(WorkflowRunStatus.Completed))
        {
            return;
        }

        var previousCalcs = ReadCalculations(row);
        var readyToAdvance = result is { CalculationId: not null, FailureCode: null };
        var updatedEntry = new WorkflowCalculationExecution(
            input.CalculationNodeId,
            input.CalculationNodeTitle,
            input.ConfigId,
            input.PathLengthMm,
            input.SourceNodeId,
            result.CalculationId,
            readyToAdvance ? "Completed" : "NeedsAttention",
            result.FailureCode,
            result.Reason);

        var updatedCalcs = previousCalcs
            .Where(c => c.NodeId != calculationNodeId)
            .Append(updatedEntry)
            .ToArray();

        WorkflowPlanStep? nextStep = null;
        WorkflowRunStatus newStatus;
        string newNodeId;
        if (readyToAdvance && work.CurrentStep.TypeId == ChiantiWorkflow.Processing)
        {
            nextStep = work.NextStep;
            newStatus = StatusForStep(nextStep);
            newNodeId = nextStep?.Id ?? calculationNodeId;
        }
        else if (!readyToAdvance)
        {
            newStatus = WorkflowRunStatus.CalculationNeedsAttention;
            newNodeId = calculationNodeId;
        }
        else
        {
            newStatus = Enum.Parse<WorkflowRunStatus>(row.Status);
            newNodeId = row.CurrentNodeId;
        }

        await connection.OpenAsync(ct);
        await using var transaction = await BeginDurableUpdateAsync(connection, ct);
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
            work.RunId,
            Result = JsonSerializer.Serialize(result, JsonOptions),
            UpdatedCalcs = JsonSerializer.Serialize(updatedCalcs, JsonOptions),
            PreviousCalcs = JsonSerializer.Serialize(previousCalcs, JsonOptions),
            NewStatus = newStatus.ToString(),
            NewNodeId = newNodeId,
            ExpectedStatus = row.Status,
            ExpectedNodeId = row.CurrentNodeId,
        }, transaction, cancellationToken: ct));

        // A competing transition won; leave it intact and let the coordinator re-read the durable state.
        if (rows == 0)
        {
            await transaction.RollbackAsync(ct);
            return;
        }

        if (readyToAdvance && nextStep?.TypeId == ChiantiWorkflow.Manual)
        {
            await InsertWaitAsync(connection, transaction, work.RunId, Guid.NewGuid(), nextStep, ct);
        }

        await transaction.CommitAsync(ct);
    }

    public async Task RegisterResultAsync(WorkflowResultWork work, IReadOnlyList<Guid> calculationIds,
        IReadOnlyList<WorkflowRegisteredStep>? steps, CancellationToken ct = default)
    {
        var registration = new WorkflowRegistrationExecution(work.CurrentStep.Id, DateTimeOffset.UtcNow, calculationIds, steps);

        await using var connection = new NpgsqlConnection(connectionString);
        if (await ReadRunAsync(connection, work.RunId, ct) is null) return;
        await connection.OpenAsync(ct);
        await using var transaction = await BeginDurableUpdateAsync(connection, ct);
        var rows = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET status = @Completed,
                registration_execution = CAST(@Registration AS jsonb)
            WHERE run_id = @RunId
                AND status = @PendingRegistration
                AND current_node_id = @RegistrationNodeId;
            """, new
        {
            work.RunId,
            RegistrationNodeId = work.CurrentStep.Id,
            Completed = nameof(WorkflowRunStatus.Completed),
            PendingRegistration = nameof(WorkflowRunStatus.PendingRegistration),
            Registration = JsonSerializer.Serialize(registration, JsonOptions),
        }, transaction, cancellationToken: ct));

        // Stale or duplicate registration must not replace the winning receipt.
        if (rows == 0)
        {
            await transaction.RollbackAsync(ct);
            return;
        }

        await transaction.CommitAsync(ct);
    }

    private static WorkflowBoundCalculationInput ResolveProcessingInput(
        WorkflowExecutionPlan plan,
        WorkflowPlanStep processingStep,
        IReadOnlyList<WorkflowScanExecution> scans,
        IReadOnlyList<WorkflowCalculationExecution> calculations)
    {
        var spectrumBinding = plan.Bindings.SingleOrDefault(
            binding => binding.To == new WorkflowPortReference(processingStep.Id, "spectrum"));
        if (spectrumBinding is null)
        {
            throw new InvalidDataException($"Processing step '{processingStep.Id}' has no bound spectrum input.");
        }

        var scan = scans.SingleOrDefault(s => s.NodeId == spectrumBinding.From.NodeId);
        if (scan is not { Phase: WorkflowScanPhase.HandedOff, Output: { } output, Evidence: { } evidence } ||
            evidence.AcquisitionId != output.AcquisitionId || evidence.ArtifactId != output.ArtifactId)
        {
            throw new InvalidDataException("The stored workflow result binding does not match the formal scan handoff.");
        }

        var existing = calculations.SingleOrDefault(c => c.NodeId == processingStep.Id);
        var processing = processingStep.Processing
            ?? throw new InvalidDataException($"Processing step '{processingStep.Id}' is missing frozen processing configuration.");
        var snapshot = processing.ProcessingConfigSnapshot;
        if (snapshot is not null && snapshot.Spectrum.Source != spectrumBinding.From)
            throw new InvalidDataException("The frozen spectrum declaration does not match the formal scan binding.");

        return new(
            processingStep.Id,
            processingStep.Title,
            processing.ConfigId,
            processing.PathlengthMm,
            spectrumBinding.From.NodeId,
            scan.Target,
            output,
            evidence,
            existing,
            snapshot);
    }

    private static WorkflowResultExecution? ReadResult(RunRow row) =>
        row.ResultExecution is null ? null : JsonSerializer.Deserialize<WorkflowResultExecution>(row.ResultExecution, JsonOptions);
}
