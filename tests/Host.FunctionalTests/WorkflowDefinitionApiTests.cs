using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Workflow;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
public sealed class WorkflowDefinitionApiTests
{
    private const string WorkflowUrl = "/api/workflows/chianti";
    private const string DraftUrl = WorkflowUrl + "/draft";
    private const string RevisionsUrl = WorkflowUrl + "/revisions";

    [Fact]
    public async Task IncompleteDraftReopensWithLayoutAndRejectsAStaleSave()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var factory = await WorkflowApiFixture.StartAsync(connectionString);
        using var firstPage = factory.CreateClient();
        using var oldPage = factory.CreateClient();

        var first = await ReadDraftAsync(firstPage);
        var old = await ReadDraftAsync(oldPage);
        Assert.Equal(first["version"]!.GetValue<long>(), old["version"]!.GetValue<long>());

        var definition = StandardDefinition();
        definition["title"] = "Chianti working copy";
        definition["edges"]!.AsArray().RemoveAt(1);
        definition["bindings"]!.AsArray().RemoveAt(0);
        var positions = new JsonObject { ["scan"] = new JsonObject { ["x"] = 345.5, ["y"] = -42 } };
        var firstVersion = first["version"]!.GetValue<long>();
        using var saved = await firstPage.PutAsJsonAsync(DraftUrl, new { expectedVersion = firstVersion, definition, positions });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var returned = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(firstVersion + 1, returned["version"]!.GetValue<long>());

        var staleDefinition = StandardDefinition();
        staleDefinition["title"] = "Chianti stale page copy";
        using var conflict = await oldPage.PutAsJsonAsync(DraftUrl,
            new { expectedVersion = old["version"]!.GetValue<long>(), definition = staleDefinition, positions });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var conflictBody = (await conflict.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("WorkflowDraftVersionConflict", conflictBody["code"]!.GetValue<string>());
        Assert.Equal(firstVersion + 1, conflictBody["currentVersion"]!.GetValue<long>());

        using var reopenedPage = factory.CreateClient();
        var reopened = await ReadDraftAsync(reopenedPage);
        Assert.True(JsonNode.DeepEquals(definition, reopened["definition"]));
        Assert.True(JsonNode.DeepEquals(positions, reopened["positions"]));
    }

    [Theory]
    [InlineData("title", "InvalidDefinition")]
    [InlineData("nodeId", "InvalidNodeId")]
    [InlineData("nodeTitle", "InvalidNodeParameters")]
    [InlineData("typeVersion", "InvalidNodeParameters")]
    [InlineData("instruction", "InvalidNodeParameters")]
    [InlineData("edgeId", "InvalidEdgeId")]
    [InlineData("portId", "InvalidBindingReference")]
    public async Task DraftRejectsNullCharactersBeforePersistence(string field, string issueCode)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var original = await ReadDraftAsync(client);
        var definition = StandardDefinition();
        var node = definition["nodes"]![0]!;
        var (target, property) = field switch
        {
            "title" => (definition, "title"),
            "nodeId" => (node, "id"),
            "nodeTitle" => (node, "title"),
            "typeVersion" => (node, "typeVersion"),
            "instruction" => (node["config"]!, "instruction"),
            "edgeId" => (definition["edges"]![0]!, "id"),
            "portId" => (definition["bindings"]![0]!["from"]!, "portId"),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        target[property] = target[property]!.GetValue<string>() + "\0";

        using var saved = await client.PutAsJsonAsync(DraftUrl,
            new { expectedVersion = original["version"]!.GetValue<long>(), definition, positions = new JsonObject() });

        Assert.Equal(HttpStatusCode.BadRequest, saved.StatusCode);
        var body = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Contains(body["issues"]!.AsArray(), issue => issue!["code"]!.GetValue<string>() == issueCode);
        Assert.True(JsonNode.DeepEquals(original, await ReadDraftAsync(client)));
    }

