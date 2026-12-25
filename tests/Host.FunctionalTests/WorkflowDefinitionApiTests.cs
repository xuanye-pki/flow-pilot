using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.Workflow;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
public sealed class WorkflowDefinitionApiTests
{
    private const string WorkflowUrl = "/api/workflows/chianti";
    private const string DraftUrl = WorkflowUrl + "/draft";
    private const string RevisionsUrl = WorkflowUrl + "/revisions";

    private static readonly Guid PublishedMethodRevisionV1 = Guid.Parse("11111111-1111-1111-1111-111111111101");
    private static readonly Guid PublishedMethodRevisionV2 = Guid.Parse("11111111-1111-1111-1111-111111111102");
    private static readonly Guid DraftOnlyMethodId = Guid.Parse("11111111-1111-1111-1111-111111111103");
    private static readonly Guid MissingMethodRevisionId = Guid.Parse("11111111-1111-1111-1111-111111111104");
    private static readonly Guid UnavailableMethodRevisionId = Guid.Parse("11111111-1111-1111-1111-111111111105");
    private static readonly Guid SharedMethodId = Guid.Parse("22222222-2222-2222-2222-222222222201");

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
        var formula = definition["nodes"]![2]!["config"]!;
        formula["spectrumName"] = "Spectrum";
        formula["steps"]![0]!["unit"] = null;
        Assert.True(JsonNode.DeepEquals(definition, reopened["definition"]));
        Assert.True(JsonNode.DeepEquals(positions, reopened["positions"]));
    }

    [Theory]
    [InlineData("title", "InvalidDefinition")]
    [InlineData("nodeId", "InvalidNodeId")]
    [InlineData("nodeTitle", "InvalidNodeParameters")]
    [InlineData("typeVersion", "InvalidNodeParameters")]
    [InlineData("instruction", "InvalidNodeParameters")]
    [InlineData("methodRevisionId", "InvalidNodeParameters")]
    [InlineData("expression", "InvalidNodeParameters")]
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
        var nodes = definition["nodes"]!.AsArray();
        var (target, property) = field switch
        {
            "title" => (definition, "title"),
            "nodeId" => (nodes[0]!, "id"),
            "nodeTitle" => (nodes[0]!, "title"),
            "typeVersion" => (nodes[0]!, "typeVersion"),
            "instruction" => (nodes[0]!["config"]!, "instruction"),
            "methodRevisionId" => (nodes[1]!["config"]!, "methodRevisionId"),
            "expression" => (nodes[2]!["config"]!["steps"]![0]!, "expression"),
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
    [InlineData("duplicateRegisterSource", "DuplicateInputBinding", "nodeId", "register")]
    [InlineData("missingBinding", "MissingInputBinding", "nodeId", "colour")]
    [InlineData("missingRegisterBinding", "MissingInputBinding", "nodeId", "register")]
    [InlineData("invalidRole", "InvalidNodeParameters", "nodeId", "prepare")]
    [InlineData("malformedMethodRevision", "InvalidNodeParameters", "nodeId", "scan")]
    [InlineData("missingMethodRevision", "MethodRevisionRequired", "nodeId", "scan")]
    [InlineData("notFoundMethodRevision", "MethodRevisionNotFound", "nodeId", "scan")]
    [InlineData("draftOnlyMethodRevision", "MethodRevisionNotPublished", "nodeId", "scan")]
    [InlineData("unavailableMethodRevision", "MethodRevisionUnavailable", "nodeId", "scan")]
    [InlineData("legacyCatalog", "WorkflowLegacyProcessingUnsupported", "nodeId", "colour")]
    [InlineData("preparationAfterScan", "PreparationMustPrecedeScan", "nodeId", "prepare")]
    [InlineData("reviewAfterRegistration", "ReviewMustPrecedeRegistration", "nodeId", "review")]
    [InlineData("reviewBeforeScan", "ReviewMustFollowProcessing", "nodeId", "review")]
    [InlineData("reviewBeforeProcessing", "ReviewMustFollowProcessing", "nodeId", "review")]
    [InlineData("missingRegistration", "RegistrationRequired", null, null)]
    [InlineData("registrationNotLast", "RegistrationMustBeLast", "nodeId", "register")]
    [InlineData("multipleRegistrations", "MultipleRegistrationNodes", "nodeId", "register2")]
    public async Task ValidationIdentifiesTheInvalidNodeEdgeOrBinding(
        string defect, string code, string? locationProperty, string? locationId)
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
                bindings[0]!["from"]!["portId"] = "result";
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
            case "duplicateRegisterSource":
                bindings.Add(bindings[1]!.DeepClone());
                break;
            case "missingBinding":
                bindings.RemoveAt(0);
                break;
            case "missingRegisterBinding":
                bindings.RemoveAt(1);
                break;
            case "invalidRole":
                nodes[0]!["config"]!["role"] = "supervisor";
                break;
            case "malformedMethodRevision":
                nodes[1]!["config"]!["methodRevisionId"] = "not-a-guid";
                break;
            case "missingMethodRevision":
                nodes[1]!["config"]!["methodRevisionId"] = null;
                break;
            case "notFoundMethodRevision":
                nodes[1]!["config"]!["methodRevisionId"] = MissingMethodRevisionId.ToString();
                break;
            case "draftOnlyMethodRevision":
                nodes[1]!["config"]!["methodRevisionId"] = DraftOnlyMethodId.ToString();
                break;
            case "unavailableMethodRevision":
                nodes[1]!["config"]!["methodRevisionId"] = UnavailableMethodRevisionId.ToString();
                break;
            case "legacyCatalog":
                nodes[2]!["config"] = JsonNode.Parse("""{"configId":"wine-colour-intensity/v1","pathlengthMm":2}""");
                var draft = await ReadDraftAsync(client);
                var version = await SaveAsync(client, draft["version"]!.GetValue<long>(), definition, new());
                using (var published = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = version }))
                    await AssertDiagnosticAsync(published, code, locationProperty, locationId);
                break;
            case "preparationAfterScan":
                edges[0]!["source"] = "scan";
                edges[0]!["target"] = "prepare";
                edges[1]!["source"] = "prepare";
                edges[1]!["target"] = "colour";
                break;
            case "reviewAfterRegistration":
                nodes.Add(JsonNode.Parse("""
                    {"id":"review","title":"Review","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Check.","role":"review"}}
                    """)!);
                edges.Add(new JsonObject { ["id"] = "fourth", ["source"] = "register", ["target"] = "review" });
                break;
            case "reviewBeforeScan":
                nodes.Add(JsonNode.Parse("""
                    {"id":"review","title":"Review","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Check.","role":"review"}}
                    """)!);
                edges[0]!["target"] = "review";
                edges.Add(new JsonObject { ["id"] = "fourth", ["source"] = "review", ["target"] = "scan" });
                break;
            case "reviewBeforeProcessing":
                nodes.Add(JsonNode.Parse("""
                    {"id":"review","title":"Review","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Check.","role":"review"}}
                    """)!);
                edges[1]!["target"] = "review";
                edges.Add(new JsonObject { ["id"] = "fourth", ["source"] = "review", ["target"] = "colour" });
                break;
            case "missingRegistration":
                nodes.RemoveAt(3);
                edges.RemoveAt(2);
                bindings.RemoveAt(1);
                break;
            case "registrationNotLast":
                nodes.Add(JsonNode.Parse($$$"""
                    {"id":"scan2","title":"Trailing Scan","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{PublishedMethodRevisionV1}}}"}}
                    """)!);
                edges.Add(new JsonObject { ["id"] = "fourth", ["source"] = "register", ["target"] = "scan2" });
                break;
            case "multipleRegistrations":
                nodes.Add(JsonNode.Parse("""
                    {"id":"register2","title":"Register 2","typeId":"result.register","typeVersion":"1.0.0","config":{}}
                    """)!);
                edges.Add(new JsonObject { ["id"] = "fourth", ["source"] = "register", ["target"] = "register2" });
                bindings.Add(JsonNode.Parse("""
                    {"from":{"nodeId":"colour","portId":"result"},"to":{"nodeId":"register2","portId":"results"}}
                    """)!);
                break;
        }

        using var validation = await client.PostAsJsonAsync(WorkflowUrl + "/validate", definition);
        await AssertDiagnosticAsync(validation, code, locationProperty, locationId);
    }

    [Fact]
    public async Task LinearWorkflowAllowsOmittingPreparationAndBindingMultipleProcessingNodesWithReviewBeforeRegistration()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        // 1. Workflow without preparation confirmation.
        var noPrep = JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Direct Scan Workflow",
              "nodes": [
                {"id":"scan","title":"Scan","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{PublishedMethodRevisionV1}}}"}},
                {"id":"colour","title":"Colour","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Number}}}},
                {"id":"register","title":"Register","typeId":"result.register","typeVersion":"1.0.0","config":{}}
              ],
              "edges": [
                {"id":"e1","source":"scan","target":"colour"},
                {"id":"e2","source":"colour","target":"register"}
              ],
              "bindings": [
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"colour","portId":"spectrum"}},
                {"from":{"nodeId":"colour","portId":"result"},"to":{"nodeId":"register","portId":"results"}}
              ]
            }
            """)!.AsObject();
        using var noPrepValidation = await client.PostAsJsonAsync(WorkflowUrl + "/validate", noPrep);
        Assert.Equal(HttpStatusCode.OK, noPrepValidation.StatusCode);

        // 2. Workflow with two processing nodes bound to same scan and review before register.
        var multiProc = JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Chianti V2",
              "nodes": [
                {"id":"prepare","title":"Prep","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Prepare."}},
                {"id":"scan","title":"Scan","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{PublishedMethodRevisionV1}}}"}},
                {"id":"colour","title":"Colour","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Number}}}},
                {"id":"hue","title":"Hue","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Number}}}},
                {"id":"review","title":"Review","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Review before register.","role":"review"}},
                {"id":"register","title":"Register","typeId":"result.register","typeVersion":"1.0.0","config":{}}
              ],
              "edges": [
                {"id":"e1","source":"prepare","target":"scan"},
                {"id":"e2","source":"scan","target":"colour"},
                {"id":"e3","source":"colour","target":"hue"},
                {"id":"e4","source":"hue","target":"review"},
                {"id":"e5","source":"review","target":"register"}
              ],
              "bindings": [
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"colour","portId":"spectrum"}},
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"hue","portId":"spectrum"}},
                {"from":{"nodeId":"colour","portId":"result"},"to":{"nodeId":"register","portId":"results"}},
                {"from":{"nodeId":"hue","portId":"result"},"to":{"nodeId":"register","portId":"results"}}
              ]
            }
            """)!.AsObject();
        using var multiValidation = await client.PostAsJsonAsync(WorkflowUrl + "/validate", multiProc);
        Assert.Equal(HttpStatusCode.OK, multiValidation.StatusCode);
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
            ["manual.confirm", "measurement.scan", "processing.scientific", "result.register"],
            steps.Select(step => step!["typeId"]!.GetValue<string>()));
        Assert.All(steps, step => Assert.Equal("1.0.0", step!["typeVersion"]!.GetValue<string>()));
        Assert.Equal("preparation", steps[0]!["manualConfirmation"]!["role"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(definition["bindings"], v1["plan"]!["bindings"]));
        Assert.Equal(PublishedMethodRevisionV1, steps[1]!["scan"]!["methodRevisionId"]!.GetValue<Guid>());
        Assert.Equal(780, steps[1]!["scan"]!["startNm"]!.GetValue<double>());
        Assert.Equal("workflow/chianti-colour-analysis/colour", steps[2]!["processing"]!["configId"]!.GetValue<string>());
        Assert.Equal("1", steps[2]!["processing"]!["processingConfigSnapshot"]!["steps"]![0]!["expression"]!.GetValue<string>());
        Assert.Null(v1["plan"]!["positions"]);

        var layout = new JsonObject { ["scan"] = new JsonObject { ["x"] = 345.5, ["y"] = -42 } };
        var movedVersion = await SaveAsync(client, savedVersion, definition, layout);
        Assert.True(JsonNode.DeepEquals(v1, await reader.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{v1Id}")));

        definition["nodes"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == "scan")!["config"]!["methodRevisionId"] =
            PublishedMethodRevisionV2.ToString();
        var editedVersion = await SaveAsync(client, movedVersion, definition, layout);
        Assert.True(JsonNode.DeepEquals(v1, await PublishAsync(reader, savedVersion)));
        using var stalePublication = await reader.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = movedVersion });
        Assert.Equal(HttpStatusCode.Conflict, stalePublication.StatusCode);
        var v2 = await PublishAsync(client, editedVersion);
        var v2Id = v2["revisionId"]!.GetValue<Guid>();
        Assert.NotEqual(v1Id, v2Id);
        Assert.Equal(2, v2["revisionNumber"]!.GetValue<int>());
        Assert.Equal(PublishedMethodRevisionV2, v2["plan"]!["steps"]![1]!["scan"]!["methodRevisionId"]!.GetValue<Guid>());
        Assert.Equal(770, v2["plan"]!["steps"]![1]!["scan"]!["startNm"]!.GetValue<double>());

        Assert.True(JsonNode.DeepEquals(v1, await reader.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{v1Id}")));
        Assert.True(JsonNode.DeepEquals(v2, await reader.GetFromJsonAsync<JsonObject>(RevisionsUrl + "/latest")));
        var listed = (await reader.GetFromJsonAsync<JsonArray>(RevisionsUrl))!;
        Assert.Equal([v2Id, v1Id], listed.Select(item => item!["revisionId"]!.GetValue<Guid>()));
        var draft = await ReadDraftAsync(reader);
        Assert.Equal(v2Id, draft["latestRevision"]!["revisionId"]!.GetValue<Guid>());
    }

    [Fact]
    public async Task DualProcessingWorkflowSharesSpectrumAndRejectsInvalidMultiResultBindings()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        var definition = DualProcessingDefinition();
        var draft = await ReadDraftAsync(client);
        var savedVersion = await SaveAsync(client, draft["version"]!.GetValue<long>(), definition, new JsonObject());

        var revision = await PublishAsync(client, savedVersion);
        var plan = revision["plan"]!;
        var steps = plan["steps"]!.AsArray();
        Assert.Equal(["prepare", "scan", "colour", "hue", "register"], steps.Select(s => s!["id"]!.GetValue<string>()));
        Assert.Equal("workflow/chianti-colour-analysis/colour", steps[2]!["processing"]!["configId"]!.GetValue<string>());
        Assert.Equal("workflow/chianti-colour-analysis/hue", steps[3]!["processing"]!["configId"]!.GetValue<string>());
        Assert.Equal(4, plan["bindings"]!.AsArray().Count);

        // Duplicate binding of hue.result -> register.results is rejected.
        var dupRegister = (JsonObject)definition.DeepClone();
        dupRegister["bindings"]!.AsArray().Add(JsonNode.Parse("""
            {"from":{"nodeId":"hue","portId":"result"},"to":{"nodeId":"register","portId":"results"}}
            """)!);
        using (var resp = await client.PostAsJsonAsync(WorkflowUrl + "/validate", dupRegister))
        {
            await AssertDiagnosticAsync(resp, "DuplicateInputBinding", "nodeId", "register");
        }

        // Missing spectrum binding on 2nd processing node (hue) is rejected.
        var missingHueSpectrum = (JsonObject)definition.DeepClone();
        missingHueSpectrum["bindings"]!.AsArray().RemoveAt(1);
        using (var resp = await client.PostAsJsonAsync(WorkflowUrl + "/validate", missingHueSpectrum))
        {
            await AssertDiagnosticAsync(resp, "MissingInputBinding", "nodeId", "hue");
        }

        // Type mismatch: binding scan.spectrum -> register.results is rejected.
        var spectrumToRegister = (JsonObject)definition.DeepClone();
        spectrumToRegister["bindings"]!.AsArray()[3] = JsonNode.Parse("""
            {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"register","portId":"results"}}
            """)!;
        using (var resp = await client.PostAsJsonAsync(WorkflowUrl + "/validate", spectrumToRegister))
        {
            await AssertDiagnosticAsync(resp, "InvalidBindingPort", "binding", null);
        }

        // Type mismatch: binding colour.result -> hue.spectrum is rejected.
        var resultToSpectrum = (JsonObject)definition.DeepClone();
        resultToSpectrum["bindings"]!.AsArray()[1] = JsonNode.Parse("""
            {"from":{"nodeId":"colour","portId":"result"},"to":{"nodeId":"hue","portId":"spectrum"}}
            """)!;
        using (var resp = await client.PostAsJsonAsync(WorkflowUrl + "/validate", resultToSpectrum))
        {
            await AssertDiagnosticAsync(resp, "InvalidBindingPort", "binding", null);
        }
    }

    [Fact]
    public async Task V2WithReviewBeforeRegistrationPublishesWithDistinctManualRolesWhileV1RemainsValid()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        // 1. Publish V1 (without review)
        var v1Def = StandardDefinition();
        var v1Draft = await ReadDraftAsync(client);
        var v1Version = await SaveAsync(client, v1Draft["version"]!.GetValue<long>(), v1Def, new JsonObject());
        var v1 = await PublishAsync(client, v1Version);
        Assert.Equal(1, v1["revisionNumber"]!.GetValue<int>());
        Assert.Equal(["prepare", "scan", "colour", "register"],
            v1["plan"]!["steps"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()));

        // 2. Publish V2 (dual processing + manual.confirm role: review before register)
        var v2Def = DualProcessingWithReviewDefinition();
        var v2Version = await SaveAsync(client, v1Version, v2Def, new JsonObject());
        var v2 = await PublishAsync(client, v2Version);
        Assert.Equal(2, v2["revisionNumber"]!.GetValue<int>());
        var steps = v2["plan"]!["steps"]!.AsArray();
        Assert.Equal(["prepare", "scan", "colour", "hue", "review", "register"],
            steps.Select(s => s!["id"]!.GetValue<string>()));
        Assert.Equal("manual.confirm", steps[0]!["typeId"]!.GetValue<string>());
        Assert.Equal("preparation", steps[0]!["manualConfirmation"]!["role"]!.GetValue<string>());
        Assert.Equal("Prepare.", steps[0]!["manualConfirmation"]!["instruction"]!.GetValue<string>());
        Assert.Equal("manual.confirm", steps[4]!["typeId"]!.GetValue<string>());
        Assert.Equal("review", steps[4]!["manualConfirmation"]!["role"]!.GetValue<string>());
        Assert.Equal("Review colour and hue before registration.", steps[4]!["manualConfirmation"]!["instruction"]!.GetValue<string>());
    }

    private static async Task<JsonObject> PublishAsync(HttpClient client, long version)
    {
        using var published = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        return (await published.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task AssertDiagnosticAsync(HttpResponseMessage response, string code, string? locationProperty, string? locationId)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        var issue = Assert.Single(body["issues"]!.AsArray(), issue => issue!["code"]!.GetValue<string>() == code)!;
        if (locationProperty is not null)
        {
            var location = issue[locationProperty];
            Assert.NotNull(location);
            if (locationId is not null)
            {
                Assert.Equal(locationId, location.GetValue<string>());
            }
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

    private static JsonObject WineFormula() => JsonNode.Parse("""
        {
          "spectrumName":"Spectrum",
          "numericVariables":[{"name":"PathLength","type":"number","unit":"mm"}],
          "steps":[
            {"name":"A420","expression":" YVal(420) ","unit":"Abs","registerResult":false},
            {"name":"A520","expression":"YVal([Spectrum], 520)","unit":"Abs","registerResult":false},
            {"name":"A620","expression":"YVal(620)","unit":"Abs","registerResult":false},
            {"name":"Factor","expression":"10 / [PathLength]","unit":null,"registerResult":false},
            {"name":"ColourIntensity","expression":"0 + [A420]*[Factor] + [A520]*[Factor] + [A620]*[Factor]","unit":"Abs","registerResult":true},
            {"name":"Hue","expression":"[A420] / [A520]","unit":null,"registerResult":true}
          ]
        }
        """)!.AsObject();

    [Fact]
    public async Task InlineDraftRoundTripsUnfinishedStepsButRejectsRuntimeValues()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var factory = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = factory.CreateClient();
        var draft = await ReadDraftAsync(client);
        var definition = StandardDefinition();
        var formula = WineFormula();
        definition["nodes"]![2]!["config"] = formula;
        formula["steps"]![5]!["expression"] = "  [A420] / ";
        formula["numericVariables"]![0]!["unit"] = " mm ";
        formula["steps"]![0]!["unit"] = " Abs ";
        formula["steps"]![5]!["unit"] = "  ";
        var version = await SaveAsync(client, draft["version"]!.GetValue<long>(), definition, new());
        formula["numericVariables"]![0]!["unit"] = "mm";
        formula["steps"]![0]!["unit"] = "Abs";
        formula["steps"]![5]!["unit"] = null;
        Assert.True(JsonNode.DeepEquals(definition, (await ReadDraftAsync(client))["definition"]));

        formula["numericVariables"]![0]!["value"] = 2;
        using var rejected = await client.PutAsJsonAsync(DraftUrl, new { expectedVersion = version, definition, positions = new { } });
        await AssertDiagnosticAsync(rejected, "InvalidNodeParameters", "nodeId", "colour");
        Assert.Equal(version, (await ReadDraftAsync(client))["version"]!.GetValue<long>());
    }

    [Fact]
    public async Task PublicationFreezesWineEquationsAndRevalidatesAgainstTheDraftMethod()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var factory = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = factory.CreateClient();
        var draft = await ReadDraftAsync(client);
        var definition = StandardDefinition();
        var formula = WineFormula();
        definition["nodes"]![2]!["config"] = formula;
        using var valid = await client.PostAsJsonAsync(WorkflowUrl + "/validate", definition);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        var version = await SaveAsync(client, draft["version"]!.GetValue<long>(), definition, new());
        Assert.True(JsonNode.DeepEquals(definition, (await ReadDraftAsync(client))["definition"]));
        using var publish = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        var revision = (await publish.Content.ReadFromJsonAsync<JsonObject>())!;
        var plan = revision["plan"]!;
        var processing = plan["steps"]![2]!["processing"]!;
        var snapshot = processing["processingConfigSnapshot"]!;
        Assert.Equal(2, snapshot["formatVersion"]!.GetValue<int>());
        Assert.False(processing.AsObject().ContainsKey("pathlengthMm"));
        Assert.True(DateTimeOffset.TryParse(revision["publishedAtUtc"]!.GetValue<string>(), out _));
        Assert.Null(revision["publishedBy"]);
        Assert.Equal("workflow/chianti-colour-analysis/colour", snapshot["configId"]!.GetValue<string>());
        Assert.Equal(" YVal(420) ", snapshot["steps"]![0]!["expression"]!.GetValue<string>());
        Assert.Equal("10 / [PathLength]", snapshot["steps"]![3]!["expression"]!.GetValue<string>());
        Assert.Null(snapshot["steps"]![5]!["unit"]);
        Assert.Equal("PathLength", Assert.Single(plan["sampleFields"]!.AsArray())!["name"]!.GetValue<string>());
        Assert.Equal(new[] { 1, 2 }, snapshot["functions"]!.AsArray().Select(f => f!["arity"]!.GetValue<int>()));
        Assert.All(snapshot["functions"]!.AsArray(), f =>
        {
            Assert.Equal("YVal", f!["name"]!.GetValue<string>());
            Assert.False(string.IsNullOrEmpty(f["version"]!.GetValue<string>()));
        });

        formula["steps"]![0]!["expression"] = "YVal(780)";
        using var before = await client.PostAsJsonAsync(WorkflowUrl + "/validate", definition);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        definition["nodes"]![1]!["config"]!["methodRevisionId"] = PublishedMethodRevisionV2;
        using var after = await client.PostAsJsonAsync(WorkflowUrl + "/validate", definition);
        Assert.Equal(HttpStatusCode.BadRequest, after.StatusCode);
        var issue = Assert.Single((await after.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray())!;
        Assert.Equal("NotSampled", issue["code"]!.GetValue<string>());
        Assert.Equal("colour", issue["nodeId"]!.GetValue<string>());
        Assert.Equal(1, issue["stepNumber"]!.GetValue<int>());
        Assert.Equal("expression", issue["field"]!.GetValue<string>());
        Assert.Equal(5, issue["start"]!.GetValue<int>());
        Assert.Equal(3, issue["length"]!.GetValue<int>());
        var changedVersion = await SaveAsync(client, version, definition, new());
        using var rejected = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = changedVersion });
        await AssertDiagnosticAsync(rejected, "NotSampled", "nodeId", "colour");
        var reloaded = await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{revision["revisionId"]}");
        Assert.True(JsonNode.DeepEquals(revision, reloaded));
    }

    [Theory]
    [InlineData("same", false)]
    [InlineData("numeric name", true)]
    [InlineData("numeric unit", true)]
    [InlineData("output name", true)]
    [InlineData("order", true)]
    [InlineData("expression", true)]
    [InlineData("step unit", true)]
    [InlineData("registration", true)]
    [InlineData("source node", true)]
    public async Task FormulaRevisionIdentifiesPublishedContent(string change, bool different)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var factory = await WorkflowApiFixture.StartAsync(connectionString, publisher: "engineering-account");
        using var client = factory.CreateClient();
        var definition = StandardDefinition();
        var formula = WineFormula();
        if (change == "numeric name")
            formula["numericVariables"]!.AsArray().Add(new JsonObject { ["name"] = "UnusedField", ["type"] = "number" });
        definition["nodes"]![2]!["config"] = formula;
        var nodes = definition["nodes"]!.AsArray();
        var secondScan = nodes[1]!.DeepClone();
        secondScan["id"] = "scan-2";
        nodes.Insert(2, secondScan);
        definition["edges"]![1]!["target"] = "scan-2";
        definition["edges"]!.AsArray().Add(new JsonObject { ["id"] = "additional", ["source"] = "scan-2", ["target"] = "colour" });
        var draftVersion = (await ReadDraftAsync(client))["version"]!.GetValue<long>();
        var firstVersion = await SaveAsync(client, draftVersion, definition, new());
        var first = await PublishFormulaAsync(firstVersion);
        var steps = formula["steps"]!.AsArray();
        switch (change)
        {
            case "numeric name": formula["numericVariables"]![1]!["name"] = "RenamedField"; break;
            case "numeric unit": formula["numericVariables"]![0]!["unit"] = null; break;
            case "output name": steps[5]!["name"] = "Tint"; break;
            case "order":
                var step = steps[0];
                steps.RemoveAt(0);
                steps.Insert(1, step);
                break;
            case "expression": steps[3]!["expression"] = "20 / [PathLength]"; break;
            case "step unit": steps[5]!["unit"] = "ratio"; break;
            case "registration": steps[5]!["registerResult"] = false; break;
            case "source node": definition["bindings"]![0]!["from"]!["nodeId"] = "scan-2"; break;
        }
        var second = await PublishFormulaAsync(await SaveAsync(client, firstVersion, definition, new()));
        Assert.Equal(different, FormulaRevision(first) != FormulaRevision(second));
        Assert.Equal("engineering-account", second["publishedBy"]!.GetValue<string>());
        Assert.NotEqual(first["revisionId"]!.GetValue<Guid>(), second["revisionId"]!.GetValue<Guid>());
        Assert.True(JsonNode.DeepEquals(first, await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{first["revisionId"]}")));

        static string FormulaRevision(JsonObject revision) => revision["plan"]!["steps"]![3]!["processing"]!["formulaRevision"]!.GetValue<string>();

        async Task<JsonObject> PublishFormulaAsync(long expectedVersion)
        {
            using var response = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion, publishedBy = "untrusted-client" });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        }
    }

    [Fact]
    public async Task PublishedSampleFieldsRequireAnEarlierPreparationOnlyWhenDeclared()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var factory = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = factory.CreateClient();
        var definition = StandardDefinition();
        var formula = WineFormula();
        definition["nodes"]![2]!["config"] = formula;
        definition["nodes"]!.AsArray().RemoveAt(0);
        definition["edges"]!.AsArray().RemoveAt(0);
        var version = await SaveAsync(client, (await ReadDraftAsync(client))["version"]!.GetValue<long>(), definition, new());
        using var blocked = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = version });
        await AssertDiagnosticAsync(blocked, "SamplePreparationRequired", "nodeId", "colour");

        formula["numericVariables"]!.AsArray().Clear();
        formula["steps"]![3]!["expression"] = "10";
        version = await SaveAsync(client, version, definition, new());
        using var allowed = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        Assert.Empty((await allowed.Content.ReadFromJsonAsync<JsonObject>())!["plan"]!["sampleFields"]!.AsArray());
    }

    [Theory]
    [InlineData("ordinate", "UnitMismatch")]
    [InlineData("unknown variable", "UndefinedVariable")]
    [InlineData("no selected result", "ResultRequired")]
    public async Task PublicationRejectsInvalidEquationsInAStructurallyValidDraft(string change, string code)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var factory = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = factory.CreateClient();
        var definition = StandardDefinition();
        var formula = WineFormula();
        definition["nodes"]![2]!["config"] = formula;
        switch (change)
        {
            case "ordinate": definition["nodes"]![1]!["config"]!["methodRevisionId"] = TransmittanceMethodRevisionId; break;
            case "unknown variable": formula["steps"]![5]!["expression"] = "[Unknown]"; break;
            case "no selected result":
                foreach (var step in formula["steps"]!.AsArray()) step!["registerResult"] = false;
                break;
        }
        var version = await SaveAsync(client, (await ReadDraftAsync(client))["version"]!.GetValue<long>(), definition, new());
        using var rejected = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains((await rejected.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray(),
            issue => issue!["code"]!.GetValue<string>() == code && issue["nodeId"]!.GetValue<string>() == "colour");
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
    }

    private static readonly Guid TransmittanceMethodRevisionId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaa008");

    [Fact]
    public async Task SharedSampleFieldsMustAgreeOnNormalizedUnits()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var factory = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = factory.CreateClient();
        var definition = DualProcessingDefinition();
        var version = (await ReadDraftAsync(client))["version"]!.GetValue<long>();
        definition["nodes"]![2]!["config"] = WineFormula();
        var second = WineFormula();
        second["numericVariables"]![0]!["unit"] = "mm ";
        definition["nodes"]![3]!["config"] = second;
        using var valid = await client.PostAsJsonAsync(WorkflowUrl + "/validate", definition);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        version = await SaveAsync(client, version, definition, new());
        using var published = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var plan = (await published.Content.ReadFromJsonAsync<JsonObject>())!["plan"]!;
        Assert.Single(plan["sampleFields"]!.AsArray());
        Assert.All(new[] { 2, 3 }, index =>
            Assert.True(JsonNode.DeepEquals(plan["sampleFields"], plan["steps"]![index]!["processing"]!["processingConfigSnapshot"]!["sampleFields"])));
        second["numericVariables"]![0]!["unit"] = null;
        using var invalid = await client.PostAsJsonAsync(WorkflowUrl + "/validate", definition);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var issues = (await invalid.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray();
        Assert.Equal(["colour", "hue"], issues.Select(i => i!["nodeId"]!.GetValue<string>()).Order());
        Assert.All(issues, i =>
        {
            Assert.Equal("SampleFieldConflict", i!["code"]!.GetValue<string>());
            Assert.Equal("unit", i["field"]!.GetValue<string>());
            Assert.Equal(2, i["variableRow"]!.GetValue<int>());
        });
        version = await SaveAsync(client, version, definition, new());
        using var rejected = await client.PostAsJsonAsync(RevisionsUrl, new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.True(JsonNode.DeepEquals(issues, (await rejected.Content.ReadFromJsonAsync<JsonObject>())!["issues"]));
    }

    [Theory]
    [InlineData("MethodRevisionNotFound")]
    [InlineData("MissingInputBinding")]
    [InlineData("InvalidControlPath")]
    public async Task SpectrumDependencyFailurePreservesIndependentFormulaDiagnostics(string cause)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var factory = await WorkflowApiFixture.StartAsync(connectionString);
        using var client = factory.CreateClient();
        var definition = StandardDefinition();
        var formula = WineFormula();
        definition["nodes"]![2]!["config"] = formula;
        formula["steps"]![5]!["expression"] = "[Unknown]";
        switch (cause)
        {
            case "MethodRevisionNotFound":
                definition["nodes"]![1]!["config"]!["methodRevisionId"] = MissingMethodRevisionId;
                break;
            case "MissingInputBinding":
                definition["bindings"]!.AsArray().RemoveAt(0);
                break;
            case "InvalidControlPath":
                definition["edges"]!.AsArray().RemoveAt(1);
                break;
        }

        using var response = await client.PostAsJsonAsync(WorkflowUrl + "/validate", definition);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var issues = (await response.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray();
        var codes = issues.Select(i => i!["code"]!.GetValue<string>()).ToArray();
        Assert.Equal([cause, "UndefinedVariable"], codes);
    }

    private static JsonObject StandardDefinition() =>
        JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Chianti",
              "nodes": [
                {"id":"prepare","title":"Prep","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Prepare."}},
                {"id":"scan","title":"Scan","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{PublishedMethodRevisionV1}}}"}},
                {"id":"colour","title":"Colour intensity","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Number}}}},
                {"id":"register","title":"Register","typeId":"result.register","typeVersion":"1.0.0","config":{}}
              ],
              "edges": [
                {"id":"first","source":"prepare","target":"scan"},
                {"id":"second","source":"scan","target":"colour"},
                {"id":"third","source":"colour","target":"register"}
              ],
              "bindings": [
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"colour","portId":"spectrum"}},
                {"from":{"nodeId":"colour","portId":"result"},"to":{"nodeId":"register","portId":"results"}}
              ]
            }
            """)!.AsObject();

    private static JsonObject DualProcessingDefinition() =>
        JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Chianti Dual Analysis",
              "nodes": [
                {"id":"prepare","title":"Prep","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Prepare."}},
                {"id":"scan","title":"Scan","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{PublishedMethodRevisionV1}}}"}},
                {"id":"colour","title":"Colour intensity","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Number}}}},
                {"id":"hue","title":"Wine hue","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Number}}}},
                {"id":"register","title":"Register","typeId":"result.register","typeVersion":"1.0.0","config":{}}
              ],
              "edges": [
                {"id":"first","source":"prepare","target":"scan"},
                {"id":"second","source":"scan","target":"colour"},
                {"id":"third","source":"colour","target":"hue"},
                {"id":"fourth","source":"hue","target":"register"}
              ],
              "bindings": [
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"colour","portId":"spectrum"}},
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"hue","portId":"spectrum"}},
                {"from":{"nodeId":"colour","portId":"result"},"to":{"nodeId":"register","portId":"results"}},
                {"from":{"nodeId":"hue","portId":"result"},"to":{"nodeId":"register","portId":"results"}}
              ]
            }
            """)!.AsObject();

    private static JsonObject DualProcessingWithReviewDefinition() =>
        JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Chianti V2 With Review",
              "nodes": [
                {"id":"prepare","title":"Prep","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Prepare.","role":"preparation"}},
                {"id":"scan","title":"Scan","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{PublishedMethodRevisionV1}}}"}},
                {"id":"colour","title":"Colour intensity","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Number}}}},
                {"id":"hue","title":"Wine hue","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Number}}}},
                {"id":"review","title":"Review","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Review colour and hue before registration.","role":"review"}},
                {"id":"register","title":"Register","typeId":"result.register","typeVersion":"1.0.0","config":{}}
              ],
              "edges": [
                {"id":"first","source":"prepare","target":"scan"},
                {"id":"second","source":"scan","target":"colour"},
                {"id":"third","source":"colour","target":"hue"},
                {"id":"fourth","source":"hue","target":"review"},
                {"id":"fifth","source":"review","target":"register"}
              ],
              "bindings": [
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"colour","portId":"spectrum"}},
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"hue","portId":"spectrum"}},
                {"from":{"nodeId":"colour","portId":"result"},"to":{"nodeId":"register","portId":"results"}},
                {"from":{"nodeId":"hue","portId":"result"},"to":{"nodeId":"register","portId":"results"}}
              ]
            }
            """)!.AsObject();

    private sealed class StubWorkflowDependencyLookup : IWorkflowDependencyLookup
    {
        public Task<WorkflowMethodLookupResult> LookupMethodRevisionAsync(Guid methodRevisionId, CancellationToken ct = default)
        {
            if (methodRevisionId == PublishedMethodRevisionV1)
            {
                return Task.FromResult(new WorkflowMethodLookupResult(
                    WorkflowMethodLookupStatus.Published,
                    new WorkflowScan(PublishedMethodRevisionV1, SharedMethodId, "CHIANTI-VIS", "Chianti Visible", 1,
                        780, 380, 1, 7, "Absorbance", "A", 401)));
            }

            if (methodRevisionId == PublishedMethodRevisionV2)
            {
                return Task.FromResult(new WorkflowMethodLookupResult(
                    WorkflowMethodLookupStatus.Published,
                    new WorkflowScan(PublishedMethodRevisionV2, SharedMethodId, "CHIANTI-VIS", "Chianti Visible", 2,
                        770, 380, 1, 7, "Absorbance", "A", 391)));
            }

            if (methodRevisionId == TransmittanceMethodRevisionId)
            {
                return Task.FromResult(new WorkflowMethodLookupResult(
                    WorkflowMethodLookupStatus.Published,
                    new WorkflowScan(TransmittanceMethodRevisionId, SharedMethodId, "CHIANTI-VIS", "Chianti Visible", 3,
                        780, 380, 1, 7, "Transmittance", "%T", 401)));
            }

            if (methodRevisionId == DraftOnlyMethodId)
            {
                return Task.FromResult(new WorkflowMethodLookupResult(WorkflowMethodLookupStatus.DraftOnly,
                    DiagnosticMessage: "方法尚未发布。"));
            }

            if (methodRevisionId == UnavailableMethodRevisionId)
            {
                return Task.FromResult(new WorkflowMethodLookupResult(WorkflowMethodLookupStatus.Unavailable,
                    DiagnosticMessage: "方法目录暂不可用。"));
            }

            return Task.FromResult(new WorkflowMethodLookupResult(WorkflowMethodLookupStatus.NotFound,
                DiagnosticMessage: "未找到采集方法修订。"));
        }

        public Task<WorkflowProcessingConfigSummary?> LookupProcessingConfigAsync(string configId, CancellationToken ct = default) =>
            Task.FromResult<WorkflowProcessingConfigSummary?>(configId switch
            {
                "wine-colour-intensity/v1" => new("wine-colour-intensity/v1", "红酒色强 (v1)", "wine-colour-intensity/v1", "Abs", 10),
                "wine-hue/v1" => new("wine-hue/v1", "红酒色调 (v1)", "wine-hue/v1", "1", 10),
                _ => null,
            });
    }

    private sealed class WorkflowApiFixture : IAsyncDisposable
    {
        private readonly string _schema = "workflow_test_" + Guid.NewGuid().ToString("N");
        private readonly string _connectionString;
        private readonly WebApplication _app;

        private WorkflowApiFixture(string connectionString, string? publisher)
        {
            _connectionString = connectionString;
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _schema, Pooling = false };
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton<IWorkflowDependencyLookup, StubWorkflowDependencyLookup>();
            builder.Services.AddScientificProcessingModule();
            builder.Services.AddSingleton<IWorkflowFormulaValidator, FlowPilot.Server.Integration.WorkflowFormulaAdapter>();
            builder.Services.AddWorkflowPersistence(new WorkflowPersistenceOptions
            {
                ConnectionString = settings.ConnectionString,
            });
            _app = builder.Build();
            if (publisher is not null)
                _app.Use(async (context, next) =>
                {
                    context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, publisher)], "test"));
                    await next(context);
                });
            _app.MapWorkflowApi();
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public static async Task<WorkflowApiFixture> StartAsync(string connectionString, string? publisher = null)
        {
            var fixture = new WorkflowApiFixture(connectionString, publisher);
            try
            {
                var assembly = typeof(WorkflowEndpoints).Assembly;
                foreach (var file in new[] { "0003_workflow.sql" })
                {
                    var migration = Assert.Single(assembly.GetManifestResourceNames(),
                        name => name.EndsWith(".Persistence.Migrations." + file, StringComparison.Ordinal));
                    using var stream = assembly.GetManifestResourceStream(migration)!;
                    using var reader = new StreamReader(stream);
                    var sql = (await reader.ReadToEndAsync())
                        .Replace("SCHEMA workflow;", $"SCHEMA {fixture._schema};", StringComparison.Ordinal)
                        .Replace("workflow.", fixture._schema + ".", StringComparison.Ordinal);
                    await fixture.ExecuteAsync(sql);
                }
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
