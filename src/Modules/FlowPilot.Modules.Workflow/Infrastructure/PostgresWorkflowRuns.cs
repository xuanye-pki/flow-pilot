using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure;

internal sealed partial class PostgresWorkflowRuns(string connectionString, IWorkflowRevisions revisions,
    IWorkflowSampleInputStore sampleInputs, IWorkflowFormulaValidator formulas) : IWorkflowRuns
{
    private const string RunColumns = """
        r.run_id AS RunId, r.sample_id AS SampleId, r.sample_name AS SampleName,
        r.status AS Status, r.started_at_utc AS StartedAtUtc, v.revision_number AS RevisionNumber
        """;
    private const string FromChiantiRuns = """
        FROM runs r JOIN definition_revisions v ON r.revision_id = v.revision_id
        WHERE v.definition_id = @DefinitionId
        """;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<WorkflowRun?> StartRunAsync(WorkflowSampleSnapshot sample, Guid revisionId, CancellationToken ct = default)
    {
        var revision = await revisions.GetRevisionAsync(revisionId, ct);
        if (revision is null || revision.Plan.Steps.Count == 0)
        {
            return null;
        }
        foreach (var step in revision.Plan.Steps.Where(step => step.TypeId == ChiantiWorkflow.Processing))
        {
            if (step.Processing?.ProcessingConfigSnapshot is not { } snapshot)
                throw new WorkflowCompatibilityException("WorkflowLegacyProcessingUnsupported",
                    "旧目录处理配置仅支持独立重处理。请发布包含处理步骤的新工作流修订。");
            formulas.RequireExecutable(snapshot);
        }

        var runId = Guid.NewGuid();
        var firstStep = revision.Plan.Steps[0];
        var status = StatusForStep(firstStep);
        Guid? prepWaitId = null;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await BeginDurableUpdateAsync(connection, ct);

        if (firstStep.TypeId == ChiantiWorkflow.Manual)
        {
            var waitId = Guid.NewGuid();
            var confirmation = firstStep.ManualConfirmation!;
            if (confirmation.Role == ChiantiWorkflow.PreparationRole)
            {
                prepWaitId = waitId;
            }

            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO runs (run_id, revision_id, sample_id, sample_name, status, current_node_id, preparation_wait_id)
                VALUES (@RunId, @RevisionId, @SampleId, @SampleName, @Status, @NodeId, @WaitId);
                """, new
            {
                RunId = runId,
                RevisionId = revisionId,
                sample.SampleId,
                SampleName = sample.Name,
                Status = status.ToString(),
                NodeId = firstStep.Id,
                WaitId = prepWaitId,
            }, transaction, cancellationToken: ct));

            await InsertWaitAsync(connection, transaction, runId, waitId, firstStep, ct);
        }
        else
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO runs (run_id, revision_id, sample_id, sample_name, status, current_node_id, preparation_wait_id)
                VALUES (@RunId, @RevisionId, @SampleId, @SampleName, @Status, @NodeId, NULL);
                """, new
            {
                RunId = runId,
                RevisionId = revisionId,
                sample.SampleId,
                SampleName = sample.Name,
                Status = status.ToString(),
                NodeId = firstStep.Id,
            }, transaction, cancellationToken: ct));
        }

        await transaction.CommitAsync(ct);
        return await GetRunAsync(runId, ct);
    }

    public async Task<WorkflowRun?> GetRunAsync(Guid runId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await ReadRunAsync(connection, runId, ct);
        if (row is null)
        {
            return null;
        }

        var plan = ReadPlan(row);
        var waitRows = await ReadWaitsAsync(connection, runId, ct);
        var evidence = plan.SampleFields.Count > 0 &&
            waitRows.Any(wait => wait.ResponseKey is not null && wait.NodeId == SamplePreparationNodeId(plan))
                ? await sampleInputs.ReadAsync(runId, null, ct)
                : null;
        var stepIndex = StepIndexMap(plan);
        var waits = waitRows
            .OrderBy(w => stepIndex.GetValueOrDefault(w.NodeId, int.MaxValue))
            .Select(w => ToRunWait(w, row, plan, evidence))
            .ToArray();
        var currentStep = plan.Steps.Single(step => step.Id == row.CurrentNodeId);
        var currentWait = currentStep.TypeId == ChiantiWorkflow.Manual
            ? waits.SingleOrDefault(w => w.NodeId == currentStep.Id)
            : null;
        var prepWait = waits.FirstOrDefault(w => w.Role == ChiantiWorkflow.PreparationRole);
        var preparation = prepWait is null ? null : new WorkflowPreparationWait(prepWait.WaitId, prepWait.Instruction, prepWait.Receipt);

        var scans = ReadScans(row);
        var activeScan = currentStep.TypeId == ChiantiWorkflow.Scan
            ? scans.SingleOrDefault(s => s.NodeId == currentStep.Id)
            : scans.LastOrDefault();

        var calculations = ReadCalculations(row);
        var activeCalc = currentStep.TypeId == ChiantiWorkflow.Processing
            ? calculations.SingleOrDefault(c => c.NodeId == currentStep.Id)
            : calculations.LastOrDefault();
        var result = ReadResult(row) ?? (activeCalc is null
            ? null
            : new WorkflowResultExecution(activeCalc.CalculationId, activeCalc.FailureCode, activeCalc.Reason));

        var registration = ReadRegistration(row);

        return new(
            row.RunId,
            new(row.SampleId, row.SampleName),
            new(row.RevisionId, ChiantiWorkflow.DefinitionId, row.RevisionNumber, row.DraftVersion,
                new(row.PublishedAtUtc), row.PublishedBy),
            plan.Title,
            Enum.Parse<WorkflowRunStatus>(row.Status),
            currentStep,
            preparation,
            new(row.StartedAtUtc),
            activeScan,
            result,
            currentWait,
            waits,
            scans,
            calculations,
            registration);
    }

    public async Task<IReadOnlyList<WorkflowRunSummary>> ListRunsAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<RunRow>(new CommandDefinition(
            "SELECT " + RunColumns + ", v.execution_plan::text AS ExecutionPlan\n" + FromChiantiRuns +
            " ORDER BY r.started_at_utc DESC, r.run_id;",
            new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
        return rows.Select(row =>
        {
            _ = ReadPlan(row);
            return new WorkflowRunSummary(row.RunId, new(row.SampleId, row.SampleName),
                row.RevisionNumber, Enum.Parse<WorkflowRunStatus>(row.Status), new(row.StartedAtUtc));
        }).ToArray();
    }

    public async Task<WorkflowPreparationResult> ConfirmPreparationAsync(
        Guid runId, Guid waitId, Guid responseKey, string operatorName, CancellationToken ct = default,
        WorkflowScanTarget? target = null, WorkflowSampleInputSubmission? sampleInput = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await BeginDurableUpdateAsync(connection, ct);
        var row = await ReadRunAsync(connection, runId, ct, transaction);
        if (row is null)
        {
            return new(WorkflowPreparationStatus.RunNotFound);
        }

        var waitRow = await ReadWaitByIdAsync(connection, runId, waitId, ct, transaction);
        if (waitRow is null)
        {
            return new(WorkflowPreparationStatus.WaitMismatch);
        }

        var plan = ReadPlan(row);
        var nextStep = NextStepAfter(plan, waitRow.NodeId);
        var nextNodeId = nextStep?.Id ?? waitRow.NodeId;
        var sampleRow = RequiredSampleRow(row, waitRow, plan);
        var evidence = sampleRow is not null && waitRow.ResponseKey is not null
            ? await sampleInputs.ReadAsync(runId, transaction, ct)
            : null;
        var receipt = ToReceipt(waitRow, nextNodeId, sampleRow, evidence);

        if (receipt is not null && (receipt.ResponseKey != responseKey || receipt.OperatorName != operatorName))
            return new(WorkflowPreparationStatus.ResponseConflict);

        var expectedStatus = waitRow.Role == ChiantiWorkflow.ReviewRole
            ? nameof(WorkflowRunStatus.WaitingForReview)
            : nameof(WorkflowRunStatus.WaitingForPreparation);
        if (receipt is null && (row.CurrentNodeId != waitRow.NodeId || row.Status != expectedStatus))
            return new(WorkflowPreparationStatus.WaitMismatch);

        if (sampleRow is not null && sampleInput is not null && sampleInput.RowId != sampleRow.RowId)
            return new(WorkflowPreparationStatus.SampleRowMismatch);

        if (!TryOrderSampleValues(sampleRow, sampleInput, out var fields, out var reason))
            return new(receipt is null ? WorkflowPreparationStatus.InvalidSampleInput : WorkflowPreparationStatus.ResponseConflict,
                Reason: reason);

        if (receipt is not null)
        {
            return receipt.SampleInput is null || receipt.SampleInput.Fields.SequenceEqual(fields)
                ? new(WorkflowPreparationStatus.Confirmed, receipt)
                : new(WorkflowPreparationStatus.ResponseConflict);
        }

        var nextStatus = StatusForStep(nextStep);
        if (nextStep?.TypeId == ChiantiWorkflow.Scan && sampleRow is null)
            await RequireConfirmedSampleInputAsync(connection, row, plan, ct, transaction);
        var scan = nextStep?.TypeId == ChiantiWorkflow.Scan && target is not null
            ? CreateScan(target, nextStep.Scan!, nextStep.Id)
            : null;
        var existingScans = ReadScans(row);
        var updatedScans = scan is null ? existingScans : [.. existingScans, scan];

        WorkflowConfirmedSampleInput? confirmedInput = null;
        if (sampleRow is not null)
        {
            confirmedInput = new(sampleRow.RowId, Guid.NewGuid(), fields);
            if (!await sampleInputs.TryAddAsync(new(runId, waitId, responseKey, confirmedInput), transaction, ct))
                return new(WorkflowPreparationStatus.ResponseConflict);
        }

        var confirmedAt = await connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition("""
            UPDATE run_waits
            SET response_key = @ResponseKey,
                operator_name = @OperatorName,
                confirmed_at_utc = NOW(),
                next_node_id = @NextNodeId
            WHERE run_id = @RunId AND wait_id = @WaitId AND response_key IS NULL
            RETURNING confirmed_at_utc;
            """, new
        {
            RunId = runId,
            WaitId = waitId,
            ResponseKey = responseKey,
            OperatorName = operatorName,
            NextNodeId = nextNodeId,
        }, transaction, cancellationToken: ct));
        if (confirmedAt is not { } timestamp) return new(WorkflowPreparationStatus.WaitMismatch);

        if (nextStep?.TypeId == ChiantiWorkflow.Manual)
            await InsertWaitAsync(connection, transaction, runId, Guid.NewGuid(), nextStep, ct);

        var updatedRuns = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET status = @NextStatus,
                current_node_id = @NextNodeId,
                preparation_response_key = CASE WHEN @IsPreparation THEN @ResponseKey ELSE preparation_response_key END,
                preparation_operator_name = CASE WHEN @IsPreparation THEN @OperatorName ELSE preparation_operator_name END,
                preparation_confirmed_at_utc = CASE WHEN @IsPreparation THEN @ConfirmedAtUtc ELSE preparation_confirmed_at_utc END,
                scan_execution = COALESCE(CAST(@Scan AS jsonb), scan_execution),
                scan_executions = CASE WHEN @HasNewScan THEN CAST(@Scans AS jsonb) ELSE scan_executions END
            WHERE run_id = @RunId AND current_node_id = @WaitNodeId AND status = @ExpectedStatus;
            """, new
        {
            RunId = runId,
            NextStatus = nextStatus.ToString(),
            NextNodeId = nextNodeId,
            WaitNodeId = waitRow.NodeId,
            ExpectedStatus = expectedStatus,
            IsPreparation = waitRow.Role == ChiantiWorkflow.PreparationRole,
            ResponseKey = responseKey,
            OperatorName = operatorName,
            ConfirmedAtUtc = timestamp,
            Scan = scan is null ? null : JsonSerializer.Serialize(scan, JsonOptions),
            HasNewScan = scan is not null,
            Scans = JsonSerializer.Serialize(updatedScans, JsonOptions),
        }, transaction, cancellationToken: ct));
        if (updatedRuns != 1) return new(WorkflowPreparationStatus.WaitMismatch);

        await transaction.CommitAsync(ct);
        return new(WorkflowPreparationStatus.Confirmed,
            new(runId, waitId, responseKey, operatorName, new(timestamp), nextNodeId, confirmedInput), scan);
    }

    public async Task<WorkflowScanExecution?> TryClaimScanAsync(
        Guid runId, WorkflowScanTarget target, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await ReadRunAsync(connection, runId, ct);
        if (row is null || row.Status != nameof(WorkflowRunStatus.PendingScan))
        {
            return null;
        }

        var plan = ReadPlan(row);
        var currentStep = plan.Steps.SingleOrDefault(s => s.Id == row.CurrentNodeId);
        if (currentStep is not { TypeId: ChiantiWorkflow.Scan, Scan: { } parameters })
        {
            return null;
        }
        await RequireConfirmedSampleInputAsync(connection, row, plan, ct);

        var previousScans = ReadScans(row);
        if (previousScans.Any(s => s.NodeId == currentStep.Id))
        {
            return null;
        }

        var scan = CreateScan(target, parameters, currentStep.Id);
        var updatedScans = previousScans.Append(scan).ToArray();

        await connection.OpenAsync(ct);
        await using var transaction = await BeginDurableUpdateAsync(connection, ct);
        var rows = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET scan_execution = CAST(@Scan AS jsonb),
                scan_executions = CAST(@UpdatedScans AS jsonb)
            WHERE run_id = @RunId AND status = @PendingScan AND current_node_id = @NodeId
                AND scan_executions = CAST(@PreviousScans AS jsonb);
            """, new
        {
            RunId = runId,
            Scan = JsonSerializer.Serialize(scan, JsonOptions),
            UpdatedScans = JsonSerializer.Serialize(updatedScans, JsonOptions),
            PreviousScans = JsonSerializer.Serialize(previousScans, JsonOptions),
            PendingScan = nameof(WorkflowRunStatus.PendingScan),
            NodeId = currentStep.Id,
        }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return rows == 1 ? scan : null;
    }

    public async Task RejectScanSubmissionAsync(Guid runId, string idempotencyKey, string failureCode, string reason,
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await ReadRunAsync(connection, runId, ct);
        if (row is null)
        {
            return;
        }

        var scans = ReadScans(row);
        var index = Array.FindIndex(scans, s => s.IdempotencyKey == idempotencyKey);
        if (index < 0)
        {
            return;
        }

        var previous = scans[index];
        if (previous.Evidence is not null || previous.Output is not null)
        {
            return;
        }

        var validState = (row.Status == nameof(WorkflowRunStatus.PendingScan) && previous.Phase == WorkflowScanPhase.Submitting) ||
            (row.Status == nameof(WorkflowRunStatus.ScanNeedsAttention) &&
             previous.Phase == WorkflowScanPhase.NeedsAttention &&
             previous.FailureCode == WorkflowScanExecution.SubmissionUncertain);
        if (!validState)
        {
            return;
        }

        var rejected = previous with
        {
            Phase = WorkflowScanPhase.NeedsAttention,
            FailureCode = failureCode,
            Reason = reason,
        };
        var updatedScans = scans.ToArray();
        updatedScans[index] = rejected;

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET status = @ScanNeedsAttention,
                scan_execution = CAST(@Current AS jsonb),
                scan_executions = CAST(@UpdatedScans AS jsonb)
            WHERE run_id = @RunId AND scan_executions = CAST(@PreviousScans AS jsonb);
            """, new
        {
            RunId = runId,
            ScanNeedsAttention = nameof(WorkflowRunStatus.ScanNeedsAttention),
            Current = JsonSerializer.Serialize(rejected, JsonOptions),
            UpdatedScans = JsonSerializer.Serialize(updatedScans, JsonOptions),
            PreviousScans = JsonSerializer.Serialize(scans, JsonOptions),
        }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<Guid>> ListUnsettledScanRunIdsAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT run_id FROM runs
            WHERE EXISTS (
                SELECT 1
                FROM jsonb_array_elements(
                    CASE WHEN jsonb_array_length(scan_executions) > 0 THEN scan_executions
                         WHEN scan_execution IS NOT NULL THEN jsonb_build_array(scan_execution)
                         ELSE '[]'::jsonb
                    END
                ) AS scan
                WHERE (scan->>'nodeId' IS NULL OR scan->>'nodeId' = current_node_id) AND (
                    (status = @PendingScan AND scan->>'phase' <> 'HandedOff') OR
                    (status = @NeedsAttention AND (
                        scan->>'failureCode' = @SubmissionUncertain OR
                        (COALESCE(scan->>'failureCode', '') NOT IN (@SpectrumIntegrityError, 'ScanEvidenceMismatch') AND
                            scan #>> '{evidence,coverageState}' = 'Partial' AND
                            scan #>> '{evidence,artifactId}' IS NULL))))
            )
            ORDER BY started_at_utc, run_id;
            """, new
        {
            PendingScan = nameof(WorkflowRunStatus.PendingScan),
            NeedsAttention = nameof(WorkflowRunStatus.ScanNeedsAttention),
            WorkflowScanExecution.SubmissionUncertain,
            WorkflowScanExecution.SpectrumIntegrityError,
        }, cancellationToken: ct));
        return rows.ToArray();
    }

    public async Task SaveScanProgressAsync(Guid runId, WorkflowScanExecution previous, WorkflowScanExecution current,
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await ReadRunAsync(connection, runId, ct);
        if (row is null)
        {
            return;
        }

        var scans = ReadScans(row);
        var index = Array.FindIndex(scans, s => s.IdempotencyKey == previous.IdempotencyKey && s.NodeId == previous.NodeId);
        if (index < 0 || scans[index] != previous)
        {
            return;
        }

        var updatedScans = scans.ToArray();
        updatedScans[index] = current;

        var plan = ReadPlan(row);
        WorkflowPlanStep? nextStep = null;
        WorkflowRunStatus status;
        string nextNodeId;
        if (current.Phase == WorkflowScanPhase.HandedOff)
        {
            nextStep = NextStepAfter(plan, previous.NodeId);
            status = StatusForStep(nextStep);
            nextNodeId = nextStep?.Id ?? previous.NodeId;
        }
        else
        {
            status = current.Phase == WorkflowScanPhase.NeedsAttention
                ? WorkflowRunStatus.ScanNeedsAttention
                : WorkflowRunStatus.PendingScan;
            nextNodeId = row.CurrentNodeId;
        }

        await connection.OpenAsync(ct);
        await using var transaction = await BeginDurableUpdateAsync(connection, ct);
        var updated = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET scan_execution = CAST(@Current AS jsonb),
                scan_executions = CAST(@UpdatedScans AS jsonb),
                status = @Status,
                current_node_id = @NextNodeId
            WHERE run_id = @RunId AND scan_executions = CAST(@PreviousScans AS jsonb);
            """, new
        {
            RunId = runId,
            Current = JsonSerializer.Serialize(current, JsonOptions),
            UpdatedScans = JsonSerializer.Serialize(updatedScans, JsonOptions),
            PreviousScans = JsonSerializer.Serialize(scans, JsonOptions),
            Status = status.ToString(),
            NextNodeId = nextNodeId,
        }, transaction, cancellationToken: ct));

        if (updated == 1 && nextStep?.TypeId == ChiantiWorkflow.Manual)
        {
            await InsertWaitAsync(connection, transaction, runId, Guid.NewGuid(), nextStep, ct);
        }

        await transaction.CommitAsync(ct);
    }

    private static WorkflowRunStatus StatusForStep(WorkflowPlanStep? step) => step?.TypeId switch
    {
        null => WorkflowRunStatus.Completed,
        ChiantiWorkflow.Manual when step.ManualConfirmation?.Role == ChiantiWorkflow.ReviewRole => WorkflowRunStatus.WaitingForReview,
        ChiantiWorkflow.Manual => WorkflowRunStatus.WaitingForPreparation,
        ChiantiWorkflow.Scan => WorkflowRunStatus.PendingScan,
        ChiantiWorkflow.Processing => WorkflowRunStatus.PendingCalculation,
        ChiantiWorkflow.Register => WorkflowRunStatus.PendingRegistration,
        _ => throw new InvalidDataException($"Unsupported plan step type '{step?.TypeId}'."),
    };

    private static WorkflowPlanStep? NextStepAfter(WorkflowExecutionPlan plan, string nodeId)
    {
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            if (plan.Steps[i].Id == nodeId)
            {
                return i + 1 < plan.Steps.Count ? plan.Steps[i + 1] : null;
            }
        }

        return null;
    }

    private static Dictionary<string, int> StepIndexMap(WorkflowExecutionPlan plan)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            map[plan.Steps[i].Id] = i;
        }
        return map;
    }

    private static Task InsertWaitAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid runId,
        Guid waitId,
        WorkflowPlanStep step,
        CancellationToken ct)
    {
        var confirmation = step.ManualConfirmation!;
        return connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO run_waits (wait_id, run_id, node_id, node_title, role, instruction)
            VALUES (@WaitId, @RunId, @NodeId, @NodeTitle, @Role, @Instruction)
            ON CONFLICT (run_id, node_id) DO NOTHING;
            """, new
        {
            WaitId = waitId,
            RunId = runId,
            NodeId = step.Id,
            NodeTitle = step.Title,
            confirmation.Role,
            confirmation.Instruction,
        }, transaction, cancellationToken: ct));
    }

    private static async Task<NpgsqlTransaction> BeginDurableUpdateAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var transaction = await connection.BeginTransactionAsync(ct);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition("SET LOCAL synchronous_commit = on;", transaction: transaction,
                cancellationToken: ct));
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private static WorkflowScanExecution CreateScan(WorkflowScanTarget target, WorkflowScan parameters, string nodeId) =>
        new($"workflow-scan-{Guid.NewGuid():N}", target, parameters, WorkflowScanPhase.Submitting, DateTimeOffset.UtcNow, NodeId: nodeId);

    private static async Task<RunRow?> ReadRunAsync(NpgsqlConnection connection, Guid runId, CancellationToken ct,
        NpgsqlTransaction? transaction = null)
    {
        var row = await connection.QuerySingleOrDefaultAsync<RunRow>(new CommandDefinition(
            "SELECT " + RunColumns + """
            , r.revision_id AS RevisionId, r.current_node_id AS CurrentNodeId, r.preparation_wait_id AS WaitId,
              r.sample_row_id AS SampleRowId,
              r.preparation_response_key AS ResponseKey, r.preparation_operator_name AS OperatorName,
              r.preparation_confirmed_at_utc AS ConfirmedAtUtc, v.draft_version AS DraftVersion,
              v.published_at_utc AS PublishedAtUtc, v.published_by AS PublishedBy, v.execution_plan::text AS ExecutionPlan,
              r.scan_execution::text AS ScanExecution, r.scan_executions::text AS ScanExecutions,
              r.result_execution::text AS ResultExecution, r.calculation_executions::text AS CalculationExecutions,
              r.registration_execution::text AS RegistrationExecution
            """ + "\n" + FromChiantiRuns + " AND r.run_id = @RunId" +
            (transaction is null ? ";" : " FOR UPDATE OF r;"),
            new { ChiantiWorkflow.DefinitionId, RunId = runId }, transaction, cancellationToken: ct));
        if (row is not null) _ = ReadPlan(row);
        return row;
    }

    private const string WaitQuery = """
        SELECT w.wait_id AS WaitId, w.run_id AS RunId, w.node_id AS NodeId, w.node_title AS NodeTitle,
               w.role AS Role, w.instruction AS Instruction, w.response_key AS ResponseKey,
               w.operator_name AS OperatorName, w.confirmed_at_utc AS ConfirmedAtUtc, w.next_node_id AS NextNodeId
        FROM run_waits w
        WHERE w.run_id = @RunId
        """;

    private static async Task<IReadOnlyList<WaitRow>> ReadWaitsAsync(NpgsqlConnection connection, Guid runId, CancellationToken ct,
        NpgsqlTransaction? transaction = null) =>
        (await connection.QueryAsync<WaitRow>(new CommandDefinition(WaitQuery + " ORDER BY w.created_at_utc, w.wait_id;",
            new { RunId = runId }, transaction, cancellationToken: ct))).ToArray();

    private static Task<WaitRow?> ReadWaitByIdAsync(NpgsqlConnection connection, Guid runId, Guid waitId, CancellationToken ct,
        NpgsqlTransaction transaction) =>
        connection.QuerySingleOrDefaultAsync<WaitRow>(new CommandDefinition(WaitQuery + " AND w.wait_id = @WaitId;",
            new { RunId = runId, WaitId = waitId }, transaction, cancellationToken: ct));

    private static WorkflowExecutionPlan ReadPlan(RunRow row)
    {
        if (row.Plan is not null) return row.Plan;
        return row.Plan = WorkflowStoredFormat.ReadPlan(row.ExecutionPlan);
    }

    private static WorkflowRunWait ToRunWait(WaitRow row, RunRow run, WorkflowExecutionPlan plan, WorkflowSampleInputEvidence? evidence)
    {
        var nextNodeId = row.NextNodeId ?? NextStepAfter(plan, row.NodeId)?.Id ?? row.NodeId;
        var sampleRow = RequiredSampleRow(run, row, plan);
        return new(row.WaitId, row.NodeId, row.NodeTitle, row.Role, row.Instruction,
            ToReceipt(row, nextNodeId, sampleRow, evidence), sampleRow);
    }

    private static WorkflowSampleRow? RequiredSampleRow(RunRow run, WaitRow wait, WorkflowExecutionPlan plan)
    {
        if (plan.SampleFields.Count == 0 || wait.NodeId != SamplePreparationNodeId(plan))
            return null;

        return new(run.RunId, run.SampleRowId ?? throw MissingSampleEvidence(), plan.SampleFields);
    }

    private static string? SamplePreparationNodeId(WorkflowExecutionPlan plan) =>
        plan.Steps.FirstOrDefault(step => step.ManualConfirmation?.Role == ChiantiWorkflow.PreparationRole)?.Id;

    private async Task RequireConfirmedSampleInputAsync(NpgsqlConnection connection, RunRow run, WorkflowExecutionPlan plan,
        CancellationToken ct, NpgsqlTransaction? transaction = null)
    {
        if (plan.SampleFields.Count == 0) return;
        var nodeId = SamplePreparationNodeId(plan);
        var waits = await ReadWaitsAsync(connection, run.RunId, ct, transaction);
        var wait = waits.SingleOrDefault(item => item.NodeId == nodeId);
        var evidence = await sampleInputs.ReadAsync(run.RunId, transaction, ct);
        if (wait is null || ToRunWait(wait, run, plan, evidence).Receipt?.SampleInput is null)
            throw MissingSampleEvidence();
    }

    private static WorkflowPreparationReceipt? ToReceipt(WaitRow row, string nextNodeId, WorkflowSampleRow? sampleRow,
        WorkflowSampleInputEvidence? evidence)
    {
        if (row.ResponseKey is not { } responseKey) return null;
        WorkflowConfirmedSampleInput? input = null;
        if (sampleRow is not null)
        {
            if (evidence is null || evidence.AnalysisScopeId != row.RunId || evidence.WaitId != row.WaitId ||
                evidence.ResponseKey != responseKey || evidence.Input.RowId != sampleRow.RowId ||
                !TryOrderSampleValues(sampleRow, new(evidence.Input.RowId, evidence.Input.Fields), out var fields, out _))
                throw MissingSampleEvidence();
            input = new(sampleRow.RowId, evidence.Input.InputRevisionId, fields);
        }
        return new(row.RunId, row.WaitId, responseKey, row.OperatorName!, new(row.ConfirmedAtUtc!.Value),
            row.NextNodeId ?? nextNodeId, input);
    }

    private static WorkflowCompatibilityException MissingSampleEvidence() =>
        new("WorkflowSampleInputEvidenceMissing", "缺少与制样确认对应的样品行输入依据。");

    private static bool TryOrderSampleValues(WorkflowSampleRow? row, WorkflowSampleInputSubmission? submission,
        out WorkflowSampleValue[] ordered, out string? reason)
    {
        ordered = [];
        reason = null;
        if (row is null)
        {
            if (submission is null) return true;
            reason = "该待办不接受样品行字段。";
            return false;
        }

        if (submission?.Fields is not { } fields)
        {
            reason = "请提交本次样品行的全部必填字段。";
            return false;
        }

        var definitions = row.Fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
        var values = new Dictionary<string, WorkflowSampleValue>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field?.Name is null || !definitions.TryGetValue(field.Name, out var definition))
            {
                reason = "包含未声明的样品行字段。";
                return false;
            }
            if (field.Unit != definition.Unit || !double.IsFinite(field.Value) || field.Value <= 0 ||
                !values.TryAdd(field.Name, new(definition.Name, definition.Unit, field.Value)))
            {
                reason = $"样品行字段 {definition.Name} 的单位、数值或出现次数无效。";
                return false;
            }
        }
        foreach (var field in row.Fields)
        {
            if (values.ContainsKey(field.Name)) continue;
            reason = $"缺少样品行字段 {field.Name}。";
            return false;
        }
        ordered = row.Fields.Select(field => values[field.Name]).ToArray();
        return true;
    }

    private static WorkflowScanExecution[] ReadScans(RunRow row)
    {
        if (!string.IsNullOrWhiteSpace(row.ScanExecutions))
        {
            var list = JsonSerializer.Deserialize<WorkflowScanExecution[]>(row.ScanExecutions, JsonOptions);
            if (list is { Length: > 0 })
            {
                return list;
            }
        }

        if (row.ScanExecution is not null)
        {
            var single = JsonSerializer.Deserialize<WorkflowScanExecution>(row.ScanExecution, JsonOptions);
            if (single is not null)
            {
                return [single];
            }
        }

        return [];
    }

    private static WorkflowCalculationExecution[] ReadCalculations(RunRow row) =>
        string.IsNullOrWhiteSpace(row.CalculationExecutions)
            ? []
            : JsonSerializer.Deserialize<WorkflowCalculationExecution[]>(row.CalculationExecutions, JsonOptions) ?? [];

    private static WorkflowRegistrationExecution? ReadRegistration(RunRow row) =>
        string.IsNullOrWhiteSpace(row.RegistrationExecution)
            ? null
            : JsonSerializer.Deserialize<WorkflowRegistrationExecution>(row.RegistrationExecution, JsonOptions);

    private sealed class RunRow
    {
        public Guid RunId { get; init; }
        public Guid SampleId { get; init; }
        public string SampleName { get; init; } = "";
        public string Status { get; init; } = "";
        public DateTime StartedAtUtc { get; init; }
        public Guid RevisionId { get; init; }
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public DateTime PublishedAtUtc { get; init; }
        public string ExecutionPlan { get; init; } = "";
        public string? PublishedBy { get; init; }
        public WorkflowExecutionPlan? Plan { get; set; }
        public string? ScanExecution { get; init; }
        public string ScanExecutions { get; init; } = "[]";
        public string? ResultExecution { get; init; }
        public string CalculationExecutions { get; init; } = "[]";
        public string? RegistrationExecution { get; init; }
        public string CurrentNodeId { get; init; } = "";
        public Guid? SampleRowId { get; init; }
        public Guid? WaitId { get; init; }
        public Guid? ResponseKey { get; init; }
        public string? OperatorName { get; init; }
        public DateTime? ConfirmedAtUtc { get; init; }
    }

    private sealed class WaitRow
    {
        public Guid WaitId { get; init; }
        public Guid RunId { get; init; }
        public string NodeId { get; init; } = "";
        public string NodeTitle { get; init; } = "";
        public string Role { get; init; } = "";
        public string Instruction { get; init; } = "";
        public Guid? ResponseKey { get; init; }
        public string? OperatorName { get; init; }
        public DateTime? ConfirmedAtUtc { get; init; }
        public string? NextNodeId { get; init; }
    }
}
