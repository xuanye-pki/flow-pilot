using Dapper;
using FlowPilot.HostRuntime;
using FlowPilot.Server.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace FlowPilot.Tests.Host;

[CollectionDefinition("Postgres", DisableParallelization = true)]
public sealed class PostgresCollectionDefinition;

[Collection("Postgres")]
public sealed class PostgresMigrationTests : IDisposable
{
    private readonly string _tempDir;

    public PostgresMigrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-pg-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public async Task MigrationsRejectNonServerLock()
    {
        var hostLockOptions = new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(Path.Combine(_tempDir, "journal.db")),
            LockDirectory = _tempDir,
        };
        using var hostLock = SingleInstanceLockFactory.Acquire(hostLockOptions, NullLogger.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DatabaseMigrationRunner.MigrateAsync(hostLock, "Host=127.0.0.1;Port=55433;Database=unused", NullLogger.Instance));
    }

    [Fact]
    public async Task MigrationsIdempotentlyCreateS1SchemasTablesAndConstraints()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await ResetSchemasAsync(connectionString);

        var serverLockOptions = new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = _tempDir,
        };
        using var serverLock = SingleInstanceLockFactory.Acquire(serverLockOptions, NullLogger.Instance);

        // First run applies 0001_s1_initial_schemas.sql.
        var firstRun = await DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance);
        Assert.Contains("0001_s1_initial_schemas.sql", firstRun.AppliedVersions);
        Assert.Empty(firstRun.SkippedVersions);

        // Second run is a clean idempotent no-op.
        var secondRun = await DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance);
        Assert.Empty(secondRun.AppliedVersions);
        Assert.Contains("0001_s1_initial_schemas.sql", secondRun.SkippedVersions);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();

        var schemas = (await conn.QueryAsync<string>(
            """
            SELECT schema_name
            FROM information_schema.schemata
            WHERE schema_name IN ('measurement', 'instruments', 'scientific_data')
            ORDER BY schema_name;
            """)).ToArray();

        Assert.Equal(["instruments", "measurement", "scientific_data"], schemas);

        var tables = (await conn.QueryAsync<string>(
            """
            SELECT table_schema || '.' || table_name
            FROM information_schema.tables
            WHERE table_schema IN ('measurement', 'instruments', 'scientific_data')
              AND table_type = 'BASE TABLE'
            ORDER BY table_schema, table_name;
            """)).ToArray();

        string[] expectedTables =
        [
            "instruments.host_registrations",
            "instruments.instrument_operations",
            "instruments.instrument_runtime",
            "instruments.instruments",
            "instruments.technical_confirmations",
            "measurement.acquisition_requests",
            "measurement.acquisitions",
            "scientific_data.artifacts",
            "scientific_data.commit_operations",
            "scientific_data.staging_chunks",
        ];

        Assert.Equal(expectedTables, tables);

        // Verify unique & check constraints enforce S1 invariants.
        var req1 = Guid.NewGuid();
        var req2 = Guid.NewGuid();
        await conn.ExecuteAsync(
            """
            INSERT INTO measurement.acquisition_requests
                (request_id, idempotency_key, instrument_id, method_snapshot_json, state)
            VALUES (@Id, 'idem-001', 'inst-1', '{"startNm":200}'::jsonb, 'Accepted');
            """,
            new { Id = req1 });

        var dupIdemEx = await Assert.ThrowsAsync<PostgresException>(() =>
            conn.ExecuteAsync(
                """
                INSERT INTO measurement.acquisition_requests
                    (request_id, idempotency_key, instrument_id, method_snapshot_json, state)
                VALUES (@Id, 'idem-001', 'inst-1', '{"startNm":200}'::jsonb, 'Accepted');
                """,
                new { Id = req2 }));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, dupIdemEx.SqlState);

        // Seed host & instrument to test device_command_id uniqueness.
        await conn.ExecuteAsync(
            """
            INSERT INTO instruments.host_registrations (device_host_id, transport_mode)
            VALUES ('host-1', 'uds');
            INSERT INTO instruments.instruments (instrument_id, device_host_id, model, serial_number)
            VALUES ('inst-1', 'host-1', 'GA', 'SN-001');
            """);

        var cmdId = Guid.NewGuid();
        await conn.ExecuteAsync(
            """
            INSERT INTO instruments.instrument_operations
                (operation_id, instrument_id, device_command_id, action_type, semantic_digest, authority_epoch, state)
            VALUES (@OpId, 'inst-1', @CmdId, 'PassiveScan', 'sha256:abc', 1, 'Armed');
            """,
            new { OpId = Guid.NewGuid(), CmdId = cmdId });

        var dupCmdEx = await Assert.ThrowsAsync<PostgresException>(() =>
            conn.ExecuteAsync(
                """
                INSERT INTO instruments.instrument_operations
                    (operation_id, instrument_id, device_command_id, action_type, semantic_digest, authority_epoch, state)
                VALUES (@OpId, 'inst-1', @CmdId, 'PassiveScan', 'sha256:abc', 1, 'Armed');
                """,
                new { OpId = Guid.NewGuid(), CmdId = cmdId }));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, dupCmdEx.SqlState);

        // Verify frozen yyyy/MM partition check constraint and staging_chunks composite PK.
        var badPartitionEx = await Assert.ThrowsAsync<PostgresException>(() =>
            conn.ExecuteAsync(
                """
                INSERT INTO scientific_data.commit_operations
                    (commit_operation_id, operation_id, artifact_date_partition, state, staging_path)
                VALUES (@CommitId, @OpId, '2026/13', 'Staging', 'staging/x/chunks.bin');
                """,
                new { CommitId = Guid.NewGuid(), OpId = Guid.NewGuid() }));
        Assert.Equal(PostgresErrorCodes.CheckViolation, badPartitionEx.SqlState);

        var commitId = Guid.NewGuid();
        await conn.ExecuteAsync(
            """
            INSERT INTO scientific_data.commit_operations
                (commit_operation_id, operation_id, artifact_date_partition, state, staging_path)
            VALUES (@CommitId, @OpId, '2026/11', 'Staging', 'staging/x/chunks.bin');
            """,
            new { CommitId = commitId, OpId = Guid.NewGuid() });

        await conn.ExecuteAsync(
            """
            INSERT INTO scientific_data.staging_chunks
                (commit_operation_id, stream_id, chunk_index, start_index, point_count, chunk_sha256, byte_offset, byte_length)
            VALUES (@CommitId, 'stream-1', 0, 0, 10, 'sha256:chunk0', 0, 120);
            """,
            new { CommitId = commitId });

        var dupChunkEx = await Assert.ThrowsAsync<PostgresException>(() =>
            conn.ExecuteAsync(
                """
                INSERT INTO scientific_data.staging_chunks
                    (commit_operation_id, stream_id, chunk_index, start_index, point_count, chunk_sha256, byte_offset, byte_length)
                VALUES (@CommitId, 'stream-1', 0, 0, 10, 'sha256:chunk0', 0, 120);
                """,
                new { CommitId = commitId }));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, dupChunkEx.SqlState);

        // Verify artifacts unique commit_operation_id constraint.
        await conn.ExecuteAsync(
            """
            INSERT INTO scientific_data.artifacts
                (artifact_id, commit_operation_id, format_id, relative_path, content_sha256, byte_length, is_partial, point_count)
            VALUES (@ArtId, @CommitId, 'pki.matchar.dset.idset2d.sp', 'artifacts/2026/11/a.sp', 'sha256:art', 512, false, 10);
            """,
            new { ArtId = Guid.NewGuid(), CommitId = commitId });

        var dupArtifactEx = await Assert.ThrowsAsync<PostgresException>(() =>
            conn.ExecuteAsync(
                """
                INSERT INTO scientific_data.artifacts
                    (artifact_id, commit_operation_id, format_id, relative_path, content_sha256, byte_length, is_partial, point_count)
                VALUES (@ArtId, @CommitId, 'pki.matchar.dset.idset2d.sp', 'artifacts/2026/11/b.sp', 'sha256:art2', 512, false, 10);
                """,
                new { ArtId = Guid.NewGuid(), CommitId = commitId }));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, dupArtifactEx.SqlState);
    }

    private static async Task ResetSchemasAsync(string connectionString)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await conn.ExecuteAsync(
            """
            DROP SCHEMA IF EXISTS measurement CASCADE;
            DROP SCHEMA IF EXISTS instruments CASCADE;
            DROP SCHEMA IF EXISTS scientific_data CASCADE;
            DROP TABLE IF EXISTS public.schema_migrations;
            """);
    }
}