    [Theory]
    [InlineData("cycle", "InvalidControlPath", "nodeId", "prepare")]
    [InlineData("disconnected", "InvalidControlPath", "nodeId", "colour")]
    [InlineData("branch", "BranchingControlPath", "edgeId", "branch")]
    [InlineData("dangling", "UnknownEdgeNode", "edgeId", "second")]
    [InlineData("unknownNodeVersion", "UnknownNodeVersion", "nodeId", "scan")]
    [InlineData("wrongPort", "InvalidBindingPort", "binding", null)]
    [InlineData("backwardsBinding", "NonUpstreamBinding", "nodeId", "colour")]
    [InlineData("duplicateBinding", "DuplicateInputBinding", "nodeId", "colour")]
    [InlineData("missingBinding", "MissingInputBinding", "nodeId", "colour")]
    [InlineData("invalidSpeed", "InvalidNodeParameters", "nodeId", "scan")]
    [InlineData("invalidPathlength", "InvalidNodeParameters", "nodeId", "colour")]
    public async Task ValidationIdentifiesTheInvalidNodeEdgeOrBinding(
        string defect, string code, string locationProperty, string? locationId)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var definition = StandardDefinition();
        var nodes = definition["nodes"]!.AsArray();
        var edges = definition["edges"]!.AsArray();
        var bindings = definition["bindings"]!.AsArray();
        switch (defect)
        {
            case "cycle":
                edges[2]!["target"] = "prepare";
                break;
            case "disconnected":
                edges.RemoveAt(1);
                break;
            case "branch":
                edges.Add(new JsonObject { ["id"] = "branch", ["source"] = "prepare", ["target"] = "colour" });
                break;
            case "dangling":
                edges[1]!["target"] = "missing";
                break;
            case "unknownNodeVersion":
                nodes[1]!["typeVersion"] = "1.0.1";
                break;
            case "wrongPort":
                bindings[0]!["from"]!["portId"] = "colourIntensity";
                break;
            case "backwardsBinding":
                edges[0]!["target"] = "colour";
                edges[1]!["source"] = "colour";
                edges[1]!["target"] = "scan";
                edges[2]!["source"] = "scan";
                break;
            case "duplicateBinding":
                bindings.Add(bindings[0]!.DeepClone());
                break;
            case "missingBinding":
                bindings.RemoveAt(0);
                break;
            case "invalidSpeed":
                nodes[1]!["config"]!["speedCode"] = 11;
                break;
            case "invalidPathlength":
                nodes[2]!["config"]!["pathlengthMm"] = 0;
                break;
        }

