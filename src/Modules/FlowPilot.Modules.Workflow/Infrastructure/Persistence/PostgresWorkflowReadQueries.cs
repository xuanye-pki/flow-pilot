using System.Data;
using Dapper;
using FlowPilot.Modules.Workflow.Application.Ports;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure.Persistence;

internal sealed class PostgresWorkflowReadQueries(string connectionString) : IWorkflowReadQueries
{
    public async Task<WorkflowDraft?> GetDraftAsync(string workflowId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<WorkflowRowMappings.DraftRow>(new CommandDefinition("""
            SELECT version AS Version, format_version AS FormatVersion, definition::text AS Definition, positions::text AS Positions
            FROM definition_drafts WHERE definition_id = @DefinitionId;
            """, new { DefinitionId = workflowId }, cancellationToken: ct));
        if (row is null)
        {
            return null;
        }

        var stored = WorkflowRowMappings.ToStoredDraft(row);
        var latest = await GetLatestRevisionSummaryAsync(connection, workflowId, ct);
        return new(stored.Version, stored.Definition, stored.Positions, latest);
    }

    public async Task<WorkflowRevision?> GetRevisionAsync(string workflowId, Guid revisionId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<WorkflowRowMappings.RevisionRow>(new CommandDefinition(
            "SELECT " + WorkflowRowMappings.RevisionColumns + WorkflowRowMappings.PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId AND revision_id = @RevisionId;
                """, new { DefinitionId = workflowId, RevisionId = revisionId }, cancellationToken: ct));
        return row is null ? null : WorkflowRowMappings.ToRevision(row);
    }

    public async Task<WorkflowRevision?> GetLatestRevisionAsync(string workflowId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<WorkflowRowMappings.RevisionRow>(new CommandDefinition(
            "SELECT " + WorkflowRowMappings.RevisionColumns + WorkflowRowMappings.PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId ORDER BY revision_number DESC LIMIT 1;
                """, new { DefinitionId = workflowId }, cancellationToken: ct));
        return row is null ? null : WorkflowRowMappings.ToRevision(row);
    }

    public async Task<WorkflowRevisionSummary?> GetLatestRevisionSummaryAsync(string workflowId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return await GetLatestRevisionSummaryAsync(connection, workflowId, ct);
    }

    public async Task<IReadOnlyList<WorkflowRevisionSummary>> ListRevisionsAsync(string workflowId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<WorkflowRowMappings.RevisionRow>(new CommandDefinition(
            "SELECT " + WorkflowRowMappings.RevisionColumns + WorkflowRowMappings.PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId ORDER BY revision_number DESC;
                """, new { DefinitionId = workflowId }, cancellationToken: ct));
        return rows.Select(WorkflowRowMappings.ToSummary).ToArray();
    }

    public async Task<WorkflowMethodReferences> FindMethodReferencesAsync(
        Guid methodId,
        Guid[] methodRevisionIds,
        CancellationToken ct = default)
    {
        if (methodRevisionIds.Length == 0)
        {
            return new([], []);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        using var rows = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT DISTINCT revision_id
            FROM definition_revisions
            CROSS JOIN LATERAL jsonb_array_elements(execution_plan -> 'steps') AS step(data)
            WHERE step.data -> 'scan' ->> 'methodId' = @MethodId
               OR step.data -> 'processing' -> 'processingConfigSnapshot' -> 'methodBinding' ->> 'methodId' = @MethodId
            ORDER BY revision_id;

            SELECT definition_id AS DefinitionId, version AS Version,
                node.data -> 'config' ->> 'methodRevisionId' AS MethodRevisionId
            FROM definition_drafts
            CROSS JOIN LATERAL jsonb_array_elements(definition -> 'nodes') AS node(data)
            WHERE node.data ->> 'typeId' IN (@ScanType, @ProcessingType);
            """,
            new
            {
                MethodId = methodId.ToString("D"),
                ScanType = WorkflowNodeTypes.MeasurementScan,
                ProcessingType = WorkflowNodeTypes.ProcessingScientific,
            },
            transaction,
            cancellationToken: ct));
        var published = (await rows.ReadAsync<Guid>()).ToArray();
        var known = methodRevisionIds.ToHashSet();
        var drafts = (await rows.ReadAsync<DraftMethodReferenceRow>())
            .Where(row => Guid.TryParse(row.MethodRevisionId, out var id) && known.Contains(id))
            .Select(row => new WorkflowDraftMethodReference(row.DefinitionId, row.Version))
            .Distinct()
            .OrderBy(row => row.DefinitionId, StringComparer.Ordinal)
            .ThenBy(row => row.Version)
            .ToArray();
        await transaction.CommitAsync(ct);
        return new(published, drafts);
    }

    public async Task<WorkflowStoredRun?> GetRunAsync(string workflowId, Guid runId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<WorkflowRowMappings.RunRow>(new CommandDefinition(
            "SELECT " + WorkflowRowMappings.RunColumns + WorkflowRowMappings.RunDetailExtraColumns + "\n" +
            WorkflowRowMappings.FromWorkflowRuns + " AND r.run_id = @RunId;",
            new { DefinitionId = workflowId, RunId = runId },
            cancellationToken: ct));
        if (row is null)
        {
            return null;
        }

        var waits = (await connection.QueryAsync<WorkflowRowMappings.WaitRow>(new CommandDefinition(
            WorkflowRowMappings.WaitQuery + " ORDER BY w.created_at_utc, w.wait_id;",
            new { RunId = runId },
            cancellationToken: ct))).ToArray();
        return WorkflowRowMappings.ToStoredRun(row, waits);
    }

    public async Task<IReadOnlyList<WorkflowRunSummary>> ListRunsAsync(string workflowId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<WorkflowRowMappings.RunRow>(new CommandDefinition(
            "SELECT " + WorkflowRowMappings.RunColumns + ", v.execution_plan::text AS ExecutionPlan\n" +
            WorkflowRowMappings.FromWorkflowRuns +
            " ORDER BY r.started_at_utc DESC, r.run_id;",
            new { DefinitionId = workflowId },
            cancellationToken: ct));
        return rows.Select(row =>
        {
            _ = WorkflowStoredFormat.ReadPlan(row.ExecutionPlan);
            return new WorkflowRunSummary(row.RunId, new(row.SampleId, row.SampleName),
                row.RevisionNumber, Enum.Parse<WorkflowRunStatus>(row.Status), new(row.StartedAtUtc));
        }).ToArray();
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
            WorkflowRunRules.FrozenVersionUnavailable,
        }, cancellationToken: ct));
        return ids.ToArray();
    }

    private static async Task<WorkflowRevisionSummary?> GetLatestRevisionSummaryAsync(
        NpgsqlConnection connection,
        string workflowId,
        CancellationToken ct)
    {
        var row = await connection.QuerySingleOrDefaultAsync<WorkflowRowMappings.RevisionRow>(new CommandDefinition(
            "SELECT " + WorkflowRowMappings.RevisionColumns + WorkflowRowMappings.PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId ORDER BY revision_number DESC LIMIT 1;
                """, new { DefinitionId = workflowId }, cancellationToken: ct));
        return row is null ? null : WorkflowRowMappings.ToSummary(row);
    }

    private sealed record DraftMethodReferenceRow(string DefinitionId, long Version, string? MethodRevisionId);
}
