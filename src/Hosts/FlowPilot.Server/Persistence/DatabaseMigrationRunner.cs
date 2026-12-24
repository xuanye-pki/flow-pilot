using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using FlowPilot.HostRuntime;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Server.Persistence;

public sealed record DatabaseMigrationResult(
    IReadOnlyList<string> AppliedVersions,
    IReadOnlyList<string> SkippedVersions);

/// <summary>
/// Applies embedded versioned SQL migrations in deterministic order ONLY after
/// FlowPilot.Server has acquired its machine-wide single-instance lock.
/// </summary>
public static class DatabaseMigrationRunner
{
    private const string MigrationResourceMarker = ".Persistence.Migrations.";

    public static async Task<DatabaseMigrationResult> MigrateAsync(
        ISingleInstanceLock heldLock,
        string connectionString,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(heldLock);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        if (!string.Equals(heldLock.LockName, SingleInstanceLockIdentity.ServerLockName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Database migrations may only run under '{SingleInstanceLockIdentity.ServerLockName}', not '{heldLock.LockName}'.");
        }

        var scripts = LoadEmbeddedScripts(typeof(DatabaseMigrationRunner).Assembly);
        var appliedVersions = new List<string>();
        var skippedVersions = new List<string>();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        CommandDefinition Command(string sql, object? args = null) =>
            new(sql, args, transaction, cancellationToken: cancellationToken);

        // Coordinate different Server machines before inspecting or creating history.
        await connection.ExecuteAsync(Command("""
            SET LOCAL synchronous_commit = on;
            SET LOCAL search_path = pg_catalog, public;
            SELECT pg_advisory_xact_lock(4729001);
            """));
        var hasHistory = await connection.ExecuteScalarAsync<bool>(Command(
            "SELECT to_regclass('public.schema_migrations') IS NOT NULL"));
        if (!hasHistory)
        {
            var occupied = await connection.ExecuteScalarAsync<bool>(Command("""
                SELECT EXISTS (SELECT FROM pg_namespace
                    WHERE nspname NOT IN ('public','information_schema') AND nspname !~ '^pg_')
                    OR EXISTS (SELECT FROM pg_depend WHERE refclassid = 'pg_namespace'::regclass
                        AND refobjid = 'public'::regnamespace)
                    OR EXISTS (SELECT FROM pg_extension WHERE extname <> 'plpgsql');
                """));
            if (occupied)
                throw new InvalidOperationException("Unknown non-empty database. Initialize a new empty Server database.");

            await connection.ExecuteAsync(Command("""
                CREATE TABLE public.schema_migrations (
                    version text PRIMARY KEY,
                    checksum_sha256 text NOT NULL,
                    applied_at_utc timestamptz NOT NULL DEFAULT now()
                );
                """));
        }

        var rows = (await connection.QueryAsync<AppliedMigrationRow>(Command("""
            SELECT version AS Version, checksum_sha256 AS ChecksumSha256
            FROM public.schema_migrations ORDER BY version COLLATE "C";
            """))).ToArray();
        if (scripts.Count == 0 || (hasHistory && rows.Length == 0) ||
            !rows.Select(r => r.Version).SequenceEqual(scripts.Take(rows.Length).Select(s => s.Version)))
            throw new InvalidOperationException("Unknown or legacy migration history. Initialize a new empty Server database.");

        foreach (var row in rows)
        {
            var script = scripts[skippedVersions.Count];
            if (!IsMatchingChecksum(row.ChecksumSha256, script.Sql))
                throw new InvalidOperationException($"Migration '{script.Version}' checksum mismatch.");
            skippedVersions.Add(script.Version);
        }

        foreach (var script in scripts.Skip(rows.Length))
        {
            await connection.ExecuteAsync(Command(script.Sql));
            await connection.ExecuteAsync(Command("""
                INSERT INTO public.schema_migrations (version, checksum_sha256)
                VALUES (@Version, @ChecksumSha256);
                """, new { script.Version, script.ChecksumSha256 }));
            appliedVersions.Add(script.Version);
        }

        await transaction.CommitAsync(cancellationToken);
        foreach (var version in appliedVersions)
            logger?.LogInformation("Applied PostgreSQL migration '{Version}'.", version);

        return new DatabaseMigrationResult(appliedVersions, skippedVersions);
    }

    private static List<EmbeddedMigrationScript> LoadEmbeddedScripts(Assembly assembly)
    {
        var scripts = new List<EmbeddedMigrationScript>();

        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            var markerIndex = resourceName.IndexOf(MigrationResourceMarker, StringComparison.Ordinal);
            if (markerIndex < 0 || !resourceName.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var version = resourceName[(markerIndex + MigrationResourceMarker.Length)..];
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Embedded migration resource '{resourceName}' could not be opened.");
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var sql = reader.ReadToEnd();
            var checksum = ComputeChecksum(sql);

            scripts.Add(new EmbeddedMigrationScript(version, sql, checksum));
        }

        scripts.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Version, b.Version));
        return scripts;
    }

    // Normalize line endings to LF so Git CRLF checkouts produce deterministic checksums,
    // while still accepting legacy CRLF checksums already recorded in schema_migrations.
    internal static string NormalizeLineEndings(string sql) =>
        sql.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);

    internal static string ComputeChecksum(string sql) =>
        ComputeRawSha256(NormalizeLineEndings(sql));

    internal static string ComputeLegacyCrlfChecksum(string sql) =>
        ComputeRawSha256(NormalizeLineEndings(sql).Replace("\n", "\r\n", StringComparison.Ordinal));

    internal static bool IsMatchingChecksum(string recordedChecksum, string scriptSql) =>
        string.Equals(recordedChecksum, ComputeChecksum(scriptSql), StringComparison.OrdinalIgnoreCase)
        || string.Equals(recordedChecksum, ComputeLegacyCrlfChecksum(scriptSql), StringComparison.OrdinalIgnoreCase);

    private static string ComputeRawSha256(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private sealed record EmbeddedMigrationScript(string Version, string Sql, string ChecksumSha256);

    private sealed record AppliedMigrationRow(string Version, string ChecksumSha256);
}
