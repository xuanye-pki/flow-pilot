using Dapper;
using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure.Persistence;

internal sealed partial class PostgresWorkflowRunRepository(
    NpgsqlConnection connection,
    NpgsqlTransaction transaction) : IWorkflowRunRepository
{
    public Task InsertRunAsync(
        Guid runId,
        Guid revisionId,
        WorkflowSampleSnapshot sample,
        WorkflowRunStatus status,
        string currentNodeId,
        Guid? preparationWaitId,
        CancellationToken ct = default) =>
        connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO runs (run_id, revision_id, sample_id, sample_name, status, current_node_id, preparation_wait_id)
            VALUES (@RunId, @RevisionId, @SampleId, @SampleName, @Status, @NodeId, @WaitId);
            """, new
        {
            RunId = runId,
            RevisionId = revisionId,
            sample.SampleId,
            SampleName = sample.Name,
            Status = status.ToString(),
            NodeId = currentNodeId,
            WaitId = preparationWaitId,
        }, transaction, cancellationToken: ct));

    public Task InsertWaitAsync(Guid runId, Guid waitId, WorkflowPlanStep step, CancellationToken ct = default)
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

    public async Task<WorkflowStoredRun?> GetRunForUpdateAsync(string workflowId, Guid runId, CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<WorkflowRowMappings.RunRow>(new CommandDefinition(
            "SELECT " + WorkflowRowMappings.RunColumns + WorkflowRowMappings.RunDetailExtraColumns + "\n" +
            WorkflowRowMappings.FromWorkflowRuns + " AND r.run_id = @RunId FOR UPDATE OF r;",
            new { DefinitionId = workflowId, RunId = runId },
            transaction,
            cancellationToken: ct));
        if (row is null)
        {
            return null;
        }

        var waits = await ReadWaitsInternalAsync(runId, ct);
        return WorkflowRowMappings.ToStoredRun(row, waits);
    }

    public async Task<IReadOnlyList<WorkflowStoredWait>> ReadWaitsAsync(Guid runId, CancellationToken ct = default) =>
        (await ReadWaitsInternalAsync(runId, ct)).Select(WorkflowRowMappings.ToStoredWait).ToArray();

    public async Task<WorkflowStoredWait?> GetWaitByIdAsync(Guid runId, Guid waitId, CancellationToken ct = default)
    {
        var row = await connection.QuerySingleOrDefaultAsync<WorkflowRowMappings.WaitRow>(new CommandDefinition(
            WorkflowRowMappings.WaitQuery + " AND w.wait_id = @WaitId;",
            new { RunId = runId, WaitId = waitId },
            transaction,
            cancellationToken: ct));
        return row is null ? null : WorkflowRowMappings.ToStoredWait(row);
    }

    public Task<DateTime?> TryConfirmWaitAsync(
        Guid runId,
        Guid waitId,
        Guid responseKey,
        string operatorName,
        string nextNodeId,
        CancellationToken ct = default) =>
        connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition("""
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

    public async Task<bool> TryUpdateRunAfterWaitConfirmationAsync(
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
        CancellationToken ct = default)
    {
        var rows = await connection.ExecuteAsync(new CommandDefinition("""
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
            WaitNodeId = waitNodeId,
            ExpectedStatus = expectedStatus,
            IsPreparation = isPreparation,
            ResponseKey = responseKey,
            OperatorName = operatorName,
            ConfirmedAtUtc = confirmedAtUtc,
            Scan = newScan is null ? null : WorkflowRowMappings.Serialize(newScan),
            HasNewScan = newScan is not null,
            Scans = WorkflowRowMappings.Serialize(updatedScans),
        }, transaction, cancellationToken: ct));
        return rows == 1;
    }

    public async Task<bool> TryClaimScanAsync(
        Guid runId,
        string currentNodeId,
        IReadOnlyList<WorkflowScanExecution> previousScans,
        WorkflowScanExecution scan,
        IReadOnlyList<WorkflowScanExecution> updatedScans,
        CancellationToken ct = default)
    {
        var rows = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET scan_execution = CAST(@Scan AS jsonb),
                scan_executions = CAST(@UpdatedScans AS jsonb)
            WHERE run_id = @RunId AND status = @PendingScan AND current_node_id = @NodeId
                AND scan_executions = CAST(@PreviousScans AS jsonb);
            """, new
        {
            RunId = runId,
            Scan = WorkflowRowMappings.Serialize(scan),
            UpdatedScans = WorkflowRowMappings.Serialize(updatedScans),
            PreviousScans = WorkflowRowMappings.Serialize(previousScans),
            PendingScan = nameof(WorkflowRunStatus.PendingScan),
            NodeId = currentNodeId,
        }, transaction, cancellationToken: ct));
        return rows == 1;
    }

    public async Task<bool> TryRejectScanSubmissionAsync(
        Guid runId,
        IReadOnlyList<WorkflowScanExecution> previousScans,
        WorkflowScanExecution rejected,
        IReadOnlyList<WorkflowScanExecution> updatedScans,
        CancellationToken ct = default)
    {
        var rows = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET status = @ScanNeedsAttention,
                scan_execution = CAST(@Current AS jsonb),
                scan_executions = CAST(@UpdatedScans AS jsonb)
            WHERE run_id = @RunId AND scan_executions = CAST(@PreviousScans AS jsonb);
            """, new
        {
            RunId = runId,
            ScanNeedsAttention = nameof(WorkflowRunStatus.ScanNeedsAttention),
            Current = WorkflowRowMappings.Serialize(rejected),
            UpdatedScans = WorkflowRowMappings.Serialize(updatedScans),
            PreviousScans = WorkflowRowMappings.Serialize(previousScans),
        }, transaction, cancellationToken: ct));
        return rows == 1;
    }

    public async Task<bool> TrySaveScanProgressAsync(
        Guid runId,
        IReadOnlyList<WorkflowScanExecution> previousScans,
        WorkflowScanExecution current,
        IReadOnlyList<WorkflowScanExecution> updatedScans,
        WorkflowRunStatus status,
        string nextNodeId,
        CancellationToken ct = default)
    {
        var rows = await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE runs
            SET scan_execution = CAST(@Current AS jsonb),
                scan_executions = CAST(@UpdatedScans AS jsonb),
                status = @Status,
                current_node_id = @NextNodeId
            WHERE run_id = @RunId AND scan_executions = CAST(@PreviousScans AS jsonb);
            """, new
        {
            RunId = runId,
            Current = WorkflowRowMappings.Serialize(current),
            UpdatedScans = WorkflowRowMappings.Serialize(updatedScans),
            PreviousScans = WorkflowRowMappings.Serialize(previousScans),
            Status = status.ToString(),
            NextNodeId = nextNodeId,
        }, transaction, cancellationToken: ct));
        return rows == 1;
    }

    private async Task<WorkflowRowMappings.WaitRow[]> ReadWaitsInternalAsync(Guid runId, CancellationToken ct) =>
        (await connection.QueryAsync<WorkflowRowMappings.WaitRow>(new CommandDefinition(
            WorkflowRowMappings.WaitQuery + " ORDER BY w.created_at_utc, w.wait_id;",
            new { RunId = runId },
            transaction,
            cancellationToken: ct))).ToArray();
}
