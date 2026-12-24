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
    public void EmbeddedMigrationsIncludeFrozenPermitSessions()
    {
        var names = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceNames();
        var resource = Assert.Single(names, n => n.EndsWith(".Persistence.Migrations.0001_server.sql", StringComparison.Ordinal));
        using var stream = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();

        Assert.Contains("instruments.instrument_operations", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("connection_session_id", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("access_session_id", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EmbeddedMigrationsIncludeUnknownRecoveryConfirmations()
    {
        var names = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceNames();
        var resource = Assert.Single(names, n => n.EndsWith(".Persistence.Migrations.0001_server.sql", StringComparison.Ordinal));
        using var stream = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();

        Assert.Contains("instruments.instrument_operations", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("requires_recovery_confirmation", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("instruments.technical_confirmation_operations", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PRIMARY KEY (confirmation_id, operation_id)", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EmbeddedMigrationsIncludeMethodLibrary()
    {
        var names = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceNames();
        var resource = Assert.Single(names, n => n.EndsWith(".Persistence.Migrations.0002_methods.sql", StringComparison.Ordinal));
        using var stream = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();

        Assert.Contains("methods.method_drafts", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("methods.method_revisions", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NULLS NOT DISTINCT", sql, StringComparison.OrdinalIgnoreCase);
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

    [Trait("RequiresPostgres", "true")]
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

        string[] expectedVersions = ["0001_server.sql", "0002_methods.sql", "0003_workflow.sql", "0004_samples.sql", "0005_processing.sql"];

        await using (var legacy = new NpgsqlConnection(connectionString))
        {
            await legacy.OpenAsync();
            await legacy.ExecuteAsync("CREATE SCHEMA methods; CREATE TABLE methods.sentinel AS SELECT 42 AS value;");
            await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString));
            Assert.True(await legacy.ExecuteScalarAsync<bool>("SELECT to_regclass('public.schema_migrations') IS NULL"));
            await legacy.ExecuteAsync("""
                CREATE TABLE public.schema_migrations(version text PRIMARY KEY, checksum_sha256 text);
                INSERT INTO public.schema_migrations VALUES ('0001_s1_initial_schemas.sql', 'old');
                """);
            await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString));
            Assert.Equal(42, await legacy.ExecuteScalarAsync<int>("SELECT value FROM methods.sentinel"));
            Assert.Equal("old", await legacy.QuerySingleAsync<string>("SELECT checksum_sha256 FROM public.schema_migrations"));
            Assert.True(await legacy.ExecuteScalarAsync<bool>("SELECT to_regnamespace('measurement') IS NULL"));
        }
        await ResetSchemasAsync(connectionString);

        // First run applies all migrations.
        var firstRun = await DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance);
        Assert.Equal(expectedVersions, firstRun.AppliedVersions);
        Assert.Empty(firstRun.SkippedVersions);
        await FlowPilot.Modules.Workflow.WorkflowModule.VerifyWorkflowStorageAsync(connectionString);

        // Second run is a clean idempotent no-op.
        var secondRun = await DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance);
        Assert.Empty(secondRun.AppliedVersions);
        Assert.Equal(expectedVersions, secondRun.SkippedVersions);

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
        Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT to_regclass('methods.method_library_examples') IS NULL;"));
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>("SELECT count(*) FROM methods.methods;"));
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>("SELECT count(*) FROM methods.method_folders;"));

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
            "instruments.technical_confirmation_operations",
            "instruments.technical_confirmations",
            "instruments.workstation_selection",
            "measurement.acquisition_requests",
            "measurement.acquisitions",
            "scientific_data.artifacts",
            "scientific_data.calculation_artifacts",
            "scientific_data.commit_operations",
            "scientific_data.staging_chunks",
        ];

        Assert.Equal(expectedTables, tables);
        var methodsTables = (await conn.QueryAsync<string>(
            """
            SELECT table_name FROM information_schema.tables
            WHERE table_schema = 'methods' AND table_type = 'BASE TABLE'
            ORDER BY table_name;
            """)).ToArray();
        Assert.Equal(
            [
                "method_create_receipts",
                "method_drafts",
                "method_favorites",
                "method_folders",
                "method_publish_receipts",
                "method_revisions",
                "methods",
            ],
            methodsTables);
        foreach (var legacyTable in new[]
        {
            "methods.wavelength_scan_methods",
            "methods.wavelength_scan_method_revisions",
            "methods.wavelength_scan_method_draft_versions",
            "methods.method_lifecycle_events",
            "methods.method_processing_revisions",
        })
        {
            Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT to_regclass(@Name) IS NULL;", new { Name = legacyTable }));
        }
        var moduleTables = (await conn.QueryAsync<string>(
            """
            SELECT table_schema || '.' || table_name FROM information_schema.tables
            WHERE table_schema IN ('workflow', 'samples', 'scientific_processing') AND table_type = 'BASE TABLE'
            ORDER BY table_schema, table_name;
            """)).ToArray();
        Assert.Equal(
            [
                "samples.confirmed_sample_inputs",
                "samples.samples",
                "scientific_processing.calculation_executions",
                "workflow.definition_drafts",
                "workflow.definition_revisions",
                "workflow.run_waits",
                "workflow.runs",
            ],
            moduleTables);
        Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT to_regclass('scientific_processing.calculation_executions') IS NOT NULL;"));
        Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT to_regclass('scientific_processing.workflow_colour_calculations') IS NULL;"));
        Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT to_regclass('scientific_processing.ix_calculation_executions_pending') IS NULL;"));
        Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT to_regclass('scientific_processing.ix_calculation_executions_recovery') IS NOT NULL;"));
        Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT to_regclass('workflow.run_waits') IS NOT NULL;"));
        Assert.Equal("YES", await conn.ExecuteScalarAsync<string>(
            """
            SELECT is_nullable
            FROM information_schema.columns
            WHERE table_schema = 'workflow' AND table_name = 'runs' AND column_name = 'preparation_wait_id';
            """));
        var runPlanColumns = (await conn.QueryAsync<string>(
            """
            SELECT column_name
            FROM information_schema.columns
            WHERE table_schema = 'workflow' AND table_name = 'runs'
              AND column_name IN ('scan_executions', 'calculation_executions', 'registration_execution')
            ORDER BY column_name;
            """)).ToArray();
        Assert.Equal(["calculation_executions", "registration_execution", "scan_executions"], runPlanColumns);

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
            INSERT INTO instruments.instruments (instrument_id, device_host_id, protocol_model, serial_number)
            VALUES ('inst-1', 'host-1', 'GA', 'SN-001');
            """);

        var opFrozenColumns = (await conn.QueryAsync<string>(
            """
            SELECT column_name
            FROM information_schema.columns
            WHERE table_schema = 'instruments'
              AND table_name = 'instrument_operations'
              AND column_name IN ('connection_session_id', 'access_session_id', 'requires_recovery_confirmation')
            ORDER BY column_name;
            """)).ToArray();
        Assert.Equal(["access_session_id", "connection_session_id", "requires_recovery_confirmation"], opFrozenColumns);

        var cmdId = Guid.NewGuid();
        await conn.ExecuteAsync(
            """
            INSERT INTO instruments.instrument_operations
                (operation_id, instrument_id, device_command_id, action_type, semantic_digest,
                 authority_epoch, connection_session_id, access_session_id, state)
            VALUES (@OpId, 'inst-1', @CmdId, 'PassiveScan', 'sha256:abc', 1, 'conn-1-abc', 'access-1-xyz', 'Armed');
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

        // Verify 0004 technical_confirmation_operations composite PK & FK constraints.
        var unkOpId = Guid.NewGuid();
        var confId = Guid.NewGuid();
        await conn.ExecuteAsync(
            """
            INSERT INTO instruments.instrument_operations
                (operation_id, instrument_id, device_command_id, action_type, semantic_digest,
                 authority_epoch, state, requires_recovery_confirmation)
            VALUES (@OpId, 'inst-1', @CmdId, 'PassiveScan', 'sha256:unk', 1, 'Unknown', true);

            INSERT INTO instruments.technical_confirmations
                (confirmation_id, instrument_id, operator_name, reason, expected_runtime_version, resulting_runtime_version)
            VALUES (@ConfId, 'inst-1', 'Op', 'Reason', 1, 2);

            INSERT INTO instruments.technical_confirmation_operations (confirmation_id, operation_id)
            VALUES (@ConfId, @OpId);
            """,
            new { OpId = unkOpId, CmdId = Guid.NewGuid(), ConfId = confId });

        var dupConfirmLinkEx = await Assert.ThrowsAsync<PostgresException>(() =>
            conn.ExecuteAsync(
                """
                INSERT INTO instruments.technical_confirmation_operations (confirmation_id, operation_id)
                VALUES (@ConfId, @OpId);
                """,
                new { ConfId = confId, OpId = unkOpId }));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, dupConfirmLinkEx.SqlState);
    }

    [Fact]
    public void ComputeChecksumNormalizesLineEndingsAcrossLfCrlfAndCr()
    {
        const string lfSql = "CREATE TABLE sample (\n    id int PRIMARY KEY\n);\n";
        const string crlfSql = "CREATE TABLE sample (\r\n    id int PRIMARY KEY\r\n);\r\n";
        const string crSql = "CREATE TABLE sample (\r    id int PRIMARY KEY\r);\r";

        var lfChecksum = DatabaseMigrationRunner.ComputeChecksum(lfSql);
        var crlfChecksum = DatabaseMigrationRunner.ComputeChecksum(crlfSql);
        var crChecksum = DatabaseMigrationRunner.ComputeChecksum(crSql);

        Assert.Equal(lfChecksum, crlfChecksum);
        Assert.Equal(lfChecksum, crChecksum);
    }

    [Fact]
    public void IsMatchingChecksumAcceptsCanonicalLfAndLegacyCrlfAndRejectsTampering()
    {
        const string lfSql = "ALTER TABLE demo ADD COLUMN note text;\n";
        const string crlfSql = "ALTER TABLE demo ADD COLUMN note text;\r\n";
        const string modifiedSql = "ALTER TABLE demo ADD COLUMN notes text;\n";

        var lfChecksum = DatabaseMigrationRunner.ComputeChecksum(lfSql);
        var legacyCrlfChecksum = DatabaseMigrationRunner.ComputeLegacyCrlfChecksum(lfSql);

        Assert.NotEqual(lfChecksum, legacyCrlfChecksum);
        Assert.True(DatabaseMigrationRunner.IsMatchingChecksum(lfChecksum, lfSql));
        Assert.True(DatabaseMigrationRunner.IsMatchingChecksum(lfChecksum, crlfSql));
        Assert.True(DatabaseMigrationRunner.IsMatchingChecksum(lfChecksum.ToUpperInvariant(), crlfSql));
        Assert.True(DatabaseMigrationRunner.IsMatchingChecksum(legacyCrlfChecksum, lfSql));
        Assert.True(DatabaseMigrationRunner.IsMatchingChecksum(legacyCrlfChecksum, crlfSql));
        Assert.False(DatabaseMigrationRunner.IsMatchingChecksum(lfChecksum, modifiedSql));
        Assert.False(DatabaseMigrationRunner.IsMatchingChecksum(legacyCrlfChecksum, modifiedSql));
    }

    [Fact]
    public void EmbeddedServerBaselineMatchesBothLfAndLegacyCrlfChecksums()
    {
        const string expectedLfChecksum = "85566b804d71bb77badeb9049e462dc0908aa803f2ec69b1d9cdd3d20693f700";
        const string expectedLegacyCrlfChecksum = "f598c549b4afa883f5e561077e7a2757c7774e1373927e38e347240bf2d3781c";

        var names = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceNames();
        var resource = Assert.Single(names, n => n.EndsWith(".Persistence.Migrations.0001_server.sql", StringComparison.Ordinal));
        using var stream = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();

        Assert.Equal(expectedLfChecksum, DatabaseMigrationRunner.ComputeChecksum(sql));
        Assert.True(DatabaseMigrationRunner.IsMatchingChecksum(expectedLfChecksum, sql));
        Assert.True(DatabaseMigrationRunner.IsMatchingChecksum(expectedLegacyCrlfChecksum, sql));
        Assert.False(DatabaseMigrationRunner.IsMatchingChecksum(new string('0', 64), sql));
    }

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task MigrationsAcceptLegacyCrlfChecksumAndRejectTamperedChecksum()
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

        await DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance);

        var names = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceNames();
        var resource = Assert.Single(names, n => n.EndsWith(".Persistence.Migrations.0001_server.sql", StringComparison.Ordinal));
        using var stream = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var legacyCrlfChecksum = DatabaseMigrationRunner.ComputeLegacyCrlfChecksum(reader.ReadToEnd());

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();

        await conn.ExecuteAsync(
            """
            UPDATE public.schema_migrations
            SET checksum_sha256 = @Checksum
            WHERE version = '0001_server.sql';
            """,
            new { Checksum = legacyCrlfChecksum });

        var legacyRun = await DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance);
        Assert.Empty(legacyRun.AppliedVersions);
        Assert.Contains("0001_server.sql", legacyRun.SkippedVersions);

        await conn.ExecuteAsync(
            """
            UPDATE public.schema_migrations
            SET checksum_sha256 = @Checksum
            WHERE version = '0001_server.sql';
            """,
            new { Checksum = new string('0', 64) });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance));
        Assert.Contains("checksum mismatch", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task MigrationsRecoverFromValidPartialPrefix()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await ResetSchemasAsync(connectionString);
        var assembly = typeof(DatabaseMigrationRunner).Assembly;
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync();
            await conn.ExecuteAsync("""
                CREATE TABLE public.schema_migrations (
                    version text PRIMARY KEY,
                    checksum_sha256 text NOT NULL,
                    applied_at_utc timestamptz NOT NULL DEFAULT now()
                );
                """);
            foreach (var version in new[] { "0001_server.sql", "0002_methods.sql" })
            {
                var resource = Assert.Single(assembly.GetManifestResourceNames(),
                    n => n.EndsWith($".Persistence.Migrations.{version}", StringComparison.Ordinal));
                using var stream = assembly.GetManifestResourceStream(resource)!;
                using var reader = new StreamReader(stream);
                var sql = await reader.ReadToEndAsync();
                await conn.ExecuteAsync(sql);
                await conn.ExecuteAsync(
                    "INSERT INTO public.schema_migrations (version, checksum_sha256) VALUES (@Version, @Checksum);",
                    new { Version = version, Checksum = DatabaseMigrationRunner.ComputeChecksum(sql) });
            }
        }

        using var serverLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = _tempDir,
        }, NullLogger.Instance);
        var recovered = await DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance);
        Assert.Equal(["0001_server.sql", "0002_methods.sql"], recovered.SkippedVersions);
        Assert.Equal(["0003_workflow.sql", "0004_samples.sql", "0005_processing.sql"], recovered.AppliedVersions);
    }

    [Trait("RequiresPostgres", "true")]
    [Fact]
    public async Task ConcurrentMigrationsSerializeViaAdvisoryLock()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await ResetSchemasAsync(connectionString);
        using var serverLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = _tempDir,
        }, NullLogger.Instance);
        var results = await Task.WhenAll(
            DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance),
            DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance));
        Assert.Equal(5, results.Sum(r => r.AppliedVersions.Count));
        Assert.Equal(5, results.Sum(r => r.SkippedVersions.Count));
        Assert.All(results, r => Assert.Equal(5, r.AppliedVersions.Count + r.SkippedVersions.Count));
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
            DROP SCHEMA IF EXISTS scientific_processing CASCADE;
            DROP SCHEMA IF EXISTS workflow CASCADE;
            DROP SCHEMA IF EXISTS methods CASCADE;
            DROP SCHEMA IF EXISTS samples CASCADE;
            DROP TABLE IF EXISTS public.schema_migrations;
            """);
    }
}
