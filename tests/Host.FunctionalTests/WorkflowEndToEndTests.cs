using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using FlowPilot.DeviceHost.Grpc;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.InstrumentSimulator.Spectra;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Methods.Contracts;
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
using FlowPilot.Server.DeviceHostAdapter;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Integration;
using FlowPilot.Server.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
public sealed class WorkflowEndToEndTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"fp-wf-e2e-{Guid.NewGuid():N}");
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<IDisposable> _disposables = [];
    private readonly ResultCoordinatorLogger _resultCoordinatorLogger = new();

    private sealed class ResultCoordinatorLogger : ILogger<WorkflowResultCoordinator>
    {
        private int _limitWarnings;

        public int LimitWarnings => Volatile.Read(ref _limitWarnings);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel) && formatter(state, exception).Contains("reached the limit", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _limitWarnings);
            }
        }
    }

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempDir);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        for (var i = _asyncDisposables.Count - 1; i >= 0; i--)
        {
            try
            {
                if (_asyncDisposables[i] is WebApplication app)
                {
                    await app.StopAsync();
                }

                await _asyncDisposables[i].DisposeAsync();
            }
            catch
            {
                // Best-effort cleanup.
            }
        }

        for (var i = _disposables.Count - 1; i >= 0; i--)
        {
            try
            {
                _disposables[i].Dispose();
            }
            catch
            {
                // Best-effort cleanup.
            }
        }

        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static string? GetPostgresConnectionString() =>
        Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");

    private sealed class PostgresRequiredFactAttribute : FactAttribute
    {
        public PostgresRequiredFactAttribute()
        {
            Skip = string.IsNullOrWhiteSpace(GetPostgresConnectionString()) ? "FLOWPILOT_TEST_POSTGRES is required." : null;
        }
    }

    [PostgresRequiredFact]
    public async Task V1FullStackRunProducesChiantiColourIntensityAndFreezesRevisionAcrossMethodAndDraftChanges()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString);

        var (methodId, methodV1Id) = await CreateAndPublishChiantiMethodAsync(harness.HttpClient, "Absorbance");
        Assert.NotEqual(methodId, methodV1Id);
        var dependencies = harness.App.Services.GetRequiredService<IWorkflowDependencyLookup>();
        var published = await dependencies.LookupMethodRevisionAsync(methodV1Id);
        Assert.Equal(WorkflowMethodLookupStatus.Published, published.Status);
        Assert.Equal(methodId, published.FrozenScan!.MethodId);
        Assert.Equal(methodV1Id, published.FrozenScan.MethodRevisionId);
        var wrongIdentity = await dependencies.LookupMethodRevisionAsync(methodId);
        Assert.Equal(WorkflowMethodLookupStatus.NotFound, wrongIdentity.Status);
        Assert.Null(wrongIdentity.FrozenScan);

        var workflowV1Id = await SaveAndPublishChiantiV1Async(harness.HttpClient, methodV1Id);

        // Publish Method V2 (completely different scan range & slit) and edit the workflow draft without publishing V2.
        using var saveMethodV2 = await harness.HttpClient.PutAsJsonAsync($"/api/methods/{methodId}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "Chianti 可见光方法 V2",
            description = "Changed after workflow V1 published",
            configuration = MethodTestBody.Scan(new
            {
                startWavelengthNm = 700.0,
                endWavelengthNm = 400.0,
                intervalNm = 2.0,
                scanSpeedCode = 8,
                measurementMode = "Absorbance",
                slitBandwidthNm = 4.0,
                uvLampEnabled = false,
                visibleLampEnabled = true,
                lampSwitchWavelengthNm = 340,
            }),
        });
        Assert.Equal(HttpStatusCode.OK, saveMethodV2.StatusCode);
        using var pubMethodV2 = await harness.HttpClient.PostAsJsonAsync($"/api/methods/{methodId}/revisions", new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pubMethodV2.StatusCode);
        var methodV2Id = (await pubMethodV2.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();

        var draft = (await harness.HttpClient.GetFromJsonAsync<JsonObject>("/api/workflows/chianti/draft"))!;
        var editedDef = draft["definition"]!.AsObject();
        editedDef["nodes"]!.AsArray().Single(n => n!["id"]!.GetValue<string>() == "prepare")!["config"]!["instruction"] =
            "未发布的 V2 草稿指引";
        editedDef["nodes"]!.AsArray().Single(n => n!["id"]!.GetValue<string>() == "scan")!["config"]!["methodRevisionId"] =
            methodV2Id.ToString();
        using var saveEditedDraft = await harness.HttpClient.PutAsJsonAsync("/api/workflows/chianti/draft", new
        {
            expectedVersion = draft["version"]!.GetValue<long>(),
            definition = editedDef,
            positions = draft["positions"],
        });
        Assert.Equal(HttpStatusCode.OK, saveEditedDraft.StatusCode);

        // Run Workflow V1 -> must still use original preparation instruction and Method V1!
        var sampleId = await CreateSampleAsync(harness.HttpClient, "Chianti 1");
        using var startRunResp = await harness.HttpClient.PostAsJsonAsync("/api/workflows/chianti/runs",
            new { sampleId, revisionId = workflowV1Id });
        Assert.Equal(HttpStatusCode.Created, startRunResp.StatusCode);
        var started = (await startRunResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var runId = started["runId"]!.GetValue<Guid>();
        var waitId = started["preparation"]!["waitId"]!.GetValue<Guid>();
        Assert.Equal("WaitingForPreparation", started["status"]!.GetValue<string>());
        Assert.Equal("完成制样并确认样品已就绪。", started["preparation"]!["instruction"]!.GetValue<string>());

        // Restart Server + DeviceHost before confirmation to verify preparation wait survival.
        await RestartServerAndDeviceHostAsync(connectionString, harness);
        var reopenedRun = (await harness.HttpClient.GetFromJsonAsync<JsonObject>($"/api/workflows/chianti/runs/{runId}"))!;
        Assert.True(JsonNode.DeepEquals(started, reopenedRun));

        var responseKey = Guid.NewGuid();
        var confirmUrl = $"/api/workflows/chianti/runs/{runId}/waits/{waitId}/confirm";
        var confirmPayload = new { responseKey, operatorName = "Operator Chen", instrumentId = harness.InstrumentId };
        using var confirmed = await harness.HttpClient.PostAsJsonAsync(confirmUrl, confirmPayload);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        using var replayedConfirm = await harness.HttpClient.PostAsJsonAsync(confirmUrl, confirmPayload);
        Assert.Equal(HttpStatusCode.OK, replayedConfirm.StatusCode);
        Assert.Equal(await confirmed.Content.ReadAsStringAsync(), await replayedConfirm.Content.ReadAsStringAsync());

        var completed = await WaitForRunStatusAsync(harness.HttpClient, $"/api/workflows/chianti/runs/{runId}", "Completed");
        Assert.Equal("register", completed["currentStep"]!["id"]!.GetValue<string>());
        Assert.Equal(1, harness.Simulator.Faults.ObservedPassiveScanCommands);
        Assert.Equal(0, _resultCoordinatorLogger.LimitWarnings);

        var registration = (await harness.HttpClient.GetFromJsonAsync<JsonObject>($"/api/workflows/chianti/runs/{runId}/results"))!;
        Assert.Equal(runId, registration["runId"]!.GetValue<Guid>());
        Assert.Equal(workflowV1Id, registration["revision"]!["revisionId"]!.GetValue<Guid>());
        Assert.Equal("register", registration["registrationNodeId"]!.GetValue<string>());

        var acq = Assert.Single(registration["acquisitions"]!.AsArray())!;
        Assert.Equal("scan", acq["scanNodeId"]!.GetValue<string>());
        Assert.Equal(401, acq["receivedPointCount"]!.GetValue<int>());
        Assert.Equal(401, acq["expectedPointCount"]!.GetValue<int>());
        Assert.Equal(methodV1Id, acq["methodSnapshot"]!["methodRevisionId"]!.GetValue<Guid>());
        Assert.Equal(1, acq["methodSnapshot"]!["methodRevisionNumber"]!.GetValue<int>());
        Assert.Equal(780.0, acq["methodSnapshot"]!["startWavelengthNm"]!.GetValue<double>());
        Assert.Equal(380.0, acq["methodSnapshot"]!["endWavelengthNm"]!.GetValue<double>());
        Assert.Equal(1.0, acq["methodSnapshot"]!["intervalNm"]!.GetValue<double>());
        Assert.Equal(1.0, acq["methodSnapshot"]!["slitBandwidthNm"]!.GetValue<double>());
        Assert.Equal("Absorbance", acq["methodSnapshot"]!["measurementMode"]!.GetValue<string>());
        Assert.Equal("A", acq["methodSnapshot"]!["resultUnit"]!.GetValue<string>());

        var calc = Assert.Single(registration["results"]!.AsArray())!;
        var calculationId = calc["calculationId"]!.GetValue<Guid>();
        Assert.Equal("colour", calc["calculationNodeId"]!.GetValue<string>());
        Assert.Equal("workflow/chianti-colour-analysis/colour", calc["config"]!["configId"]!.GetValue<string>());
        Assert.Equal("ColourIntensity", calc["variableName"]!.GetValue<string>());
        Assert.Equal(7.7, calc["result"]!["value"]!.GetValue<double>(), precision: 3);
        Assert.Equal(calculationId, calc["provenance"]!["calculationId"]!.GetValue<Guid>());
        var calcArtifact = await harness.HttpClient.GetByteArrayAsync($"/api/scientific-calculations/{calculationId}/artifact");
        Assert.Equal(calc["resultManifest"]!["contentSha256"]!.GetValue<string>(),
            harness.SpCodec.ComputeSha256Hex(calcArtifact));

        var confirmation = Assert.Single(registration["confirmations"]!.AsArray())!;
        Assert.Equal("prepare", confirmation["nodeId"]!.GetValue<string>());
        Assert.Equal("preparation", confirmation["role"]!.GetValue<string>());
        Assert.Equal("Operator Chen", confirmation["operatorName"]!.GetValue<string>());
    }

    [PostgresRequiredFact]
    public async Task FractionalPercentTransmittanceUsesTheExactRecordedPhoenixPoint()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString);

        var (_, percentTMethodRevId) = await CreateAndPublishChiantiMethodAsync(harness.HttpClient, "PercentTransmittance",
            startNm: 421, endNm: 420, intervalNm: 0.1);
        var workflowRevId = await SaveAndPublishChiantiV1Async(harness.HttpClient, percentTMethodRevId, WorkflowFormulaFixtures.PercentTransmittance);
        var sampleId = await CreateSampleAsync(harness.HttpClient, "Chianti 1");

        using var startRunResp = await harness.HttpClient.PostAsJsonAsync("/api/workflows/chianti/runs",
            new { sampleId, revisionId = workflowRevId });
        Assert.Equal(HttpStatusCode.Created, startRunResp.StatusCode);
        var started = (await startRunResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var runId = started["runId"]!.GetValue<Guid>();
        var waitId = started["preparation"]!["waitId"]!.GetValue<Guid>();

        using var confirmed = await harness.HttpClient.PostAsJsonAsync($"/api/workflows/chianti/runs/{runId}/waits/{waitId}/confirm",
            new { responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = harness.InstrumentId });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

        var runUrl = $"/api/workflows/chianti/runs/{runId}";
        var completed = await WaitForRunStatusAsync(harness.HttpClient, runUrl, "Completed");
        var acqId = completed["scan"]!["output"]!["acquisitionId"]!.GetValue<Guid>();
        var spBytes = await harness.HttpClient.GetByteArrayAsync($"/api/acquisitions/{acqId}/sp");
        var decoded = harness.SpCodec.Decode(spBytes);
        var spectrum = decoded.DSets["Spectrum"];
        Assert.Equal(SpUnitType.PercentTransmittance, spectrum.Y.UnitType);
        Assert.Equal(SpAcquisitionMetadata.PhoenixBinary32WavelengthEncoding, decoded.AcquisitionMetadata!.WavelengthEncoding);
        var point = Assert.Single(spectrum.X.Values.Zip(spectrum.Y.Values), pair => pair.First == (double)420.1f);
        var registration = (await harness.HttpClient.GetFromJsonAsync<JsonObject>(runUrl + "/results"))!;
        var result = Assert.Single(registration["results"]!.AsArray())!;
        Assert.Equal("%T", result["result"]!["unit"]!.GetValue<string>());
        Assert.Equal(point.Second, result["result"]!["value"]!.GetValue<double>());
        Assert.Equal(1, harness.Simulator.Faults.ObservedPassiveScanCommands);
    }

    [PostgresRequiredFact]
    public async Task V2DualProcessingFullStackRunComputesColourAndHueFromSingleChiantiScan()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString);

        var (_, methodV1Id) = await CreateAndPublishChiantiMethodAsync(harness.HttpClient, "Absorbance");
        var workflowRevId = await SaveAndPublishChiantiDualProcessingAsync(harness.HttpClient, methodV1Id);
        var sampleId = await CreateSampleAsync(harness.HttpClient, "Chianti 1");

        using var startRunResp = await harness.HttpClient.PostAsJsonAsync("/api/workflows/chianti/runs",
            new { sampleId, revisionId = workflowRevId });
        Assert.Equal(HttpStatusCode.Created, startRunResp.StatusCode);
        var started = (await startRunResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var runId = started["runId"]!.GetValue<Guid>();
        var waitId = started["preparation"]!["waitId"]!.GetValue<Guid>();

        using var confirmed = await harness.HttpClient.PostAsJsonAsync($"/api/workflows/chianti/runs/{runId}/waits/{waitId}/confirm",
            new { responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = harness.InstrumentId });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

        var completed = await WaitForRunStatusAsync(harness.HttpClient, $"/api/workflows/chianti/runs/{runId}", "Completed");
        Assert.Equal("register", completed["currentStep"]!["id"]!.GetValue<string>());
        Assert.Equal(1, harness.Simulator.Faults.ObservedPassiveScanCommands);

        var registration = (await harness.HttpClient.GetFromJsonAsync<JsonObject>($"/api/workflows/chianti/runs/{runId}/results"))!;
        var acq = Assert.Single(registration["acquisitions"]!.AsArray())!;
        var spectrumArtifactId = acq["artifactId"]!.GetValue<Guid>();
        Assert.Equal(401, acq["receivedPointCount"]!.GetValue<int>());

        var results = registration["results"]!.AsArray();
        Assert.Equal(2, results.Count);

        var colour = results[0]!;
        var hue = results[1]!;
        Assert.Equal("colour", colour["calculationNodeId"]!.GetValue<string>());
        Assert.Equal("workflow/chianti-colour-analysis/colour", colour["config"]!["configId"]!.GetValue<string>());
        Assert.Equal(7.7, colour["result"]!["value"]!.GetValue<double>(), precision: 3);
        Assert.Equal("Abs", colour["result"]!["unit"]!.GetValue<string>());
        Assert.Equal(spectrumArtifactId, colour["input"]!["artifactId"]!.GetValue<Guid>());

        Assert.Equal("hue", hue["calculationNodeId"]!.GetValue<string>());
        Assert.Equal("workflow/chianti-colour-analysis/hue", hue["config"]!["configId"]!.GetValue<string>());
        Assert.Equal(0.9, hue["result"]!["value"]!.GetValue<double>(), precision: 3);
        Assert.Null(hue["result"]!["unit"]);
        Assert.Equal(spectrumArtifactId, hue["input"]!["artifactId"]!.GetValue<Guid>());

        var colourId = colour["calculationId"]!.GetValue<Guid>();
        var hueId = hue["calculationId"]!.GetValue<Guid>();
        Assert.NotEqual(colourId, hueId);
        Assert.NotEqual(
            colour["resultManifest"]!["artifactId"]!.GetValue<Guid>(),
            hue["resultManifest"]!["artifactId"]!.GetValue<Guid>());

        var colourArtifact = await harness.HttpClient.GetByteArrayAsync($"/api/scientific-calculations/{colourId}/artifact");
        Assert.Equal(colour["resultManifest"]!["contentSha256"]!.GetValue<string>(),
            harness.SpCodec.ComputeSha256Hex(colourArtifact));

        var hueArtifact = await harness.HttpClient.GetByteArrayAsync($"/api/scientific-calculations/{hueId}/artifact");
        Assert.Equal(hue["resultManifest"]!["contentSha256"]!.GetValue<string>(),
            harness.SpCodec.ComputeSha256Hex(hueArtifact));
    }

    [PostgresRequiredFact]
    public async Task V2WithManualReviewFullStackWaitsRecoversAndKeepsV1FrozenAcrossRevisions()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString);

        var (_, methodV1Id) = await CreateAndPublishChiantiMethodAsync(harness.HttpClient, "Absorbance");
        var v1RevisionId = await SaveAndPublishChiantiV1Async(harness.HttpClient, methodV1Id);
        var v2RevisionId = await SaveAndPublishChiantiV2WithReviewAsync(harness.HttpClient, methodV1Id);
        var sampleId = await CreateSampleAsync(harness.HttpClient, "Chianti 1");

        // 1. Start V2 run and confirm preparation
        using var startV2Resp = await harness.HttpClient.PostAsJsonAsync("/api/workflows/chianti/runs",
            new { sampleId, revisionId = v2RevisionId });
        Assert.Equal(HttpStatusCode.Created, startV2Resp.StatusCode);
        var startedV2 = (await startV2Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v2RunId = startedV2["runId"]!.GetValue<Guid>();
        var prepWaitId = startedV2["preparation"]!["waitId"]!.GetValue<Guid>();
        Assert.Equal("完成制样并确认样品已就绪。", startedV2["preparation"]!["instruction"]!.GetValue<string>());

        using var prepConfirmed = await harness.HttpClient.PostAsJsonAsync(
            $"/api/workflows/chianti/runs/{v2RunId}/waits/{prepWaitId}/confirm",
            new { responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = harness.InstrumentId });
        Assert.Equal(HttpStatusCode.OK, prepConfirmed.StatusCode);

        // 2. Wait at WaitingForReview after single scan + 2 calculations; registration is blocked!
        var waitingReview = await WaitForRunStatusAsync(
            harness.HttpClient, $"/api/workflows/chianti/runs/{v2RunId}", "WaitingForReview");
        Assert.Equal(1, harness.Simulator.Faults.ObservedPassiveScanCommands);
        Assert.Equal("review", waitingReview["currentStep"]!["id"]!.GetValue<string>());
        var reviewWait = waitingReview["currentWait"]!;
        var reviewWaitId = reviewWait["waitId"]!.GetValue<Guid>();
        Assert.NotEqual(prepWaitId, reviewWaitId);
        Assert.Equal("review", reviewWait["nodeId"]!.GetValue<string>());
        Assert.Equal("review", reviewWait["role"]!.GetValue<string>());
        Assert.Equal("复核色强与色调结果，确认后再登记。", reviewWait["instruction"]!.GetValue<string>());

        using (var blockedResults = await harness.HttpClient.GetAsync($"/api/workflows/chianti/runs/{v2RunId}/results"))
        {
            Assert.Equal(HttpStatusCode.NotFound, blockedResults.StatusCode);
        }
        using (var blockedResult = await harness.HttpClient.GetAsync($"/api/workflows/chianti/runs/{v2RunId}/result"))
        {
            Assert.Equal(HttpStatusCode.NotFound, blockedResult.StatusCode);
        }

        // 3. Restart Server + DeviceHost while WaitingForReview and verify wait recovery
        await RestartServerAndDeviceHostAsync(connectionString, harness);
        var recovered = (await harness.HttpClient.GetFromJsonAsync<JsonObject>($"/api/workflows/chianti/runs/{v2RunId}"))!;
        Assert.Equal("WaitingForReview", recovered["status"]!.GetValue<string>());
        Assert.Equal("review", recovered["currentStep"]!["id"]!.GetValue<string>());
        Assert.Equal(reviewWaitId, recovered["currentWait"]!["waitId"]!.GetValue<Guid>());
        Assert.Equal("复核色强与色调结果，确认后再登记。", recovered["currentWait"]!["instruction"]!.GetValue<string>());

        using (var stillBlocked = await harness.HttpClient.GetAsync($"/api/workflows/chianti/runs/{v2RunId}/results"))
        {
            Assert.Equal(HttpStatusCode.NotFound, stillBlocked.StatusCode);
        }

        // 4. Submit concurrent review confirmations with same (responseKey, operatorName) + conflict checks
        var reviewConfirmUrl = $"/api/workflows/chianti/runs/{v2RunId}/waits/{reviewWaitId}/confirm";
        var reviewKey = Guid.NewGuid();
        var reviewPayload = new { responseKey = reviewKey, operatorName = "Reviewer Wang" };
        var concurrentResults = await Task.WhenAll(
            harness.HttpClient.PostAsJsonAsync(reviewConfirmUrl, reviewPayload),
            harness.HttpClient.PostAsJsonAsync(reviewConfirmUrl, reviewPayload));
        using var r1 = concurrentResults[0];
        using var r2 = concurrentResults[1];
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        var receiptBody1 = await r1.Content.ReadAsStringAsync();
        var receiptBody2 = await r2.Content.ReadAsStringAsync();
        Assert.Equal(receiptBody1, receiptBody2);

        using (var conflictOp = await harness.HttpClient.PostAsJsonAsync(reviewConfirmUrl,
            new { responseKey = reviewKey, operatorName = "Other Reviewer" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflictOp.StatusCode);
        }
        using (var conflictKey = await harness.HttpClient.PostAsJsonAsync(reviewConfirmUrl,
            new { responseKey = Guid.NewGuid(), operatorName = "Reviewer Wang" }))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflictKey.StatusCode);
        }

        // 5. V2 completes registration with 1 scan, 2 distinct results sharing spectrum ArtifactId, and 2 confirmations
        var completedV2 = await WaitForRunStatusAsync(
            harness.HttpClient, $"/api/workflows/chianti/runs/{v2RunId}", "Completed");
        Assert.Equal("register", completedV2["currentStep"]!["id"]!.GetValue<string>());
        Assert.Equal(1, harness.Simulator.Faults.ObservedPassiveScanCommands);

        var v2Registration = (await harness.HttpClient.GetFromJsonAsync<JsonObject>(
            $"/api/workflows/chianti/runs/{v2RunId}/results"))!;
        var v2Acq = Assert.Single(v2Registration["acquisitions"]!.AsArray())!;
        var spectrumArtifactId = v2Acq["artifactId"]!.GetValue<Guid>();
        var v2Results = v2Registration["results"]!.AsArray();
        Assert.Equal(2, v2Results.Count);
        Assert.Equal("workflow/chianti-colour-analysis/colour", v2Results[0]!["config"]!["configId"]!.GetValue<string>());
        Assert.Equal(7.7, v2Results[0]!["result"]!["value"]!.GetValue<double>(), precision: 3);
        Assert.Equal(spectrumArtifactId, v2Results[0]!["input"]!["artifactId"]!.GetValue<Guid>());
        Assert.Equal("workflow/chianti-colour-analysis/hue", v2Results[1]!["config"]!["configId"]!.GetValue<string>());
        Assert.Equal(0.9, v2Results[1]!["result"]!["value"]!.GetValue<double>(), precision: 3);
        Assert.Equal(spectrumArtifactId, v2Results[1]!["input"]!["artifactId"]!.GetValue<Guid>());
        Assert.NotEqual(
            v2Results[0]!["calculationId"]!.GetValue<Guid>(),
            v2Results[1]!["calculationId"]!.GetValue<Guid>());

        var confirmations = v2Registration["confirmations"]!.AsArray();
        Assert.Equal(2, confirmations.Count);
        Assert.Equal("preparation", confirmations[0]!["role"]!.GetValue<string>());
        Assert.Equal("Operator Chen", confirmations[0]!["operatorName"]!.GetValue<string>());
        Assert.Equal("review", confirmations[1]!["role"]!.GetValue<string>());
        Assert.Equal("Reviewer Wang", confirmations[1]!["operatorName"]!.GetValue<string>());
        Assert.Equal("复核色强与色调结果，确认后再登记。", confirmations[1]!["instruction"]!.GetValue<string>());

        // 6. Start a new run on V1 AFTER V2 is published -> must still execute frozen 4-step V1 without review!
        using var startV1Resp = await harness.HttpClient.PostAsJsonAsync("/api/workflows/chianti/runs",
            new { sampleId, revisionId = v1RevisionId });
        Assert.Equal(HttpStatusCode.Created, startV1Resp.StatusCode);
        var startedV1 = (await startV1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v1RunId = startedV1["runId"]!.GetValue<Guid>();
        var v1PrepWaitId = startedV1["preparation"]!["waitId"]!.GetValue<Guid>();

        using var v1PrepConfirmed = await harness.HttpClient.PostAsJsonAsync(
            $"/api/workflows/chianti/runs/{v1RunId}/waits/{v1PrepWaitId}/confirm",
            new { responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = harness.InstrumentId });
        Assert.Equal(HttpStatusCode.OK, v1PrepConfirmed.StatusCode);

        var completedV1 = await WaitForRunStatusAsync(
            harness.HttpClient, $"/api/workflows/chianti/runs/{v1RunId}", "Completed");
        Assert.Equal("register", completedV1["currentStep"]!["id"]!.GetValue<string>());
        Assert.Equal(2, harness.Simulator.Faults.ObservedPassiveScanCommands);

        var v1Registration = (await harness.HttpClient.GetFromJsonAsync<JsonObject>(
            $"/api/workflows/chianti/runs/{v1RunId}/results"))!;
        var v1SingleResult = Assert.Single(v1Registration["results"]!.AsArray())!;
        Assert.Equal("workflow/chianti-colour-analysis/colour", v1SingleResult["config"]!["configId"]!.GetValue<string>());
        var v1SingleConfirmation = Assert.Single(v1Registration["confirmations"]!.AsArray())!;
        Assert.Equal("preparation", v1SingleConfirmation["role"]!.GetValue<string>());
    }

    [PostgresRequiredFact]
    public async Task DisconnectedScanRetainsPartialSpectrumWithoutRescanOrRegistration()
    {
        var connectionString = GetPostgresConnectionString()!;
        var harness = await StartFullStackAsync(connectionString);

        var (_, methodV1Id) = await CreateAndPublishChiantiMethodAsync(harness.HttpClient, "Absorbance");
        var workflowV1Id = await SaveAndPublishChiantiV1Async(harness.HttpClient, methodV1Id);
        var sampleId = await CreateSampleAsync(harness.HttpClient, "Chianti 1");

        using var startRunResp = await harness.HttpClient.PostAsJsonAsync("/api/workflows/chianti/runs",
            new { sampleId, revisionId = workflowV1Id });
        Assert.Equal(HttpStatusCode.Created, startRunResp.StatusCode);
        var started = (await startRunResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var runId = started["runId"]!.GetValue<Guid>();
        var waitId = started["preparation"]!["waitId"]!.GetValue<Guid>();

        var barrier = harness.Simulator.Faults.ArmPassiveScanBarrier(pauseAtPointIndex: 80);
        try
        {
            using var confirmed = await harness.HttpClient.PostAsJsonAsync($"/api/workflows/chianti/runs/{runId}/waits/{waitId}/confirm",
                new { responseKey = Guid.NewGuid(), operatorName = "Operator Chen", instrumentId = harness.InstrumentId });
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);

            await barrier.WaitUntilReachedAsync(CancellationToken.None);
            harness.Simulator.Faults.InjectDisconnectBeforePassiveRead(readOrdinal: 2);
        }
        finally
        {
            barrier.Release();
        }

        var attention = await WaitForRunStatusAsync(harness.HttpClient, $"/api/workflows/chianti/runs/{runId}", "ScanNeedsAttention",
            TimeSpan.FromSeconds(25));
        var scan = attention["scan"]!;
        Assert.Equal("NeedsAttention", scan["phase"]!.GetValue<string>());
        Assert.Equal("Partial", scan["evidence"]!["coverageState"]!.GetValue<string>());
        var acqId = scan["evidence"]!["acquisitionId"]!.GetValue<Guid>();
        Assert.NotNull(scan["evidence"]!["operationId"]);
        Assert.Null(scan["output"]);

        // Wait until the partial .sp artifact is published and attached to scan evidence.
        var withPartialArtifact = await WaitForRunAsync(harness.HttpClient, $"/api/workflows/chianti/runs/{runId}",
            run => run["scan"]?["evidence"]?["artifactId"] is not null, TimeSpan.FromSeconds(20));
        Assert.NotNull(withPartialArtifact["scan"]!["evidence"]!["artifactId"]);

        var partialSp = await harness.HttpClient.GetByteArrayAsync($"/api/acquisitions/{acqId}/sp");
        var decoded = harness.SpCodec.Decode(partialSp);
        Assert.InRange(decoded.DSets["Spectrum"].PointCount, 1, 400);

        using var resultsResp = await harness.HttpClient.GetAsync($"/api/workflows/chianti/runs/{runId}/results");
        Assert.Equal(HttpStatusCode.NotFound, resultsResp.StatusCode);
        Assert.Equal(1, harness.Simulator.Faults.ObservedPassiveScanCommands);
    }

    private sealed class FullStackHarness
    {
        public required WebApplication App { get; set; }
        public required HttpClient HttpClient { get; set; }
        public required PhoenixVirtualInstrument Simulator { get; init; }
        public required PhoenixResidentSession DeviceSession { get; set; }
        public required DeviceHostDualStreamClient DualStreamClient { get; set; }
        public required IDisposable DeviceHostLock { get; set; }
        public required ISpSpectrumCodec SpCodec { get; init; }
        public required string LockDir { get; init; }
        public required string StorageRoot { get; init; }
        public required string UdsPath { get; init; }
        public required string HostDbPath { get; init; }
        public required string SerialNumber { get; init; }
        public required string InstrumentId { get; init; }
    }

    private async Task<FullStackHarness> StartFullStackAsync(string connectionString)
    {
        var lockDir = Path.Combine(_tempDir, "locks");
        var storageRoot = Path.Combine(_tempDir, "storage");
        var udsPath = Path.Combine(_tempDir, "devicehost.sock");
        var hostDbPath = Path.Combine(_tempDir, "devicehost-journal.db");
        Directory.CreateDirectory(lockDir);
        Directory.CreateDirectory(storageRoot);

        await ResetAndMigrateAsync(connectionString, Path.Combine(_tempDir, "mig-lock"));

        var chiantiCsvPath = Path.Combine(FindRepoRoot(), "tests", "fixtures", "wine-analysis", "samples", "chianti-1.csv");
        var chiantiSpectrum = InMemorySpectrumSource.LoadFromCsv(chiantiCsvPath, "Chianti 1");
        var spectrumSource = new InMemorySpectrumSource(chiantiSpectrum);
        spectrumSource.Register("Chianti 1", chiantiSpectrum);

        var serialNumber = "SIM-CHIANTI-E2E";
        var simOptions = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = serialNumber,
            Model = "GA",
            InitialPowerOnCalibrated = true,
        }.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);

        var simulator = new PhoenixVirtualInstrument(simOptions, spectrumSource);
        simulator.Start();
        _asyncDisposables.Add(simulator);

        var (app, httpClient) = await StartServerAsync(connectionString, serialNumber, storageRoot, udsPath);
        var (session, dualClient, hostLock) = await StartDeviceHostAsync(
            simulator.Port, lockDir, hostDbPath, udsPath, TimeSpan.FromSeconds(5));
        await WaitForDeviceHostConnectedAsync(app);

        using var regResp = await httpClient.PostAsJsonAsync("/api/instruments", new
        {
            displayName = "Chianti Simulator",
            model = "GA",
            serialNumber,
            host = "127.0.0.1",
            port = simulator.Port,
        });
        Assert.Equal(HttpStatusCode.Created, regResp.StatusCode);
        var instrumentId = (await regResp.Content.ReadFromJsonAsync<JsonObject>())!["instrumentId"]!.GetValue<string>();

        using var selectResp = await httpClient.PutAsJsonAsync("/api/instruments/selection", new { instrumentId });
        Assert.True(selectResp.IsSuccessStatusCode, await selectResp.Content.ReadAsStringAsync());
        await WaitForGateOpenAsync(app, instrumentId);

        return new FullStackHarness
        {
            App = app,
            HttpClient = httpClient,
            Simulator = simulator,
            DeviceSession = session,
            DualStreamClient = dualClient,
            DeviceHostLock = hostLock,
            SpCodec = app.Services.GetRequiredService<ISpSpectrumCodec>(),
            LockDir = lockDir,
            StorageRoot = storageRoot,
            UdsPath = udsPath,
            HostDbPath = hostDbPath,
            SerialNumber = serialNumber,
            InstrumentId = instrumentId,
        };
    }

    private async Task RestartServerAndDeviceHostAsync(string connectionString, FullStackHarness harness)
    {
        await harness.DualStreamClient.DisposeAsync();
        await harness.DeviceSession.DisposeAsync();
        harness.DeviceHostLock.Dispose();
        await harness.App.StopAsync();
        await harness.App.DisposeAsync();

        var (restartedApp, restartedClient) = await StartServerAsync(
            connectionString, harness.SerialNumber, harness.StorageRoot, harness.UdsPath);
        var (restartedSession, restartedDual, restartedLock) = await StartDeviceHostAsync(
            harness.Simulator.Port, harness.LockDir, harness.HostDbPath, harness.UdsPath, TimeSpan.FromSeconds(5));
        await WaitForDeviceHostConnectedAsync(restartedApp);
        using var reselect = await restartedClient.PutAsJsonAsync("/api/instruments/selection",
            new { instrumentId = harness.InstrumentId });
        Assert.True(reselect.IsSuccessStatusCode, await reselect.Content.ReadAsStringAsync());
        await WaitForGateOpenAsync(restartedApp, harness.InstrumentId);

        harness.App = restartedApp;
        harness.HttpClient = restartedClient;
        harness.DeviceSession = restartedSession;
        harness.DualStreamClient = restartedDual;
        harness.DeviceHostLock = restartedLock;
    }

    private async Task<(WebApplication App, HttpClient Client)> StartServerAsync(
        string connectionString,
        string serialNumber,
        string storageRoot,
        string udsPath)
    {
        var httpPort = GetFreeTcpPort();
        var serverTransport = new DeviceHostServerTransportOptions
        {
            Transport = "uds",
            UdsSocketPath = udsPath,
        };

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Development",
        });
        builder.Logging.ClearProviders();
        builder.Configuration["FlowPilot:Workflows:Chianti:SimulatorSerialNumber"] = serialNumber;
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, httpPort);
            DeviceHostServerTransportConfigurator.ConfigureKestrelListener(kestrel, serverTransport);
        });

        var gateState = new RuntimeGateState();
        gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);

        builder.Services.AddHealthChecks();
        builder.Services.AddSingleton(gateState);
        builder.Services.AddSingleton<IDeviceHostGateObserver>(sp => new RuntimeGateDeviceHostObserver(gateState, "inst-phoenix-1", sp));

        builder.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
        {
            ConnectionString = connectionString,
            DefaultDeviceHostId = "host-1",
            DefaultInstrumentId = "inst-phoenix-1",
            DefaultInstrumentModel = "GA",
            DefaultInstrumentSerialNumber = serialNumber,
            UseManagedInstrumentSelection = true,
            TransportMode = "uds",
        });

        builder.Services.AddSingleton<IWindowsDurabilityProbe, TestVerifiedWindowsDurabilityProbe>();
        builder.Services.AddScientificDataManagedStorage(new ManagedStorageOptions
        {
            ConnectionString = connectionString,
            StorageRoot = storageRoot,
        });

        builder.Services.AddMethodsModule();
        builder.Services.AddMethodsPersistence(new MethodsPersistenceOptions
        {
            ConnectionString = connectionString,
        });
        builder.Services.AddSingleton<IMethodRevisionLookupPort, MethodRevisionLookupPortAdapter>();
        builder.Services.AddSamplesPersistence(new SamplesPersistenceOptions
        {
            ConnectionString = connectionString,
        });
        builder.Services.AddSingleton<IWorkflowSampleInputStore, WorkflowSampleInputStoreAdapter>();
        builder.Services.AddScientificProcessingPersistence(new ScientificProcessingPersistenceOptions
        {
            ConnectionString = connectionString,
        });
        builder.Services.AddCalculationArtifactStorage(new CalculationArtifactStorageOptions
        {
            ConnectionString = connectionString,
        });
        builder.Services.AddSingleton<ICalculationSpectrumSource, ManagedCalculationSpectrumSource>();
        builder.Services.AddSingleton<ICalculationArtifactStore, ManagedCalculationArtifactStore>();
        builder.Services.AddSingleton<IWorkflowDependencyLookup, WorkflowDependencyLookupAdapter>();
        builder.Services.AddSingleton<IWorkflowFormulaValidator, WorkflowFormulaAdapter>();
        builder.Services.AddWorkflowPersistence(new WorkflowPersistenceOptions
        {
            ConnectionString = connectionString,
        });
        builder.Services.AddSingleton<IWorkflowMethodReferenceReader, WorkflowMethodReferenceReaderAdapter>();
        builder.Services.AddSingleton<IMethodInstrumentCatalog, MethodInstrumentCatalogAdapter>();

        builder.Services.AddMeasurementPersistence(
            new MeasurementPersistenceOptions
            {
                ConnectionString = connectionString,
                DefaultInstrumentId = "inst-phoenix-1",
            },
            new MeasurementAdvancementOptions
            {
                RescanInterval = TimeSpan.FromMilliseconds(200),
                PageLimit = 50,
                ActivePollDelay = TimeSpan.FromMilliseconds(25),
                EnableBackgroundWorker = true,
            });

        builder.Services.AddSingleton<WorkflowScanCoordinator>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkflowScanCoordinator>());
        builder.Services.AddHostedService<ScientificCalculationRecovery>();
        builder.Services.AddSingleton<ILogger<WorkflowResultCoordinator>>(_resultCoordinatorLogger);
        builder.Services.AddHostedService<WorkflowResultCoordinator>();
        builder.Services.AddServerDeviceHostAdapter(new DeviceHostRegistration("host-1"));
        builder.Services.AddServerIntegration();

        var app = builder.Build();
        if (app.Services.GetService<IWorkstationInstrumentService>() is { } workstation)
        {
            await workstation.InitializeAsync(CancellationToken.None);
        }

        app.MapHealthChecks("/health/live");
        app.MapDeviceHostGrpcBridge();
        app.MapAcquisitionApi();
        app.MapInstrumentApi();
        app.MapMethodApi();
        app.MapSamplesApi();
        app.MapWorkflowApi();
        app.MapWorkflowRunApi();
        app.MapScientificCalculationApi();

        await app.StartAsync();
        _asyncDisposables.Add(app);

        var httpClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{httpPort}") };
        _disposables.Add(httpClient);
        return (app, httpClient);
    }

    private async Task<(PhoenixResidentSession Session, DeviceHostDualStreamClient Client, IDisposable HostLock)> StartDeviceHostAsync(
        int simulatorPort,
        string lockDir,
        string hostDbPath,
        string udsPath,
        TimeSpan commandTimeout)
    {
        var hostLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(hostDbPath),
            LockDirectory = lockDir,
        });
        _disposables.Add(hostLock);

        var session = await PhoenixResidentSession.StartStrictAsync(
            hostLock,
            hostDbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = simulatorPort,
                AwaitSelectedInstrument = true,
                CommandTimeout = commandTimeout,
                StopTimeout = TimeSpan.FromSeconds(3),
                PollInterval = TimeSpan.FromMilliseconds(15),
            });
        _asyncDisposables.Add(session);

        var dualClient = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                Transport = "uds",
                UdsSocketPath = udsPath,
                DeviceHostId = "host-1",
            },
            session);
        _asyncDisposables.Add(dualClient);

        var connectResult = await dualClient.ConnectAsync();
        Assert.True(connectResult.ControlAccepted, connectResult.ControlRejectReason);
        Assert.True(connectResult.SpectrumAccepted, connectResult.SpectrumRejectReason);

        return (session, dualClient, hostLock);
    }

    private static async Task ResetAndMigrateAsync(string connectionString, string lockDir)
    {
        await using (var conn = new NpgsqlConnection(connectionString))
        {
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

        using var migrationLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName,
            LockDirectory = lockDir,
        });
        await DatabaseMigrationRunner.MigrateAsync(migrationLock, connectionString);
    }

    private static async Task WaitForDeviceHostConnectedAsync(WebApplication app)
    {
        var gateway = app.Services.GetRequiredService<IDeviceHostGateway>();
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var snap = gateway.GetSessionSnapshot();
            if (snap.ControlStreamConnected && snap.SpectrumStreamConnected)
            {
                return;
            }

            await Task.Delay(40);
        }

        throw new TimeoutException("DeviceHost streams did not connect in time.");
    }

    private static async Task WaitForGateOpenAsync(WebApplication app, string instrumentId)
    {
        var runtime = app.Services.GetRequiredService<IInstrumentRuntimeService>();
        var gateway = app.Services.GetRequiredService<IDeviceHostGateway>();
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(12);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var rt = await runtime.GetRuntimeAsync(instrumentId);
            if (rt is { CanAcceptNewWork: true } && gateway.GetSessionSnapshot().CanAcceptNewOrdinaryWork)
            {
                return;
            }

            await Task.Delay(40);
        }

        throw new TimeoutException("Instrument gate did not open in time.");
    }

    private static async Task<(Guid MethodId, Guid RevisionId)> CreateAndPublishChiantiMethodAsync(
        HttpClient client, string measurementMode, double startNm = 780, double endNm = 380, double intervalNm = 1)
    {
        using var createResp = await client.PostAsJsonAsync("/api/methods", new
        {
            requestId = Guid.NewGuid(),
            name = $"Chianti 可见光 ({measurementMode})",
            configuration = MethodTestBody.Scan(new
            {
                startWavelengthNm = startNm,
                endWavelengthNm = endNm,
                intervalNm,
                scanSpeedCode = intervalNm < 0.2 ? 5 : 7,
                measurementMode,
                slitBandwidthNm = 1.0,
                uvLampEnabled = false,
                visibleLampEnabled = true,
                lampSwitchWavelengthNm = 340,
            }),
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var methodId = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();

        using var pubResp = await client.PostAsJsonAsync($"/api/methods/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pubResp.StatusCode);
        var revisionId = (await pubResp.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
        return (methodId, revisionId);
    }

    private static async Task<Guid> SaveAndPublishChiantiV1Async(HttpClient client, Guid methodRevisionId,
        string formula = WorkflowFormulaFixtures.Colour)
    {
        var draft = (await client.GetFromJsonAsync<JsonObject>("/api/workflows/chianti/draft"))!;
        var definition = draft["definition"]!.AsObject();
        var scanNode = definition["nodes"]!.AsArray().Single(node => node!["typeId"]!.GetValue<string>() == "measurement.scan")!;
        scanNode["config"]!["methodRevisionId"] = methodRevisionId.ToString();
        definition["nodes"]![2]!["config"] = JsonNode.Parse(formula);

        using var saved = await client.PutAsJsonAsync("/api/workflows/chianti/draft", new
        {
            expectedVersion = draft["version"]!.GetValue<long>(),
            definition,
            positions = draft["positions"],
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var version = (await saved.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>();

        using var published = await client.PostAsJsonAsync("/api/workflows/chianti/revisions", new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        return (await published.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
    }

    private static async Task<Guid> SaveAndPublishChiantiDualProcessingAsync(HttpClient client, Guid methodRevisionId)
    {
        var draft = (await client.GetFromJsonAsync<JsonObject>("/api/workflows/chianti/draft"))!;
        var definition = JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Chianti 色强与色调分析",
              "nodes": [
                {"id":"prepare","title":"制样确认","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"完成制样并确认样品已就绪。"}},
                {"id":"scan","title":"可见光扫描","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{methodRevisionId}}}"}},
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

        using var saved = await client.PutAsJsonAsync("/api/workflows/chianti/draft", new
        {
            expectedVersion = draft["version"]!.GetValue<long>(),
            definition,
            positions = draft["positions"],
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var version = (await saved.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>();

        using var published = await client.PostAsJsonAsync("/api/workflows/chianti/revisions", new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        return (await published.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
    }

    private static async Task<Guid> SaveAndPublishChiantiV2WithReviewAsync(HttpClient client, Guid methodRevisionId)
    {
        var draft = (await client.GetFromJsonAsync<JsonObject>("/api/workflows/chianti/draft"))!;
        var definition = JsonNode.Parse($$$"""
            {
              "schemaVersion": 1,
              "definitionId": "chianti-colour-analysis",
              "title": "Chianti 色强与色调分析（复核后登记）",
              "nodes": [
                {"id":"prepare","title":"制样确认","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"完成制样并确认样品已就绪。","role":"preparation"}},
                {"id":"scan","title":"可见光扫描","typeId":"measurement.scan","typeVersion":"1.0.0","config":{"methodRevisionId":"{{{methodRevisionId}}}"}},
                {"id":"colour","title":"色强计算","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Colour}}}},
                {"id":"hue","title":"色调计算","typeId":"processing.scientific","typeVersion":"1.0.0","config":{{{WorkflowFormulaFixtures.Hue}}}},
                {"id":"review","title":"结果复核","typeId":"manual.confirm","typeVersion":"1.0.0","config":{"instruction":"复核色强与色调结果，确认后再登记。","role":"review"}},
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

        using var saved = await client.PutAsJsonAsync("/api/workflows/chianti/draft", new
        {
            expectedVersion = draft["version"]!.GetValue<long>(),
            definition,
            positions = draft["positions"],
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var version = (await saved.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>();

        using var published = await client.PostAsJsonAsync("/api/workflows/chianti/revisions", new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        return (await published.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
    }

    private static async Task<Guid> CreateSampleAsync(HttpClient client, string name)
    {
        using var resp = await client.PostAsJsonAsync("/api/samples", new { name });
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<JsonObject>())!["sampleId"]!.GetValue<Guid>();
    }

    private static Task<JsonObject> WaitForRunStatusAsync(HttpClient client, string runUrl, string status, TimeSpan? timeout = null) =>
        WaitForRunAsync(client, runUrl, run => run["status"]?.GetValue<string>() == status, timeout);

    private static async Task<JsonObject> WaitForRunAsync(
        HttpClient client, string runUrl, Func<JsonObject, bool> predicate, TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(20));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        do
        {
            var run = (await client.GetFromJsonAsync<JsonObject>(runUrl, cts.Token))!;
            if (predicate(run))
            {
                return run;
            }
        }
        while (await timer.WaitForNextTickAsync(cts.Token));

        throw new TimeoutException($"Run at {runUrl} did not satisfy predicate.");
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FindRepoRoot([CallerFilePath] string sourcePath = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(sourcePath)!);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FlowPilot.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not find FlowPilot.sln.");
    }
}
