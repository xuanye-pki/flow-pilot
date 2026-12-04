using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.Workflow;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
public sealed class WorkflowRunApiTests
{
    private const string WorkflowUrl = "/api/workflows/chianti";
    private const string RunsUrl = WorkflowUrl + "/runs";
    private const string SamplesUrl = "/api/samples";

    [Fact]
    public async Task PublishedRevisionAndPreparationWaitSurviveReopeningAndServerRestart()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString);
        JsonObject started;
        await using (var app = await storage.StartServerAsync())
        {
            using var client = app.GetTestClient();
            var sampleId = await CreateSampleAsync(client);

            using var badRevision = await client.PostAsJsonAsync(RunsUrl, new { sampleId, revisionId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.NotFound, badRevision.StatusCode);

            await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft");
            var revisionId = await PublishAsync(client, 1);
            started = await StartRunAsync(client, sampleId, revisionId);
            Assert.Equal("WaitingForPreparation", started["status"]!.GetValue<string>());
            Assert.Equal("prepare", started["currentStep"]!["id"]!.GetValue<string>());
            Assert.Equal(sampleId, started["sample"]!["sampleId"]!.GetValue<Guid>());
            Assert.Equal("Chianti 1", started["sample"]!["name"]!.GetValue<string>());
            Assert.Equal(revisionId, started["revision"]!["revisionId"]!.GetValue<Guid>());
            Assert.Equal("完成制样并确认样品已就绪。", started["preparation"]!["instruction"]!.GetValue<string>());
            Assert.NotEqual(Guid.Empty, started["preparation"]!["waitId"]!.GetValue<Guid>());

            var draft = (await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft"))!;
            var definition = draft["definition"]!;
            definition["nodes"]![0]!["config"]!["instruction"] = "准备下一修订的样品。";
            using var saved = await client.PutAsJsonAsync(WorkflowUrl + "/draft",
                new { expectedVersion = draft["version"]!.GetValue<long>(), definition, positions = draft["positions"] });
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.NotEqual(revisionId, await PublishAsync(client, 2));
        }

        await using var restartedApp = await storage.StartServerAsync();
        using var reopened = restartedApp.GetTestClient();
        var listedSample = Assert.Single((await reopened.GetFromJsonAsync<JsonArray>(SamplesUrl))!)!;
        Assert.Equal(started["sample"]!["sampleId"]!.GetValue<Guid>(), listedSample["sampleId"]!.GetValue<Guid>());
        var runId = started["runId"]!.GetValue<Guid>();
        var listedRun = Assert.Single((await reopened.GetFromJsonAsync<JsonArray>(RunsUrl))!)!;
        Assert.Equal(runId, listedRun["runId"]!.GetValue<Guid>());
        Assert.True(JsonNode.DeepEquals(started, await reopened.GetFromJsonAsync<JsonObject>($"{RunsUrl}/{runId}")));
    }

    [Fact]
    public async Task ConcurrentPreparationResponseSettlesOnceAndReplaysAfterRestart()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString);
        string confirmationUrl;
        var responseKey = Guid.NewGuid();
        JsonObject originalReceipt;
        await using (var app = await storage.StartServerAsync())
        {
            using var client = app.GetTestClient();
            using var anotherPage = app.GetTestClient();
            var sampleId = await CreateSampleAsync(client);
            await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft");
            var revisionId = await PublishAsync(client, 1);
            var run = await StartRunAsync(client, sampleId, revisionId);
            var other = await StartRunAsync(anotherPage, sampleId, revisionId);
            var runId = run["runId"]!.GetValue<Guid>();
            var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
            var otherRunId = other["runId"]!.GetValue<Guid>();
            confirmationUrl = $"{RunsUrl}/{runId}/waits/{waitId}/confirm";

            using var misdirected = await anotherPage.PostAsJsonAsync($"{RunsUrl}/{otherRunId}/waits/{waitId}/confirm",
                new { responseKey, operatorName = "Operator Chen" });
            Assert.Equal(HttpStatusCode.Conflict, misdirected.StatusCode);

            var receipts = await Task.WhenAll(ConfirmAsync(client, confirmationUrl, responseKey), ConfirmAsync(anotherPage, confirmationUrl, responseKey));
            originalReceipt = receipts[0];
            Assert.True(JsonNode.DeepEquals(originalReceipt, receipts[1]));
            Assert.Equal(runId, originalReceipt["runId"]!.GetValue<Guid>());
            Assert.Equal(waitId, originalReceipt["waitId"]!.GetValue<Guid>());
            Assert.Equal(responseKey, originalReceipt["responseKey"]!.GetValue<Guid>());
            Assert.Equal("Operator Chen", originalReceipt["operatorName"]!.GetValue<string>());
            Assert.Equal("scan", originalReceipt["nextNodeId"]!.GetValue<string>());

            using var changedOperator = await client.PostAsJsonAsync(confirmationUrl,
                new { responseKey, operatorName = "Another operator" });
            Assert.Equal(HttpStatusCode.Conflict, changedOperator.StatusCode);
            using var differentResponse = await client.PostAsJsonAsync(confirmationUrl,
                new { responseKey = Guid.NewGuid(), operatorName = "Operator Chen" });
            Assert.Equal(HttpStatusCode.Conflict, differentResponse.StatusCode);

            var progressed = (await client.GetFromJsonAsync<JsonObject>($"{RunsUrl}/{runId}"))!;
            Assert.Equal("PendingScan", progressed["status"]!.GetValue<string>());
            Assert.Equal("scan", progressed["currentStep"]!["id"]!.GetValue<string>());
            Assert.True(JsonNode.DeepEquals(originalReceipt, progressed["preparation"]!["receipt"]));
            var untouched = (await anotherPage.GetFromJsonAsync<JsonObject>($"{RunsUrl}/{otherRunId}"))!;
            Assert.Equal("WaitingForPreparation", untouched["status"]!.GetValue<string>());
        }

        await using var restartedApp = await storage.StartServerAsync();
        using var reopened = restartedApp.GetTestClient();
        Assert.True(JsonNode.DeepEquals(originalReceipt, await ConfirmAsync(reopened, confirmationUrl, responseKey)));
    }

    private static async Task<JsonObject> ConfirmAsync(HttpClient client, string confirmationUrl, Guid responseKey)
    {
        using var response = await client.PostAsJsonAsync(confirmationUrl, new { responseKey, operatorName = "Operator Chen" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task<Guid> CreateSampleAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync(SamplesUrl, new { name = "Chianti 1" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonObject>())!["sampleId"]!.GetValue<Guid>();
    }

    private static async Task<Guid> PublishAsync(HttpClient client, long expectedVersion)
    {
        using var published = await client.PostAsJsonAsync(WorkflowUrl + "/revisions", new { expectedVersion });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        return (await published.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
    }

    private static async Task<JsonObject> StartRunAsync(HttpClient client, Guid sampleId, Guid revisionId)
    {
        using var started = await client.PostAsJsonAsync(RunsUrl, new { sampleId, revisionId });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        return (await started.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private sealed class WorkflowRunTestStorage(string connectionString) : IAsyncDisposable
    {
        private readonly string _workflowSchema = "workflow_test_" + Guid.NewGuid().ToString("N");
        private readonly string _samplesSchema = "samples_test_" + Guid.NewGuid().ToString("N");

        public static async Task<WorkflowRunTestStorage> CreateAsync(string connectionString)
        {
            var storage = new WorkflowRunTestStorage(connectionString);
            try
            {
                await storage.ApplyMigrationAsync("0007_workflow_definitions.sql");
                await storage.ApplyMigrationAsync("0008_workflow_runs.sql");
                return storage;
            }
            catch
            {
                await storage.DisposeAsync();
                throw;
            }
        }

        private async Task ApplyMigrationAsync(string fileName)
        {
            var assembly = typeof(WorkflowEndpoints).Assembly;
            var migration = Assert.Single(assembly.GetManifestResourceNames(),
                name => name.EndsWith($".Persistence.Migrations.{fileName}", StringComparison.Ordinal));
            using var stream = assembly.GetManifestResourceStream(migration)!;
            using var reader = new StreamReader(stream);
            var sql = (await reader.ReadToEndAsync())
                .Replace("EXISTS workflow;", $"EXISTS {_workflowSchema};", StringComparison.Ordinal)
                .Replace("workflow.", _workflowSchema + ".", StringComparison.Ordinal)
                .Replace("EXISTS samples;", $"EXISTS {_samplesSchema};", StringComparison.Ordinal)
                .Replace("samples.", _samplesSchema + ".", StringComparison.Ordinal);
            await ExecuteAsync(sql);
        }

        public async Task<WebApplication> StartServerAsync()
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _workflowSchema, Pooling = false };
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddWorkflowDefinitions(settings.ConnectionString);
            settings.SearchPath = _samplesSchema;
            builder.Services.AddSamplesPersistence(settings.ConnectionString);
            var app = builder.Build();
            app.MapWorkflowApi();
            app.MapSamplesApi();
            app.MapWorkflowRunApi();
            await app.StartAsync();
            return app;
        }

        public async ValueTask DisposeAsync() => await ExecuteAsync($"DROP SCHEMA IF EXISTS {_workflowSchema}, {_samplesSchema} CASCADE;");

        private async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
