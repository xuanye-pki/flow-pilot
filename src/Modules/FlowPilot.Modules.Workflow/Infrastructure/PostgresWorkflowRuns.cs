using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure;

internal sealed partial class PostgresWorkflowRuns(string connectionString, IWorkflowRevisions revisions) : IWorkflowRuns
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
        if (revision is null)
        {
            return null;
        }

        var (runId, waitId) = (Guid.NewGuid(), Guid.NewGuid());
        var preparation = revision.Plan.Steps[0];
        var status = WorkflowRunStatus.WaitingForPreparation;
        await using var connection = new NpgsqlConnection(connectionString);
        var startedAt = await connection.QuerySingleAsync<DateTime>(new CommandDefinition("""
            INSERT INTO runs (run_id, revision_id, sample_id, sample_name, status, current_node_id, preparation_wait_id)
            VALUES (@RunId, @RevisionId, @SampleId, @SampleName, @Status, @NodeId, @WaitId)
            RETURNING started_at_utc;
            """, new
        {
            RunId = runId,
            RevisionId = revisionId,
            sample.SampleId,
            SampleName = sample.Name,
            Status = status.ToString(),
            NodeId = preparation.Id,
            WaitId = waitId,
        }, cancellationToken: ct));
        return new(runId, sample, ToSummary(revision), revision.Plan.Title, status, preparation,
            new(waitId, preparation.ManualConfirmation!.Instruction), new(startedAt));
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
        return new(row.RunId, new(row.SampleId, row.SampleName),
            new(row.RevisionId, ChiantiWorkflow.DefinitionId, row.RevisionNumber, row.DraftVersion, new(row.PublishedAtUtc)),
            plan.Title, Enum.Parse<WorkflowRunStatus>(row.Status), plan.Steps.Single(step => step.Id == row.CurrentNodeId),
            new(row.WaitId, plan.Steps[0].ManualConfirmation!.Instruction, ReadReceipt(row, plan.Steps[1].Id)),
            new(row.StartedAtUtc), ReadScan(row), ReadResult(row));
    }

    public async Task<IReadOnlyList<WorkflowRunSummary>> ListRunsAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<RunRow>(new CommandDefinition(
            "SELECT " + RunColumns + "\n" + FromChiantiRuns + " ORDER BY r.started_at_utc DESC, r.run_id;",
            new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
        return rows.Select(row => new WorkflowRunSummary(row.RunId, new(row.SampleId, row.SampleName),
            row.RevisionNumber, Enum.Parse<WorkflowRunStatus>(row.Status), new(row.StartedAtUtc))).ToArray();
    }

    public async Task<WorkflowPreparationResult> ConfirmPreparationAsync(
        Guid runId, Guid waitId, Guid responseKey, string operatorName, CancellationToken ct = default,
        WorkflowScanTarget? target = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await ReadRunAsync(connection, runId, ct);
        if (row is null)
        {
            return new(WorkflowPreparationStatus.RunNotFound);
        }

        if (row.WaitId != waitId)
        {
            return new(WorkflowPreparationStatus.WaitMismatch);
        }

        var scanStep = ReadPlan(row).Steps[1];
        var nextNodeId = scanStep.Id;
        if (row.ResponseKey is null)
        {
            var scan = target is null ? null : CreateScan(target, scanStep.Scan!);
            await connection.OpenAsync(ct);
            await using var transaction = await BeginDurableUpdateAsync(connection, ct);
            var confirmedAt = await connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition("""
                UPDATE runs
                SET status = @PendingScan, current_node_id = @NextNodeId, preparation_response_key = @ResponseKey,
                    preparation_operator_name = @OperatorName, preparation_confirmed_at_utc = NOW(),
                    scan_execution = CAST(@Scan AS jsonb)
                WHERE run_id = @RunId AND preparation_wait_id = @WaitId
                    AND status = @Waiting AND preparation_response_key IS NULL
                RETURNING preparation_confirmed_at_utc;
                """, new
            {
                RunId = runId,
                WaitId = waitId,
                ResponseKey = responseKey,
                OperatorName = operatorName,
                NextNodeId = nextNodeId,
                PendingScan = nameof(WorkflowRunStatus.PendingScan),
                Waiting = nameof(WorkflowRunStatus.WaitingForPreparation),
                Scan = scan is null ? null : JsonSerializer.Serialize(scan, JsonOptions),
            }, transaction, cancellationToken: ct));
            await transaction.CommitAsync(ct);
            if (confirmedAt is { } timestamp)
            {
                return new(WorkflowPreparationStatus.Confirmed,
                    new(runId, waitId, responseKey, operatorName, new(timestamp), nextNodeId), scan);
            }

            // Read the committed receipt after a concurrent response wins the conditional update.
            row = await ReadRunAsync(connection, runId, ct);
            if (row is null)
            {
                return new(WorkflowPreparationStatus.RunNotFound);
            }
        }

        var receipt = ReadReceipt(row, nextNodeId);
        return receipt is not null && receipt.ResponseKey == responseKey && receipt.OperatorName == operatorName
            ? new(WorkflowPreparationStatus.Confirmed, receipt)
            : new(WorkflowPreparationStatus.ResponseConflict);
    }

    public async Task<WorkflowScanExecution?> TryClaimScanAsync(
        Guid runId, WorkflowScanTarget target, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await ReadRunAsync(connection, runId, ct);
        if (row is null || row.Status != nameof(WorkflowRunStatus.PendingScan) || row.ScanExecution is not null)
        {
            return null;
        }

        var scan = CreateScan(target, ReadPlan(row).Steps[1].Scan!);
        await connection.OpenAsync(ct);
        await using var transaction = await BeginDurableUpdateAsync(connection, ct);
        var rows = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET scan_execution = CAST(@Scan AS jsonb)
            WHERE run_id = @RunId AND status = @PendingScan AND scan_execution IS NULL;
            """, new { RunId = runId, Scan = JsonSerializer.Serialize(scan, JsonOptions), PendingScan = nameof(WorkflowRunStatus.PendingScan) },
            transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return rows == 1 ? scan : null;
    }

    public async Task RejectScanSubmissionAsync(Guid runId, string idempotencyKey, string failureCode, string reason,
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET status = @ScanNeedsAttention,
                scan_execution = scan_execution || jsonb_build_object(
                    'phase', @NeedsAttention, 'failureCode', @FailureCode, 'reason', @Reason)
            WHERE run_id = @RunId AND scan_execution->>'idempotencyKey' = @IdempotencyKey
                AND scan_execution->>'evidence' IS NULL AND scan_execution->>'output' IS NULL
                AND ((status = @PendingScan AND scan_execution->>'phase' = @Submitting)
                    OR (status = @ScanNeedsAttention AND scan_execution->>'phase' = @NeedsAttention
                        AND scan_execution->>'failureCode' = @SubmissionUncertain));
            """, new
        {
            RunId = runId,
            IdempotencyKey = idempotencyKey,
            FailureCode = failureCode,
            Reason = reason,
            PendingScan = nameof(WorkflowRunStatus.PendingScan),
            ScanNeedsAttention = nameof(WorkflowRunStatus.ScanNeedsAttention),
            Submitting = nameof(WorkflowScanPhase.Submitting),
            NeedsAttention = nameof(WorkflowScanPhase.NeedsAttention),
            WorkflowScanExecution.SubmissionUncertain,
        }, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<Guid>> ListUnsettledScanRunIdsAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT run_id FROM runs
            WHERE scan_execution IS NOT NULL AND (
                status = @PendingScan OR
                (status = @NeedsAttention AND (
                    scan_execution->>'failureCode' = @SubmissionUncertain OR
                    (scan_execution->>'failureCode' NOT IN (@SpectrumIntegrityError, 'ScanEvidenceMismatch') AND
                        scan_execution #>> '{evidence,coverageState}' = 'Partial' AND
                        scan_execution #>> '{evidence,artifactId}' IS NULL))))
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
        var status = current.Phase switch
        {
            WorkflowScanPhase.HandedOff => WorkflowRunStatus.PendingCalculation,
            WorkflowScanPhase.NeedsAttention => WorkflowRunStatus.ScanNeedsAttention,
            _ => WorkflowRunStatus.PendingScan,
        };

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs r
            SET scan_execution = CAST(@Current AS jsonb), status = @Status,
                current_node_id = CASE WHEN @HandedOff THEN v.execution_plan #>> '{steps,2,id}' ELSE r.current_node_id END
            FROM definition_revisions v
            WHERE v.revision_id = r.revision_id AND r.run_id = @RunId
                AND r.scan_execution = CAST(@Previous AS jsonb);
            """, new
        {
            RunId = runId,
            Previous = JsonSerializer.Serialize(previous, JsonOptions),
            Current = JsonSerializer.Serialize(current, JsonOptions),
            Status = status.ToString(),
            HandedOff = current.Phase == WorkflowScanPhase.HandedOff,
        }, cancellationToken: ct));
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

    private static WorkflowScanExecution CreateScan(WorkflowScanTarget target, WorkflowScan parameters) =>
        new($"workflow-scan-{Guid.NewGuid():N}", target, parameters, WorkflowScanPhase.Submitting, DateTimeOffset.UtcNow);

    private static Task<RunRow?> ReadRunAsync(NpgsqlConnection connection, Guid runId, CancellationToken ct) =>
        connection.QuerySingleOrDefaultAsync<RunRow>(new CommandDefinition(
            "SELECT " + RunColumns + """
            , r.revision_id AS RevisionId, r.current_node_id AS CurrentNodeId, r.preparation_wait_id AS WaitId,
              r.preparation_response_key AS ResponseKey, r.preparation_operator_name AS OperatorName,
              r.preparation_confirmed_at_utc AS ConfirmedAtUtc, v.draft_version AS DraftVersion,
              v.published_at_utc AS PublishedAtUtc, v.execution_plan::text AS ExecutionPlan,
              r.scan_execution::text AS ScanExecution, r.result_execution::text AS ResultExecution
            """ + "\n" + FromChiantiRuns + " AND r.run_id = @RunId;",
            new { ChiantiWorkflow.DefinitionId, RunId = runId }, cancellationToken: ct));

    private static WorkflowExecutionPlan ReadPlan(RunRow row) =>
        JsonSerializer.Deserialize<WorkflowExecutionPlan>(row.ExecutionPlan, JsonOptions)
            ?? throw new InvalidDataException("Missing stored workflow execution plan.");

    private static WorkflowPreparationReceipt? ReadReceipt(RunRow row, string nextNodeId) =>
        row.ResponseKey is { } responseKey
            ? new(row.RunId, row.WaitId, responseKey, row.OperatorName!, new(row.ConfirmedAtUtc!.Value), nextNodeId)
            : null;

    private static WorkflowRevisionSummary ToSummary(WorkflowRevision revision) =>
        new(revision.RevisionId, revision.DefinitionId, revision.RevisionNumber, revision.DraftVersion, revision.PublishedAtUtc);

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
        public string? ScanExecution { get; init; }
        public string? ResultExecution { get; init; }
        public string CurrentNodeId { get; init; } = "";
        public Guid WaitId { get; init; }
        public Guid? ResponseKey { get; init; }
        public string? OperatorName { get; init; }
        public DateTime? ConfirmedAtUtc { get; init; }
    }
}
