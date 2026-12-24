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
    public void EmbeddedMigrationsInclude0003FrozenPermitSessions()
    {
        var names = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceNames();
        var resource = Assert.Single(names, n => n.EndsWith(".Persistence.Migrations.0003_s1_frozen_permit_sessions.sql", StringComparison.Ordinal));
        using var stream = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();

        Assert.Contains("instruments.instrument_operations", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("connection_session_id", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("access_session_id", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EmbeddedMigrationsInclude0004UnknownRecoveryConfirmations()
    {
        var names = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceNames();
        var resource = Assert.Single(names, n => n.EndsWith(".Persistence.Migrations.0004_s1_unknown_recovery_confirmations.sql", StringComparison.Ordinal));
        using var stream = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();

        Assert.Contains("instruments.instrument_operations", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("requires_recovery_confirmation", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("instruments.technical_confirmation_operations", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PRIMARY KEY (confirmation_id, operation_id)", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EmbeddedMigrationsInclude0034MethodLifecycleAudit()
    {
        var names = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceNames();
        var resource = Assert.Single(names, n => n.EndsWith(".Persistence.Migrations.0034_method_lifecycle_audit.sql", StringComparison.Ordinal));
        using var stream = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();

        Assert.Contains("methods.method_lifecycle_events", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ux_method_lifecycle_events_request_id", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("action IN ('lock', 'unlock', 'review', 'approve')", sql, StringComparison.OrdinalIgnoreCase);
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

        string[] expectedVersions =
        [
            "0001_s1_initial_schemas.sql",
            "0002_s1_windows_db_staging_fallback.sql",
            "0003_s1_frozen_permit_sessions.sql",
            "0004_s1_unknown_recovery_confirmations.sql",
            "0006_instrument_registration.sql",
            "0007_workflow_definitions.sql",
            "0008_workflow_runs.sql",
            "0009_workflow_scan_execution.sql",
            "0010_workflow_colour_results.sql",
            "0011_instrument_directory_metadata.sql",
            "0012_instrument_product_model.sql",
            "0013_wavelength_scan_methods.sql",
            "0014_acquisition_method_and_evidence.sql",
            "0015_wavelength_scan_method_type.sql",
            "0016_formal_scientific_calculations.sql",
            "0017_scientific_calculation_recovery.sql",
            "0018_drop_redundant_calculation_pending_index.sql",
            "0019_workflow_plan_execution.sql",
            "0020_workflow_formula_publication.sql",
            "0021_workflow_confirmed_sample_inputs.sql",
            "0022_method_library.sql",
            "0023_versioned_method_configuration.sql",
            "0024_method_draft_versions.sql",
            "0025_method_publication_receipts.sql",
            "0026_reference_scan_drafts.sql",
            "0027_method_processing_revisions.sql",
            "0028_method_favorites.sql",
            "0029_method_draft_origin.sql",
            "0030_method_archive.sql",
            "0031_method_concurrency_receipts.sql",
            "0032_method_library_examples.sql",
            "0033_method_lifecycle.sql",
            "0034_method_lifecycle_audit.sql",
            "0035_remove_method_library_examples.sql",
        ];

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
        Assert.Equal(0, await conn.ExecuteScalarAsync<int>("SELECT count(*) FROM methods.wavelength_scan_methods;"));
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
    public void EmbeddedMigration0011MatchesBothLfAndLegacyCrlfChecksums()
    {
        const string expectedLfChecksum = "c512b95dc624a21977b8ffd4a646f183b6d4f942ac30af85f1333d0ce81777dc";
        const string expectedLegacyCrlfChecksum = "7af8623f6948b1b7c1e14d81f74b87559ef765a51325bfd760a989c253f5fbbf";

        var names = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceNames();
        var resource = Assert.Single(names, n => n.EndsWith(".Persistence.Migrations.0011_instrument_directory_metadata.sql", StringComparison.Ordinal));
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
        var resource = Assert.Single(names, n => n.EndsWith(".Persistence.Migrations.0011_instrument_directory_metadata.sql", StringComparison.Ordinal));
        using var stream = typeof(DatabaseMigrationRunner).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var legacyCrlfChecksum = DatabaseMigrationRunner.ComputeLegacyCrlfChecksum(reader.ReadToEnd());

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();

        await conn.ExecuteAsync(
            """
            UPDATE public.schema_migrations
            SET checksum_sha256 = @Checksum
            WHERE version = '0011_instrument_directory_metadata.sql';
            """,
            new { Checksum = legacyCrlfChecksum });

        var legacyRun = await DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance);
        Assert.Empty(legacyRun.AppliedVersions);
        Assert.Contains("0011_instrument_directory_metadata.sql", legacyRun.SkippedVersions);

        await conn.ExecuteAsync(
            """
            UPDATE public.schema_migrations
            SET checksum_sha256 = @Checksum
            WHERE version = '0011_instrument_directory_metadata.sql';
            """,
            new { Checksum = new string('0', 64) });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DatabaseMigrationRunner.MigrateAsync(serverLock, connectionString, NullLogger.Instance));
        Assert.Contains("checksum mismatch", ex.Message, StringComparison.OrdinalIgnoreCase);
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

    internal static async Task RemoveInstrumentManagementSchemaAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.ExecuteAsync("""
            DROP TABLE instruments.workstation_selection;
            ALTER TABLE instruments.instruments DROP CONSTRAINT ck_instruments_model_present,
                DROP CONSTRAINT ck_instruments_serial_protocol, DROP COLUMN model;
            ALTER TABLE instruments.instruments RENAME COLUMN protocol_model TO model;
            ALTER TABLE instruments.instruments DROP COLUMN display_name, DROP COLUMN host, DROP COLUMN port,
                ALTER COLUMN model SET NOT NULL, DROP COLUMN device_source, DROP COLUMN tier, DROP COLUMN location, DROP COLUMN notes,
                DROP COLUMN verified_at_utc, DROP COLUMN archived_at_utc, ALTER COLUMN serial_number SET NOT NULL;
            DELETE FROM public.schema_migrations WHERE version IN (
                '0006_instrument_registration.sql', '0011_instrument_directory_metadata.sql', '0012_instrument_product_model.sql');
            """);
    }
}
