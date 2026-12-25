using System.Data;
using Dapper;
using FlowPilot.Modules.Methods.Application;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure.Persistence;

internal sealed class PostgresMethodReadQueries(string connectionString) : IMethodReadQueries
{
    private const string VerifiedActorKey = "verified";

    private const string FavoriteLookup = """
        LEFT JOIN LATERAL (
            SELECT true AS is_favorite
            FROM method_favorites f
            WHERE f.method_id = m.method_id AND f.issuer = @Issuer AND f.subject = @Subject
        ) favorite ON true
        """;

    private const string DraftState = """
        CASE
            WHEN latest_published_revision_id IS NULL THEN 'draft'
            WHEN has_draft THEN 'modified'
            ELSE 'published'
        END
        """;

    public async Task<IReadOnlyList<WavelengthScanMethodSummary>> ListAsync(
        string? query = null,
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var trimmedQuery = query?.Trim();
        IEnumerable<MethodRowMappings.MethodRow> rows;

        if (string.IsNullOrEmpty(trimmedQuery))
        {
            rows = await connection.QueryAsync<MethodRowMappings.MethodRow>(new CommandDefinition($"""
                SELECT {MethodRowMappings.MethodColumns}
                FROM method_heads WHERE archived_at_utc IS NULL
                ORDER BY updated_at_utc DESC, method_code ASC;
                """, cancellationToken: ct)).ConfigureAwait(false);
        }
        else
        {
            var pattern = BrowsePattern(trimmedQuery);
            rows = await connection.QueryAsync<MethodRowMappings.MethodRow>(new CommandDefinition($"""
                SELECT {MethodRowMappings.MethodColumns}
                FROM method_heads
                WHERE archived_at_utc IS NULL AND (
                    name ILIKE @Pattern ESCAPE '\' OR method_code ILIKE @Pattern ESCAPE '\'
                )
                ORDER BY updated_at_utc DESC, method_code ASC;
                """, new { Pattern = pattern }, cancellationToken: ct)).ConfigureAwait(false);
        }

        return rows.Select(MethodRowMappings.ToSummary).ToArray();
    }

