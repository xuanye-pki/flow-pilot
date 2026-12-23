using System.Data;
using Dapper;
using FlowPilot.Modules.Methods.Contracts;
using Npgsql;

namespace FlowPilot.Modules.Methods.Infrastructure;

internal sealed partial class PostgresWavelengthScanMethods
{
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
            WHEN latest_published_draft_version IS DISTINCT FROM draft_version THEN 'modified'
            ELSE 'published'
        END
        """;

    public async Task<MethodLibraryPage> BrowseLibraryAsync(MethodLibraryQuery query, MethodVerifiedPrincipal? owner, CancellationToken ct = default)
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
            ? $"folder_id IN ({FolderSubtree} SELECT folder_id FROM descendants)"
            : "(NOT @FolderOnly OR folder_id IS NOT DISTINCT FROM @FolderId)";
        var metadata = query.SearchMetadata && pattern is not null ? """
            OR description ILIKE @Pattern ESCAPE '\'
            OR updated_by ILIKE @Pattern ESCAPE '\'
            OR draft_configuration->>'instrumentModel' ILIKE @Pattern ESCAPE '\'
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
            WHERE archived_at_utc IS NULL AND {folderScope}
              AND (CAST(@MethodType AS text) IS NULL OR method_type = @MethodType)
              AND (CAST(@Status AS text) IS NULL OR ({DraftState}) = @Status)
              AND (CAST(@LifecycleStatus AS text) IS NULL OR lifecycle_status = @LifecycleStatus)
              AND (NOT @FavoritesOnly OR COALESCE(is_favorite, false))
              AND (CAST(@Pattern AS text) IS NULL OR name ILIKE @Pattern ESCAPE '\' OR method_code ILIKE @Pattern ESCAPE '\' {metadata})
            """;
        var args = new
        {
            query.FolderOnly, query.FolderId, query.MethodType, query.Status, query.LifecycleStatus, query.FavoritesOnly, Pattern = pattern,
            Issuer = owner?.Issuer, Subject = owner?.Subject, query.PageSize, Offset = query.Page * query.PageSize,
        };

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        // One snapshot keeps page rows, total and folder counts consistent within a response.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition($"""
            SELECT {MethodColumns}, draft_configuration->>'instrumentModel' AS InstrumentModel,
                   COALESCE(is_favorite, false) AS IsFavorite
            FROM wavelength_scan_methods m {FavoriteLookup} {where}
            ORDER BY {order} {direction}, m.method_id ASC
            LIMIT @PageSize OFFSET @Offset;

            SELECT count(*)::integer FROM wavelength_scan_methods m {FavoriteLookup} {where};

            SELECT folder_id AS FolderId, count(*)::integer AS MethodCount,
                   count(*) FILTER (WHERE is_favorite)::integer AS FavoriteCount
            FROM wavelength_scan_methods m {FavoriteLookup}
            WHERE archived_at_utc IS NULL
            GROUP BY folder_id;
            """, args, transaction, cancellationToken: ct));
        var items = (await results.ReadAsync<MethodRow>())
            .Select(row => new MethodLibraryItem(ToSummary(row), row.InstrumentModel, row.IsFavorite)).ToArray();
        var total = await results.ReadSingleAsync<int>();
        var counts = (await results.ReadAsync<MethodLibraryFolderCount>()).ToArray();
        await transaction.CommitAsync(ct);
        return new(items, total, owner is not null, counts);
    }

    private static string BrowsePattern(string query)
    {
        var escaped = query
            .Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("%", @"\%", StringComparison.Ordinal)
            .Replace("_", @"\_", StringComparison.Ordinal);
        return $"%{escaped}%";

    }

    public async Task<bool> SetFavoriteAsync(Guid methodId, MethodVerifiedPrincipal owner, bool isFavorite, CancellationToken ct = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var args = new { MethodId = methodId, owner.Issuer, owner.Subject };
        var method = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT method_id FROM wavelength_scan_methods WHERE method_id = @MethodId AND archived_at_utc IS NULL FOR SHARE;
            """, args, transaction, cancellationToken: ct));
        if (method is null)
            return false;
        var sql = isFavorite
            ? "INSERT INTO method_favorites (issuer, subject, method_id) VALUES (@Issuer, @Subject, @MethodId) ON CONFLICT DO NOTHING;"
            : "DELETE FROM method_favorites WHERE issuer = @Issuer AND subject = @Subject AND method_id = @MethodId;";
        await connection.ExecuteAsync(new CommandDefinition(sql, args, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return true;
    }
}
