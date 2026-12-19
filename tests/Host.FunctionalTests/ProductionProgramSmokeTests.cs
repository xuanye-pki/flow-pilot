using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Dapper;
using System.Text.Json;
using FlowPilot.HostRuntime;
using FlowPilot.Server.Persistence;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
public sealed class ProductionProgramSmokeTests
{
    [PostgresAcceptanceFact]
    public async Task FirstMethodSaveIsDurableIdempotentAndIsolatedAcrossTwoEmptyDatabases()
    {
        var provisionerSettings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES"))
        { Pooling = false };
        Assert.Equal("127.0.0.1", provisionerSettings.Host);
        Assert.InRange(provisionerSettings.Port, 1025, 65535);
        Assert.NotEqual(55432, provisionerSettings.Port);
        Assert.Matches("^fp_accept_[0-9a-f]{24}$", provisionerSettings.Database ?? "");
        Assert.Equal(provisionerSettings.Database, provisionerSettings.Username);

        await using var provisioner = new NpgsqlConnection(provisionerSettings.ConnectionString);
        await provisioner.OpenAsync();
        var dbNames = Enumerable.Range(0, 2).Select(_ => $"flowpilot_firstsave_{Guid.NewGuid():N}").ToArray();
        var dirs = dbNames.Select(n => Path.Combine(Path.GetTempPath(), n)).ToArray();
        var createdDatabases = new List<string>();
        string Configure(string database) =>
            new NpgsqlConnectionStringBuilder(provisionerSettings.ConnectionString) { Database = database }.ConnectionString;

        try
        {
            foreach (var name in dbNames)
            {
                await provisioner.ExecuteAsync($"CREATE DATABASE {name} TEMPLATE template0");
                createdDatabases.Add(name);
            }

            const string url = "/api/methods";
            var requestId = Guid.NewGuid();
            var configuration = MethodTestBody.Scan(new
            {
                startWavelengthNm = 713.25, endWavelengthNm = 350.50, intervalNm = 0.25,
                scanSpeedCode = 7, measurementMode = "Absorbance", slitBandwidthNm = 1,
                uvLampEnabled = true, visibleLampEnabled = false, lampSwitchWavelengthNm = (int?)null,
            });
            var save = new { requestId, name = "  Fresh Scan  ", configuration };
            JsonObject persisted;
            JsonObject advanced;
            string[] structureA;
            using (var factory = new ProductionServerFactory(Configure(dbNames[0]), dirs[0]))
            using (var client = factory.CreateClient())
            {
                Assert.Empty((await client.GetFromJsonAsync<JsonArray>(url))!);
                var validated = (await (await client.PostAsJsonAsync($"{url}/validate", new { save.name, configuration }))
                    .Content.ReadFromJsonAsync<JsonObject>())!;
                Assert.True(validated["isValid"]!.GetValue<bool>());
                // Opening, editing, validating and abandoning have no persistence command.
                Assert.Empty((await client.GetFromJsonAsync<JsonArray>(url))!);

                var replies = await Task.WhenAll(client.PostAsJsonAsync(url, save), client.PostAsJsonAsync(url, save));
                using var first = replies[0];
                using var second = replies[1];
                Assert.Equal(HttpStatusCode.Created, first.StatusCode);
                Assert.Equal(HttpStatusCode.Created, second.StatusCode);
                persisted = (await first.Content.ReadFromJsonAsync<JsonObject>())!;
                var replayed = (await second.Content.ReadFromJsonAsync<JsonObject>())!;
                Assert.True(JsonNode.DeepEquals(persisted, replayed));
                Assert.Equal("Fresh Scan", persisted["name"]!.GetValue<string>());
                Assert.Equal("M-001", persisted["methodCode"]!.GetValue<string>());
                Assert.Equal(1L, persisted["draftVersion"]!.GetValue<long>());
                Assert.Equal(713.25m, persisted["configuration"]!["acquisition"]!["startWavelengthNm"]!.GetValue<decimal>());
                Assert.Null(persisted["configuration"]!["acquisition"]!["lampSwitchWavelengthNm"]);
                using var badReplay = await client.PostAsJsonAsync(url, new { requestId, name = "Changed name", configuration });
                Assert.Equal(HttpStatusCode.Conflict, badReplay.StatusCode);
                Assert.Single((await client.GetFromJsonAsync<JsonArray>(url))!);
                structureA = await ReadStructureAsync(Configure(dbNames[0]));

                using var independentEditor = factory.CreateClient();
                using var update = await independentEditor.PutAsJsonAsync($"{url}/{persisted["methodId"]!.GetValue<Guid>()}/draft",
                    new { expectedDraftVersion = 1, name = "Second editor's changes", configuration });
                Assert.Equal(HttpStatusCode.OK, update.StatusCode);
                advanced = (await update.Content.ReadFromJsonAsync<JsonObject>())!;
                Assert.Equal(2L, advanced["draftVersion"]!.GetValue<long>());
            }

            await WaitForTestServerLockReleaseAsync(dirs[0]);
            using (var restarted = new ProductionServerFactory(Configure(dbNames[0]), dirs[0]))
            using (var client = restarted.CreateClient())
            {
                var methodId = persisted["methodId"]!.GetValue<Guid>();
                var reopened = await client.GetFromJsonAsync<JsonObject>($"{url}/{methodId}");
                Assert.True(JsonNode.DeepEquals(advanced, reopened));
                Assert.Single((await client.GetFromJsonAsync<JsonArray>(url))!);
                Assert.Equal(structureA, await ReadStructureAsync(Configure(dbNames[0])));
                using var replay = await client.PostAsJsonAsync(url, new { requestId, name = "Fresh Scan", configuration });
                Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
                var originalReceipt = (await replay.Content.ReadFromJsonAsync<JsonObject>())!;
                Assert.True(JsonNode.DeepEquals(persisted, originalReceipt));
                var replayVersion = originalReceipt["draftVersion"]!.GetValue<long>();
                using var stale = await client.PutAsJsonAsync($"{url}/{methodId}/draft",
                    new { expectedDraftVersion = replayVersion, name = "Stale first editor's changes", configuration });
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
                Assert.True(JsonNode.DeepEquals(advanced, await client.GetFromJsonAsync<JsonObject>($"{url}/{methodId}")));
            }

            using (var independent = new ProductionServerFactory(Configure(dbNames[1]), dirs[1]))
            using (var client = independent.CreateClient())
            {
                Assert.Empty((await client.GetFromJsonAsync<JsonArray>(url))!);
                Assert.Equal(structureA, await ReadStructureAsync(Configure(dbNames[1])));
                using var create = await client.PostAsJsonAsync(url, save);
                Assert.Equal(HttpStatusCode.Created, create.StatusCode);
                var row = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
                Assert.Equal("M-001", row["methodCode"]!.GetValue<string>());
                Assert.NotEqual(persisted["methodId"]!.GetValue<Guid>(), row["methodId"]!.GetValue<Guid>());
            }
        }
        finally
        {
            foreach (var name in createdDatabases)
                await provisioner.ExecuteAsync($"DROP DATABASE {name}");
            foreach (var dir in dirs)
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [PostgresAcceptanceFact]
    public async Task PopulatedLegacyMethodsStopMigrationWithoutChangingRowsOrSchema()
    {
        var provisionerSettings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES"))
        { Pooling = false };
        Assert.Equal("127.0.0.1", provisionerSettings.Host);
        Assert.InRange(provisionerSettings.Port, 1025, 65535);
        Assert.NotEqual(55432, provisionerSettings.Port);
        Assert.Matches("^fp_accept_[0-9a-f]{24}$", provisionerSettings.Database ?? "");
        Assert.Equal(provisionerSettings.Database, provisionerSettings.Username);

        var database = $"flowpilot_legacy_{Guid.NewGuid():N}";
        var directory = Path.Combine(Path.GetTempPath(), database);
        await using var provisioner = new NpgsqlConnection(provisionerSettings.ConnectionString);
        await provisioner.ExecuteAsync($"CREATE DATABASE {database} TEMPLATE template0");
        var isolated = new NpgsqlConnectionStringBuilder(provisionerSettings.ConnectionString) { Database = database };
        try
        {
            const string blockedVersion = "0023_versioned_method_configuration.sql";
            const string resourceMarker = ".Persistence.Migrations.";
            var assembly = typeof(DatabaseMigrationRunner).Assembly;
            await using var connection = new NpgsqlConnection(isolated.ConnectionString);
            await connection.ExecuteAsync("""
                CREATE TABLE public.schema_migrations (
                    version text PRIMARY KEY, checksum_sha256 text NOT NULL, applied_at_utc timestamptz NOT NULL DEFAULT now()
                );
                """);
            foreach (var resource in assembly.GetManifestResourceNames()
                .Where(n => n.Contains(resourceMarker, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal))
            {
                var version = resource[(resource.IndexOf(resourceMarker, StringComparison.Ordinal) + resourceMarker.Length)..];
                if (string.CompareOrdinal(version, blockedVersion) >= 0) break;
                using var source = new StreamReader(assembly.GetManifestResourceStream(resource)!);
                var sql = await source.ReadToEndAsync();
                await connection.ExecuteAsync(sql);
                await connection.ExecuteAsync("INSERT INTO public.schema_migrations (version, checksum_sha256) VALUES (@Version, @Checksum);",
                    new { Version = version, Checksum = DatabaseMigrationRunner.ComputeChecksum(sql) });
            }

            var id = Guid.NewGuid();
            var revision = Guid.NewGuid();
            await connection.ExecuteAsync("""
                INSERT INTO methods.wavelength_scan_methods (method_id, method_code, acquisition_type, name, draft_version, draft_parameters)
                VALUES (@Id, 'M-001', 'MpWavelengthScan', 'Existing legacy draft', 2, '{"startWavelengthNm":713.25}');
                INSERT INTO methods.wavelength_scan_method_revisions (revision_id, method_id, method_code, method_name,
                    acquisition_type, revision_number, draft_version, parameters, expected_point_count, semantic_digest)
                VALUES (@Revision, @Id, 'M-001', 'Existing legacy revision', 'MpWavelengthScan', 1, 1, '{"startWavelengthNm":700}', 101, 'legacy-evidence');
                """, new { Id = id, Revision = revision });
            var before = await ReadStructureAsync(isolated.ConnectionString);
            var beforeDraft = await connection.QuerySingleAsync<string>(
                "SELECT row_to_json(m)::text FROM methods.wavelength_scan_methods m WHERE method_id = @Id;", new { Id = id });
            var beforeRevision = await connection.QuerySingleAsync<string>(
                "SELECT row_to_json(r)::text FROM methods.wavelength_scan_method_revisions r WHERE revision_id = @Id;", new { Id = revision });

            using var heldLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
            {
                LockName = SingleInstanceLockIdentity.ServerLockName,
                LockDirectory = directory,
            }, NullLogger.Instance);
            var failure = await Assert.ThrowsAsync<PostgresException>(() =>
                DatabaseMigrationRunner.MigrateAsync(heldLock, isolated.ConnectionString, NullLogger.Instance));
            Assert.Contains("existing methods were not changed", failure.MessageText, StringComparison.Ordinal);
            Assert.Equal(before, await ReadStructureAsync(isolated.ConnectionString));
            Assert.Equal(beforeDraft, await connection.QuerySingleAsync<string>(
                "SELECT row_to_json(m)::text FROM methods.wavelength_scan_methods m WHERE method_id = @Id;", new { Id = id }));
            Assert.Equal(beforeRevision, await connection.QuerySingleAsync<string>(
                "SELECT row_to_json(r)::text FROM methods.wavelength_scan_method_revisions r WHERE revision_id = @Id;", new { Id = revision }));
        }
        finally
        {
            await provisioner.ExecuteAsync($"DROP DATABASE {database}");
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<string[]> ReadStructureAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return (await connection.QueryAsync<string>("""
            SELECT 'migration:' || version || ':' || checksum_sha256 FROM public.schema_migrations
            UNION ALL
            SELECT 'column:' || table_schema || '.' || table_name || '.' || column_name || ':' || data_type || ':' || is_nullable
              FROM information_schema.columns WHERE table_schema NOT IN ('pg_catalog', 'information_schema')
            UNION ALL
            SELECT 'constraint:' || n.nspname || '.' || r.relname || ':' || c.conname || ':' || pg_get_constraintdef(c.oid)
              FROM pg_constraint c JOIN pg_class r ON r.oid = c.conrelid JOIN pg_namespace n ON n.oid = r.relnamespace
              WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
            ORDER BY 1
            """)).ToArray();
    }

    [PostgresAcceptanceFact]
    public async Task PersistsWorkflowDraftAcrossProductionProgramRestart()
    {
        var configuredConnection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        Assert.False(string.IsNullOrWhiteSpace(configuredConnection),
            "FLOWPILOT_TEST_POSTGRES must identify the acceptance PostgreSQL instance.");
        var scopedConnection = new NpgsqlConnectionStringBuilder(configuredConnection) { Pooling = false };
        Assert.Equal("127.0.0.1", scopedConnection.Host);
        Assert.InRange(scopedConnection.Port, 1025, 65535);
        Assert.NotEqual(55432, scopedConnection.Port);
        Assert.Matches("^fp_accept_[0-9a-f]{24}$", scopedConnection.Database ?? "");
        Assert.Equal(scopedConnection.Database, scopedConnection.Username);

        // Never run migrations on the database in the supplied connection string.
        // The acceptance role creates a database that only this smoke test will use.
        var database = $"flowpilot_smoke_{Guid.NewGuid():N}";
        await using var provisioner = new NpgsqlConnection(scopedConnection.ConnectionString);
        await provisioner.OpenAsync();
        await using (var identity = new NpgsqlCommand(
            "SELECT current_database(), current_user, to_regclass('public.schema_migrations') IS NULL", provisioner))
        await using (var row = await identity.ExecuteReaderAsync())
        {
            Assert.True(await row.ReadAsync());
            Assert.Equal(scopedConnection.Database, row.GetString(0));
            Assert.Equal(scopedConnection.Username, row.GetString(1));
            Assert.True(row.GetBoolean(2), "The acceptance database must not be initialized yet.");
        }
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {database} TEMPLATE template0", provisioner))
        {
            await create.ExecuteNonQueryAsync();
        }

        var tempDirectory = Path.Combine(Path.GetTempPath(), database);
        scopedConnection.Database = database;
        try
        {
            const string draftUrl = "/api/workflows/chianti/draft";
            const string changedTitle = "Production Program smoke draft";
            long savedVersion;
            using (var factory = new ProductionServerFactory(scopedConnection.ConnectionString, tempDirectory))
            using (var client = factory.CreateClient())
            {
                Assert.Equal("Healthy", await client.GetStringAsync("/health/live"));
                Assert.True(factory.Services.GetRequiredService<IHostEnvironment>().IsProduction());
                var draft = await client.GetFromJsonAsync<WorkflowDraft>(draftUrl);
                Assert.NotNull(draft);
                Assert.Equal("chianti-colour-analysis", draft.Definition.DefinitionId);
                using var saved = await client.PutAsJsonAsync(draftUrl,
                    new SaveWorkflowDraft(draft.Version, draft.Definition with { Title = changedTitle }, draft.Positions));
                saved.EnsureSuccessStatusCode();
                var updated = await saved.Content.ReadFromJsonAsync<WorkflowDraft>();
                Assert.NotNull(updated);
                savedVersion = updated.Version;
                Assert.Equal(draft.Version + 1, savedVersion);
            }
            Assert.True(Directory.Exists(Path.Combine(tempDirectory, "storage")));

            await WaitForTestServerLockReleaseAsync(tempDirectory);
            using var restartedFactory = new ProductionServerFactory(scopedConnection.ConnectionString, tempDirectory);
            using var restartedClient = restartedFactory.CreateClient();
            var reopened = await restartedClient.GetFromJsonAsync<WorkflowDraft>(draftUrl);
            Assert.NotNull(reopened);
            Assert.Equal(savedVersion, reopened.Version);
            Assert.Equal(changedTitle, reopened.Definition.Title);

            var status = await restartedClient.GetFromJsonAsync<JsonElement>("/api/system/status");
            Assert.False(status.GetProperty("canAcceptNewWork").GetBoolean());
            Assert.False(status.GetProperty("deviceHostReadiness").GetProperty("controlStreamConnected").GetBoolean());
        }
        finally
        {
            try
            {
                // Only runs after CREATE succeeded; no FORCE and no caller-supplied identifiers.
                await using var drop = new NpgsqlCommand($"DROP DATABASE {database}", provisioner);
                await drop.ExecuteNonQueryAsync();
            }
            finally
            {
                if (Directory.Exists(tempDirectory))
                {
                    Directory.Delete(tempDirectory, recursive: true);
                }
            }
        }
    }

    private static async Task WaitForTestServerLockReleaseAsync(string tempDirectory)
    {
        var options = new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = tempDirectory,
        };
        // The test host can stop before the entry point exits and releases its lock.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var released = SingleInstanceLockFactory.Acquire(options);
                return;
            }
            catch (SingleInstanceLockException error)
            {
                if (attempt == 49)
                {
                    throw new InvalidOperationException("The production entry point did not release its smoke-test lock.", error);
                }
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }
        }
    }

    private sealed class PostgresAcceptanceFactAttribute : FactAttribute
    {
        public PostgresAcceptanceFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FLOWPILOT_POSTGRES_ACCEPTANCE") != "1")
            {
                Skip = "Run the isolated PostgreSQL acceptance lane.";
            }
        }
    }

    private sealed class ProductionServerFactory(string connectionString, string tempDirectory)
        : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            [
                new("ConnectionStrings:FlowPilot", connectionString),
                new("FlowPilot:Runtime:LockDirectory", tempDirectory),
                new("FlowPilot:Storage:RootPath", Path.Combine(tempDirectory, "storage")),
                new("FlowPilot:Storage:AllowDevelopmentUnverifiedWindowsPublication", "false"),
                new("FlowPilot:Instruments:UseFixedTarget", "false"),
                new("FlowPilot:DeviceHost:Enabled", "false"),
                new("FlowPilot:DeviceHost:Transport", "uds"),
                new("FlowPilot:DeviceHost:UdsSocketPath", string.Empty),
                new("FlowPilot:DeviceHost:TcpPort", "0"),
                new("FlowPilot:DeviceHost:RegisteredDeviceHostId", string.Empty),
            ]));
            return base.CreateHost(builder);
        }
    }
}