    public async Task<MethodLibraryPage> BrowseLibraryAsync(
        MethodLibraryQuery query,
        MethodVerifiedPrincipal? owner,
        CancellationToken ct = default)
    {
        if (!query.IsValid())
            throw new ArgumentException("Invalid method library query.", nameof(query));

        var trimmed = query.Search?.Trim();
        var pattern = string.IsNullOrEmpty(trimmed) ? null : BrowsePattern(trimmed);
        var order = query.Sort switch
        {
            "name" => "lower(name)",
            "type" => "method_type",
            "status" => "lifecycle_status",
            "version" => "method_version",
            "modified" => "updated_at_utc",
            _ => throw new ArgumentOutOfRangeException(nameof(query)),
        };
        var direction = query.Descending ? "DESC" : "ASC";
        var folderScope = query.IncludeDescendants
            ? $"folder_id IN ({MethodRowMappings.FolderSubtree} SELECT folder_id FROM descendants)"
            : "(NOT @FolderOnly OR folder_id IS NOT DISTINCT FROM @FolderId)";
        var metadata = query.SearchMetadata && pattern is not null ? """
            OR description ILIKE @Pattern ESCAPE '\'
            OR updated_by ILIKE @Pattern ESCAPE '\'
            OR instrument_model ILIKE @Pattern ESCAPE '\'
            OR folder_id IN (
                WITH RECURSIVE paths AS (
                    SELECT folder_id, name::text AS path FROM method_folders WHERE parent_folder_id IS NULL
                    UNION ALL
                    SELECT f.folder_id, p.path || ' / ' || f.name
                    FROM method_folders f JOIN paths p ON f.parent_folder_id = p.folder_id
                )
                SELECT folder_id FROM paths WHERE path ILIKE @Pattern ESCAPE '\'
            )
            """ : "";
        var where = $"""
            WHERE (archived_at_utc IS NOT NULL) = @ArchivedOnly AND {folderScope}
              AND (CAST(@MethodType AS text) IS NULL OR method_type = @MethodType)
              AND (CAST(@Status AS text) IS NULL OR ({DraftState}) = @Status)
              AND (CAST(@LifecycleStatus AS text) IS NULL OR lifecycle_status = @LifecycleStatus)
              AND (NOT @FavoritesOnly OR COALESCE(is_favorite, false))
              AND (CAST(@Pattern AS text) IS NULL OR name ILIKE @Pattern ESCAPE '\' OR method_code ILIKE @Pattern ESCAPE '\' {metadata})
            """;
        var args = new
        {
            query.ArchivedOnly,
            query.FolderOnly,
            query.FolderId,
            query.MethodType,
            query.Status,
            query.LifecycleStatus,
            query.FavoritesOnly,
            Pattern = pattern,
            Issuer = owner?.Issuer,
            Subject = owner?.Subject,
            query.PageSize,
            Offset = query.Page * query.PageSize,
        };

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        // One snapshot keeps page rows, total and folder counts consistent within a response.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct).ConfigureAwait(false);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition($"""
            SELECT {MethodRowMappings.MethodColumns}, instrument_model AS InstrumentModel,
                   COALESCE(is_favorite, false) AS IsFavorite
            FROM method_heads m {FavoriteLookup} {where}
            ORDER BY {order} {direction}, m.method_id ASC
            LIMIT @PageSize OFFSET @Offset;

            SELECT count(*)::integer FROM method_heads m {FavoriteLookup} {where};

            SELECT folder_id AS FolderId, count(*)::integer AS MethodCount,
                   count(*) FILTER (WHERE is_favorite)::integer AS FavoriteCount
            FROM method_heads m {FavoriteLookup}
            WHERE (archived_at_utc IS NOT NULL) = @ArchivedOnly
            GROUP BY folder_id;
            """, args, transaction, cancellationToken: ct)).ConfigureAwait(false);
        var items = (await results.ReadAsync<MethodRowMappings.MethodRow>().ConfigureAwait(false))
            .Select(row => new MethodLibraryItem(MethodRowMappings.ToSummary(row), row.InstrumentModel, row.IsFavorite)).ToArray();
        var total = await results.ReadSingleAsync<int>().ConfigureAwait(false);
        var counts = (await results.ReadAsync<MethodLibraryFolderCount>().ConfigureAwait(false)).ToArray();
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new(items, total, owner is not null, counts);
    }

    public async Task<WavelengthScanMethodDetail?> GetMethodAsync(Guid methodId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<MethodRowMappings.MethodRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.MethodColumns}
            FROM method_heads
            WHERE method_id = @MethodId;
            """, new { MethodId = methodId }, cancellationToken: ct)).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var revisionRows = await connection.QueryAsync<MethodRowMappings.RevisionSummaryRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.RevisionSummaryColumns}
            FROM method_revisions
            WHERE method_id = @MethodId
            ORDER BY revision_number DESC;
            """, new { MethodId = methodId }, cancellationToken: ct)).ConfigureAwait(false);

        return MethodRowMappings.ToHeadState(row)
            .ToDetail(revisionRows.Select(MethodRowMappings.ToRevisionSummary).ToArray());
    }

    public async Task<MethodHeadState?> GetMethodHeadAsync(Guid methodId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<MethodRowMappings.MethodRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.MethodColumns}
            FROM method_heads
            WHERE method_id = @MethodId;
            """, new { MethodId = methodId }, cancellationToken: ct)).ConfigureAwait(false);
        return row is null ? null : MethodRowMappings.ToHeadState(row);
    }

    public async Task<IReadOnlyList<MethodFolderSummary>> ListFoldersAsync(CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var folders = await connection.QueryAsync<MethodFolderSummary>(new CommandDefinition($"""
            SELECT {MethodRowMappings.FolderColumns} FROM method_folders ORDER BY lower(name), folder_id;
            """, cancellationToken: ct)).ConfigureAwait(false);
        return folders.ToArray();
    }

    public async Task<MethodLibraryResult<MethodFolderDeleteImpact>> GetFolderDeleteImpactAsync(
        Guid folderId,
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(MethodRowMappings.FolderSubtree + "\n" + """
            SELECT ARRAY(SELECT folder_id FROM descendants ORDER BY folder_id),
                   ARRAY(SELECT m.method_id FROM method_heads m
                         JOIN descendants d ON m.folder_id = d.folder_id ORDER BY m.method_id);
            """, connection);
        command.Parameters.AddWithValue("FolderId", folderId);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        var impact = new MethodFolderDeleteImpact(reader.GetFieldValue<Guid[]>(0), reader.GetFieldValue<Guid[]>(1));
        return impact.FolderIds.Length == 0 ? new(Error: MethodLibraryError.FolderNotFound) : new(Value: impact);
    }

    public async Task<IReadOnlyList<WavelengthScanMethodRevisionSummary>> ListPublishedRevisionsAsync(
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var rows = await connection.QueryAsync<MethodRowMappings.RevisionSummaryRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.RevisionSummaryColumns}
            FROM method_revisions
            ORDER BY published_at_utc DESC, revision_number DESC;
            """, cancellationToken: ct)).ConfigureAwait(false);
        return rows.Select(MethodRowMappings.ToRevisionSummary).ToArray();
    }

    public async Task<WavelengthScanMethodRevision?> GetRevisionAsync(Guid revisionId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<MethodRowMappings.RevisionRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.RevisionFullColumns}
            FROM method_revisions
            WHERE revision_id = @RevisionId;
            """, new { RevisionId = revisionId }, cancellationToken: ct)).ConfigureAwait(false);
        return row is null ? null : MethodRowMappings.ToRevision(row);
    }

    public async Task<MethodProcessingRevision?> GetProcessingRevisionAsync(
        Guid methodId,
        string revision,
        CancellationToken ct = default)
    {
        // Preview fingerprints can resolve only the current draft, never an earlier save.
        if (!Guid.TryParse(revision, out var id))
        {
            var current = await GetMethodAsync(methodId, ct).ConfigureAwait(false);
            return current is { HasUnpublishedChanges: true, Configuration.Processing: { } processing }
                && current.ProcessingRevision == revision
                ? new(methodId, revision, current.DraftVersion, current.UpdatedAtUtc, processing)
                : null;
        }

        var published = await GetRevisionAsync(id, ct).ConfigureAwait(false);
        return published?.MethodId != methodId || published.Configuration?.Processing is not { } chain
            ? null
            : new(methodId, revision, published.DraftVersion, published.PublishedAtUtc, chain);
    }

    public async Task<IReadOnlyList<MethodLifecycleEvent>?> ListLifecycleEventsAsync(
        Guid methodId,
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var exists = await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM method_heads WHERE method_id = @MethodId);
            """, new { MethodId = methodId }, cancellationToken: ct)).ConfigureAwait(false);
        if (!exists)
        {
            return null;
        }

        var rows = await connection.QueryAsync<MethodRowMappings.LifecycleEventRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.LifecycleEventColumns}, request_digest AS RequestDigest
            FROM method_approvals
            WHERE method_id = @MethodId
            ORDER BY created_at_utc DESC, event_id DESC;
            """, new { MethodId = methodId }, cancellationToken: ct)).ConfigureAwait(false);

        return rows.Select(MethodRowMappings.ToLifecycleEvent).ToArray();
    }

    public async Task<WavelengthScanMethodDetail?> ReadCreateReceiptAsync(
        Guid requestId,
        MethodVerifiedPrincipal principal,
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var receipt = await connection.QuerySingleOrDefaultAsync<MethodRowMappings.CreationReceiptRow>(new CommandDefinition("""
            SELECT create_response::text AS ResponseJson, create_request::text AS RequestJson, create_request_digest AS Digest
            FROM method_create_receipts
            WHERE create_request_id = @RequestId
              AND create_issuer IS NOT DISTINCT FROM @Issuer AND create_subject IS NOT DISTINCT FROM @Subject
              AND (create_issuer IS NOT NULL OR create_request->>'actor' IS NULL);
            """, new { RequestId = requestId, Issuer = principal?.Issuer, Subject = principal?.Subject },
            cancellationToken: ct)).ConfigureAwait(false);
        return receipt is null
            ? null
            : MethodWireAndValidationRules.ProjectDecimalWire(
                MethodCommandDigest.Deserialize<WavelengthScanMethodDetail>(receipt.ResponseJson));
    }

    public async Task<WavelengthScanMethodRevision?> ReadPublishReceiptAsync(
        Guid requestId,
        MethodVerifiedPrincipal principal,
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var receipt = await connection.QuerySingleOrDefaultAsync<MethodRowMappings.PublishReceiptRow>(new CommandDefinition("""
            SELECT method_id AS MethodId, draft_version AS DraftVersion, revision_id AS RevisionId,
                   expected_library_version AS ExpectedLibraryVersion, request_digest AS Digest
            FROM method_publish_receipts
            WHERE request_id = @RequestId AND actor_key = @ActorKey
              AND issuer IS NOT DISTINCT FROM @Issuer AND subject IS NOT DISTINCT FROM @Subject;
            """, new { RequestId = requestId, ActorKey = VerifiedActorKey, Issuer = principal?.Issuer, Subject = principal?.Subject },
            cancellationToken: ct)).ConfigureAwait(false);
        if (receipt is null)
        {
            return null;
        }

        var row = await connection.QuerySingleAsync<MethodRowMappings.RevisionRow>(new CommandDefinition($"""
            SELECT {MethodRowMappings.RevisionFullColumns} FROM method_revisions WHERE revision_id = @RevisionId;
            """, new { receipt.RevisionId }, cancellationToken: ct)).ConfigureAwait(false);
        return MethodRowMappings.ToRevision(row);
    }

    public async Task<bool> IsMethodArchivedAsync(Guid methodId, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return await connection.QuerySingleAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (
                SELECT 1 FROM method_heads WHERE method_id = @MethodId AND archived_at_utc IS NOT NULL);
            """, new { MethodId = methodId }, cancellationToken: ct)).ConfigureAwait(false);
    }

    public async Task<MethodLibraryResult<MethodArchiveSource>> GetArchiveSourceAsync(
        Guid methodId,
        CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<MethodRowMappings.MethodArchiveRow>(new CommandDefinition("""
            SELECT name AS Name, draft_version AS DraftVersion, library_version AS LibraryVersion, folder_id AS FolderId,
                latest_published_revision_id AS LatestPublishedRevisionId, archived_at_utc AS ArchivedAtUtc,
                lifecycle_status NOT IN ('draft', 'unlocked') AS IsReadOnly
            FROM method_heads WHERE method_id = @MethodId;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct)).ConfigureAwait(false);

        if (MethodArchiveRules.CheckArchiveEligibility(
                exists: row is not null,
                isArchived: row?.ArchivedAtUtc is not null,
                isReadOnly: row?.IsReadOnly == true) is { } error)
        {
            return new(Error: error);
        }

        var revisions = await connection.QueryAsync<Guid>(new CommandDefinition("""
            SELECT revision_id FROM method_revisions WHERE method_id = @MethodId ORDER BY revision_id;
            """, new { MethodId = methodId }, transaction, cancellationToken: ct)).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new(Value: new(
            methodId,
            row!.Name,
            new(row.DraftVersion, row.LibraryVersion, row.FolderId, row.LatestPublishedRevisionId),
            revisions.ToArray()));
    }

    private static string BrowsePattern(string query)
    {
        var escaped = query
            .Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
        return $"%{escaped}%";
    }
}
