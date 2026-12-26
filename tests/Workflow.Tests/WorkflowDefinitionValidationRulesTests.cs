using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace Workflow.Tests;

public sealed class WorkflowDefinitionValidationRulesTests
{
    private static readonly Guid PublishedMethodRevisionV1 = Guid.Parse("11111111-1111-1111-1111-111111111101");
    private static readonly Guid SharedMethodId = Guid.Parse("22222222-2222-2222-2222-222222222201");
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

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
    public void DraftRejectsNullCharactersInEveryValidatedField(string field, string issueCode)
    {
        var definition = StandardDefinitionJson();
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

        var model = definition.Deserialize<WorkflowDefinition>(WebJson)!;
        var issues = WorkflowDefinitionRules.CheckDraft(new SaveWorkflowDraft(1, model, new Dictionary<string, WorkflowPosition>()), out _);

        Assert.Contains(issues, issue => issue.Code == issueCode);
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
    [InlineData("legacyCatalog", "WorkflowLegacyProcessingUnsupported", "nodeId", "colour")]
    [InlineData("preparationAfterScan", "PreparationMustPrecedeScan", "nodeId", "prepare")]
    [InlineData("reviewAfterRegistration", "ReviewMustPrecedeRegistration", "nodeId", "review")]
    [InlineData("reviewBeforeScan", "ReviewMustFollowProcessing", "nodeId", "review")]
    [InlineData("reviewBeforeProcessing", "ReviewMustFollowProcessing", "nodeId", "review")]
    [InlineData("missingRegistration", "RegistrationRequired", null, null)]
    [InlineData("registrationNotLast", "RegistrationMustBeLast", "nodeId", "register")]
    [InlineData("multipleRegistrations", "MultipleRegistrationNodes", "nodeId", "register2")]
    public async Task ValidationIdentifiesInvalidNodeEdgeBindingOrderAndLegacyCatalog(
        string defect, string code, string? locationProperty, string? locationId)
    {
        var definition = StandardDefinitionJson();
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
            case "legacyCatalog":
                nodes[2]!["config"] = JsonNode.Parse("""{"configId":"wine-colour-intensity/v1","pathlengthMm":2}""");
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

        var model = definition.Deserialize<WorkflowDefinition>(WebJson)!;
        var (plan, issues) = await WorkflowDefinitionRules.CompileAsync(
            model, new StubDependencies(), new StubFormulaValidator());

        Assert.Null(plan);
        var issue = Assert.Single(issues, i => i.Code == code);
        switch (locationProperty)
        {
            case "nodeId":
                Assert.Equal(locationId, issue.NodeId);
                break;
            case "edgeId":
                Assert.Equal(locationId, issue.EdgeId);
                break;
            case "binding":
                Assert.NotNull(issue.Binding);
                break;
        }
    }

    private static JsonObject StandardDefinitionJson() =>
        JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Chianti",
              "nodes": [
                {"id":"prepare","title":"Prep","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"Prepare."}},
                {"id":"scan","title":"Scan","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{PublishedMethodRevisionV1}}}"}},
                {"id":"colour","title":"Colour intensity","typeId":"processing.scientific","typeVersion":"1.0.0","config":{"numericVariables":[],"steps":[{"name":"Reading","expression":"1","registerResult":true}]}},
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

    private sealed class StubDependencies : IWorkflowDependencyLookup
    {
        public Task<WorkflowMethodLookupResult> LookupMethodRevisionAsync(Guid methodRevisionId, CancellationToken ct = default) =>
            Task.FromResult(new WorkflowMethodLookupResult(
                WorkflowMethodLookupStatus.Published,
                new WorkflowScan(PublishedMethodRevisionV1, SharedMethodId, "CHIANTI-VIS", "Chianti Visible", 1,
                    780, 380, 1, 7, "Absorbance", "A", 401)));

        public Task<WorkflowProcessingConfigSummary?> LookupProcessingConfigAsync(string configId, CancellationToken ct = default) =>
            Task.FromResult<WorkflowProcessingConfigSummary?>(null);
    }

    private sealed class StubFormulaValidator : IWorkflowFormulaValidator
    {
        public WorkflowFormulaAnalysis Analyze(string nodeId, WorkflowFormula formula, WorkflowScan? scan) =>
            new([], scan?.ResultUnit ?? "A", "double", "proc", "1", "1", "1", []);

        public void RequireExecutable(WorkflowProcessingConfigSnapshot snapshot)
        {
        }
    }
}
