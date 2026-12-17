using System.Net.Http.Json;
using System.Text.Json;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
public sealed class ProductionProgramSmokeTests
{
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
