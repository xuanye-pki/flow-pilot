using System.Text.Json;
using Dapper;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;
using Npgsql;

namespace FlowPilot.Modules.Workflow.Infrastructure;

internal sealed class PostgresWorkflowDefinitions(
    string connectionString,
    IWorkflowDependencyLookup dependencies,
    IWorkflowFormulaValidator formulaValidator) : IWorkflowDefinitions, IWorkflowRevisions
{
    private const string RevisionColumns = """
        revision_id AS RevisionId, definition_id AS DefinitionId, revision_number AS RevisionNumber,
        draft_version AS DraftVersion, published_at_utc AS PublishedAtUtc, published_by AS PublishedBy
        """;
    private const string PlanColumn = ", execution_plan::text AS ExecutionPlan";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<WorkflowDraft> GetDraftAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var initial = ChiantiWorkflow.InitialDraft;
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO definition_drafts (definition_id, version, definition, positions, format_version)
            VALUES (@DefinitionId, @Version, CAST(@Definition AS jsonb), CAST(@Positions AS jsonb), @FormatVersion)
            ON CONFLICT (definition_id) DO NOTHING;
            """, new
        {
            initial.Definition.DefinitionId,
            initial.Version,
            WorkflowFormulas.FormatVersion,
            Definition = JsonSerializer.Serialize(initial.Definition, JsonOptions),
            Positions = JsonSerializer.Serialize(initial.Positions, JsonOptions),
        }, cancellationToken: ct));

        var row = await connection.QuerySingleAsync<DraftRow>(new CommandDefinition("""
            SELECT version AS Version, format_version AS FormatVersion, definition::text AS Definition, positions::text AS Positions
            FROM definition_drafts WHERE definition_id = @DefinitionId;
            """, new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
        var latest = await GetLatestSummaryAsync(connection, ct);
        WorkflowStoredFormat.CheckDraftVersion(row.FormatVersion);
        return new(row.Version, Deserialize<WorkflowDefinition>(row.Definition),
            Deserialize<Dictionary<string, WorkflowPosition>>(row.Positions), latest);
    }

    public async Task<WorkflowDraftResult> SaveDraftAsync(SaveWorkflowDraft request, CancellationToken ct = default)
    {
        var issues = WorkflowDefinitionRules.CheckDraft(request, out var definition);
        if (issues.Count > 0)
        {
            return new(Issues: issues);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        var version = await connection.QuerySingleOrDefaultAsync<long?>(new CommandDefinition("""
            UPDATE definition_drafts
            SET version = version + 1, definition = CAST(@Definition AS jsonb), positions = CAST(@Positions AS jsonb)
            WHERE definition_id = @DefinitionId AND version = @ExpectedVersion AND format_version = @FormatVersion
            RETURNING version;
            """, new
        {
            ChiantiWorkflow.DefinitionId,
            request.ExpectedVersion,
            WorkflowFormulas.FormatVersion,
            Definition = JsonSerializer.Serialize(definition, JsonOptions),
            Positions = JsonSerializer.Serialize(request.Positions, JsonOptions),
        }, cancellationToken: ct));

        if (version is null)
        {
            var current = await connection.QuerySingleOrDefaultAsync<DraftRow>(new CommandDefinition("""
                SELECT version AS Version, format_version AS FormatVersion
                FROM definition_drafts WHERE definition_id = @DefinitionId;
                """, new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
            if (current is not null) WorkflowStoredFormat.CheckDraftVersion(current.FormatVersion);
            return new(CurrentVersion: current?.Version ?? ChiantiWorkflow.InitialDraft.Version);
        }

        var latest = await GetLatestSummaryAsync(connection, ct);
        return new(Draft: new(version.Value, definition, request.Positions, latest));
    }

    public async Task<IReadOnlyList<WorkflowIssue>> ValidateAsync(WorkflowDefinition definition, CancellationToken ct = default) =>
        (await WorkflowDefinitionRules.CompileAsync(definition, dependencies, formulaValidator, ct)).Issues;

    public async Task<WorkflowPublicationResult> PublishAsync(long expectedVersion, CancellationToken ct = default, string? publishedBy = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var draft = await connection.QuerySingleOrDefaultAsync<DraftRow>(new CommandDefinition("""
            SELECT version AS Version, format_version AS FormatVersion, definition::text AS Definition
            FROM definition_drafts WHERE definition_id = @DefinitionId FOR UPDATE;
            """, new { ChiantiWorkflow.DefinitionId }, transaction, cancellationToken: ct));
        if (draft is not null) WorkflowStoredFormat.CheckDraftVersion(draft.FormatVersion);
        var existing = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition(
            "SELECT " + RevisionColumns + PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId AND draft_version = @ExpectedVersion;
                """, new { ChiantiWorkflow.DefinitionId, ExpectedVersion = expectedVersion }, transaction, cancellationToken: ct));
        if (existing is not null)
        {
            return new(Revision: ToRevision(existing));
        }

        if (draft is null || draft.Version != expectedVersion)
        {
            return new(CurrentVersion: draft?.Version ?? ChiantiWorkflow.InitialDraft.Version);
        }

        // Hold eligibility stable through commit. Methods takes the exclusive counterpart on archive.
        await connection.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock_shared(hashtextextended('methods.binding', 0))",
            transaction: transaction, cancellationToken: ct));
        var definition = Deserialize<WorkflowDefinition>(draft.Definition);
        var (plan, issues) = await WorkflowDefinitionRules.CompileAsync(definition, dependencies, formulaValidator, ct);
        if (plan is null)
        {
            return new(Issues: issues);
        }

        var revisionId = Guid.NewGuid();
        var row = await connection.QuerySingleAsync<RevisionRow>(new CommandDefinition("""
            INSERT INTO definition_revisions
                (revision_id, definition_id, revision_number, draft_version, execution_plan, published_by)
            SELECT @RevisionId, @DefinitionId, COALESCE(MAX(revision_number), 0) + 1, @DraftVersion,
                CAST(@ExecutionPlan AS jsonb), @PublishedBy
            FROM definition_revisions WHERE definition_id = @DefinitionId
            RETURNING
            """ + " " + RevisionColumns + PlanColumn + ";", new
        {
            RevisionId = revisionId,
            ChiantiWorkflow.DefinitionId,
            DraftVersion = expectedVersion,
            PublishedBy = publishedBy,
            ExecutionPlan = JsonSerializer.Serialize(plan, JsonOptions),
        }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return new(Revision: ToRevision(row));
    }

    public async Task<WorkflowMethodReferences> FindMethodReferencesAsync(
        Guid methodId, Guid[] methodRevisionIds, CancellationToken ct = default)
    {
        if (methodRevisionIds.Length == 0) return new([], []);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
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
            """, new { MethodId = methodId.ToString("D"), ScanType = WorkflowNodeTypes.MeasurementScan, ProcessingType = WorkflowNodeTypes.ProcessingScientific }, transaction, cancellationToken: ct));
        var published = (await rows.ReadAsync<Guid>()).ToArray();
        var known = methodRevisionIds.ToHashSet();
        var drafts = (await rows.ReadAsync<DraftMethodReferenceRow>())
            .Where(row => Guid.TryParse(row.MethodRevisionId, out var id) && known.Contains(id))
            .Select(row => new WorkflowDraftMethodReference(row.DefinitionId, row.Version))
            .Distinct().OrderBy(row => row.DefinitionId, StringComparer.Ordinal).ThenBy(row => row.Version).ToArray();
        await transaction.CommitAsync(ct);
        return new(published, drafts);
    }

    private sealed record DraftMethodReferenceRow(string DefinitionId, long Version, string? MethodRevisionId);

    public async Task<WorkflowRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition(
            "SELECT " + RevisionColumns + PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId AND revision_id = @RevisionId;
                """, new { ChiantiWorkflow.DefinitionId, RevisionId = revisionId }, cancellationToken: ct));
        return row is null ? null : ToRevision(row);
    }

    public async Task<WorkflowRevision?> GetLatestRevisionAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition(
            "SELECT " + RevisionColumns + PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId ORDER BY revision_number DESC LIMIT 1;
                """, new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
        return row is null ? null : ToRevision(row);
    }

    public async Task<IReadOnlyList<WorkflowRevisionSummary>> ListRevisionsAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<RevisionRow>(new CommandDefinition(
            "SELECT " + RevisionColumns + PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId ORDER BY revision_number DESC;
                """, new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
        return rows.Select(ToSummary).ToArray();
    }

    private static async Task<WorkflowRevisionSummary?> GetLatestSummaryAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        var row = await connection.QuerySingleOrDefaultAsync<RevisionRow>(new CommandDefinition(
            "SELECT " + RevisionColumns + PlanColumn + """
                 FROM definition_revisions WHERE definition_id = @DefinitionId ORDER BY revision_number DESC LIMIT 1;
                """, new { ChiantiWorkflow.DefinitionId }, cancellationToken: ct));
        return row is null ? null : ToSummary(row);
    }

    private static WorkflowRevisionSummary ToSummary(RevisionRow row)
    {
        _ = WorkflowStoredFormat.ReadPlan(row.ExecutionPlan);
        return new(row.RevisionId, row.DefinitionId, row.RevisionNumber, row.DraftVersion,
            new DateTimeOffset(row.PublishedAtUtc), row.PublishedBy);
    }

    private static WorkflowRevision ToRevision(RevisionRow row) =>
        new(row.RevisionId, row.DefinitionId, row.RevisionNumber, row.DraftVersion, new DateTimeOffset(row.PublishedAtUtc),
            WorkflowStoredFormat.ReadPlan(row.ExecutionPlan), row.PublishedBy);

    private static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, JsonOptions) ?? throw new InvalidDataException($"Missing stored {typeof(T).Name}.");

    private sealed class DraftRow
    {
        public long Version { get; init; }
        public int? FormatVersion { get; init; }
        public string Definition { get; init; } = "";
        public string Positions { get; init; } = "";
    }

    private sealed class RevisionRow
    {
        public Guid RevisionId { get; init; }
        public string DefinitionId { get; init; } = "";
        public int RevisionNumber { get; init; }
        public long DraftVersion { get; init; }
        public DateTime PublishedAtUtc { get; init; }
        public string? PublishedBy { get; init; }
        public string ExecutionPlan { get; init; } = "";
    }
}
