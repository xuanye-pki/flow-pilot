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
using FlowPilot.Tests.Support;

namespace FlowPilot.Tests.Host;
[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "WorkflowManagedSpectraA")]
public sealed class WorkflowRunManagedSpectraApiTestsA : WorkflowRunApiTestBase
{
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
}

[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "WorkflowManagedSpectraB")]
public sealed class WorkflowRunManagedSpectraApiTestsB : WorkflowRunApiTestBase
{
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

    [PostgresRequiredTheory]
    [InlineData(null)]
    [InlineData("MissingWavelength")]
    [InlineData("WrongArtifact")]
    [InlineData("DuplicateWavelength")]
    [InlineData("WrongUnit")]
    public async Task PublishedSpectrumSettlesColourIntensityOrRetainsEvidence(string? inputProblem)
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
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
}
