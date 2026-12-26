using Dapper;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Server;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Integration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
public sealed class WorkflowRunApiTests
{
    private const string WorkflowUrl = "/api/workflows/chianti";
    private const string RunsUrl = WorkflowUrl + "/runs";
    private const string SamplesUrl = "/api/samples";
    private static readonly Guid TestMethodRevisionId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaa001");
    private static readonly Guid TestMethodId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbb001");

    [PostgresRequiredFact]
    public async Task DefaultInlineDraftPublishesAndStartsWithItsFrozenSampleFields()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!);
        await using var app = await storage.StartServerAsync();
        using var client = app.GetTestClient();
        var draft = (await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft"))!;
        var definition = draft["definition"]!;
        definition["nodes"]![1]!["config"]!["methodRevisionId"] = TestMethodRevisionId;
        using var saved = await client.PutAsJsonAsync(WorkflowUrl + "/draft",
            new { expectedVersion = draft["version"]!.GetValue<long>(), definition, positions = draft["positions"] });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var revisionId = await PublishAsync(client, (await saved.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>());
        var sampleId = await CreateSampleAsync(client);
        var run = await StartRunAsync(client, sampleId, revisionId);
        Assert.Equal("WaitingForPreparation", run["status"]!.GetValue<string>());
        var field = Assert.Single(run["currentWait"]!["sampleRow"]!["fields"]!.AsArray());
        Assert.Equal("PathLength", field!["name"]!.GetValue<string>());
        Assert.Equal("mm", field["unit"]!.GetValue<string>());
    }

    [PostgresRequiredFact]
    public async Task FormulaTraceRejectsMissingOrMismatchedConfirmedSampleInputEvidence()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var fixture = ReadGoldenChianti();
        var boundary = new SimulatedScanBoundary { FrozenValues = fixture };
        await using var app = await storage.StartServerAsync(boundary, enableResults: true);
        using var client = app.GetTestClient();
        var revisionId = await PublishGoldenAsync(client);
        var sampleId = await CreateSampleAsync(client);
        var run = await StartRunAsync(client, sampleId, revisionId);
        var runId = run["runId"]!.GetValue<Guid>();
        var runUrl = $"{RunsUrl}/{runId}";
        var wait = run["currentWait"]!;
        var rowId = wait["sampleRow"]!["rowId"]!.GetValue<Guid>();
        using (var confirmResp = await client.PostAsJsonAsync($"{runUrl}/waits/{wait["waitId"]!.GetValue<Guid>()}/confirm", new
        {
            responseKey = Guid.NewGuid(),
            operatorName = "Operator Chen",
            instrumentId = "chianti-simulator",
            sampleInput = new { rowId, fields = new[] { new { name = "PathLength", unit = "mm", value = 1.0 } } },
        }))
        {
            confirmResp.EnsureSuccessStatusCode();
        }
        await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null);
        var completed = await WaitForStatusAsync(client, runUrl, "Completed", TimeSpan.FromSeconds(25));
        var calcId = completed["registration"]!["calculationIds"]![0]!.GetValue<Guid>();

        // Mismatched sample input field unit must return 409 WorkflowSampleInputEvidenceMissing.
        await storage.CorruptConfirmedSampleInputFieldAsync(runId);
        foreach (var path in new[] { $"{runUrl}/nodes/colour/formula-trace", $"{runUrl}/results/{calcId}/steps/5/formula-trace" })
        {
            using var response = await client.GetAsync(path);
            await AssertCompatibilityErrorAsync(response, HttpStatusCode.Conflict, "WorkflowSampleInputEvidenceMissing");
        }

        // Deleted confirmed sample input must return 409 WorkflowSampleInputEvidenceMissing.
        await storage.DeleteConfirmedSampleInputAsync(runId);
        foreach (var path in new[] { $"{runUrl}/nodes/colour/formula-trace", $"{runUrl}/results/{calcId}/steps/5/formula-trace" })
        {
            using var response = await client.GetAsync(path);
            await AssertCompatibilityErrorAsync(response, HttpStatusCode.Conflict, "WorkflowSampleInputEvidenceMissing");
        }
    }

    [PostgresRequiredFact]
    public async Task PublishedFormulaTraceContainsOnlyFrozenDeclarationsAndVersionEvidence()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!);
        await using var app = await storage.StartServerAsync();
        using var client = app.GetTestClient();
        var revisionId = await PublishGoldenAsync(client);
        var url = $"{WorkflowUrl}/revisions/{revisionId}/nodes/colour/formula-trace";
        var trace = (await client.GetFromJsonAsync<JsonObject>(url))!;
        AssertGoldenFormulaTrace(trace);

        await EditGoldenDraftAsync(client);
        Assert.True(JsonNode.DeepEquals(trace, await client.GetFromJsonAsync<JsonObject>(url)));
    }

    private static void AssertFormulaTraceKeys(JsonNode node, params string[] keys) =>
        Assert.Equal(keys.Order(StringComparer.Ordinal), node.AsObject().Select(pair => pair.Key).Order(StringComparer.Ordinal));

    private static void AssertGoldenFormulaTrace(JsonObject trace, params string[] executionKeys)
    {
        AssertFormulaTraceKeys(trace, ["nodeId", "spectrum", "sampleFields", "steps", "formulaRevision",
            "formatVersion", "numericPolicy", "frozenVersion", .. executionKeys]);
        Assert.Equal("colour", trace["nodeId"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            {"name":"Spectrum","type":"spectrum","unit":"Abs","sourceNodeId":"scan","sourcePortId":"spectrum"}
            """), trace["spectrum"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            [{"name":"PathLength","type":"number","unit":"mm","source":"sampleRow","fieldName":"PathLength"}]
            """), trace["sampleFields"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            [{"name":"A420","expression":"YVal(420)","unit":"Abs","registerResult":false},
             {"name":"A520","expression":"YVal([Spectrum], 520)","unit":"Abs","registerResult":false},
             {"name":"A620","expression":"YVal(620)","unit":"Abs","registerResult":false},
             {"name":"Factor","expression":"10 / [PathLength]","unit":null,"registerResult":false},
             {"name":"ColourIntensity","expression":"0 + [A420]*[Factor] + [A520]*[Factor] + [A620]*[Factor]","unit":"Abs","registerResult":true},
             {"name":"Hue","expression":"[A420] / [A520]","unit":null,"registerResult":true}]
            """), trace["steps"]));
        var version = trace["frozenVersion"]!;
        AssertFormulaTraceKeys(version, "processorId", "processorVersion", "parserVersion", "expressionSemanticsVersion", "functions");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""
            [{"name":"YVal","arity":1,"version":"1"},{"name":"YVal","arity":2,"version":"1"}]
            """), version["functions"]));
    }

    [PostgresRequiredFact]
    public async Task InlineNodesShareOneFormalSpectrumAndPublishOnlyTheirSelectedSteps()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var boundary = new SimulatedScanBoundary();
        await using var app = await storage.StartServerAsync(boundary, enableResults: true);
        using var client = app.GetTestClient();
        var revisionId = await PublishDualProcessingAsync(client, inline: true);
        var started = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
        var url = $"{RunsUrl}/{started["runId"]!.GetValue<Guid>()}";
        var waitId = started["preparation"]!["waitId"]!.GetValue<Guid>();
        using var confirmed = await client.PostAsJsonAsync($"{url}/waits/{waitId}/confirm", new
        {
            responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = "chianti-simulator",
        });
        confirmed.EnsureSuccessStatusCode();
        await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null);
        await WaitForStatusAsync(client, url, "Completed");
        var record = (await client.GetFromJsonAsync<JsonObject>(url + "/results"))!;
        var artifactId = Assert.Single(record["acquisitions"]!.AsArray())!["artifactId"]!.GetValue<Guid>();
        var results = record["results"]!.AsArray();
        Assert.Collection(results, item => Check(item!, "colour", 3, "Diff"), item => Check(item!, "hue", 1, "Point"));
        Assert.Equal(0.34 - 1, results[0]!["result"]!["value"]!.GetValue<double>());
        Assert.Null(results[0]!["result"]!["unit"]);
        Assert.NotEqual(results[0]!["calculationId"]!.GetValue<Guid>(), results[1]!["calculationId"]!.GetValue<Guid>());
        Assert.Single(boundary.Requests);

        foreach (var (environment, remote) in new[] { ("Development", IPAddress.Parse("192.0.2.10")), ("Production", IPAddress.Loopback) })
        {
            await using var reviewer = await storage.StartServerAsync(SavedSpectrumFixture(), enableResults: true,
                remoteAddress: remote, environmentName: environment);
            using var reader = reviewer.GetTestClient();
            foreach (var (index, node, step, name) in new[] { (0, "colour", 3, "Diff"), (1, "hue", 1, "Point") })
            {
                var calculationId = results[index]!["calculationId"]!.GetValue<Guid>();
                var runTrace = await reader.GetFromJsonAsync<JsonObject>($"{url}/nodes/{node}/formula-trace");
                var resultTrace = (await reader.GetFromJsonAsync<JsonObject>(
                    $"{url}/results/{calculationId}/steps/{step}/formula-trace"))!;
                Assert.True(JsonNode.DeepEquals(runTrace, resultTrace));
                AssertFormulaTraceKeys(resultTrace, "nodeId", "spectrum", "sampleFields", "steps", "formulaRevision",
                    "formatVersion", "numericPolicy", "frozenVersion", "status", "actualInputs", "executedVersions");
                Assert.Equal(node, resultTrace["nodeId"]!.GetValue<string>());
                Assert.Equal(name, resultTrace["steps"]![step - 1]!["name"]!.GetValue<string>());
                Assert.Empty(resultTrace["actualInputs"]!.AsArray());
                var revisionTrace = await reader.GetFromJsonAsync<JsonObject>(
                    $"{WorkflowUrl}/revisions/{revisionId}/nodes/{node}/formula-trace");
                Assert.True(JsonNode.DeepEquals(revisionTrace!["steps"], resultTrace["steps"]));
                using var artifact = await reader.GetAsync($"/api/scientific-calculations/{calculationId}/artifact");
                Assert.Equal(HttpStatusCode.Forbidden, artifact.StatusCode);
            }
            using var fullResults = await reader.GetAsync(url + "/results");
            using var fullResult = await reader.GetAsync(url + "/result");
            var id = results[0]!["calculationId"]!.GetValue<Guid>();
            using var configList = await reader.GetAsync("/api/scientific-calculations/configs");
            using var calculation = await reader.GetAsync($"/api/scientific-calculations/{id}");
            using var submit = await reader.PostAsJsonAsync("/api/scientific-calculations",
                new IndependentCalculationRequest(Guid.NewGuid(), artifactId, "wine-hue/v1", 1));
            Assert.All(new[] { fullResults, fullResult, configList, calculation, submit },
                response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        }

        var damagedId = results[0]!["calculationId"]!.GetValue<Guid>();
        await storage.SwapCalculationFunctionsAsync(damagedId);
        using (var swapped = await client.GetAsync($"{url}/nodes/colour/formula-trace"))
            await AssertCompatibilityErrorAsync(swapped, HttpStatusCode.Conflict, "WorkflowFormulaTraceEvidenceUnavailable");
        await storage.RemoveCalculationProvenanceAsync(damagedId);
        foreach (var path in new[] { $"{url}/nodes/colour/formula-trace", $"{url}/results/{damagedId}/steps/3/formula-trace" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var error = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("WorkflowFormulaTraceEvidenceUnavailable", error["code"]!.GetValue<string>());
        }

        void Check(JsonNode item, string node, int step, string name)
        {
            Assert.Equal(artifactId, item["input"]!["artifactId"]!.GetValue<Guid>());
            Assert.Equal(node, item["calculationNodeId"]!.GetValue<string>());
            Assert.Equal(step, item["stepNumber"]!.GetValue<int>());
            Assert.Equal(name, item["variableName"]!.GetValue<string>());
            Assert.Null(item["input"]!["sampleInput"]);
        }
    }

    [PostgresRequiredTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FrozenGoldenFormulaUsesEachConfirmedInputAndRegistersTheOriginalOutputsAfterRestart(bool afterPublication)
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var fixture = ReadGoldenChianti();
        var one = new SimulatedScanBoundary { FrozenValues = fixture };
        var two = new SimulatedScanBoundary { FrozenValues = fixture };
        Guid revisionId;
        Guid sampleId;
        WorkflowPreparationReceipt oneReceipt;
        string oneUrl;
        await using (var app = await storage.StartServerAsync(one, enableResults: true))
        {
            using var client = app.GetTestClient();
            revisionId = await PublishGoldenAsync(client);
            sampleId = await CreateSampleAsync(client);
            (oneUrl, oneReceipt) = await ConfirmAsync(client, sampleId, revisionId, 1);
            var trace = await ReadRunTrace(client, oneUrl);
            AssertGoldenFormulaTrace(trace, "status");
            Assert.Equal("Pending", trace["status"]!.GetValue<string>());
        }

        CalculationExecution oneCalculation;
        var equivalents = new Dictionary<(string ConfigId, int Path), long>();
        await using (var app = await storage.StartServerAsync(one, enableResults: true))
        {
            using var client = app.GetTestClient();
            var spectra = app.Services.GetRequiredService<IManagedSpectrumStorage>();
            await one.PublishSpectrumAsync(spectra, null);
            var completed = await AwaitGoldenStatusAsync(client, oneUrl, "Completed");
            oneCalculation = await VerifyEvidenceAsync(client, completed, oneReceipt, 1);
            var artifactId = oneCalculation.Input.ArtifactId;
            foreach (var config in new[] { "wine-colour-intensity/v1", "wine-hue/v1" })
                foreach (var path in new[] { 1, 2 })
                {
                    var independent = await SubmitCalculationAsync(client, new(Guid.NewGuid(), artifactId, config, path));
                    equivalents[(config, path)] = Bits(independent.Result!.Value);
                }
        }

        var interruption = new InterruptedPublication(afterPublication);
        WorkflowPreparationReceipt twoReceipt;
        string twoUrl;
        Guid acceptedId;
        await using (var app = await storage.StartServerAsync(two, enableResults: true, enableRecovery: false,
            wrapArtifacts: interruption.Wrap))
        {
            using var client = app.GetTestClient();
            (twoUrl, twoReceipt) = await ConfirmAsync(client, sampleId, revisionId, 2);
            await two.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null);
            acceptedId = await interruption.Interrupted.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var accepted = await client.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{acceptedId}");
            Assert.Equal("Accepted", accepted!.Status);
            Assert.Equal(twoReceipt.SampleInput!.InputRevisionId, accepted.Input.SampleInput!.InputRevisionId);
            var trace = await ReadRunTrace(client, twoUrl);
            AssertGoldenFormulaTrace(trace, "status", "actualInputs");
            AssertActualPath(trace, 2);
        }

        if (!afterPublication)
        {
            await using var app = await storage.StartServerAsync(two, enableResults: true, executorUnavailable: true);
            using var client = app.GetTestClient();
            var blocked = await AwaitGoldenStatusAsync(client, twoUrl, "CalculationNeedsAttention");
            Assert.Equal("FrozenVersionUnavailable", blocked["result"]!["failureCode"]!.GetValue<string>());
            Assert.Equal(acceptedId, blocked["result"]!["calculationId"]!.GetValue<Guid>());
        }

        await using (var app = await storage.StartServerAsync(two, enableResults: true,
            spectrumUnavailable: afterPublication, executorUnavailable: afterPublication))
        {
            using var client = app.GetTestClient();
            var completed = await AwaitGoldenStatusAsync(client, twoUrl, "Completed");
            var twoCalculation = await VerifyEvidenceAsync(client, completed, twoReceipt, 2);
            Assert.Equal(acceptedId, twoCalculation.CalculationId);
            Assert.NotEqual(oneCalculation.Input.SampleInput!.RowId, twoCalculation.Input.SampleInput!.RowId);
            Assert.NotEqual(oneCalculation.Input.SampleInput.InputRevisionId, twoCalculation.Input.SampleInput.InputRevisionId);
            Assert.Equal(oneCalculation.Config.FormulaRevision, twoCalculation.Config.FormulaRevision);
            foreach (var (calculation, path) in new[] { (oneCalculation, 1), (twoCalculation, 2) })
            {
                var outputs = calculation.Result!.Outputs!;
                Assert.Equal(equivalents[("wine-colour-intensity/v1", path)], Bits(outputs[0].Value));
                Assert.Equal(equivalents[("wine-hue/v1", path)], Bits(outputs[1].Value));
            }
            Assert.Equal(Bits(oneCalculation.Result!.Outputs![0].Value / 2), Bits(twoCalculation.Result!.Outputs![0].Value));
            Assert.Equal(Bits(oneCalculation.Result.Outputs[1].Value), Bits(twoCalculation.Result.Outputs[1].Value));

            var results = (await client.GetFromJsonAsync<JsonObject>(twoUrl + "/results"))!["results"]!.AsArray();
            Assert.Collection(results, row => CheckRegistration(row!, 5, "ColourIntensity", "Abs"),
                row => CheckRegistration(row!, 6, "Hue", null));
            Assert.Equal(2, completed["registration"]!["steps"]!.AsArray().Count);
            Assert.Single(completed["registration"]!["calculationIds"]!.AsArray());
            await EditGoldenDraftAsync(client);
            foreach (var step in new[] { 5, 6 })
            {
                var resultTrace = (await client.GetFromJsonAsync<JsonObject>(
                    $"{twoUrl}/results/{acceptedId}/steps/{step}/formula-trace"))!;
                AssertGoldenFormulaTrace(resultTrace, "status", "actualInputs", "executedVersions");
                AssertActualPath(resultTrace, 2);
                Assert.Equal("Completed", resultTrace["status"]!.GetValue<string>());
                Assert.True(JsonNode.DeepEquals(await ReadRunTrace(client, twoUrl), resultTrace));
            }
            using var intermediate = await client.GetAsync($"{twoUrl}/results/{acceptedId}/steps/1/formula-trace");
            using var otherRun = await client.GetAsync($"{oneUrl}/results/{acceptedId}/steps/5/formula-trace");
            Assert.Equal(HttpStatusCode.NotFound, intermediate.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, otherRun.StatusCode);
            foreach (var (url, path) in new[] { (oneUrl, 1), (twoUrl, 2) })
            {
                var trace = await ReadRunTrace(client, url);
                AssertGoldenFormulaTrace(trace, "status", "actualInputs", "executedVersions");
                AssertActualPath(trace, path);
                Assert.Equal("Completed", trace["status"]!.GetValue<string>());
                var versions = trace["executedVersions"]!.AsArray();
                Assert.Equal(6, versions.Count);
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""[{"name":"YVal","arity":2,"version":"1"}]"""),
                    versions[1]!["functions"]));
                Assert.Empty(versions[4]!["functions"]!.AsArray());
                Assert.All(versions, version => AssertFormulaTraceKeys(version!, "processorId", "processorVersion",
                    "parserVersion", "expressionSemanticsVersion", "functions"));
            }
            if (afterPublication)
            {
                Assert.Equal(interruption.Receipt, twoCalculation.ResultManifest);
                Assert.Equal(interruption.AttemptId, twoCalculation.Provenance!.AttemptId);
            }

            var calculations = app.Services.GetRequiredService<IScientificCalculations>();
            var replay = await calculations.AcceptWorkflowFormulaAsync(twoCalculation.Input.ArtifactId,
                twoCalculation.Workflow!, twoCalculation.Config, twoCalculation.Input.SampleInput);
            Assert.Equal(twoCalculation.ResultManifest, replay.ResultManifest);
            await Assert.ThrowsAsync<CalculationRequestConflictException>(() =>
                calculations.AcceptWorkflowFormulaAsync(twoCalculation.Input.ArtifactId, twoCalculation.Workflow!,
                    twoCalculation.Config, twoCalculation.Input.SampleInput with { Fields = [new("PathLength", "mm", 1)] }));

            void CheckRegistration(JsonNode item, int step, string name, string? unit)
            {
                Assert.Equal(twoCalculation.Workflow!.CalculationNodeId, item["calculationNodeId"]!.GetValue<string>());
                Assert.Equal(acceptedId, item["calculationId"]!.GetValue<Guid>());
                Assert.Equal(step, item["stepNumber"]!.GetValue<int>());
                Assert.Equal(name, item["variableName"]!.GetValue<string>());
                Assert.Equal(unit, item["result"]!["unit"]?.GetValue<string>());
                Assert.Empty(item["result"]!["scalarValues"]!.AsObject());
            }
        }
        Assert.Single(one.Requests);
        Assert.Single(two.Requests);

        static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

        static async Task<JsonObject> ReadRunTrace(HttpClient client, string url) =>
            (await client.GetFromJsonAsync<JsonObject>(url + "/nodes/colour/formula-trace"))!;

        static void AssertActualPath(JsonObject trace, double path)
        {
            var input = Assert.Single(trace["actualInputs"]!.AsArray())!;
            AssertFormulaTraceKeys(input, "name", "unit", "value");
            Assert.Equal("PathLength", input["name"]!.GetValue<string>());
            Assert.Equal("mm", input["unit"]!.GetValue<string>());
            Assert.Equal(path, input["value"]!.GetValue<double>());
        }

        static async Task<JsonObject> AwaitGoldenStatusAsync(HttpClient client, string url, string expected)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            JsonObject state;
            do
            {
                state = (await client.GetFromJsonAsync<JsonObject>(url))!;
                if (state["status"]?.GetValue<string>() == expected) return state;
                await Task.Delay(250);
            }
            while (elapsed.Elapsed < TimeSpan.FromSeconds(25));
            throw new InvalidOperationException($"Expected {expected}; last state was {state["status"]} " +
                $"(scan: {state["scan"]?["failureCode"]}; calculation: {state["result"]?["failureCode"]}).");
        }

        static async Task<(string Url, WorkflowPreparationReceipt Receipt)> ConfirmAsync(
            HttpClient client, Guid sampleId, Guid revisionId, double path)
        {
            var run = await StartRunAsync(client, sampleId, revisionId);
            var url = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
            var wait = run["currentWait"]!;
            var rowId = wait["sampleRow"]!["rowId"]!.GetValue<Guid>();
            using var response = await client.PostAsJsonAsync($"{url}/waits/{wait["waitId"]!.GetValue<Guid>()}/confirm", new
            {
                responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = "chianti-simulator",
                sampleInput = new { rowId, fields = new[] { new { name = "PathLength", unit = "mm", value = path } } },
            });
            response.EnsureSuccessStatusCode();
            var confirmed = (await client.GetFromJsonAsync<JsonObject>(url))!;
            var receipt = confirmed["preparation"]!["receipt"]!.Deserialize<WorkflowPreparationReceipt>(JsonSerializerOptions.Web)!;
            return (url, receipt);
        }

        static async Task<CalculationExecution> VerifyEvidenceAsync(
            HttpClient client, JsonObject completed, WorkflowPreparationReceipt receipt, double path)
        {
            var id = completed["result"]!["calculationId"]!.GetValue<Guid>();
            var calculation = (await client.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{id}"))!;
            var actual = calculation.Input.SampleInput!;
            Assert.Equal(receipt.RunId, actual.AnalysisScopeId);
            Assert.Equal(receipt.SampleInput!.RowId, actual.RowId);
            Assert.Equal(receipt.SampleInput.InputRevisionId, actual.InputRevisionId);
            Assert.Equal(new CalculationSampleValue("PathLength", "mm", path), Assert.Single(actual.Fields));
            Assert.Equal(calculation.CalculationId, calculation.Provenance!.CalculationId);
            Assert.Equal(new FunctionVersion("YVal", 1, "1"), Assert.Single(calculation.Provenance.Steps[0].Functions));
            Assert.Equal(new FunctionVersion("YVal", 2, "1"), Assert.Single(calculation.Provenance.Steps[1].Functions));
            Assert.Empty(calculation.Provenance.Steps[4].Functions);
            return calculation;
        }
    }

    private static double[] ReadGoldenChianti()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FlowPilot.sln")))
            root = root.Parent;
        var fixture = Path.Combine(root!.FullName, "tests", "fixtures", "wine-analysis", "samples", "chianti-1.csv");
        return File.ReadLines(fixture).Skip(1).Select(line => double.Parse(line.Split(',')[1], CultureInfo.InvariantCulture)).ToArray();
    }

    [PostgresRequiredTheory]
    [InlineData(false, "rowId")]
    [InlineData(false, "value")]
    [InlineData(true, "inputRevisionId")]
    [InlineData(true, "unit")]
    public async Task WorkflowRejectsCalculationInputThatDisagreesWithTheConfirmedReceipt(bool atRegistration, string field)
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var boundary = new SimulatedScanBoundary { FrozenValues = ReadGoldenChianti() };
        var interruption = new InterruptedPublication(afterPublication: false);
        string runUrl;
        Guid calculationId;
        Guid? reviewWaitId = null;
        Func<ICalculationArtifactStore, ICalculationArtifactStore>? wrap = atRegistration ? null : interruption.Wrap;
        await using (var app = await storage.StartServerAsync(boundary, enableResults: true, enableRecovery: false, wrapArtifacts: wrap))
        {
            using var client = app.GetTestClient();
            var revision = await PublishGoldenAsync(client, review: atRegistration);
            var run = await StartRunAsync(client, await CreateSampleAsync(client), revision);
            runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
            var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
            var rowId = run["currentWait"]!["sampleRow"]!["rowId"]!.GetValue<Guid>();
            using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
            {
                responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = "chianti-simulator",
                sampleInput = new { rowId, fields = new[] { new { name = "PathLength", unit = "mm", value = 2 } } },
            });
            confirmed.EnsureSuccessStatusCode();
            await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null);
            if (atRegistration)
            {
                var waiting = await WaitForStatusAsync(client, runUrl, "WaitingForReview");
                calculationId = waiting["calculations"]![0]!["calculationId"]!.GetValue<Guid>();
                reviewWaitId = waiting["currentWait"]!["waitId"]!.GetValue<Guid>();
            }
            else
                calculationId = await interruption.Interrupted.Task.WaitAsync(TimeSpan.FromSeconds(8));
        }

        await storage.CorruptCalculationSampleInputAsync(calculationId, atRegistration, field);
        await using var restarted = await storage.StartServerAsync(boundary, enableResults: true);
        using var reader = restarted.GetTestClient();
        if (reviewWaitId is { } review)
            await ConfirmReviewAsync(reader, $"{runUrl}/waits/{review}/confirm", Guid.NewGuid(), "Reviewer Wang");

        var blocked = await WaitForStatusAsync(reader, runUrl, "CalculationNeedsAttention");
        Assert.Equal(atRegistration ? "CalculationRegistrationInputMismatch" : "CalculationRequestConflict",
            blocked["result"]!["failureCode"]!.GetValue<string>());
        using var registration = await reader.GetAsync(runUrl + "/results");
        Assert.Equal(HttpStatusCode.NotFound, registration.StatusCode);
        var execution = await reader.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{calculationId}");
        Assert.Equal(atRegistration ? "Completed" : "Accepted", execution!.Status);
        Assert.Single(boundary.Requests);
    }

    private static async Task<Guid> PublishGoldenAsync(HttpClient client, bool review = false)
    {
        var draft = (await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft"))!;
        var definition = draft["definition"]!;
        definition["nodes"]![1]!["config"]!["methodRevisionId"] = TestMethodRevisionId;
        definition["nodes"]![2]!["config"] = JsonNode.Parse("""
            {"numericVariables":[{"name":"PathLength","type":"number","unit":"mm"}],"steps":[
             {"name":"A420","expression":"YVal(420)","unit":"Abs","registerResult":false},
             {"name":"A520","expression":"YVal([Spectrum], 520)","unit":"Abs","registerResult":false},
             {"name":"A620","expression":"YVal(620)","unit":"Abs","registerResult":false},
             {"name":"Factor","expression":"10 / [PathLength]","registerResult":false},
             {"name":"ColourIntensity","expression":"0 + [A420]*[Factor] + [A520]*[Factor] + [A620]*[Factor]","unit":"Abs","registerResult":true},
             {"name":"Hue","expression":"[A420] / [A520]","registerResult":true}]}
            """);
        if (review)
        {
            definition["nodes"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"review","title":"Review","typeId":"manual.confirm","typeVersion":"1.0.0",
                 "config":{"instruction":"Review.","role":"review"}}
                """));
            definition["edges"]![2]!["target"] = "review";
            definition["edges"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"review-register","source":"review","target":"register"}
                """));
        }
        using var saved = await client.PutAsJsonAsync(WorkflowUrl + "/draft",
            new { expectedVersion = draft["version"]!.GetValue<long>(), definition, positions = draft["positions"] });
        saved.EnsureSuccessStatusCode();
        return await PublishAsync(client, (await saved.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>());
    }

    private static async Task EditGoldenDraftAsync(HttpClient client)
    {
        var draft = (await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft"))!;
        var definition = draft["definition"]!;
        definition["nodes"]![2]!["config"]!["steps"]![0]!["expression"] = "YVal(430)";
        using var saved = await client.PutAsJsonAsync(WorkflowUrl + "/draft",
            new { expectedVersion = draft["version"]!.GetValue<long>(), definition, positions = draft["positions"] });
        saved.EnsureSuccessStatusCode();
    }

    [PostgresRequiredFact]
    public async Task PreparationFreezesOnlyThisRunsExactSampleFieldsAndReplaysAfterRestart()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!);
        Guid runId;
        Guid otherRunId;
        Guid waitId;
        Guid rowId;
        var responseKey = Guid.NewGuid();
        JsonObject receipt;
        await using (var app = await storage.StartServerAsync())
        {
            using var client = app.GetTestClient();
            var sampleId = await CreateSampleAsync(client);
            var revisionId = await PublishStandardAsync(client);
            await storage.SeedSampleFieldsAsync(revisionId);
            var run = await StartRunAsync(client, sampleId, revisionId);
            var other = await StartRunAsync(client, sampleId, revisionId);
            runId = run["runId"]!.GetValue<Guid>();
            otherRunId = other["runId"]!.GetValue<Guid>();
            waitId = run["currentWait"]!["waitId"]!.GetValue<Guid>();
            var sampleRow = run["currentWait"]!["sampleRow"]!;
            var otherWait = other["currentWait"]!;
            rowId = sampleRow["rowId"]!.GetValue<Guid>();
            var otherRowId = otherWait["sampleRow"]!["rowId"]!.GetValue<Guid>();
            Assert.NotEqual(rowId, otherRowId);
            Assert.Equal(runId, sampleRow["analysisScopeId"]!.GetValue<Guid>());
            Assert.Null(sampleRow["fields"]![1]!["unit"]);
            var path = $"{RunsUrl}/{runId}/waits/{waitId}/confirm";
            using var noInput = await client.PostAsJsonAsync(path, new { responseKey, operatorName = "Operator Chen" });
            Assert.Equal(HttpStatusCode.BadRequest, noInput.StatusCode);
            using var wrongWait = await Submit(client, $"{RunsUrl}/{otherRunId}/waits/{waitId}/confirm", otherRowId, responseKey, 1);
            Assert.Equal(HttpStatusCode.Conflict, wrongWait.StatusCode);
            foreach (var fields in new[]
            {
                """[]""",
                """[{"name":"pathLength","unit":"mm","value":1},{"name":"Factor","value":1}]""",
                """[{"name":"PathLength","unit":"cm","value":1},{"name":"Factor","value":1}]""",
                """[{"name":"PathLength","unit":"mm","value":1},{"name":"Factor","unit":"","value":1}]""",
                """[{"name":"PathLength","unit":"mm","value":1},{"name":"Factor","value":0}]""",
                """[{"name":"PathLength","unit":"mm","value":1},{"name":"Factor","value":1e999}]""",
                """[{"name":"PathLength","unit":"mm","value":"1"},{"name":"Factor","value":1}]""",
                """[{"name":"PathLength","unit":"mm","value":1},{"name":"PathLength","unit":"mm","value":1}]""",
                """[{"name":"PathLength","unit":"mm","value":1},{"name":"Factor","value":1},{"name":"Extra","value":1}]""",
            })
            {
                using var invalid = await client.PostAsJsonAsync(path, new
                {
                    responseKey, operatorName = "Operator Chen",
                    sampleInput = new { rowId, fields = JsonNode.Parse(fields) },
                });
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }
            using var wrongRow = await Submit(client, path, otherRowId, responseKey, 1);
            Assert.Equal(HttpStatusCode.Conflict, wrongRow.StatusCode);
            var pending = (await client.GetFromJsonAsync<JsonObject>($"{RunsUrl}/{runId}"))!;
            Assert.Equal("WaitingForPreparation", pending["status"]!.GetValue<string>());
            Assert.Null(pending["scan"]);

            var submissions = await Task.WhenAll(Submit(client, path, rowId, responseKey, 1),
                Submit(client, path, rowId, responseKey, 1));
            using var first = submissions[0];
            using var duplicate = submissions[1];
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
            receipt = (await first.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(JsonNode.DeepEquals(receipt, await duplicate.Content.ReadFromJsonAsync<JsonObject>()));

            var otherPath = $"{RunsUrl}/{otherRunId}/waits/{otherWait["waitId"]!.GetValue<Guid>()}/confirm";
            using var crossRunKey = await Submit(client, otherPath, otherRowId, responseKey, 2);
            Assert.Equal(HttpStatusCode.Conflict, crossRunKey.StatusCode);
            using var otherSubmission = await Submit(client, otherPath, otherRowId, Guid.NewGuid(), 2);
            Assert.Equal(HttpStatusCode.OK, otherSubmission.StatusCode);
        }

        await using var restarted = await storage.StartServerAsync();
        using var reopened = restarted.GetTestClient();
        var originalPath = $"{RunsUrl}/{runId}/waits/{waitId}/confirm";
        using var replay = await Submit(reopened, originalPath, rowId, responseKey, 1);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(receipt, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        using var changed = await Submit(reopened, originalPath, rowId, responseKey, 2);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        using var expired = await Submit(reopened, originalPath, rowId, Guid.NewGuid(), 1);
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        foreach (var (id, value) in new[] { (runId, 1), (otherRunId, 2) })
        {
            var persisted = (await reopened.GetFromJsonAsync<JsonObject>($"{RunsUrl}/{id}"))!;
            Assert.Equal("PendingScan", persisted["status"]!.GetValue<string>());
            Assert.Null(persisted["scan"]);
            var input = persisted["waits"]![0]!["receipt"]!["sampleInput"]!;
            Assert.Equal(value, input["fields"]![0]!["value"]!.GetValue<int>());
            Assert.Equal("mm", input["fields"]![0]!["unit"]!.GetValue<string>());
            Assert.Null(input["fields"]![1]!["unit"]);
            if (id == runId) Assert.True(JsonNode.DeepEquals(receipt["sampleInput"], input));
        }

        static Task<HttpResponseMessage> Submit(HttpClient client, string path, Guid rowId, Guid responseKey, double value) =>
            client.PostAsJsonAsync(path, new
            {
                responseKey, operatorName = "Operator Chen",
                sampleInput = new
                {
                    rowId,
                    fields = new[] { new { name = "Factor", unit = (string?)null, value = 2d },
                        new { name = "PathLength", unit = (string?)"mm", value } },
                },
            });
    }

    [PostgresRequiredFact]
    public async Task LegacyStoredPlanAndSingleExpressionDraftAreRejectedWithoutRewritingHistory()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!);
        await using var app = await storage.StartServerAsync();
        using var client = app.GetTestClient();
        var sampleId = await CreateSampleAsync(client);
        var revisionId = await PublishStandardAsync(client);
        var run = await StartRunAsync(client, sampleId, revisionId);
        var runId = run["runId"]!.GetValue<Guid>();
        await storage.SeedLegacyCatalogSnapshotAsync();
        using var readableLegacy = await client.GetAsync($"{WorkflowUrl}/revisions/{revisionId}");
        Assert.Equal(HttpStatusCode.OK, readableLegacy.StatusCode);
        using var legacyStart = await client.PostAsJsonAsync(RunsUrl, new { sampleId, revisionId });
        await AssertCompatibilityErrorAsync(legacyStart, HttpStatusCode.Conflict, "WorkflowLegacyProcessingUnsupported");
        await storage.SeedLegacyPlanAsync();

        using var revision = await client.GetAsync($"{WorkflowUrl}/revisions/{revisionId}");
        await AssertCompatibilityErrorAsync(revision, HttpStatusCode.UnprocessableEntity, "UnsupportedWorkflowFormat");
        using var execution = await client.GetAsync($"{RunsUrl}/{runId}");
        await AssertCompatibilityErrorAsync(execution, HttpStatusCode.Conflict, "UnsupportedWorkflowFormat");
        using var admission = await client.PostAsJsonAsync(RunsUrl, new { sampleId, revisionId });
        await AssertCompatibilityErrorAsync(admission, HttpStatusCode.Conflict, "UnsupportedWorkflowFormat");
        var runs = app.Services.GetRequiredService<IWorkflowRuns>();
        var recovery = await Assert.ThrowsAsync<WorkflowCompatibilityException>(() => runs.GetPendingResultWorkAsync(runId));
        Assert.Equal("UnsupportedWorkflowFormat", recovery.Code);
        Assert.Equal("UnsupportedWorkflowFormat", (await Assert.ThrowsAsync<WorkflowCompatibilityException>(
            storage.VerifyWorkflowStorageAsync)).Code);

        await storage.SeedLegacyDraftAsync();
        using var draft = await client.GetAsync(WorkflowUrl + "/draft");
        await AssertCompatibilityErrorAsync(draft, HttpStatusCode.UnprocessableEntity, "UnsupportedWorkflowFormat");
        Assert.Contains("草稿", (await Assert.ThrowsAsync<WorkflowCompatibilityException>(storage.VerifyWorkflowStorageAsync)).Message);
        await storage.AssertLegacyRecordsRemainAsync();
    }

    private static async Task AssertCompatibilityErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
    }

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

            var revisionId = await PublishStandardAsync(client);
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
            var nextVersion = (await saved.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>();
            Assert.NotEqual(revisionId, await PublishAsync(client, nextVersion));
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
            var revisionId = await PublishStandardAsync(client);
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

    [PostgresRequiredFact]
    public async Task PreparationDoesNotLeaveReceiptWhenRunChangesDuringConfirmation()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!);
        await using var app = await storage.StartServerAsync();
        using var client = app.GetTestClient();
        var sampleId = await CreateSampleAsync(client);
        var run = await StartRunAsync(client, sampleId, await PublishStandardAsync(client));
        var runId = run["runId"]!.GetValue<Guid>();
        var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        await using var connection = storage.OpenWorkflowConnection();
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var lockRun = new NpgsqlCommand(
            "SELECT run_id FROM runs WHERE run_id = @id FOR UPDATE;", connection, transaction);
        lockRun.Parameters.AddWithValue("id", runId);
        Assert.Equal(runId, await lockRun.ExecuteScalarAsync(ct));

        var confirmation = app.Services.GetRequiredService<IWorkflowRuns>()
            .ConfirmPreparationAsync(runId, waitId, Guid.NewGuid(), "Operator Chen", ct);
        await using var isBlocked = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM pg_locks WHERE NOT granted AND pg_backend_pid() = ANY(pg_blocking_pids(pid))
            );
            """, connection, transaction);
        while (!(bool)(await isBlocked.ExecuteScalarAsync(ct))!)
        {
            await Task.Delay(20, ct);
        }

        await using var moveRun = new NpgsqlCommand("""
            UPDATE runs SET status = 'PendingScan', current_node_id = 'scan' WHERE run_id = @id;
            """, connection, transaction);
        moveRun.Parameters.AddWithValue("id", runId);
        Assert.Equal(1, await moveRun.ExecuteNonQueryAsync(ct));
        await transaction.CommitAsync(ct);

        var result = await confirmation;
        Assert.Equal(WorkflowPreparationStatus.WaitMismatch, result.Status);
        Assert.Null(result.Receipt);
        var updated = await client.GetFromJsonAsync<JsonObject>($"{RunsUrl}/{runId}", ct);
        Assert.Equal("PendingScan", updated!["status"]!.GetValue<string>());
        var wait = Assert.Single(updated["waits"]!.AsArray());
        Assert.Null(wait!["receipt"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentManagedConfirmationReplaysReceiptAfterTargetBecomesUnavailable(bool selectionChanged)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString);
        var firstSelection = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var selections = 0;
        var boundary = new SimulatedScanBoundary
        {
            BeforeSelection = async ct =>
            {
                if (Interlocked.Increment(ref selections) == 1)
                {
                    firstSelection.SetResult();
                    await resume.Task.WaitAsync(TimeSpan.FromSeconds(8), ct);
                }
            },
        };
        await using var app = await storage.StartServerAsync(boundary);
        using var firstPage = app.GetTestClient();
        using var secondPage = app.GetTestClient();
        var run = await StartRunAsync(firstPage, await CreateSampleAsync(firstPage), await PublishStandardAsync(firstPage));
        var runId = run["runId"]!.GetValue<Guid>();
        var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
        var confirmationUrl = $"{RunsUrl}/{runId}/waits/{waitId}/confirm";
        var instrumentId = boundary.Selection.ActiveInstrumentId;
        var payload = new { responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId };

        var delayed = firstPage.PostAsJsonAsync(confirmationUrl, payload);
        await firstSelection.Task.WaitAsync(TimeSpan.FromSeconds(8));
        using var original = await secondPage.PostAsJsonAsync(confirmationUrl, payload);
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        if (selectionChanged)
        {
            boundary.Selection = new(null, instrumentId);
        }
        else
        {
            boundary.RegistrationUnavailable = true;
        }

        resume.SetResult();
        using var replayed = await delayed;
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        Assert.True(JsonNode.DeepEquals(await original.Content.ReadFromJsonAsync<JsonObject>(),
            await replayed.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Single(boundary.Requests);
    }

    [Fact]
    public async Task StaleScanTargetLeavesPreparationWaiting()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString);
        var boundary = new SimulatedScanBoundary();
        await using var app = await storage.StartServerAsync(boundary);
        using var client = app.GetTestClient();
        var sampleId = await CreateSampleAsync(client);
        var revisionId = await PublishStandardAsync(client);
        var run = await StartRunAsync(client, sampleId, revisionId);
        var runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
        var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();

        using var stale = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm",
            new { responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = "old-instrument" });

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var error = (await stale.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("CurrentInstrumentChanged", error["code"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(run, await client.GetFromJsonAsync<JsonObject>(runUrl)));
        Assert.Empty(boundary.Requests);
    }

    [Fact]
    public async Task LateAdmissionRejectionSettlesTheOriginalUncertainScan()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString);
        var admission = new TaskCompletionSource<StartAcquisitionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var boundary = new SimulatedScanBoundary { AdmissionOverride = ct => admission.Task.WaitAsync(ct) };
        await using var app = await storage.StartServerAsync(boundary);
        using var client = app.GetTestClient();
        var run = await StartRunAsync(client, await CreateSampleAsync(client), await PublishStandardAsync(client));
        var runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
        var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
        var confirmation = client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm",
            new { responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = boundary.Selection.ActiveInstrumentId });

        var uncertain = await WaitForStatusAsync(client, runUrl, "ScanNeedsAttention", TimeSpan.FromSeconds(20));
        Assert.Equal("SubmissionUncertain", uncertain["scan"]!["failureCode"]!.GetValue<string>());

        admission.SetResult(new(StartAcquisitionStatus.GateClosed, null, "The measurement gate is closed."));
        using var confirmed = await confirmation;
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

        var settled = (await client.GetFromJsonAsync<JsonObject>(runUrl))!;
        Assert.Equal("ScanNeedsAttention", settled["status"]!.GetValue<string>());
        var scan = settled["scan"]!;
        Assert.Equal("GateClosed", scan["failureCode"]!.GetValue<string>());
        Assert.Equal("The measurement gate is closed.", scan["reason"]!.GetValue<string>());
        Assert.Equal(Assert.Single(boundary.Requests).IdempotencyKey, scan["idempotencyKey"]!.GetValue<string>());
        Assert.Null(scan["evidence"]);
        Assert.Null(scan["output"]);
    }

    [Fact]
    public async Task ScanBindsOneAcquisitionOnlyAfterTheFormalSpectrumIsReadable()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString);
        var boundary = new SimulatedScanBoundary();
        string runUrl;
        JsonObject handedOff;
        await using (var app = await storage.StartServerAsync(boundary))
        {
            using var client = app.GetTestClient();
            var target = (await client.GetFromJsonAsync<JsonObject>(RunsUrl + "/scan-target"))!["target"]!;
            Assert.Equal("SIM-CHIANTI", target["serialNumber"]!.GetValue<string>());
            Assert.True(target["isSimulated"]!.GetValue<bool>());
            var sampleId = await CreateSampleAsync(client);
            var revisionId = await PublishStandardAsync(client);
            var run = await StartRunAsync(client, sampleId, revisionId);
            runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
            var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
            var response = new
            {
                responseKey = Guid.NewGuid(),
                operatorName = "Operator Chen",
                instrumentId = target["instrumentId"]!.GetValue<string>(),
            };
            var confirmUrl = $"{runUrl}/waits/{waitId}/confirm";
            var confirmations = await Task.WhenAll(client.PostAsJsonAsync(confirmUrl, response), client.PostAsJsonAsync(confirmUrl, response));
            foreach (var confirmation in confirmations)
            {
                using (confirmation)
                {
                    Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
                }
            }

            var acquiring = await WaitForPhaseAsync(client, runUrl, "Acquiring");
            var scan = acquiring["scan"]!;
            var sent = Assert.Single(boundary.Requests);
            Assert.Equal(sent.IdempotencyKey, scan["idempotencyKey"]!.GetValue<string>());
            Assert.Equal("chianti-simulator", sent.InstrumentId);
            Assert.Equal(780, sent.StartWavelengthNm);
            Assert.Equal(380, sent.EndWavelengthNm);
            Assert.Equal(1, sent.IntervalNm);
            Assert.Equal(7u, sent.ScanSpeedCode);
            Assert.Equal(TestMethodRevisionId, sent.MethodRevisionId);
            Assert.Null(scan["output"]);

            boundary.Acquisition = boundary.Acquisition! with
            {
                State = AcquisitionState.Completed,
                CoverageState = SpectrumCoverageState.Full,
                ReceivedPointCount = 401,
                ArtifactId = Guid.NewGuid(),
            };
            var waiting = await WaitForPhaseAsync(client, runUrl, "AwaitingArtifact");
            Assert.Equal("scan", waiting["currentStep"]!["id"]!.GetValue<string>());
            Assert.Null(waiting["scan"]!["output"]);

            boundary.ArtifactReadable = true;
            handedOff = await WaitForPhaseAsync(client, runUrl, "HandedOff");
            Assert.Equal("PendingCalculation", handedOff["status"]!.GetValue<string>());
            Assert.Equal("colour", handedOff["currentStep"]!["id"]!.GetValue<string>());
            var output = handedOff["scan"]!["output"]!;
            Assert.Equal(boundary.Acquisition.AcquisitionId, output["acquisitionId"]!.GetValue<Guid>());
            Assert.Equal(boundary.Acquisition.ArtifactId, output["artifactId"]!.GetValue<Guid>());
            Assert.Equal(401, handedOff["scan"]!["evidence"]!["receivedPointCount"]!.GetValue<int>());
            Assert.Single(boundary.Requests);
        }

        await using var restarted = await storage.StartServerAsync();
        using var reopened = restarted.GetTestClient();
        Assert.True(JsonNode.DeepEquals(handedOff, await reopened.GetFromJsonAsync<JsonObject>(runUrl)));
    }

    [Theory]
    [InlineData(AcquisitionState.Unknown, "Unknown", "Instrument link interrupted during passive scan.")]
    [InlineData(AcquisitionState.Interrupted, "Interrupted", "Instrument link interrupted during passive scan.")]
    [InlineData(AcquisitionState.Completed, "IncompleteSpectrum", "原谱覆盖不完整。")]
    public async Task LostAdmissionResponseRecoversOriginalScanAndPublishesOnlyReadablePartialSpectrum(
        AcquisitionState acquisitionState, string failureCode, string failureReason)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString);
        var options = new PhoenixInstrumentOptions { Port = 0, SerialNumber = "SIM-CHIANTI", InitialPowerOnCalibrated = true }
            .ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        await using var simulator = new PhoenixVirtualInstrument(options);
        simulator.Start();
        var deviceDirectory = Directory.CreateTempSubdirectory("fp-chianti-recovery-");
        var journalPath = Path.Combine(deviceDirectory.FullName, "journal.db");
        using var deviceLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(journalPath),
            LockDirectory = deviceDirectory.FullName,
        });
        await using var device = await PhoenixResidentSession.StartStrictAsync(deviceLock, journalPath, new PhoenixConnectionOptions
        {
            Port = simulator.Port, ExpectedSerialNumber = options.SerialNumber, ExpectedModel = options.Model,
        });
        var disconnectAfterSampling = acquisitionState != AcquisitionState.Completed;
        Task? physicalDispatch = null;
        var boundary = new SimulatedScanBoundary
        {
            LoseAdmissionResponse = true,
            HideAcquisitionLookup = true,
            Dispatch = (request, acquisition, ct) => physicalDispatch =
                DispatchScanAsync(device, simulator, request, acquisition, disconnectAfterSampling, ct),
        };
        string runUrl;
        string scanKey;
        await using (var app = await storage.StartServerAsync(boundary))
        {
            using var client = app.GetTestClient();
            var sampleId = await CreateSampleAsync(client);
            var revisionId = await PublishStandardAsync(client);
            var run = await StartRunAsync(client, sampleId, revisionId);
            runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
            var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
            using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
            {
                responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = "chianti-simulator",
            });
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

            var uncertain = (await WaitForPhaseAsync(client, runUrl, "NeedsAttention"))["scan"]!;
            Assert.Equal("SubmissionUncertain", uncertain["failureCode"]!.GetValue<string>());
            scanKey = uncertain["idempotencyKey"]!.GetValue<string>();
            Assert.Equal(Assert.Single(boundary.Requests).IdempotencyKey, scanKey);
            Assert.Null(uncertain["evidence"]);
        }

        await Assert.IsAssignableFrom<Task>(physicalDispatch);
        var admitted = Assert.IsType<AcquisitionRecord>(boundary.Acquisition);
        var journal = Assert.IsType<CommandJournalRecord>(
            await device.Journal.GetOperationAsync(admitted.OperationId!.Value.ToString("D")));
        Assert.Equal(disconnectAfterSampling ? JournalExecutionState.Interrupted : JournalExecutionState.Completed, journal.State);
        var received = disconnectAfterSampling ? journal.ObservedPoints : 83u;
        Assert.InRange(received, 1u, 400u);
        var original = admitted with
        {
            State = acquisitionState,
            CoverageState = SpectrumCoverageState.Partial,
            ReceivedPointCount = (int)received,
            ArtifactId = Guid.NewGuid(),
            FailureReason = failureReason,
        };
        boundary.Acquisition = original;
        boundary.HideAcquisitionLookup = false;
        await using var restarted = await storage.StartServerAsync(boundary);
        using var reopened = restarted.GetTestClient();
        var observed = await WaitForRunAsync(reopened, runUrl, run => run["scan"]?["evidence"] is not null);
        Assert.Equal("ScanNeedsAttention", observed["status"]!.GetValue<string>());
        Assert.Equal("scan", observed["currentStep"]!["id"]!.GetValue<string>());
        var scan = observed["scan"]!;
        Assert.Equal(scanKey, scan["idempotencyKey"]!.GetValue<string>());
        Assert.Equal("chianti-simulator", scan["target"]!["instrumentId"]!.GetValue<string>());
        Assert.Equal(failureCode, scan["failureCode"]!.GetValue<string>());
        Assert.Contains(failureReason, scan["reason"]!.GetValue<string>());
        Assert.Null(scan["output"]);
        Assert.Equal(original.AcquisitionId, scan["evidence"]!["acquisitionId"]!.GetValue<Guid>());
        Assert.Equal(original.RequestId, scan["evidence"]!["requestId"]!.GetValue<Guid>());
        Assert.Equal(original.OperationId, scan["evidence"]!["operationId"]!.GetValue<Guid>());
        Assert.Equal(acquisitionState.ToString(), scan["evidence"]!["acquisitionState"]!.GetValue<string>());
        Assert.Equal("Partial", scan["evidence"]!["coverageState"]!.GetValue<string>());
        Assert.Equal((int)received, scan["evidence"]!["receivedPointCount"]!.GetValue<int>());
        Assert.Equal(401, scan["evidence"]!["expectedPointCount"]!.GetValue<int>());
        Assert.Null(scan["evidence"]!["artifactId"]);

        var artifactUrl = $"/api/acquisitions/{original.AcquisitionId}/sp";
        using var unavailable = await reopened.GetAsync(artifactUrl);
        Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
        boundary.ArtifactReadable = true;
        var readable = await WaitForRunAsync(reopened, runUrl, run => run["scan"]?["evidence"]?["artifactId"] is not null);
        Assert.Equal(original.ArtifactId, readable["scan"]!["evidence"]!["artifactId"]!.GetValue<Guid>());
        Assert.Equal("ScanNeedsAttention", readable["status"]!.GetValue<string>());
        Assert.Equal(failureCode, readable["scan"]!["failureCode"]!.GetValue<string>());
        Assert.Equal(original.OperationId, readable["scan"]!["evidence"]!["operationId"]!.GetValue<Guid>());
        Assert.Null(readable["scan"]!["output"]);
        Assert.Equal(new byte[] { 1 }, await reopened.GetByteArrayAsync(artifactUrl));

        using var replay = await reopened.PostAsJsonAsync($"{runUrl}/scan", new { instrumentId = "chianti-simulator" });
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(readable, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Single(boundary.Requests);
        Assert.Equal(1, simulator.Faults.ObservedPassiveScanCommands);
    }

    private static async Task DispatchScanAsync(PhoenixResidentSession device, PhoenixVirtualInstrument simulator,
        StartAcquisitionRequest request, AcquisitionRecord acquisition, bool disconnectAfterSampling, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var barrier = disconnectAfterSampling ? simulator.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 83) : null;
        var operationId = acquisition.OperationId!.Value.ToString("D");
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1",
            request.StartWavelengthNm, request.EndWavelengthNm, request.IntervalNm, request.ScanSpeedCode);
        var dispatch = await device.DispatchPassiveScanAsync(new PassiveScanDispatchCommand(
            operationId, request.IdempotencyKey, "PassiveScan", "v1", digest, device.Store.HostGeneration,
            request.StartWavelengthNm, request.EndWavelengthNm, request.IntervalNm, (PhoenixScanSpeed)request.ScanSpeedCode),
            timeout.Token);
        Assert.Equal(PreInvokeJournalOutcome.Journaled, dispatch.JournalOutcome);
        if (barrier is not null)
        {
            try
            {
                await barrier.WaitUntilReachedAsync(timeout.Token);
                while ((await device.Journal.GetOperationAsync(operationId, timeout.Token))?.ObservedPoints is not > 0)
                {
                    await Task.Delay(20, timeout.Token);
                }
                simulator.Faults.InjectDisconnectBeforePassiveRead(readOrdinal: 1);
            }
            finally
            {
                barrier.Release();
            }
        }
        await dispatch.CompletionTask!.WaitAsync(timeout.Token);
        if (disconnectAfterSampling)
        {
            Assert.True(device.Journal.RequiresRecoveryConfirmationFlag);
        }
    }

    private static Task<JsonObject> WaitForPhaseAsync(HttpClient client, string runUrl, string phase) =>
        WaitForRunAsync(client, runUrl, run => run["scan"]?["phase"]?.GetValue<string>() == phase);

    private static async Task<JsonObject> WaitForRunAsync(HttpClient client, string runUrl, Func<JsonObject, bool> matches)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        do
        {
            var run = (await client.GetFromJsonAsync<JsonObject>(runUrl, timeout.Token))!;
            if (matches(run))
            {
                return run;
            }
        }
        while (await timer.WaitForNextTickAsync(timeout.Token));

        throw new InvalidOperationException($"The run at {runUrl} did not reach the expected state.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("MissingWavelength")]
    [InlineData("WrongArtifact")]
    [InlineData("DuplicateWavelength")]
    [InlineData("WrongUnit")]
    public async Task PublishedSpectrumSettlesColourIntensityOrRetainsEvidence(string? inputProblem)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString, managedSpectra: true);
        var boundary = new SimulatedScanBoundary();
        string runUrl;
        JsonObject expected;
        await using (var app = await storage.StartServerAsync(boundary, enableResults: true))
        {
            using var client = app.GetTestClient();
            var revisionId = await PublishStandardAsync(client);
            var run = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
            runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
            var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
            using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
            {
                responseKey = Guid.NewGuid(),
                operatorName = "Operator Chen",
                instrumentId = "chianti-simulator",
            });
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            using (var premature = await client.GetAsync(runUrl + "/result"))
            {
                Assert.Equal(HttpStatusCode.NotFound, premature.StatusCode);
            }

            await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), inputProblem);
            if (inputProblem is not null)
            {
                var blocked = await WaitForStatusAsync(client, runUrl, "CalculationNeedsAttention");
                Assert.Equal(boundary.Acquisition!.AcquisitionId, blocked["scan"]!["evidence"]!["acquisitionId"]!.GetValue<Guid>());
                Assert.Equal(boundary.Acquisition.ArtifactId, blocked["scan"]!["output"]!["artifactId"]!.GetValue<Guid>());
                var expectedCode = inputProblem == "WrongArtifact" ? "SpectrumNotFound" : "InvalidScientificInput";
                Assert.Equal(expectedCode, blocked["result"]!["failureCode"]!.GetValue<string>());
                Assert.Contains(inputProblem switch
                {
                    "WrongArtifact" => "交接记录",
                    "WrongUnit" => "nm/Abs",
                    _ => "520 nm",
                }, blocked["result"]!["reason"]!.GetValue<string>());
                if (inputProblem == "WrongArtifact")
                {
                    Assert.Null(blocked["result"]!["calculationId"]);
                }
                else
                {
                    var failedCalcId = blocked["result"]!["calculationId"]!.GetValue<Guid>();
                    Assert.NotEqual(Guid.Empty, failedCalcId);
                    var failedCalc = await client.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{failedCalcId}");
                    Assert.Equal("Failed", failedCalc!.Status);
                    Assert.Equal("InvalidScientificInput", failedCalc.Diagnostic!.Code);
                }
                using var failed = await client.GetAsync(runUrl + "/result");
                Assert.Equal(HttpStatusCode.NotFound, failed.StatusCode);
                using var failedResults = await client.GetAsync(runUrl + "/results");
                Assert.Equal(HttpStatusCode.NotFound, failedResults.StatusCode);
                Assert.Single(boundary.Requests);
                return;
            }

            var completed = await WaitForStatusAsync(client, runUrl, "Completed");
            var resultsRecord = (await client.GetFromJsonAsync<JsonObject>(runUrl + "/results"))!;
            expected = Assert.Single(resultsRecord["results"]!.AsArray())!.AsObject();
            Assert.Equal("register", resultsRecord["registrationNodeId"]!.GetValue<string>());
            Assert.Equal("register", completed["currentStep"]!["id"]!.GetValue<string>());
            Assert.Equal(revisionId, completed["revision"]!["revisionId"]!.GetValue<Guid>());
            Assert.Equal("Operator Chen", completed["preparation"]!["receipt"]!["operatorName"]!.GetValue<string>());
            Assert.True(completed["scan"]!["target"]!["isSimulated"]!.GetValue<bool>());
            Assert.Equal(boundary.Acquisition!.ArtifactId, expected["input"]!["artifactId"]!.GetValue<Guid>());
            Assert.Equal(boundary.Acquisition.AcquisitionId, expected["input"]!["acquisitionId"]!.GetValue<Guid>());
            Assert.Equal("ColourIntensity", expected["variableName"]!.GetValue<string>());
            Assert.Equal(7.7, expected["result"]!["value"]!.GetValue<double>(), 10);
            Assert.Equal(expected["calculationId"]!.GetValue<Guid>(), completed["result"]!["calculationId"]!.GetValue<Guid>());
            var registeredAcq = Assert.Single(resultsRecord["acquisitions"]!.AsArray())!;
            Assert.Equal("scan", registeredAcq["scanNodeId"]!.GetValue<string>());
            Assert.Equal(TestMethodRevisionId, registeredAcq["methodSnapshot"]!["methodRevisionId"]!.GetValue<Guid>());
            var registeredRes = Assert.Single(resultsRecord["results"]!.AsArray())!;
            Assert.Equal("colour", registeredRes["calculationNodeId"]!.GetValue<string>());
            Assert.Equal(expected["calculationId"]!.GetValue<Guid>(), registeredRes["calculationId"]!.GetValue<Guid>());
            Assert.Equal("workflow/chianti-colour-analysis/colour", registeredRes["config"]!["configId"]!.GetValue<string>());
            Assert.Equal(7.7, registeredRes["result"]!["value"]!.GetValue<double>(), 10);
            Assert.NotNull(registeredRes["provenance"]);
            Assert.NotNull(registeredRes["resultManifest"]);
            var registeredConfirmation = Assert.Single(resultsRecord["confirmations"]!.AsArray())!;
            Assert.Equal("prepare", registeredConfirmation["nodeId"]!.GetValue<string>());
            Assert.Equal("preparation", registeredConfirmation["role"]!.GetValue<string>());
            Assert.Equal("Operator Chen", registeredConfirmation["operatorName"]!.GetValue<string>());
            Assert.Single(boundary.Requests);
        }

        await using var reopened = await storage.StartServerAsync(boundary, enableResults: true, enableRecovery: false);
        using var history = reopened.GetTestClient();
        var historicalResults = (await history.GetFromJsonAsync<JsonObject>(runUrl + "/results"))!;
        Assert.True(JsonNode.DeepEquals(expected, Assert.Single(historicalResults["results"]!.AsArray())));
        var entry = Assert.Single((await history.GetFromJsonAsync<JsonArray>(RunsUrl))!)!;
        Assert.Equal("Completed", entry["status"]!.GetValue<string>());
        using var downloaded = await history.GetAsync($"/api/acquisitions/{boundary.Acquisition!.AcquisitionId}/sp");
        Assert.Equal(HttpStatusCode.OK, downloaded.StatusCode);
        Assert.Equal($"{boundary.Acquisition.ArtifactId}.sp", downloaded.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal(expected["input"]!["contentSha256"]!.GetValue<string>(),
            ScientificDataModule.CreateSpSpectrumCodec().ComputeSha256Hex(await downloaded.Content.ReadAsByteArrayAsync()));
        var request = new
        {
            requestId = Guid.NewGuid(),
            artifactId = boundary.Acquisition.ArtifactId!.Value,
            configId = "wine-colour-intensity/v1",
            pathLengthMm = 2d,
        };
        using var submitted = await history.PostAsJsonAsync("/api/scientific-calculations", request);
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        var independent = (await submitted.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("Completed", independent["status"]!.GetValue<string>());
        Assert.Null(independent["workflow"]);
        Assert.NotEqual(expected["calculationId"]!.GetValue<Guid>(), independent["calculationId"]!.GetValue<Guid>());
        Assert.Equal(7.7, independent["result"]!["value"]!.GetValue<double>(), 10);
        Assert.Equal(expected["input"]!["contentSha256"]!.GetValue<string>(),
            independent["input"]!["contentSha256"]!.GetValue<string>());
        Assert.Equal("wine-colour-intensity/v1", independent["config"]!["formulaRevision"]!.GetValue<string>());
        Assert.NotNull(independent["resultManifest"]!["artifactId"]);
        var step = independent["config"]!["steps"]!.AsArray().Single()!;
        Assert.Equal("expression", step["processorId"]!.GetValue<string>());
        Assert.StartsWith("7.7.0", step["parserVersion"]!.GetValue<string>());
        Assert.Contains("[A420]", step["formula"]!.GetValue<string>());
        Assert.Equal(0.34, independent["result"]!["scalarValues"]!["value.A520"]!.GetValue<double>(), 12);
        Assert.Equal(1.7, independent["result"]!["readings"]![1]!["normalizedAbsorbance"]!.GetValue<double>(), 12);
        var resultUrl = $"/api/scientific-calculations/{independent["calculationId"]!.GetValue<Guid>()}";
        var resultContent = await history.GetByteArrayAsync(resultUrl + "/artifact");
        Assert.Equal(independent["resultManifest"]!["contentSha256"]!.GetValue<string>(),
            ScientificDataModule.CreateSpSpectrumCodec().ComputeSha256Hex(resultContent));
        Assert.True(JsonNode.DeepEquals(independent["result"], JsonNode.Parse(resultContent)));
        using var replay = await history.PostAsJsonAsync("/api/scientific-calculations", request);
        Assert.True(JsonNode.DeepEquals(independent, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        using var conflict = await history.PostAsJsonAsync("/api/scientific-calculations", request with { pathLengthMm = 3d });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var differentSpectrum = await history.PostAsJsonAsync("/api/scientific-calculations", request with { artifactId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, differentSpectrum.StatusCode);
        using var differentConfig = await history.PostAsJsonAsync("/api/scientific-calculations", request with { configId = "different/v1" });
        Assert.Equal(HttpStatusCode.Conflict, differentConfig.StatusCode);
        using var repeated = await history.PostAsJsonAsync("/api/scientific-calculations", request with { requestId = Guid.NewGuid() });
        var repeatedResult = (await repeated.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.NotEqual(independent["calculationId"]!.GetValue<Guid>(), repeatedResult["calculationId"]!.GetValue<Guid>());
        Assert.True(JsonNode.DeepEquals(independent, await history.GetFromJsonAsync<JsonObject>(resultUrl)));
        foreach (var (path, diagnostic) in new[] { (0d, "InvalidScientificInput"), (8e-308, "ExpressionEvaluationFailed") })
        {
            using var rejected = await history.PostAsJsonAsync("/api/scientific-calculations",
                request with { requestId = Guid.NewGuid(), pathLengthMm = path });
            Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
            var failed = (await rejected.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("Failed", failed["status"]!.GetValue<string>());
            Assert.Equal(diagnostic, failed["diagnostic"]!["code"]!.GetValue<string>());
            Assert.Null(failed["result"]);
            Assert.Null(failed["resultManifest"]);
        }

        await VerifyRecoveryAsync(storage, boundary, new(Guid.NewGuid(), request.artifactId, request.configId, request.pathLengthMm),
            afterPublication: false);
        await VerifyRecoveryAsync(storage, boundary, new(Guid.NewGuid(), request.artifactId, request.configId, request.pathLengthMm),
            afterPublication: true);
        Assert.Single((await history.GetFromJsonAsync<JsonArray>(RunsUrl))!);
        Assert.Single(boundary.Requests);
    }

    [PostgresRequiredFact]
    public async Task ReprocessingTheSameSavedSpectrumPublishesDistinctColourIntensityAndWineHue()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var boundary = SavedSpectrumFixture();
        await using var app = await storage.StartServerAsync(boundary, enableResults: true);
        using var client = app.GetTestClient();
        var spectra = app.Services.GetRequiredService<IManagedSpectrumStorage>();
        await boundary.PublishSpectrumAsync(spectra, null);
        var acquisition = boundary.Acquisition!;
        var request = new IndependentCalculationRequest(Guid.NewGuid(), acquisition.ArtifactId!.Value,
            "wine-colour-intensity/v1", 2);
        var raw = (await spectra.ReadArtifactBytesAsync(request.ArtifactId))!.Value.Content;

        var intensity = await SubmitCalculationAsync(client, request);
        var intensityUrl = $"/api/scientific-calculations/{intensity.CalculationId}";
        var originalCalculation = await client.GetStringAsync(intensityUrl);
        var originalArtifact = await client.GetByteArrayAsync(intensityUrl + "/artifact");
        var hueRequest = request with { RequestId = Guid.NewGuid(), ConfigId = "wine-hue/v1" };
        var hue = await SubmitCalculationAsync(client, hueRequest);
        var hueUrl = $"/api/scientific-calculations/{hue.CalculationId}";
        var queriedHueJson = await client.GetStringAsync(hueUrl);
        var queriedHue = JsonSerializer.Deserialize<CalculationExecution>(queriedHueJson, JsonSerializerOptions.Web)!;

        Assert.Equal("Completed", intensity.Status);
        Assert.Equal("Completed", queriedHue.Status);
        Assert.Equal(hueRequest.RequestId, queriedHue.RequestId);
        Assert.Null(intensity.Workflow);
        Assert.Null(queriedHue.Workflow);
        Assert.NotEqual(intensity.CalculationId, queriedHue.CalculationId);
        Assert.Equal(intensity.Input, queriedHue.Input);
        Assert.Equal(acquisition.ArtifactId, queriedHue.Input.ArtifactId);
        Assert.Equal(acquisition.AcquisitionId, queriedHue.Input.AcquisitionId);
        Assert.Equal(acquisition.OperationId, queriedHue.Input.OperationId);
        var codec = ScientificDataModule.CreateSpSpectrumCodec();
        Assert.Equal(codec.ComputeSha256Hex(raw), queriedHue.Input.ContentSha256);

        var intensityStep = Assert.Single(intensity.Config.Steps);
        var hueStep = Assert.Single(queriedHue.Config.Steps);
        Assert.Equal(hueRequest.ConfigId, queriedHue.Config.ConfigId);
        Assert.Equal("wine-hue/v1", queriedHue.Config.FormulaRevision);
        Assert.Equal("wine-hue/v1", hueStep.FormulaRevision);
        Assert.NotEqual(intensityStep.FormulaRevision, hueStep.FormulaRevision);
        Assert.Equal("[A420] / [A520]", hueStep.Formula);
        Assert.Equal("expression", hueStep.ProcessorId);
        Assert.Equal(intensityStep.ProcessorId, hueStep.ProcessorId);
        Assert.NotEmpty(hueStep.ProcessorVersion);
        Assert.Equal(intensityStep.ProcessorVersion, hueStep.ProcessorVersion);
        Assert.StartsWith("7.7.0", hueStep.ParserVersion);
        Assert.Equal(intensityStep.ParserVersion, hueStep.ParserVersion);
        Assert.NotEmpty(hueStep.ExpressionSemanticsVersion);
        Assert.Equal(intensityStep.ExpressionSemanticsVersion, hueStep.ExpressionSemanticsVersion);
        Assert.Equal(intensity.Config.NumericPolicy, queriedHue.Config.NumericPolicy);
        Assert.Empty(hueStep.Functions);
        Assert.Equal([new ScalarBinding("A420", "absorbance", "Abs", 420), new("A520", "absorbance", "Abs", 520)],
            hueStep.Bindings);

        // The fixture gives 10/17; 1e-12 covers binary64 rounding, not method uncertainty.
        Assert.Equal(0.5882352941176471, queriedHue.Result!.Value, 1e-12);
        Assert.Null(queriedHue.Result.Unit);
        Assert.Equal(0.2, queriedHue.Result.ScalarValues["value.A420"]);
        Assert.Equal(0.34, queriedHue.Result.ScalarValues["value.A520"]);
        Assert.Equal([420, 520], queriedHue.Result.Readings.Select(reading => reading.WavelengthNm));
        Assert.Equal(7.7, intensity.Result!.Value, 1e-12);
        Assert.Equal("Abs", intensity.Result.Unit);
        var hueArtifact = await client.GetByteArrayAsync(hueUrl + "/artifact");
        Assert.NotEqual(intensity.ResultManifest!.ArtifactId, queriedHue.ResultManifest!.ArtifactId);
        Assert.Equal(codec.ComputeSha256Hex(hueArtifact), queriedHue.ResultManifest.ContentSha256);
        var storedHue = JsonNode.Parse(hueArtifact)!;
        Assert.Equal("1", storedHue["unit"]!.GetValue<string>());
        storedHue["unit"] = null;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(queriedHueJson)!["result"], storedHue));
        Assert.Equal(originalCalculation, await client.GetStringAsync(intensityUrl));
        Assert.Equal(originalArtifact, await client.GetByteArrayAsync(intensityUrl + "/artifact"));
        Assert.Equal(raw, (await spectra.ReadArtifactBytesAsync(request.ArtifactId))!.Value.Content);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(RunsUrl))!);
        Assert.Empty(boundary.Requests);
    }

    [PostgresRequiredTheory]
    [InlineData("MissingWavelength", null, "InvalidScientificInput", "520 nm")]
    [InlineData(null, 0d, "ExpressionEvaluationFailed", "Division by zero")]
    [InlineData(null, double.PositiveInfinity, "InvalidScientificInput", "520 nm")]
    [InlineData(null, 1e-310, "ExpressionEvaluationFailed", "finite number")]
    public async Task InvalidWineHueInputsRetainDiagnosticsWithoutPublishingResult(
        string? spectrumProblem, double? absorbanceAt520, string diagnosticCode, string message)
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var boundary = SavedSpectrumFixture();
        await using var app = await storage.StartServerAsync(boundary, enableResults: true);
        using var client = app.GetTestClient();
        await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(),
            spectrumProblem, absorbanceAt520);
        var artifactId = boundary.Acquisition!.ArtifactId!.Value;

        var submitted = await SubmitCalculationAsync(client, new(Guid.NewGuid(), artifactId, "wine-hue/v1", 10));
        var url = $"/api/scientific-calculations/{submitted.CalculationId}";
        var failed = (await client.GetFromJsonAsync<CalculationExecution>(url))!;

        Assert.Equal("Failed", submitted.Status);
        Assert.Equal("Failed", failed.Status);
        Assert.Equal(artifactId, failed.Input.ArtifactId);
        Assert.Equal(diagnosticCode, failed.Diagnostic!.Code);
        Assert.Contains(message, failed.Diagnostic.Message);
        Assert.Null(failed.Result);
        Assert.Null(failed.ResultManifest);
        using var artifact = await client.GetAsync(url + "/artifact");
        Assert.Equal(HttpStatusCode.NotFound, artifact.StatusCode);
        Assert.Empty(boundary.Requests);
    }

    [PostgresRequiredTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkflowRegistrationResumesTheOriginalCalculationAfterDeploymentChanges(bool afterPublication)
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var boundary = new SimulatedScanBoundary();
        var interruption = new InterruptedPublication(afterPublication);
        string runUrl;
        Guid calculationId;
        await using (var first = await storage.StartServerAsync(boundary, enableResults: true, enableRecovery: false,
            wrapArtifacts: interruption.Wrap))
        {
            using var client = first.GetTestClient();
            var revisionId = await PublishStandardAsync(client);
            var run = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
            runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
            var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
            using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
            {
                responseKey = Guid.NewGuid(),
                operatorName = "Operator Chen",
                instrumentId = "chianti-simulator",
            });
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            await boundary.PublishSpectrumAsync(first.Services.GetRequiredService<IManagedSpectrumStorage>(), null);
            calculationId = await interruption.Interrupted.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var accepted = await client.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{calculationId}");
            Assert.Equal("Accepted", accepted!.Status);
        }

        if (!afterPublication)
        {
            await using var blocked = await storage.StartServerAsync(boundary, enableResults: true, executorUnavailable: true);
            using var client = blocked.GetTestClient();
            var needsAttention = await WaitForStatusAsync(client, runUrl, "CalculationNeedsAttention");
            Assert.Equal(calculationId, needsAttention["result"]!["calculationId"]!.GetValue<Guid>());
            Assert.Equal("FrozenVersionUnavailable", needsAttention["result"]!["failureCode"]!.GetValue<string>());
        }

        await using var restarted = await storage.StartServerAsync(boundary, enableResults: true,
            spectrumUnavailable: afterPublication, executorUnavailable: afterPublication);
        using var history = restarted.GetTestClient();
        var registered = await WaitForStatusAsync(history, runUrl, "Completed", TimeSpan.FromSeconds(12));
        Assert.Equal(calculationId, registered["result"]!["calculationId"]!.GetValue<Guid>());
        var completed = await history.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{calculationId}");
        Assert.Equal("workflow/chianti-colour-analysis/colour", completed!.Config.ConfigId);
        Assert.Equal(7.7, completed.Result!.Value, 1e-12);
        Assert.Equal(calculationId, completed.Provenance!.CalculationId);
        if (afterPublication)
        {
            Assert.Equal(interruption.Receipt, completed.ResultManifest);
            Assert.Equal(interruption.AttemptId, completed.Provenance.AttemptId);
        }
        Assert.Single(boundary.Requests);
    }

    [PostgresRequiredFact]
    public async Task WorkflowRegistrationReportsMissingArtifactWithoutLosingTheCalculationId()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var boundary = new SimulatedScanBoundary();
        await using var app = await storage.StartServerAsync(boundary, enableResults: true, enableRecovery: false,
            wrapArtifacts: store => new HideArtifactAfterCommit(store));
        using var client = app.GetTestClient();
        var revisionId = await PublishStandardAsync(client);
        var run = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
        var runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
        var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
        using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
        {
            responseKey = Guid.NewGuid(),
            operatorName = "Operator Chen",
            instrumentId = "chianti-simulator",
        });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null);

        var attention = await WaitForStatusAsync(client, runUrl, "CalculationNeedsAttention");
        var result = attention["result"]!;
        Assert.Equal("CalculationArtifactMissing", result["failureCode"]!.GetValue<string>());
        var id = result["calculationId"]!.GetValue<Guid>();
        var calculation = await client.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{id}");
        Assert.Equal("Completed", calculation!.Status);
        Assert.NotNull(calculation.ResultManifest);
        Assert.Equal(CalculationArtifactState.Missing, calculation.ArtifactState);
    }

    [PostgresRequiredTheory]
    [InlineData(false, HttpStatusCode.NotFound, "CalculationArtifactMissing")]
    [InlineData(true, HttpStatusCode.Conflict, "CalculationArtifactCorrupt")]
    public async Task HistoricalSuccessDistinguishesMissingAndDamagedArtifacts(bool corrupt, HttpStatusCode status, string code)
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var boundary = SavedSpectrumFixture();
        CalculationExecution completed;
        await using (var first = await storage.StartServerAsync(boundary, enableResults: true))
        {
            using var client = first.GetTestClient();
            await boundary.PublishSpectrumAsync(first.Services.GetRequiredService<IManagedSpectrumStorage>(), null);
            completed = await SubmitCalculationAsync(client, new(Guid.NewGuid(), boundary.Acquisition!.ArtifactId!.Value, "wine-hue/v1", 2));
        }

        await using var restarted = await storage.StartServerAsync(boundary, enableResults: true,
            wrapArtifacts: store => new AlteredRead(store, id => id == completed.CalculationId, corrupt));
        using var history = restarted.GetTestClient();
        var url = $"/api/scientific-calculations/{completed.CalculationId}";
        var execution = await history.GetFromJsonAsync<CalculationExecution>(url);
        Assert.Equal("Completed", execution!.Status);
        Assert.Equal(completed.ResultManifest, execution.ResultManifest);
        Assert.Equal(completed.Provenance!.AttemptId, execution.Provenance!.AttemptId);
        Assert.Null(execution.Result);
        Assert.Equal(corrupt ? CalculationArtifactState.Corrupt : CalculationArtifactState.Missing, execution.ArtifactState);
        using var download = await history.GetAsync(url + "/artifact");
        Assert.Equal(status, download.StatusCode);
        Assert.Equal(code, (await download.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
    }

    [PostgresRequiredFact]
    public async Task SettlementTransactionFailureSchedulesRetryAndReusesPublishedEvidence()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var boundary = SavedSpectrumFixture();
        await using var app = await storage.StartServerAsync(boundary, enableResults: true, enableRecovery: false,
            wrapArtifacts: store => new BeforeArtifactRead(store, storage.AssertCalculationRowIsUnlockedAsync));
        using var client = app.GetTestClient();
        await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null);
        await storage.RejectFirstCalculationSettlementAsync();

        var request = new IndependentCalculationRequest(Guid.NewGuid(), boundary.Acquisition!.ArtifactId!.Value, "wine-hue/v1", 2);
        var deferred = await SubmitCalculationAsync(client, request);
        Assert.Equal("Accepted", deferred.Status);
        Assert.Equal("RetryScheduled", deferred.Recovery!.State);
        var url = $"/api/scientific-calculations/{deferred.CalculationId}";
        var persisted = await client.GetFromJsonAsync<CalculationExecution>(url);
        Assert.Equal(deferred.Recovery, persisted!.Recovery);
        Assert.Null(persisted.ResultManifest);

        var artifact = await app.Services.GetRequiredService<ICalculationArtifactStore>().ReadAsync(deferred.CalculationId, default);
        Assert.NotNull(artifact);
        var original = JsonSerializer.Deserialize<CalculationResult>(artifact.Value.Content, JsonSerializerOptions.Web);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        while (await timer.WaitForNextTickAsync(timeout.Token))
        {
            var completed = await SubmitCalculationAsync(client, request);
            if (completed.Status == "Completed")
            {
                Assert.Equal(deferred.CalculationId, completed.CalculationId);
                Assert.Equal(artifact.Value.Manifest, completed.ResultManifest);
                Assert.Equal(original!.Provenance!.AttemptId, completed.Provenance!.AttemptId);
                return;
            }
        }
    }

    [PostgresRequiredFact]
    public async Task DurableRecoveryErrorsDoNotStarveLaterAcceptedWork()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!, managedSpectra: true);
        var boundary = SavedSpectrumFixture();
        CalculationExecution? oldest = null;
        CalculationExecution later;
        var interruption = new InterruptedPublication(false);
        await using (var first = await storage.StartServerAsync(boundary, enableResults: true, enableRecovery: false,
            wrapArtifacts: store => new AlteredRead(store, _ => true, corrupt: true)))
        {
            using var client = first.GetTestClient();
            await boundary.PublishSpectrumAsync(first.Services.GetRequiredService<IManagedSpectrumStorage>(), null);
            for (var i = 0; i < 100; i++)
            {
                var item = await SubmitCalculationAsync(client, new(Guid.NewGuid(), boundary.Acquisition!.ArtifactId!.Value, "wine-hue/v1", 2));
                Assert.Equal("Accepted", item.Status);
                Assert.Equal("CalculationArtifactCorrupt", item.Recovery!.Diagnostic.Code);
                oldest ??= item;
            }
        }
        await using (var second = await storage.StartServerAsync(boundary, enableResults: true, enableRecovery: false,
            wrapArtifacts: interruption.Wrap))
        {
            using var client = second.GetTestClient();
            later = await SubmitCalculationAsync(client, new(Guid.NewGuid(), boundary.Acquisition!.ArtifactId!.Value, "wine-hue/v1", 2));
            Assert.Equal("RetryScheduled", later.Recovery!.State);
        }

        var readCount = 0;
        await using var restarted = await storage.StartServerAsync(boundary, enableResults: true,
            wrapArtifacts: store => new AlteredRead(store, id =>
            {
                if (id == later.CalculationId)
                {
                    Interlocked.Increment(ref readCount);
                }
                return id != later.CalculationId;
            }, corrupt: true));
        using var history = restarted.GetTestClient();
        var url = $"/api/scientific-calculations/{later.CalculationId}";
        var completed = await WaitForCalculationAsync(history, url, item => item.Status == "Completed");
        Assert.Equal(0.5882352941176471, completed.Result!.Value, 1e-12);
        var retained = await history.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{oldest!.CalculationId}");
        Assert.Equal("Accepted", retained!.Status);
        Assert.Equal("Attention", retained.Recovery!.State);
        var readsBeforeDownload = Volatile.Read(ref readCount);
        var content = await history.GetByteArrayAsync(url + "/artifact");
        Assert.Equal(completed.ResultManifest!.ContentSha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content)));
        Assert.Equal(1, Volatile.Read(ref readCount) - readsBeforeDownload);
    }

    [PostgresRequiredFact]
    public async Task NonLocalClientsCannotSubmitOrReadFormalCalculations()
    {
        await using var storage = await WorkflowRunTestStorage.CreateAsync(
            Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!);
        var id = Guid.NewGuid();
        await using var app = await storage.StartServerAsync(SavedSpectrumFixture(), enableResults: true,
            remoteAddress: IPAddress.Parse("192.0.2.10"));
        using var client = app.GetTestClient();
        using var submission = await client.PostAsJsonAsync("/api/scientific-calculations",
            new IndependentCalculationRequest(id, id, "wine-hue/v1", 2));
        using var query = await client.GetAsync($"/api/scientific-calculations/{id}");
        using var download = await client.GetAsync($"/api/scientific-calculations/{id}/artifact");
        using var workflowResult = await client.GetAsync($"{RunsUrl}/{id}/result");
        using var workflowResults = await client.GetAsync($"{RunsUrl}/{id}/results");
        Assert.All(new[] { submission, query, download, workflowResult, workflowResults },
            response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));

        using var configs = await client.GetAsync("/api/scientific-calculations/configs");
        Assert.Equal(HttpStatusCode.Forbidden, configs.StatusCode);

        await using var localApp = await storage.StartServerAsync(SavedSpectrumFixture(), enableResults: true);
        using var localClient = localApp.GetTestClient();
        var configList = (await localClient.GetFromJsonAsync<JsonArray>("/api/scientific-calculations/configs"))!;
        Assert.Contains(configList, item => item!["configId"]!.GetValue<string>() == "wine-colour-intensity/v1");
        Assert.Contains(configList, item => item!["configId"]!.GetValue<string>() == "wine-hue/v1");
        using var malformedId = await localClient.GetAsync("/api/scientific-calculations/not-a-guid");
        Assert.Equal(HttpStatusCode.NotFound, malformedId.StatusCode);
    }

    [PostgresRequiredFact]
    public async Task WorkflowWithoutPreparationStartsDirectlyAtPendingScanAndCompletesRegistration()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString!, managedSpectra: true);
        var boundary = new SimulatedScanBoundary();
        await using var app = await storage.StartServerAsync(boundary, enableResults: true);
        using var client = app.GetTestClient();

        var draft = (await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft"))!;
        var noPrepDef = JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Direct Chianti Scan",
              "nodes": [
                {"id":"scan","title":"可见光扫描","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{TestMethodRevisionId}}}"}},
                {"id":"colour","title":"色强计算","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Colour}}}},
                {"id":"register","title":"结果登记","typeId":"result.register","typeVersion":"1.0.0","config":{}}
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
            """)!;
        using var saved = await client.PutAsJsonAsync(WorkflowUrl + "/draft",
            new { expectedVersion = draft["version"]!.GetValue<long>(), definition = noPrepDef, positions = new JsonObject() });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var savedVersion = (await saved.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>();
        var revisionId = await PublishAsync(client, savedVersion);

        var started = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
        Assert.Equal("PendingScan", started["status"]!.GetValue<string>());
        Assert.Equal("scan", started["currentStep"]!["id"]!.GetValue<string>());
        Assert.Null(started["preparation"]);
        var runUrl = $"{RunsUrl}/{started["runId"]!.GetValue<Guid>()}";

        using var began = await client.PostAsJsonAsync(runUrl + "/scan", new { instrumentId = "chianti-simulator" });
        Assert.Equal(HttpStatusCode.OK, began.StatusCode);
        await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null);

        var completed = await WaitForStatusAsync(client, runUrl, "Completed");
        Assert.Equal("register", completed["currentStep"]!["id"]!.GetValue<string>());
        var resultsRecord = (await client.GetFromJsonAsync<JsonObject>(runUrl + "/results"))!;
        Assert.Empty(resultsRecord["confirmations"]!.AsArray());
        Assert.Single(resultsRecord["acquisitions"]!.AsArray());
        Assert.Equal(7.7, resultsRecord["results"]![0]!["result"]!["value"]!.GetValue<double>(), 10);
    }

    [PostgresRequiredFact]
    public async Task ScanObservationRejectsMismatchedMethodRevisionId()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString!);
        var boundary = new SimulatedScanBoundary { OverrideMethodRevisionId = Guid.NewGuid() };
        await using var app = await storage.StartServerAsync(boundary);
        using var client = app.GetTestClient();

        var revisionId = await PublishStandardAsync(client);
        var run = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
        var runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
        var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();
        using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
        {
            responseKey = Guid.NewGuid(),
            operatorName = "Operator Chen",
            instrumentId = "chianti-simulator",
        });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

        var mismatched = await WaitForStatusAsync(client, runUrl, "ScanNeedsAttention");
        Assert.Equal("ScanEvidenceMismatch", mismatched["scan"]!["failureCode"]!.GetValue<string>());
    }

    [PostgresRequiredFact]
    public async Task DualProcessingWorkflowComputesBothResultsOnSingleScanWithDistinctIdentities()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString!, managedSpectra: true);
        var boundary = new SimulatedScanBoundary();
        await using var app = await storage.StartServerAsync(boundary, enableResults: true);
        using var client = app.GetTestClient();

        var revisionId = await PublishDualProcessingAsync(client);
        var run = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
        var runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
        var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();

        using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
        {
            responseKey = Guid.NewGuid(),
            operatorName = "Operator Chen",
            instrumentId = "chianti-simulator",
        });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null);

        var completed = await WaitForStatusAsync(client, runUrl, "Completed");
        Assert.Equal("register", completed["currentStep"]!["id"]!.GetValue<string>());
        Assert.Single(boundary.Requests);

        var registration = (await client.GetFromJsonAsync<JsonObject>(runUrl + "/results"))!;
        var acq = Assert.Single(registration["acquisitions"]!.AsArray())!;
        var spectrumArtifactId = acq["artifactId"]!.GetValue<Guid>();
        var results = registration["results"]!.AsArray();
        Assert.Equal(2, results.Count);

        var colour = results[0]!;
        var hue = results[1]!;
        Assert.Equal("colour", colour["calculationNodeId"]!.GetValue<string>());
        Assert.Equal("workflow/chianti-colour-analysis/colour", colour["config"]!["configId"]!.GetValue<string>());
        Assert.Equal(7.7, colour["result"]!["value"]!.GetValue<double>(), 1e-12);
        Assert.Equal("Abs", colour["result"]!["unit"]!.GetValue<string>());
        Assert.Equal(spectrumArtifactId, colour["input"]!["artifactId"]!.GetValue<Guid>());

        Assert.Equal("hue", hue["calculationNodeId"]!.GetValue<string>());
        Assert.Equal("workflow/chianti-colour-analysis/hue", hue["config"]!["configId"]!.GetValue<string>());
        Assert.Equal(0.2 / 0.34, hue["result"]!["value"]!.GetValue<double>(), 1e-12);
        Assert.Null(hue["result"]!["unit"]);
        Assert.Equal(spectrumArtifactId, hue["input"]!["artifactId"]!.GetValue<Guid>());

        Assert.NotEqual(colour["calculationId"]!.GetValue<Guid>(), hue["calculationId"]!.GetValue<Guid>());
        Assert.NotEqual(colour["resultManifest"]!["artifactId"]!.GetValue<Guid>(), hue["resultManifest"]!["artifactId"]!.GetValue<Guid>());

        using var legacy = await client.GetAsync(runUrl + "/result");
        Assert.Equal(HttpStatusCode.NotFound, legacy.StatusCode);
    }

    [PostgresRequiredFact]
    public async Task SecondProcessingFailurePreservesFirstCalculationAndRawSpectrumWithoutRegistration()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString!, managedSpectra: true);
        var boundary = new SimulatedScanBoundary();
        await using var app = await storage.StartServerAsync(boundary, enableResults: true);
        using var client = app.GetTestClient();

        var revisionId = await PublishDualProcessingAsync(client);
        var run = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
        var runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
        var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();

        using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
        {
            responseKey = Guid.NewGuid(),
            operatorName = "Operator Chen",
            instrumentId = "chianti-simulator",
        });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        // A520 = 0 lets colour succeed (6.0 Abs) while hue fails division by zero.
        await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null, absorbanceAt520: 0d);

        var attention = await WaitForStatusAsync(client, runUrl, "CalculationNeedsAttention");
        Assert.Equal("hue", attention["currentStep"]!["id"]!.GetValue<string>());
        Assert.Equal("ExpressionEvaluationFailed", attention["result"]!["failureCode"]!.GetValue<string>());

        var calculations = attention["calculations"]!.AsArray();
        Assert.Equal(2, calculations.Count);
        var colourExec = Assert.Single(calculations, c => c!["nodeId"]!.GetValue<string>() == "colour")!;
        var hueExec = Assert.Single(calculations, c => c!["nodeId"]!.GetValue<string>() == "hue")!;
        Assert.Equal("Completed", colourExec["status"]!.GetValue<string>());
        Assert.Equal("NeedsAttention", hueExec["status"]!.GetValue<string>());
        Assert.Equal("ExpressionEvaluationFailed", hueExec["failureCode"]!.GetValue<string>());

        var colourCalcId = colourExec["calculationId"]!.GetValue<Guid>();
        var hueCalcId = hueExec["calculationId"]!.GetValue<Guid>();
        Assert.NotEqual(colourCalcId, hueCalcId);

        var colourCalc = await client.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{colourCalcId}");
        Assert.Equal("Completed", colourCalc!.Status);
        Assert.Equal(6.0, colourCalc.Result!.Value, 1e-12);

        var hueCalc = await client.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{hueCalcId}");
        Assert.Equal("Failed", hueCalc!.Status);
        Assert.Equal("ExpressionEvaluationFailed", hueCalc.Diagnostic!.Code);

        var acqId = attention["scan"]!["output"]!["acquisitionId"]!.GetValue<Guid>();
        using var spResp = await client.GetAsync($"/api/acquisitions/{acqId}/sp");
        Assert.Equal(HttpStatusCode.OK, spResp.StatusCode);

        using var resultsResp = await client.GetAsync(runUrl + "/results");
        Assert.Equal(HttpStatusCode.NotFound, resultsResp.StatusCode);
        using var resultResp = await client.GetAsync(runUrl + "/result");
        Assert.Equal(HttpStatusCode.NotFound, resultResp.StatusCode);
        Assert.Single(boundary.Requests);
    }

    [PostgresRequiredFact]
    public async Task DualProcessingWithReviewBlocksRegistrationUntilConfirmedAndPreservesIdempotency()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString!, managedSpectra: true);
        var boundary = new SimulatedScanBoundary();
        Guid runId;
        Guid prepWaitId;
        Guid reviewWaitId;
        string runUrl;
        string reviewConfirmUrl;

        await using (var app = await storage.StartServerAsync(boundary, enableResults: true))
        {
            using var client = app.GetTestClient();
            var revisionId = await PublishDualProcessingWithReviewAsync(client);
            var run = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
            runId = run["runId"]!.GetValue<Guid>();
            runUrl = $"{RunsUrl}/{runId}";
            prepWaitId = run["preparation"]!["waitId"]!.GetValue<Guid>();

            using var prepConfirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{prepWaitId}/confirm", new
            {
                responseKey = Guid.NewGuid(),
                operatorName = "Operator Chen",
                instrumentId = "chianti-simulator",
            });
            Assert.Equal(HttpStatusCode.OK, prepConfirmed.StatusCode);
            await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null);

            var waitingReview = await WaitForStatusAsync(client, runUrl, "WaitingForReview");
            Assert.Equal("review", waitingReview["currentStep"]!["id"]!.GetValue<string>());
            var currentWait = waitingReview["currentWait"]!;
            reviewWaitId = currentWait["waitId"]!.GetValue<Guid>();
            Assert.NotEqual(prepWaitId, reviewWaitId);
            Assert.Equal("review", currentWait["nodeId"]!.GetValue<string>());
            Assert.Equal("review", currentWait["role"]!.GetValue<string>());
            Assert.Equal("复核色强与色调结果，确认后登记。", currentWait["instruction"]!.GetValue<string>());
            Assert.Null(currentWait["receipt"]);

            var waits = waitingReview["waits"]!.AsArray();
            Assert.Equal(2, waits.Count);
            Assert.Equal("preparation", waits[0]!["role"]!.GetValue<string>());
            Assert.NotNull(waits[0]!["receipt"]);
            Assert.Equal("review", waits[1]!["role"]!.GetValue<string>());
            Assert.Null(waits[1]!["receipt"]);

            using var blockedResults = await client.GetAsync(runUrl + "/results");
            Assert.Equal(HttpStatusCode.NotFound, blockedResults.StatusCode);
            using var blockedResult = await client.GetAsync(runUrl + "/result");
            Assert.Equal(HttpStatusCode.NotFound, blockedResult.StatusCode);
        }

        // Restart Server while WaitingForReview and verify wait survival and concurrent idempotent confirmation.
        await using var restartedApp = await storage.StartServerAsync(boundary, enableResults: true);
        using var clientA = restartedApp.GetTestClient();
        using var clientB = restartedApp.GetTestClient();

        var recovered = (await clientA.GetFromJsonAsync<JsonObject>(runUrl))!;
        Assert.Equal("WaitingForReview", recovered["status"]!.GetValue<string>());
        Assert.Equal("review", recovered["currentStep"]!["id"]!.GetValue<string>());
        Assert.Equal(reviewWaitId, recovered["currentWait"]!["waitId"]!.GetValue<Guid>());
        Assert.Equal("复核色强与色调结果，确认后登记。", recovered["currentWait"]!["instruction"]!.GetValue<string>());

        using var stillBlocked = await clientA.GetAsync(runUrl + "/results");
        Assert.Equal(HttpStatusCode.NotFound, stillBlocked.StatusCode);

        // Old preparation wait cannot be re-confirmed with a different response key.
        using var stalePrepConfirm = await clientA.PostAsJsonAsync($"{runUrl}/waits/{prepWaitId}/confirm", new
        {
            responseKey = Guid.NewGuid(),
            operatorName = "Operator Chen",
        });
        Assert.Equal(HttpStatusCode.Conflict, stalePrepConfirm.StatusCode);

        reviewConfirmUrl = $"{runUrl}/waits/{reviewWaitId}/confirm";
        var reviewResponseKey = Guid.NewGuid();
        var reviewReceipts = await Task.WhenAll(
            ConfirmReviewAsync(clientA, reviewConfirmUrl, reviewResponseKey, "Reviewer Wang"),
            ConfirmReviewAsync(clientB, reviewConfirmUrl, reviewResponseKey, "Reviewer Wang"));
        Assert.True(JsonNode.DeepEquals(reviewReceipts[0], reviewReceipts[1]));
        Assert.Equal(runId, reviewReceipts[0]["runId"]!.GetValue<Guid>());
        Assert.Equal(reviewWaitId, reviewReceipts[0]["waitId"]!.GetValue<Guid>());
        Assert.Equal(reviewResponseKey, reviewReceipts[0]["responseKey"]!.GetValue<Guid>());
        Assert.Equal("Reviewer Wang", reviewReceipts[0]["operatorName"]!.GetValue<string>());
        Assert.Equal("register", reviewReceipts[0]["nextNodeId"]!.GetValue<string>());

        using var conflictOperator = await clientA.PostAsJsonAsync(reviewConfirmUrl,
            new { responseKey = reviewResponseKey, operatorName = "Other Reviewer" });
        Assert.Equal(HttpStatusCode.Conflict, conflictOperator.StatusCode);
        using var conflictKey = await clientA.PostAsJsonAsync(reviewConfirmUrl,
            new { responseKey = Guid.NewGuid(), operatorName = "Reviewer Wang" });
        Assert.Equal(HttpStatusCode.Conflict, conflictKey.StatusCode);

        var completed = await WaitForStatusAsync(clientA, runUrl, "Completed");
        Assert.Equal("register", completed["currentStep"]!["id"]!.GetValue<string>());
        Assert.Single(boundary.Requests);

        // Replaying review confirmation after Completed still returns the original receipt idempotently.
        Assert.True(JsonNode.DeepEquals(reviewReceipts[0],
            await ConfirmReviewAsync(clientA, reviewConfirmUrl, reviewResponseKey, "Reviewer Wang")));

        var registration = (await clientA.GetFromJsonAsync<JsonObject>(runUrl + "/results"))!;
        var acq = Assert.Single(registration["acquisitions"]!.AsArray())!;
        var spectrumArtifactId = acq["artifactId"]!.GetValue<Guid>();
        var results = registration["results"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(spectrumArtifactId, r!["input"]!["artifactId"]!.GetValue<Guid>()));

        var confirmations = registration["confirmations"]!.AsArray();
        Assert.Equal(2, confirmations.Count);
        Assert.Equal("prepare", confirmations[0]!["nodeId"]!.GetValue<string>());
        Assert.Equal("preparation", confirmations[0]!["role"]!.GetValue<string>());
        Assert.Equal("Operator Chen", confirmations[0]!["operatorName"]!.GetValue<string>());
        Assert.Equal("完成制样并确认样品已就绪。", confirmations[0]!["instruction"]!.GetValue<string>());
        Assert.Equal("review", confirmations[1]!["nodeId"]!.GetValue<string>());
        Assert.Equal("review", confirmations[1]!["role"]!.GetValue<string>());
        Assert.Equal("Reviewer Wang", confirmations[1]!["operatorName"]!.GetValue<string>());
        Assert.Equal("复核色强与色调结果，确认后登记。", confirmations[1]!["instruction"]!.GetValue<string>());
        Assert.NotEqual(
            confirmations[0]!["waitId"]!.GetValue<Guid>(),
            confirmations[1]!["waitId"]!.GetValue<Guid>());
    }

    [PostgresRequiredFact]
    public async Task ResultsEndpointReturnsNotFoundWhenAcquisitionSnapshotIsMissing()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString!, managedSpectra: true);
        var boundary = new SimulatedScanBoundary();
        await using var app = await storage.StartServerAsync(boundary, enableResults: true);
        using var client = app.GetTestClient();

        var revisionId = await PublishStandardAsync(client);
        var run = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
        var runUrl = $"{RunsUrl}/{run["runId"]!.GetValue<Guid>()}";
        var waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();

        using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
        {
            responseKey = Guid.NewGuid(),
            operatorName = "Operator Chen",
            instrumentId = "chianti-simulator",
        });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        await boundary.PublishSpectrumAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(), null);
        await WaitForStatusAsync(client, runUrl, "Completed");

        boundary.HideAcquisitionLookup = true;
        using var missingSnapshot = await client.GetAsync(runUrl + "/results");
        Assert.Equal(HttpStatusCode.NotFound, missingSnapshot.StatusCode);
        var error = (await missingSnapshot.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("AcquisitionSnapshotNotFound", error["code"]!.GetValue<string>());
    }

    [PostgresRequiredFact]
    public async Task ListingUnsettledScansAndPendingResultsInspectsArrayColumns()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString!, managedSpectra: true);
        var boundary = new SimulatedScanBoundary();

        // 1. Unsettled scan in scan_executions without singular scan_execution column.
        Guid scanRunId;
        await using (var app = await storage.StartServerAsync(boundary))
        {
            using var client = app.GetTestClient();
            var revisionId = await PublishStandardAsync(client);
            var started = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
            scanRunId = started["runId"]!.GetValue<Guid>();
            var waitId = started["preparation"]!["waitId"]!.GetValue<Guid>();

            var runs = app.Services.GetRequiredService<IWorkflowRuns>();
            await runs.ConfirmPreparationAsync(scanRunId, waitId, Guid.NewGuid(), "Operator Chen");
            var claimed = await runs.TryClaimScanAsync(scanRunId, new("chianti-simulator", "Chianti 仪器", "SIM-CHIANTI", true));
            Assert.NotNull(claimed);

            await storage.ClearLegacyExecutionColumnsAsync(scanRunId);
            var unsettledIds = await runs.ListUnsettledScanRunIdsAsync();
            Assert.Contains(scanRunId, unsettledIds);
        }

        // 2. CalculationNeedsAttention(FrozenVersionUnavailable) in calculation_executions without singular result_execution column.
        var interruption = new InterruptedPublication(afterPublication: false);
        Guid calcRunId;
        await using (var first = await storage.StartServerAsync(boundary, enableResults: true, enableRecovery: false,
            wrapArtifacts: interruption.Wrap))
        {
            using var client = first.GetTestClient();
            var revisionId = await PublishStandardAsync(client);
            var started = await StartRunAsync(client, await CreateSampleAsync(client), revisionId);
            calcRunId = started["runId"]!.GetValue<Guid>();
            var runUrl = $"{RunsUrl}/{calcRunId}";
            var waitId = started["preparation"]!["waitId"]!.GetValue<Guid>();
            using var confirmed = await client.PostAsJsonAsync($"{runUrl}/waits/{waitId}/confirm", new
            {
                responseKey = Guid.NewGuid(),
                operatorName = "Operator Chen",
                instrumentId = "chianti-simulator",
            });
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            await boundary.PublishSpectrumAsync(first.Services.GetRequiredService<IManagedSpectrumStorage>(), null);
            await interruption.Interrupted.Task.WaitAsync(TimeSpan.FromSeconds(8));
        }

        await using var blocked = await storage.StartServerAsync(boundary, enableResults: true, executorUnavailable: true);
        using var blockedClient = blocked.GetTestClient();
        await WaitForStatusAsync(blockedClient, $"{RunsUrl}/{calcRunId}", "CalculationNeedsAttention");
        await storage.ClearLegacyExecutionColumnsAsync(calcRunId);

        var blockedRuns = blocked.Services.GetRequiredService<IWorkflowRuns>();
        var pendingIds = await blockedRuns.ListPendingResultRunIdsAsync();
        Assert.Contains(calcRunId, pendingIds);
        var work = await blockedRuns.GetPendingResultWorkAsync(calcRunId);
        Assert.NotNull(work);
    }

    private sealed class AlteredRead(ICalculationArtifactStore store, Predicate<Guid> matches, bool corrupt) : ICalculationArtifactStore
    {
        public Task<(CalculationResultManifest Manifest, byte[] Content)?> ReadAsync(Guid id, CancellationToken ct) =>
            !matches(id) ? store.ReadAsync(id, ct) : corrupt
                ? throw new InvalidDataException("Simulated integrity failure at the artifact storage boundary.")
                : Task.FromResult<(CalculationResultManifest, byte[])?>(null);

        public Task<CalculationResultManifest> CommitAsync(Guid id, byte[] content, CancellationToken ct) =>
            store.CommitAsync(id, content, ct);
    }

    private sealed class BeforeArtifactRead(ICalculationArtifactStore store, Func<Guid, CancellationToken, Task> check) : ICalculationArtifactStore
    {
        public async Task<(CalculationResultManifest Manifest, byte[] Content)?> ReadAsync(Guid id, CancellationToken ct)
        {
            await check(id, ct);
            return await store.ReadAsync(id, ct);
        }

        public Task<CalculationResultManifest> CommitAsync(Guid id, byte[] content, CancellationToken ct) =>
            store.CommitAsync(id, content, ct);
    }

    private sealed class HideArtifactAfterCommit(ICalculationArtifactStore store) : ICalculationArtifactStore
    {
        private Guid? committedId;

        public Task<(CalculationResultManifest Manifest, byte[] Content)?> ReadAsync(Guid id, CancellationToken ct) =>
            id == committedId ? Task.FromResult<(CalculationResultManifest, byte[])?>(null) : store.ReadAsync(id, ct);

        public async Task<CalculationResultManifest> CommitAsync(Guid id, byte[] content, CancellationToken ct)
        {
            var manifest = await store.CommitAsync(id, content, ct);
            committedId = id;
            return manifest;
        }
    }

    private static async Task<CalculationExecution> SubmitCalculationAsync(HttpClient client, IndependentCalculationRequest request)
    {
        using var response = await client.PostAsJsonAsync("/api/scientific-calculations", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CalculationExecution>())!;
    }

    private static SimulatedScanBoundary SavedSpectrumFixture()
    {
        var now = DateTimeOffset.UtcNow;
        return new()
        {
            Acquisition = new(Guid.NewGuid(), Guid.NewGuid(), "chianti-simulator", Guid.NewGuid(), null,
                new(780, 380, 1, 1, 401, "PassiveScan", 1, "test-digest"), SpectrumCoverageState.None, 0, 401,
                null, AcquisitionState.Running, null, 1, now, now),
        };
    }

    private sealed class PostgresRequiredFactAttribute : FactAttribute
    {
        public PostgresRequiredFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")))
            {
                Skip = "FLOWPILOT_TEST_POSTGRES is required.";
            }
        }
    }

    private sealed class PostgresRequiredTheoryAttribute : TheoryAttribute
    {
        public PostgresRequiredTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")))
            {
                Skip = "FLOWPILOT_TEST_POSTGRES is required.";
            }
        }
    }

    private static async Task VerifyRecoveryAsync(WorkflowRunTestStorage storage, SimulatedScanBoundary boundary,
        IndependentCalculationRequest request, bool afterPublication)
    {
        CalculationExecution accepted;
        var failure = new InterruptedPublication(afterPublication);
        await using (var interrupted = await storage.StartServerAsync(boundary, enableResults: true, enableRecovery: false,
            wrapArtifacts: failure.Wrap))
        {
            using var client = interrupted.GetTestClient();
            using var submitted = await client.PostAsJsonAsync("/api/scientific-calculations", request);
            Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
            accepted = (await submitted.Content.ReadFromJsonAsync<CalculationExecution>())!;
            Assert.Equal("Accepted", accepted.Status);
            Assert.Equal("RetryScheduled", accepted.Recovery!.State);
            Assert.Equal(failure.CalculationId, accepted.CalculationId);
            if (afterPublication)
            {
                Assert.NotNull(failure.Receipt);
            }

            var pending = await client.GetFromJsonAsync<CalculationExecution>($"/api/scientific-calculations/{accepted.CalculationId}");
            Assert.Equal("Accepted", pending!.Status);
            Assert.Null(pending.ResultManifest);
        }

        var url = $"/api/scientific-calculations/{accepted.CalculationId}";
        if (!afterPublication)
        {
            await using var missingVersion = await storage.StartServerAsync(boundary, enableResults: true,
                spectrumUnavailable: true, executorUnavailable: true);
            using var blockedClient = missingVersion.GetTestClient();
            var blocked = await WaitForCalculationAsync(blockedClient, url, item => item.Recovery?.State == "Blocked");
            Assert.Equal("Accepted", blocked.Status);
            Assert.Equal("FrozenVersionUnavailable", blocked.Recovery!.Diagnostic.Code);
            Assert.Null(blocked.ResultManifest);
        }

        await using var restarted = await storage.StartServerAsync(boundary, enableResults: true,
            spectrumUnavailable: afterPublication, executorUnavailable: afterPublication);
        using var history = restarted.GetTestClient();
        var settled = await WaitForCalculationAsync(history, url, item => item.Status == "Completed");
        Assert.Equal(accepted.CalculationId, settled.CalculationId);
        Assert.Equal(request.RequestId, settled.RequestId);
        Assert.Equal(accepted.Input, settled.Input);
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(accepted.Config), JsonSerializer.SerializeToNode(settled.Config)));
        Assert.Equal(7.7, settled.Result!.Value, 10);
        Assert.Null(settled.Recovery);
        var provenance = settled.Provenance!;
        Assert.Equal(settled.CalculationId, provenance.CalculationId);
        Assert.NotEqual(Guid.Empty, provenance.AttemptId);
        Assert.Equal("finite-binary64/as-written/v1", provenance.NumericPolicy);
        var executed = Assert.Single(provenance.Steps);
        Assert.Equal("expression", executed.ProcessorId);
        Assert.StartsWith("7.7.0", executed.ParserVersion);
        if (failure.Receipt is { } receipt)
        {
            Assert.Equal(receipt, settled.ResultManifest);
            Assert.Equal(failure.AttemptId, provenance.AttemptId);
        }
        using var replay = await history.PostAsJsonAsync("/api/scientific-calculations", request);
        var replayed = (await replay.Content.ReadFromJsonAsync<CalculationExecution>())!;
        Assert.Equal(settled.CalculationId, replayed.CalculationId);
        Assert.Equal(settled.ResultManifest, replayed.ResultManifest);
    }

    private static async Task<CalculationExecution> WaitForCalculationAsync(HttpClient client, string url,
        Predicate<CalculationExecution> ready, TimeSpan? wait = null)
    {
        using var timeout = new CancellationTokenSource(wait ?? TimeSpan.FromSeconds(12));
        while (true)
        {
            var item = (await client.GetFromJsonAsync<CalculationExecution>(url, timeout.Token))!;
            if (ready(item))
            {
                return item;
            }
            await Task.Delay(50, timeout.Token);
        }
    }

    private sealed class InterruptedPublication(bool afterPublication)
    {
        private readonly bool _afterPublication = afterPublication;
        public Guid? CalculationId { get; private set; }
        public CalculationResultManifest? Receipt { get; private set; }
        public Guid? AttemptId { get; private set; }
        public TaskCompletionSource<Guid> Interrupted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ICalculationArtifactStore Wrap(ICalculationArtifactStore store) => new Boundary(this, store);

        private sealed class Boundary(InterruptedPublication fault, ICalculationArtifactStore store) : ICalculationArtifactStore
        {
            public Task<(CalculationResultManifest Manifest, byte[] Content)?> ReadAsync(Guid id, CancellationToken ct)
            {
                fault.CalculationId = id;
                if (!fault._afterPublication)
                {
                    fault.Interrupted.TrySetResult(id);
                    throw new IOException("Simulated storage interruption after HTTP acceptance.");
                }
                return store.ReadAsync(id, ct);
            }

            public async Task<CalculationResultManifest> CommitAsync(Guid id, byte[] content, CancellationToken ct)
            {
                if (fault._afterPublication)
                {
                    fault.Receipt = await store.CommitAsync(id, content, ct);
                    fault.AttemptId = JsonSerializer.Deserialize<CalculationResult>(content, JsonSerializerOptions.Web)?.Provenance?.AttemptId;
                }

                fault.Interrupted.TrySetResult(id);
                throw new IOException("Simulated loss of the publication acknowledgement.");
            }
        }
    }

    private sealed class UnavailableCalculationSpectrum : ICalculationSpectrumSource
    {
        public Task<FrozenSpectrum> ReadAsync(Guid artifactId, double? pathLengthMm, WorkflowCalculationOrigin? workflow,
            CancellationToken ct) => throw new IOException("Simulated unavailable spectrum storage after publication.");
    }

    private static async Task<JsonObject> WaitForStatusAsync(HttpClient client, string runUrl, string status, TimeSpan? wait = null)
    {
        using var timeout = new CancellationTokenSource(wait ?? TimeSpan.FromSeconds(8));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        do
        {
            var run = (await client.GetFromJsonAsync<JsonObject>(runUrl, timeout.Token))!;
            if (run["status"]?.GetValue<string>() == status)
            {
                return run;
            }
        }
        while (await timer.WaitForNextTickAsync(timeout.Token));

        throw new InvalidOperationException($"The run did not reach status {status}.");
    }

    private static async Task<JsonObject> ConfirmAsync(HttpClient client, string confirmationUrl, Guid responseKey)
    {
        using var response = await client.PostAsJsonAsync(confirmationUrl, new { responseKey, operatorName = "Operator Chen" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task<JsonObject> ConfirmReviewAsync(
        HttpClient client, string confirmationUrl, Guid responseKey, string operatorName)
    {
        using var response = await client.PostAsJsonAsync(confirmationUrl, new { responseKey, operatorName });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private static async Task<Guid> CreateSampleAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync(SamplesUrl, new { name = "Chianti 1" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonObject>())!["sampleId"]!.GetValue<Guid>();
    }

    private static async Task<Guid> PublishStandardAsync(HttpClient client)
    {
        var draft = (await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft"))!;
        var definition = draft["definition"]!.AsObject();
        var scanNode = definition["nodes"]!.AsArray().Single(node => node!["typeId"]!.GetValue<string>() == "measurement.scan")!;
        if (scanNode["config"]!["methodRevisionId"]?.GetValue<string?>() is null)
        {
            scanNode["config"]!["methodRevisionId"] = TestMethodRevisionId.ToString();
            definition["nodes"]![2]!["config"] = JsonNode.Parse(WorkflowFormulaFixtures.Colour);
            using var saved = await client.PutAsJsonAsync(WorkflowUrl + "/draft",
                new { expectedVersion = draft["version"]!.GetValue<long>(), definition, positions = draft["positions"] });
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var updated = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
            return await PublishAsync(client, updated["version"]!.GetValue<long>());
        }

        return await PublishAsync(client, draft["version"]!.GetValue<long>());
    }

    private static async Task<Guid> PublishDualProcessingAsync(HttpClient client, bool inline = false)
    {
        var draft = (await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft"))!;
        var definition = JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Chianti Dual Analysis",
              "nodes": [
                {"id":"prepare","title":"制样确认","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"完成制样并确认样品已就绪。"}},
                {"id":"scan","title":"可见光扫描","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{TestMethodRevisionId}}}"}},
                {"id":"colour","title":"色强计算","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Colour}}}},
                {"id":"hue","title":"色调计算","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Hue}}}},
                {"id":"register","title":"结果登记","typeId":"result.register","typeVersion":"1.0.0","config":{}}
              ],
              "edges": [
                {"id":"e1","source":"prepare","target":"scan"},
                {"id":"e2","source":"scan","target":"colour"},
                {"id":"e3","source":"colour","target":"hue"},
                {"id":"e4","source":"hue","target":"register"}
              ],
              "bindings": [
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"colour","portId":"spectrum"}},
                {"from":{"nodeId":"scan","portId":"spectrum"},"to":{"nodeId":"hue","portId":"spectrum"}},
                {"from":{"nodeId":"colour","portId":"result"},"to":{"nodeId":"register","portId":"results"}},
                {"from":{"nodeId":"hue","portId":"result"},"to":{"nodeId":"register","portId":"results"}}
              ]
            }
            """)!;
        if (inline)
        {
            definition["nodes"]![2]!["config"] = JsonNode.Parse("""
                {"numericVariables":[],"steps":[
                 {"name":"A520","expression":"YVal(520)","registerResult":false},
                 {"name":"A620","expression":"YVal([Spectrum], 620)","registerResult":false},
                 {"name":"Diff","expression":"[A520] - [A620]","registerResult":true}]}
                """);
            definition["nodes"]![3]!["config"] = JsonNode.Parse("""
                {"numericVariables":[],"steps":[{"name":"Point","expression":"YVal([Spectrum], 520)","unit":"Abs","registerResult":true}]}
                """);
        }
        using var saved = await client.PutAsJsonAsync(WorkflowUrl + "/draft",
            new { expectedVersion = draft["version"]!.GetValue<long>(), definition, positions = draft["positions"] });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var updated = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
        return await PublishAsync(client, updated["version"]!.GetValue<long>());
    }

    private static async Task<Guid> PublishDualProcessingWithReviewAsync(HttpClient client)
    {
        var draft = (await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft"))!;
        var definition = JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Chianti V2 With Review",
              "nodes": [
                {"id":"prepare","title":"制样确认","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"完成制样并确认样品已就绪。","role":"preparation"}},
                {"id":"scan","title":"可见光扫描","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{TestMethodRevisionId}}}"}},
                {"id":"colour","title":"色强计算","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Colour}}}},
                {"id":"hue","title":"色调计算","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Hue}}}},
                {"id":"review","title":"结果复核","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"复核色强与色调结果，确认后登记。","role":"review"}},
                {"id":"register","title":"结果登记","typeId":"result.register","typeVersion":"1.0.0","config":{}}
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
            """)!;
        using var saved = await client.PutAsJsonAsync(WorkflowUrl + "/draft",
            new { expectedVersion = draft["version"]!.GetValue<long>(), definition, positions = draft["positions"] });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var updated = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
        return await PublishAsync(client, updated["version"]!.GetValue<long>());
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

    private sealed class SimulatedScanBoundary :
        IWorkstationInstrumentService, IInstrumentRegistrationService, IMeasurementAcquisitionService
    {
        private static readonly RegisteredInstrument Instrument = new(
            "chianti-simulator", "Chianti 仪器", "Lambda 35 Peak", "SIM-CHIANTI", "127.0.0.1", 7000, true, ProtocolModel: "GA");

        public System.Collections.Concurrent.ConcurrentQueue<StartAcquisitionRequest> Requests { get; } = new();
        public volatile AcquisitionRecord? Acquisition;
        public volatile bool ArtifactReadable;
        public bool LoseAdmissionResponse { get; init; }
        public volatile bool HideAcquisitionLookup;
        public Func<StartAcquisitionRequest, AcquisitionRecord, CancellationToken, Task>? Dispatch { get; init; }
        public Func<CancellationToken, Task<StartAcquisitionResult>>? AdmissionOverride { get; init; }
        public Guid? OverrideMethodRevisionId { get; init; }
        public double[]? FrozenValues { get; init; }
        private ArtifactRecord? _publishedArtifact;
        private byte[]? _publishedContent;

        public async Task PublishSpectrumAsync(IManagedSpectrumStorage storage, string? inputProblem, double? absorbanceAt520 = null)
        {
            var acquisition = Acquisition ?? throw new InvalidOperationException("Start the scan before publishing.");
            var wavelengths = Enumerable.Range(0, 401).Select(index => 780d - index).ToArray();
            var values = FrozenValues ?? new double[401];
            if (FrozenValues is null)
            {
                values[360] = 0.2;
                values[260] = absorbanceAt520 ?? 0.34;
                values[160] = 1;
            }
            if (inputProblem == "MissingWavelength")
            {
                wavelengths[260] = 520.25;
            }

            if (inputProblem == "DuplicateWavelength")
            {
                wavelengths[261] = 520;
            }

            var operationId = acquisition.OperationId!.Value;
            const string stream = "spectrum";
            await storage.EnsureCommitOperationAsync(new(operationId, operationId));
            var points = wavelengths.Zip(values, (wave, value) => new SpectrumChunkPoint(wave, value)).ToArray();
            var received = await storage.ReceiveChunkAsync(new(operationId, operationId, stream, 0, 0, points));
            Assert.Equal(ChunkReceiveStatus.Accepted, received.Status);
            var published = await storage.SealAndPublishAsync(new(operationId, stream, false, new()
            {
                SpectrumId = acquisition.AcquisitionId.ToString(),
                YUnitType = inputProblem == "WrongUnit" ? SpUnitType.PercentTransmittance : SpUnitType.Absorbance,
                AcquisitionMetadata = new()
                {
                    InstrumentId = acquisition.InstrumentId,
                    AcquisitionId = acquisition.AcquisitionId.ToString(),
                    OperationId = operationId.ToString(),
                    ReceivedPointCount = 401,
                    ExpectedPointCount = 401,
                },
            }, ExpectedChunkCount: 1, ExpectedPointCount: 401));
            Assert.True(published.Status == SealAndPublishStatus.Committed, published.DiagnosticMessage);
            _publishedArtifact = published.Receipt!.Artifact;
            _publishedContent = (await storage.ReadArtifactBytesAsync(_publishedArtifact.ArtifactId))!.Value.Content;
            Acquisition = acquisition with
            {
                State = AcquisitionState.Completed,
                CoverageState = SpectrumCoverageState.Full,
                ReceivedPointCount = 401,
                ArtifactId = inputProblem == "WrongArtifact" ? Guid.NewGuid() : _publishedArtifact.ArtifactId,
            };
            ArtifactReadable = true;
        }

        public WorkstationInstrumentSelection Selection { get; set; } = new(Instrument.InstrumentId, null);
        public Func<CancellationToken, Task>? BeforeSelection { get; init; }
        public bool RegistrationUnavailable { get; set; }

        public async Task<TResult> WithSelectionAsync<TResult>(Func<WorkstationInstrumentSelection, Task<TResult>> action, CancellationToken ct)
        {
            if (BeforeSelection is not null)
            {
                await BeforeSelection(ct);
            }

            return await action(Selection);
        }

        public Task<RegisteredInstrument?> FindAsync(string instrumentId, CancellationToken ct) =>
            Task.FromResult<RegisteredInstrument?>(!RegistrationUnavailable && instrumentId == Instrument.InstrumentId ? Instrument : null);

        public async Task<StartAcquisitionResult> StartAcquisitionAsync(StartAcquisitionRequest request, CancellationToken ct)
        {
            Requests.Enqueue(request);
            if (AdmissionOverride is not null)
            {
                return await AdmissionOverride(ct);
            }

            var method = new PassiveScanMethodSnapshot(request.StartWavelengthNm, request.EndWavelengthNm,
                request.IntervalNm, request.ScanSpeedCode, 401, "PassiveScan", 1, "test-digest",
                SourceKind: "PublishedMethod",
                MethodId: TestMethodId,
                MethodCode: "CHIANTI-VIS",
                MethodName: "Chianti Visible",
                MethodRevisionId: OverrideMethodRevisionId ?? request.MethodRevisionId,
                MethodRevisionNumber: 1,
                MeasurementMode: "Absorbance",
                ResultUnit: "A");
            var now = DateTimeOffset.UtcNow;
            var acquisition = new AcquisitionRecord(Guid.NewGuid(), Guid.NewGuid(), request.InstrumentId!, Guid.NewGuid(),
                request.SampleLabel, method, SpectrumCoverageState.None, 0, 401, null, AcquisitionState.Running, null, 1, now, now);
            if (Dispatch is not null)
            {
                await Dispatch(request, acquisition, ct);
            }
            Acquisition = acquisition;
            if (LoseAdmissionResponse)
            {
                throw new IOException("Simulated loss of the admission response after acceptance.");
            }

            return new(StartAcquisitionStatus.Accepted, acquisition);
        }

        public Task<AcquisitionRecord?> GetAcquisitionAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(!HideAcquisitionLookup && Acquisition is { } acquisition && acquisition.AcquisitionId == id ? acquisition : null);

        public Task<AcquisitionRecord?> GetAcquisitionByIdempotencyKeyAsync(string key, CancellationToken ct) =>
            Task.FromResult(!HideAcquisitionLookup && Requests.TryPeek(out var request) && request.IdempotencyKey == key ? Acquisition : null);

        public Task<ArtifactDownloadResult?> GetArtifactDownloadAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<ArtifactDownloadResult?>(ArtifactReadable &&
                Acquisition is { ArtifactId: { } artifactId } acquisition && acquisition.AcquisitionId == id
                    ? new(artifactId, $"{artifactId}.sp", _publishedArtifact?.ContentSha256 ?? "test-sha256", _publishedContent ?? [1])
                    : null);

        public Task InitializeAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task SynchronizeHostAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<InstrumentSelectionResult> SelectAsync(string? instrumentId, CancellationToken ct) => throw new NotSupportedException();
        public Task<InstrumentSelectionResult> SetDefaultAsync(string instrumentId, CancellationToken ct) => throw new NotSupportedException();
        public Task<InstrumentSelectionResult> ArchiveRegistrationAsync(string instrumentId, CancellationToken ct) => throw new NotSupportedException();
        public Task<InstrumentConnectionTestResult> TestConnectionAsync(InstrumentConnectionTest input, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<InstrumentRegistrationResult> UpdateRegistrationAsync(string instrumentId, UpdateInstrument input, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<RegisteredInstrument>> ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<InstrumentRegistrationResult> RegisterAsync(RegisterInstrument input, CancellationToken ct) => throw new NotSupportedException();
        public Task<InstrumentRegistrationResult> UpdateAsync(string instrumentId, UpdateInstrument input, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<StopAcquisitionResult> StopAcquisitionAsync(Guid id, string? reason, CancellationToken ct) => throw new NotSupportedException();
        public Task<AcquisitionListResult> ListAcquisitionsAsync(int limit, int offset, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, AcquisitionRecord>> GetAcquisitionsByOperationIdsAsync(IReadOnlyList<Guid> ids, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<AcquisitionSpectrumResult?> GetSpectrumAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> AdvancePendingAcquisitionsOnceAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class WorkflowRunTestStorage(string connectionString) : IAsyncDisposable
    {
        private readonly string _workflowSchema = "workflow_test_" + Guid.NewGuid().ToString("N");
        private readonly string _samplesSchema = "samples_test_" + Guid.NewGuid().ToString("N");
        private readonly string _processingSchema = "processing_test_" + Guid.NewGuid().ToString("N");
        private readonly string _scientificDataSchema = "scientific_data_test_" + Guid.NewGuid().ToString("N");
        private readonly string _storageRoot = Path.Combine(Path.GetTempPath(), $"fp-s3-spectra-{Guid.NewGuid():N}");

        public static async Task<WorkflowRunTestStorage> CreateAsync(string connectionString, bool managedSpectra = false)
        {
            var storage = new WorkflowRunTestStorage(connectionString);
            try
            {
                await storage.ApplyMigrationAsync("0003_workflow.sql");
                await storage.ApplyMigrationAsync("0004_samples.sql");
                await storage.ApplyMigrationAsync("0005_processing.sql");
                await storage.ExecuteAsync($"CREATE SCHEMA {storage._scientificDataSchema};");
                await storage.ApplyMigrationAsync("0001_server.sql");
                if (managedSpectra)
                    await storage.ApplyMigrationAsync("0001_server.sql", useOriginalSchemas: true);
                return storage;
            }
            catch
            {
                await storage.DisposeAsync();
                throw;
            }
        }

        private async Task ApplyMigrationAsync(string fileName, bool useOriginalSchemas = false)
        {
            var assembly = typeof(WorkflowEndpoints).Assembly;
            var migration = Assert.Single(assembly.GetManifestResourceNames(),
                name => name.EndsWith($".Persistence.Migrations.{fileName}", StringComparison.Ordinal));
            using var stream = assembly.GetManifestResourceStream(migration)!;
            using var reader = new StreamReader(stream);
            var sql = await reader.ReadToEndAsync();
            if (fileName == "0001_server.sql")
            {
                if (useOriginalSchemas)
                {
                    await using var connection = new NpgsqlConnection(connectionString);
                    if (await connection.ExecuteScalarAsync<bool>("SELECT to_regclass('scientific_data.artifacts') IS NOT NULL"))
                        return;
                }
                else
                {
                    sql = string.Join("\n", sql.ReplaceLineEndings("\n").Split("\n\n")
                        .Where(block => block.Contains("scientific_data.calculation_artifacts", StringComparison.Ordinal)));
                }
            }
            if (!useOriginalSchemas)
            {
                sql = sql.Replace("SCHEMA workflow;", $"SCHEMA {_workflowSchema};", StringComparison.Ordinal)
                    .Replace("workflow.", _workflowSchema + ".", StringComparison.Ordinal)
                    .Replace("SCHEMA samples;", $"SCHEMA {_samplesSchema};", StringComparison.Ordinal)
                    .Replace("samples.", _samplesSchema + ".", StringComparison.Ordinal)
                    .Replace("SCHEMA scientific_processing;", $"SCHEMA {_processingSchema};", StringComparison.Ordinal)
                    .Replace("scientific_processing.", _processingSchema + ".", StringComparison.Ordinal)
                    .Replace("scientific_data.", _scientificDataSchema + ".", StringComparison.Ordinal);
            }
            await ExecuteAsync(sql);
        }

        public async Task<WebApplication> StartServerAsync(SimulatedScanBoundary? boundary = null, bool enableResults = false,
            bool enableRecovery = true, bool spectrumUnavailable = false,
            bool executorUnavailable = false, IPAddress? remoteAddress = null,
            Func<ICalculationArtifactStore, ICalculationArtifactStore>? wrapArtifacts = null, string environmentName = "Development")
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _workflowSchema, Pooling = false };
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environmentName });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton<IWorkflowDependencyLookup>(sp =>
                new TestWorkflowDependencyLookup(enableResults ? sp.GetRequiredService<IScientificCalculations>() : null));
            builder.Services.AddSingleton<IWorkflowFormulaValidator, FlowPilot.Server.Integration.WorkflowFormulaAdapter>();
            builder.Services.AddWorkflowPersistence(new WorkflowPersistenceOptions
            {
                ConnectionString = settings.ConnectionString,
            });
            settings.SearchPath = _samplesSchema;
            builder.Services.AddSamplesPersistence(new SamplesPersistenceOptions
            {
                ConnectionString = settings.ConnectionString,
                AnalysisSchema = _samplesSchema,
            });
            builder.Services.AddSingleton<IWorkflowSampleInputStore, FlowPilot.Server.Integration.WorkflowSampleInputStoreAdapter>();
            settings.SearchPath = _processingSchema;
            if (executorUnavailable)
            {
                builder.Services.AddScientificCalculationsWithoutProcessors(settings.ConnectionString);
            }
            else
            {
                builder.Services.AddScientificProcessingPersistence(new ScientificProcessingPersistenceOptions
                {
                    ConnectionString = settings.ConnectionString,
                });
            }
            settings.SearchPath = _scientificDataSchema;
            builder.Services.AddCalculationArtifactStorage(new CalculationArtifactStorageOptions
            {
                ConnectionString = settings.ConnectionString,
            });
            builder.Services.AddSingleton<ICalculationArtifactStore>(sp =>
            {
                var artifacts = new ManagedCalculationArtifactStore(sp.GetRequiredService<ICalculationArtifactStorage>());
                return wrapArtifacts?.Invoke(artifacts) ?? artifacts;
            });
            if (enableResults && boundary is not null)
            {
                if (spectrumUnavailable)
                {
                    builder.Services.AddSingleton<ICalculationSpectrumSource, UnavailableCalculationSpectrum>();
                }
                else
                {
                    builder.Services.AddSingleton<ICalculationSpectrumSource, ManagedCalculationSpectrumSource>();
                }
                builder.Services.AddScientificDataManagedStorage(new()
                {
                    ConnectionString = connectionString,
                    StorageRoot = _storageRoot,
                }, allowDevelopmentUnverifiedWindowsPublication: true);
                builder.Services.AddSingleton<IWorkflowCalculationEvidenceReader, WorkflowCalculationEvidenceReaderAdapter>();
                builder.Services.AddHostedService(sp => new WorkflowResultCoordinator(
                    sp.GetRequiredService<FlowPilot.Modules.Workflow.Contracts.IWorkflowRuns>(),
                    sp.GetRequiredService<IScientificCalculations>(),
                    sp.GetRequiredService<IWorkflowResultTransitions>(),
                    sp.GetRequiredService<ILogger<WorkflowResultCoordinator>>()));
                if (enableRecovery)
                {
                    builder.Services.AddHostedService<ScientificCalculationRecovery>();
                }
            }
            if (boundary is not null)
            {
                builder.Configuration["FlowPilot:Workflows:Chianti:SimulatorSerialNumber"] = "SIM-CHIANTI";
                builder.Services.AddSingleton<IWorkstationInstrumentService>(boundary);
                builder.Services.AddSingleton<IInstrumentRegistrationService>(boundary);
                builder.Services.AddSingleton<IMeasurementAcquisitionService>(boundary);
                builder.Services.AddSingleton<WorkflowScanCoordinator>();
                builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkflowScanCoordinator>());
            }
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.Connection.RemoteIpAddress = remoteAddress ?? IPAddress.Loopback;
                await next(context);
            });
            app.MapWorkflowApi();
            app.MapSamplesApi();
            app.MapWorkflowRunApi();
            app.MapAcquisitionApi();
            app.MapScientificCalculationApi();
            await app.StartAsync();
            return app;
        }

        public async ValueTask DisposeAsync() => await ExecuteAsync(
            $"DROP SCHEMA IF EXISTS {_workflowSchema}, {_samplesSchema}, {_processingSchema}, {_scientificDataSchema} CASCADE;");

        public Task VerifyWorkflowStorageAsync() =>
            WorkflowModule.VerifyWorkflowStorageAsync(new NpgsqlConnectionStringBuilder(connectionString)
            {
                SearchPath = _workflowSchema,
                Pooling = false,
            }.ConnectionString);

        public async Task SeedSampleFieldsAsync(Guid revisionId)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($$"""
                UPDATE {{_workflowSchema}}.definition_revisions
                SET execution_plan = jsonb_set(execution_plan, '{sampleFields}',
                    '[{"name":"PathLength","type":"number","unit":"mm"},{"name":"Factor","type":"number","unit":null}]'::jsonb)
                WHERE revision_id = @revision;
                """, connection);
            command.Parameters.AddWithValue("revision", revisionId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        public Task SeedLegacyPlanAsync() => ExecuteAsync($"""
            UPDATE {_workflowSchema}.definition_revisions SET execution_plan = execution_plan - 'formatVersion';
            """);

        public Task SeedLegacyCatalogSnapshotAsync() => ExecuteAsync($$"""
            UPDATE {{_workflowSchema}}.definition_revisions SET execution_plan = jsonb_set(execution_plan,
                '{steps,2,processing}', '{"configId":"wine-colour-intensity/v1","displayName":"Wine colour",
                "formulaRevision":"wine-colour-intensity/v1","outputUnit":"Abs","pathlengthMm":2}');
            """);

        public Task SeedLegacyDraftAsync() => ExecuteAsync($$"""
            UPDATE {{_workflowSchema}}.definition_drafts SET format_version = NULL, definition = jsonb_set(
                definition, '{nodes,2,config}', '{"expression":"[A420]", "bindings":[{"name":"A420","wavelengthNm":420}]}'::jsonb);
            """);

        public Task AssertLegacyRecordsRemainAsync() => ExecuteAsync($$"""
            DO $$ BEGIN
                IF (SELECT count(*) FROM {{_workflowSchema}}.runs WHERE status = 'WaitingForPreparation') <> 1
                    OR (SELECT count(*) FROM {{_workflowSchema}}.definition_revisions WHERE NOT (execution_plan ? 'formatVersion')) <> 1
                    OR (SELECT count(*) FROM {{_workflowSchema}}.definition_drafts
                        WHERE format_version IS NULL AND definition #>> '{nodes,2,config,expression}' = '[A420]') <> 1
                THEN RAISE EXCEPTION 'Expected legacy workflow data and pending responsibility to remain untouched';
                END IF;
            END $$;
            """);

        public Task RemoveCalculationProvenanceAsync(Guid calculationId) => ExecuteAsync($"""
            UPDATE {_processingSchema}.calculation_executions
            SET settlement = settlement - 'provenance'
            WHERE calculation_id = '{calculationId:D}';
            """);

        public Task DeleteConfirmedSampleInputAsync(Guid runId) => ExecuteAsync($"""
            DELETE FROM {_samplesSchema}.confirmed_sample_inputs
            WHERE run_id = '{runId:D}';
            """);

        public Task CorruptConfirmedSampleInputFieldAsync(Guid runId) => ExecuteAsync($$"""
            UPDATE {{_samplesSchema}}.confirmed_sample_inputs
            SET fields = jsonb_set(fields, '{0,unit}', '"cm"')
            WHERE run_id = '{{runId:D}}';
            """);

        public Task SwapCalculationFunctionsAsync(Guid calculationId) => ExecuteAsync($$"""
            UPDATE {{_processingSchema}}.calculation_executions
            SET settlement = jsonb_set(
                jsonb_set(settlement, '{provenance,steps,0,functions}', settlement #> '{provenance,steps,1,functions}'),
                '{provenance,steps,1,functions}', settlement #> '{provenance,steps,0,functions}')
            WHERE calculation_id = '{{calculationId:D}}';
            """);

        public Task CorruptCalculationSampleInputAsync(Guid calculationId, bool settled, string field)
        {
            var column = settled ? "settlement" : "basis";
            var path = field is "unit" or "value" ? $"input,sampleInput,fields,0,{field}" : $"input,sampleInput,{field}";
            var json = field switch
            {
                "unit" => "\"cm\"",
                "value" => "3",
                _ => JsonSerializer.Serialize(Guid.NewGuid()),
            };
            return ExecuteAsync($$"""
                UPDATE {{_processingSchema}}.calculation_executions
                SET {{column}} = jsonb_set({{column}}, '{{{path}}}', '{{json}}')
                WHERE calculation_id = '{{calculationId:D}}';
                """);
        }

        public Task RejectFirstCalculationSettlementAsync() => ExecuteAsync($"""
            CREATE SEQUENCE {_processingSchema}.settlement_attempt;
            CREATE FUNCTION {_processingSchema}.reject_first_settlement() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF nextval('{_processingSchema}.settlement_attempt') = 1 THEN
                    RAISE EXCEPTION 'Simulated settlement serialization failure' USING ERRCODE = '40001';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER reject_first_settlement BEFORE UPDATE OF settlement
                ON {_processingSchema}.calculation_executions FOR EACH ROW
                WHEN (NEW.settlement IS NOT NULL) EXECUTE FUNCTION {_processingSchema}.reject_first_settlement();
            """);

        public async Task AssertCalculationRowIsUnlockedAsync(Guid calculationId, CancellationToken ct)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand(
                $"SELECT calculation_id FROM {_processingSchema}.calculation_executions WHERE calculation_id = @id FOR UPDATE NOWAIT;",
                connection);
            command.Parameters.AddWithValue("id", calculationId);
            Assert.Equal(calculationId, await command.ExecuteScalarAsync(ct));
        }

        private sealed class TestWorkflowDependencyLookup(IScientificCalculations? calculations) : IWorkflowDependencyLookup
        {
            public Task<WorkflowMethodLookupResult> LookupMethodRevisionAsync(Guid methodRevisionId, CancellationToken ct = default) =>
                Task.FromResult(methodRevisionId == TestMethodRevisionId
                    ? new WorkflowMethodLookupResult(WorkflowMethodLookupStatus.Published,
                        new WorkflowScan(TestMethodRevisionId, TestMethodId, "CHIANTI-VIS", "Chianti Visible", 1,
                            780, 380, 1, 7, "Absorbance", "A", 401))
                    : new WorkflowMethodLookupResult(WorkflowMethodLookupStatus.NotFound));

            public Task<WorkflowProcessingConfigSummary?> LookupProcessingConfigAsync(string configId, CancellationToken ct = default)
            {
                if (calculations is not null)
                {
                    var found = calculations.FindPublishedConfig(configId);
                    return Task.FromResult<WorkflowProcessingConfigSummary?>(found is null
                        ? null
                        : new(found.ConfigId, found.DisplayName, found.FormulaRevision, found.OutputUnit, found.ReferencePathLengthMm));
                }

                return Task.FromResult<WorkflowProcessingConfigSummary?>(configId switch
                {
                    "wine-colour-intensity/v1" => new("wine-colour-intensity/v1", "红酒色强 (v1)", "wine-colour-intensity/v1", "Abs", 10),
                    "wine-hue/v1" => new("wine-hue/v1", "红酒色调 (v1)", "wine-hue/v1", "1", 10),
                    _ => null,
                });
            }
        }

        public NpgsqlConnection OpenWorkflowConnection() =>
            new(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _workflowSchema }.ConnectionString);

        public async Task ClearLegacyExecutionColumnsAsync(Guid runId)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                $"UPDATE {_workflowSchema}.runs SET scan_execution = NULL, result_execution = NULL WHERE run_id = @id;",
                connection);
            command.Parameters.AddWithValue("id", runId);
            await command.ExecuteNonQueryAsync();
        }

        private async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
