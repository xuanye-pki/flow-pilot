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
public abstract class WorkflowRunApiTestBase
{
    protected const string WorkflowUrl = "/api/workflows/chianti";
    protected const string RunsUrl = WorkflowUrl + "/runs";
    protected const string SamplesUrl = "/api/samples";
    protected static readonly Guid TestMethodRevisionId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaa001");
    protected static readonly Guid TestMethodId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbb001");

    protected static void AssertFormulaTraceKeys(JsonNode node, params string[] keys) =>
        Assert.Equal(keys.Order(StringComparer.Ordinal), node.AsObject().Select(pair => pair.Key).Order(StringComparer.Ordinal));

    protected static void AssertGoldenFormulaTrace(JsonObject trace, params string[] executionKeys)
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

    protected static double[] ReadGoldenChianti()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "FlowPilot.sln")))
            root = root.Parent;
        var fixture = Path.Combine(root!.FullName, "tests", "fixtures", "wine-analysis", "samples", "chianti-1.csv");
        return File.ReadLines(fixture).Skip(1).Select(line => double.Parse(line.Split(',')[1], CultureInfo.InvariantCulture)).ToArray();
    }

    protected static async Task<Guid> PublishGoldenAsync(HttpClient client, bool review = false)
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

    protected static async Task EditGoldenDraftAsync(HttpClient client)
    {
        var draft = (await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft"))!;
        var definition = draft["definition"]!;
        definition["nodes"]![2]!["config"]!["steps"]![0]!["expression"] = "YVal(430)";
        using var saved = await client.PutAsJsonAsync(WorkflowUrl + "/draft",
            new { expectedVersion = draft["version"]!.GetValue<long>(), definition, positions = draft["positions"] });
        saved.EnsureSuccessStatusCode();
    }

    protected static async Task AssertCompatibilityErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
    }

    protected static Task<JsonObject> WaitForPhaseAsync(HttpClient client, string runUrl, string phase) =>
        WaitForRunAsync(client, runUrl, run => run["scan"]?["phase"]?.GetValue<string>() == phase);

    protected static async Task<JsonObject> WaitForRunAsync(HttpClient client, string runUrl, Func<JsonObject, bool> matches)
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

    protected sealed class AlteredRead(ICalculationArtifactStore store, Predicate<Guid> matches, bool corrupt) : ICalculationArtifactStore
    {
        public Task<(CalculationResultManifest Manifest, byte[] Content)?> ReadAsync(Guid id, CancellationToken ct) =>
            !matches(id) ? store.ReadAsync(id, ct) : corrupt
                ? throw new InvalidDataException("Simulated integrity failure at the artifact storage boundary.")
                : Task.FromResult<(CalculationResultManifest, byte[])?>(null);

        public Task<CalculationResultManifest> CommitAsync(Guid id, byte[] content, CancellationToken ct) =>
            store.CommitAsync(id, content, ct);
    }

    protected sealed class BeforeArtifactRead(ICalculationArtifactStore store, Func<Guid, CancellationToken, Task> check) : ICalculationArtifactStore
    {
        public async Task<(CalculationResultManifest Manifest, byte[] Content)?> ReadAsync(Guid id, CancellationToken ct)
        {
            await check(id, ct);
            return await store.ReadAsync(id, ct);
        }

        public Task<CalculationResultManifest> CommitAsync(Guid id, byte[] content, CancellationToken ct) =>
            store.CommitAsync(id, content, ct);
    }

    protected sealed class HideArtifactAfterCommit(ICalculationArtifactStore store) : ICalculationArtifactStore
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

    protected static async Task<CalculationExecution> SubmitCalculationAsync(HttpClient client, IndependentCalculationRequest request)
    {
        using var response = await client.PostAsJsonAsync("/api/scientific-calculations", request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CalculationExecution>())!;
    }

    protected static SimulatedScanBoundary SavedSpectrumFixture()
    {
        var now = DateTimeOffset.UtcNow;
        return new()
        {
            Acquisition = new(Guid.NewGuid(), Guid.NewGuid(), "chianti-simulator", Guid.NewGuid(), null,
                new(780, 380, 1, 1, 401, "PassiveScan", 1, "test-digest"), SpectrumCoverageState.None, 0, 401,
                null, AcquisitionState.Running, null, 1, now, now),
        };
    }

    protected static async Task VerifyRecoveryAsync(WorkflowRunTestStorage storage, SimulatedScanBoundary boundary,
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

    protected static async Task<CalculationExecution> WaitForCalculationAsync(HttpClient client, string url,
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

    protected sealed class InterruptedPublication(bool afterPublication)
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

    protected sealed class UnavailableCalculationSpectrum : ICalculationSpectrumSource
    {
        public Task<FrozenSpectrum> ReadAsync(Guid artifactId, double? pathLengthMm, WorkflowCalculationOrigin? workflow,
            CancellationToken ct) => throw new IOException("Simulated unavailable spectrum storage after publication.");
    }

    protected static async Task<JsonObject> WaitForStatusAsync(HttpClient client, string runUrl, string status, TimeSpan? wait = null)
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

    protected static async Task<JsonObject> ConfirmAsync(HttpClient client, string confirmationUrl, Guid responseKey)
    {
        using var response = await client.PostAsJsonAsync(confirmationUrl, new { responseKey, operatorName = "Operator Chen" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    protected static async Task<JsonObject> ConfirmReviewAsync(
        HttpClient client, string confirmationUrl, Guid responseKey, string operatorName)
    {
        using var response = await client.PostAsJsonAsync(confirmationUrl, new { responseKey, operatorName });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    protected static async Task<Guid> CreateSampleAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync(SamplesUrl, new { name = "Chianti 1" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonObject>())!["sampleId"]!.GetValue<Guid>();
    }

    protected static async Task<Guid> PublishStandardAsync(HttpClient client)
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

    protected static async Task<Guid> PublishDualProcessingAsync(HttpClient client, bool inline = false)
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

    protected static async Task<Guid> PublishDualProcessingWithReviewAsync(HttpClient client)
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

    protected static async Task<Guid> PublishAsync(HttpClient client, long expectedVersion)
    {
        using var published = await client.PostAsJsonAsync(WorkflowUrl + "/revisions", new { expectedVersion });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        return (await published.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
    }

    protected static async Task<JsonObject> StartRunAsync(HttpClient client, Guid sampleId, Guid revisionId)
    {
        using var started = await client.PostAsJsonAsync(RunsUrl, new { sampleId, revisionId });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        return (await started.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    protected sealed class SimulatedScanBoundary :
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

    protected sealed class WorkflowRunTestStorage(string connectionString) : IAsyncDisposable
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