        using var validation = await client.PostAsJsonAsync(WorkflowUrl + "/validate", definition);
        await AssertDiagnosticAsync(validation, code, locationProperty, locationId);
    }

    [Fact]
    public async Task PublicationRevalidatesTheSavedDraftAndRejectsAnUnboundInput()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var version = (await ReadDraftAsync(client))["version"]!.GetValue<long>();
        var definition = StandardDefinition();
        definition["bindings"]!.AsArray().RemoveAt(0);
        var savedVersion = await SaveAsync(client, version, definition, new JsonObject());

        using var published = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = savedVersion });
        await AssertDiagnosticAsync(published, "MissingInputBinding", "nodeId", "colour");
        using var latest = await client.GetAsync(RevisionsUrl + "/latest");
        Assert.Equal(HttpStatusCode.NotFound, latest.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
    }

    [Fact]
    public async Task PublishedRevisionFreezesTheOrderedPlanAcrossLayoutAndDraftEdits()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        using var reader = fixture.CreateClient();
        var definition = StandardDefinition();
        var nodes = definition["nodes"]!.AsArray();
        definition["nodes"] = new JsonArray(nodes.Reverse().Select(node => node!.DeepClone()).ToArray());
        var version = (await ReadDraftAsync(client))["version"]!.GetValue<long>();
        var savedVersion = await SaveAsync(client, version, definition, new JsonObject());

        using var validation = await client.PostAsJsonAsync(WorkflowUrl + "/validate", definition);
        Assert.Equal(HttpStatusCode.OK, validation.StatusCode);
        var publications = await Task.WhenAll(PublishAsync(client, savedVersion), PublishAsync(reader, savedVersion));
        var v1 = publications[0];
        var v1Id = v1["revisionId"]!.GetValue<Guid>();
        Assert.NotEqual(Guid.Empty, v1Id);
        Assert.Equal(1, v1["revisionNumber"]!.GetValue<int>());
        Assert.Equal(v1Id, publications[1]["revisionId"]!.GetValue<Guid>());
        var steps = v1["plan"]!["steps"]!.AsArray();
        Assert.Equal(
            ["manual.confirm", "measurement.scan", "processing.colourIntensity", "result.register"],
            steps.Select(step => step!["typeId"]!.GetValue<string>()));
        Assert.All(steps, step => Assert.Equal("1.0.0", step!["typeVersion"]!.GetValue<string>()));
        Assert.True(JsonNode.DeepEquals(definition["bindings"], v1["plan"]!["bindings"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"startNm":780,"endNm":380,"intervalNm":1,"speedCode":7}"""), steps[1]!["scan"]));
        Assert.Null(v1["plan"]!["positions"]);

        var layout = new JsonObject { ["scan"] = new JsonObject { ["x"] = 345.5, ["y"] = -42 } };
        var movedVersion = await SaveAsync(client, savedVersion, definition, layout);
        Assert.True(JsonNode.DeepEquals(v1, await reader.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{v1Id}")));

        definition["nodes"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == "scan")!["config"]!["startNm"] = 770;
        var editedVersion = await SaveAsync(client, movedVersion, definition, layout);
        Assert.True(JsonNode.DeepEquals(v1, await PublishAsync(reader, savedVersion)));
        using var stalePublication = await reader.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = movedVersion });
        Assert.Equal(HttpStatusCode.Conflict, stalePublication.StatusCode);
        var v2 = await PublishAsync(client, editedVersion);
        var v2Id = v2["revisionId"]!.GetValue<Guid>();
        Assert.NotEqual(v1Id, v2Id);
        Assert.Equal(2, v2["revisionNumber"]!.GetValue<int>());
        Assert.Equal(770, v2["plan"]!["steps"]![1]!["scan"]!["startNm"]!.GetValue<double>());

        Assert.True(JsonNode.DeepEquals(v1, await reader.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{v1Id}")));
        Assert.True(JsonNode.DeepEquals(v2, await reader.GetFromJsonAsync<JsonObject>(RevisionsUrl + "/latest")));
        var listed = (await reader.GetFromJsonAsync<JsonArray>(RevisionsUrl))!;
        Assert.Equal([v2Id, v1Id], listed.Select(item => item!["revisionId"]!.GetValue<Guid>()));
        var draft = await ReadDraftAsync(reader);
        Assert.Equal(v2Id, draft["latestRevision"]!["revisionId"]!.GetValue<Guid>());
    }

    private static async Task<JsonObject> PublishAsync(HttpClient client, long version)
    {
        using var published = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        return (await published.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task AssertDiagnosticAsync(HttpResponseMessage response, string code, string locationProperty, string? locationId)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        var issue = Assert.Single(body["issues"]!.AsArray(), issue => issue!["code"]!.GetValue<string>() == code)!;
        var location = issue[locationProperty];
        Assert.NotNull(location);
        if (locationId is not null)
        {
            Assert.Equal(locationId, location.GetValue<string>());
        }
    }

    private static async Task<long> SaveAsync(HttpClient client, long version, JsonObject definition, JsonObject positions)
    {
        using var saved = await client.PutAsJsonAsync(DraftUrl, new { expectedVersion = version, definition, positions });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        return (await saved.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>();
    }

    private static async Task<JsonObject> ReadDraftAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonObject>(DraftUrl))!;

    private static JsonObject StandardDefinition() =>
        JsonNode.Parse("""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Chianti",
              "nodes": [
                {"id":"prepare","title":"Prep","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Prepare."}},
                {"id":"scan","title":"Scan","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"startNm":780,"endNm":380,"intervalNm":1}},
                {"id":"colour","title":"Colour intensity","typeId":"processing.colourIntensity","typeVersion":"1.0.0","config":{"pathlengthMm":2}},
                {"id":"register","title":"Register","typeId":"result.register","typeVersion":"1.0.0","config":{}}
              ],
              "edges": [
                {"id":"first","source":"prepare","target":"scan"},
                {"id":"second","source":"scan","target":"colour"},
                {"id":"third","source":"colour","target":"register"}
              ],
              "bindings": [
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"colour","portId":"spectrum"}},
                {"from":{"nodeId":"colour","portId":"colourIntensity"},"to":{"nodeId":"register","portId":"colourIntensity"}}
              ]
            }
            """)!.AsObject();

    private sealed class WorkflowApiFixture : IAsyncDisposable
    {
        private readonly string _schema = "workflow_test_" + Guid.NewGuid().ToString("N");
        private readonly string _connectionString;
        private readonly WebApplication _app;

        private WorkflowApiFixture(string connectionString)
        {
            _connectionString = connectionString;
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _schema, Pooling = false };
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddWorkflowDefinitions(settings.ConnectionString);
            _app = builder.Build();
            _app.MapWorkflowApi();
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public static async Task<WorkflowApiFixture> StartAsync(string connectionString)
        {
            var fixture = new WorkflowApiFixture(connectionString);
            try
            {
                var assembly = typeof(WorkflowEndpoints).Assembly;
                var migration = Assert.Single(assembly.GetManifestResourceNames(),
                    name => name.EndsWith(".Persistence.Migrations.0007_workflow_definitions.sql", StringComparison.Ordinal));
                using var stream = assembly.GetManifestResourceStream(migration)!;
                using var reader = new StreamReader(stream);
                var sql = (await reader.ReadToEndAsync())
                    .Replace("EXISTS workflow;", $"EXISTS {fixture._schema};", StringComparison.Ordinal)
                    .Replace("workflow.", fixture._schema + ".", StringComparison.Ordinal);
                await fixture.ExecuteAsync(sql);
                await fixture._app.StartAsync();
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            await ExecuteAsync($"DROP SCHEMA IF EXISTS {_schema} CASCADE;");
        }

        private async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
