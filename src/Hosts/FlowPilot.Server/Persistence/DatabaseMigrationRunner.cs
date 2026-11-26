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

        var integrity = heldLock.VerifyIntegrity();
        if (!integrity.IsValid)
        {
            throw new InvalidOperationException(
                $"Cannot execute database migrations because single-instance lock integrity failed: {integrity.Reason}");
        }

        var scripts = LoadEmbeddedScripts(typeof(DatabaseMigrationRunner).Assembly);
        var appliedVersions = new List<string>();
        var skippedVersions = new List<string>();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        const string ensureHistoryTableSql = """
            CREATE TABLE IF NOT EXISTS public.schema_migrations (
                version         text        PRIMARY KEY,
                checksum_sha256 text        NOT NULL,
                applied_at_utc  timestamptz NOT NULL DEFAULT now()
            );
            """;

        await connection.ExecuteAsync(new CommandDefinition(
            ensureHistoryTableSql,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        var existingRows = (await connection.QueryAsync<AppliedMigrationRow>(new CommandDefinition(
            "SELECT version AS Version, checksum_sha256 AS ChecksumSha256 FROM public.schema_migrations;",
            cancellationToken: cancellationToken)).ConfigureAwait(false))
            .ToDictionary(row => row.Version, row => row.ChecksumSha256, StringComparer.Ordinal);

        foreach (var script in scripts)
        {
            if (existingRows.TryGetValue(script.Version, out var existingChecksum))
            {
                if (!string.Equals(existingChecksum, script.ChecksumSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Migration '{script.Version}' checksum mismatch: database recorded '{existingChecksum}', embedded script is '{script.ChecksumSha256}'.");
                }

                skippedVersions.Add(script.Version);
                continue;
            }

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "SET LOCAL synchronous_commit = on;",
                    transaction: transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                await connection.ExecuteAsync(new CommandDefinition(
                    script.Sql,
                    transaction: transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                await connection.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO public.schema_migrations (version, checksum_sha256)
                    VALUES (@Version, @ChecksumSha256);
                    """,
                    new { script.Version, script.ChecksumSha256 },
                    transaction: transaction,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                appliedVersions.Add(script.Version);
                logger?.LogInformation("Applied PostgreSQL migration '{Version}'.", script.Version);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }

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
            var checksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));

            scripts.Add(new EmbeddedMigrationScript(version, sql, checksum));
        }

        scripts.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Version, b.Version));
        return scripts;
    }

    private sealed record EmbeddedMigrationScript(string Version, string Sql, string ChecksumSha256);

    private sealed record AppliedMigrationRow(string Version, string ChecksumSha256);
}
