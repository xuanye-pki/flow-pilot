using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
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
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.Workflow;
using FlowPilot.Server;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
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
        await firstPage.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft");
        var run = await StartRunAsync(firstPage, await CreateSampleAsync(firstPage), await PublishAsync(firstPage, 1));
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
        await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft");
        var revisionId = await PublishAsync(client, 1);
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
        await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft");
        var run = await StartRunAsync(client, await CreateSampleAsync(client), await PublishAsync(client, 1));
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
            await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft");
            var revisionId = await PublishAsync(client, 1);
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
            await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft");
            var revisionId = await PublishAsync(client, 1);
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
    public async Task PublishedSpectrumSettlesColourIntensityOrRetainsEvidence(string? inputProblem)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var storage = await WorkflowRunTestStorage.CreateAsync(connectionString);
        var boundary = new SimulatedScanBoundary();
        string runUrl;
        JsonObject expected;
        await using (var app = await storage.StartServerAsync(boundary, enableResults: true))
        {
            using var client = app.GetTestClient();
            await client.GetFromJsonAsync<JsonObject>(WorkflowUrl + "/draft");
            var revisionId = await PublishAsync(client, 1);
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

            boundary.PublishSpectrum(inputProblem);
            if (inputProblem is not null)
            {
                var blocked = await WaitForStatusAsync(client, runUrl, "CalculationNeedsAttention");
                Assert.Equal(boundary.Acquisition!.AcquisitionId, blocked["scan"]!["evidence"]!["acquisitionId"]!.GetValue<Guid>());
                Assert.Equal(boundary.Acquisition.ArtifactId, blocked["scan"]!["output"]!["artifactId"]!.GetValue<Guid>());
                Assert.Equal("InvalidColourIntensityInput", blocked["result"]!["failureCode"]!.GetValue<string>());
                Assert.Contains(inputProblem == "MissingWavelength" ? "520 nm" : "交接记录", blocked["result"]!["reason"]!.GetValue<string>());
                Assert.Null(blocked["result"]!["calculationId"]);
                using var failed = await client.GetAsync(runUrl + "/result");
                Assert.Equal(HttpStatusCode.NotFound, failed.StatusCode);
                Assert.Single(boundary.Requests);
                return;
            }

            var completed = await WaitForStatusAsync(client, runUrl, "Completed");
            expected = (await client.GetFromJsonAsync<JsonObject>(runUrl + "/result"))!;
            Assert.Equal("register", completed["currentStep"]!["id"]!.GetValue<string>());
            Assert.Equal(revisionId, completed["revision"]!["revisionId"]!.GetValue<Guid>());
            Assert.Equal("Operator Chen", completed["preparation"]!["receipt"]!["operatorName"]!.GetValue<string>());
            Assert.True(completed["scan"]!["target"]!["isSimulated"]!.GetValue<bool>());
            Assert.Equal(boundary.Acquisition!.ArtifactId, expected["input"]!["artifactId"]!.GetValue<Guid>());
            Assert.Equal(boundary.Acquisition.AcquisitionId, expected["input"]!["acquisitionId"]!.GetValue<Guid>());
            Assert.Equal(2, expected["input"]!["pathLengthMm"]!.GetValue<double>());
            Assert.Equal("wine-colour-intensity/v1", expected["algorithmVersion"]!.GetValue<string>());
            Assert.Equal(7.7, expected["value"]!.GetValue<double>(), 10);
            Assert.Equal(expected["calculationId"]!.GetValue<Guid>(), completed["result"]!["calculationId"]!.GetValue<Guid>());
            Assert.Single(boundary.Requests);
        }

        await using var reopened = await storage.StartServerAsync(boundary, enableResults: true);
        using var history = reopened.GetTestClient();
        Assert.True(JsonNode.DeepEquals(expected, await history.GetFromJsonAsync<JsonObject>(runUrl + "/result")));
        var entry = Assert.Single((await history.GetFromJsonAsync<JsonArray>(RunsUrl))!)!;
        Assert.Equal("Completed", entry["status"]!.GetValue<string>());
        using var downloaded = await history.GetAsync($"/api/acquisitions/{boundary.Acquisition!.AcquisitionId}/sp");
        Assert.Equal(HttpStatusCode.OK, downloaded.StatusCode);
        Assert.Equal($"{boundary.Acquisition.ArtifactId}.sp", downloaded.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal(expected["input"]!["contentSha256"]!.GetValue<string>(),
            new SpSpectrumCodec().ComputeSha256Hex(await downloaded.Content.ReadAsByteArrayAsync()));
        Assert.Single(boundary.Requests);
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

    private sealed class SimulatedScanBoundary :
        IWorkstationInstrumentService, IInstrumentRegistrationService, IMeasurementAcquisitionService, IManagedSpectrumStorage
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
        private ArtifactRecord? _publishedArtifact;
        private byte[]? _publishedContent;
        private bool _wrongPublishedArtifact;

        public void PublishSpectrum(string? inputProblem)
        {
            var acquisition = Acquisition ?? throw new InvalidOperationException("Start the scan before publishing.");
            var artifactId = Guid.NewGuid();
            var wavelengths = Enumerable.Range(0, 401).Select(index => 780d - index).ToArray();
            var values = new double[401];
            values[360] = 0.2;
            values[260] = 0.34;
            values[160] = 1;
            if (inputProblem == "MissingWavelength")
            {
                wavelengths[260] = 520.25;
            }

            var document = new SpSpectrumDocument
            {
                Id = acquisition.AcquisitionId.ToString(),
                DSets = new Dictionary<string, SpDSet2D>
                {
                    [SpDSetNames.Spectrum] = new(new("Wavelength", SpUnitType.Nanometer, wavelengths),
                        new("Absorbance", SpUnitType.Absorbance, values)),
                },
                AcquisitionMetadata = new()
                {
                    InstrumentId = acquisition.InstrumentId,
                    AcquisitionId = acquisition.AcquisitionId.ToString(),
                    OperationId = acquisition.OperationId!.Value.ToString(),
                    ReceivedPointCount = 401,
                    ExpectedPointCount = 401,
                },
            };
            var codec = new SpSpectrumCodec();
            _publishedContent = codec.Encode(document);
            _publishedArtifact = new(artifactId, acquisition.OperationId!.Value, ManagedStorageOptions.DefaultArtifactFormatId,
                $"{artifactId}.sp", codec.ComputeSha256Hex(_publishedContent), _publishedContent.Length, false, 401, DateTimeOffset.UtcNow);
            Acquisition = acquisition with
            {
                State = AcquisitionState.Completed,
                CoverageState = SpectrumCoverageState.Full,
                ReceivedPointCount = 401,
                ArtifactId = artifactId,
            };
            _wrongPublishedArtifact = inputProblem == "WrongArtifact";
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
                request.IntervalNm, request.ScanSpeedCode, 401, "PassiveScan", 1, "test-digest");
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
            Task.FromResult(Acquisition is { } acquisition && acquisition.AcquisitionId == id ? acquisition : null);

        public Task<AcquisitionRecord?> GetAcquisitionByIdempotencyKeyAsync(string key, CancellationToken ct) =>
            Task.FromResult(!HideAcquisitionLookup && Requests.TryPeek(out var request) && request.IdempotencyKey == key ? Acquisition : null);

        public Task<ArtifactDownloadResult?> GetArtifactDownloadAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<ArtifactDownloadResult?>(ArtifactReadable &&
                Acquisition is { ArtifactId: { } artifactId } acquisition && acquisition.AcquisitionId == id
                    ? new(artifactId, $"{artifactId}.sp", _publishedArtifact?.ContentSha256 ?? "test-sha256", _publishedContent ?? [1])
                    : null);

        public Task<(ArtifactRecord Artifact, byte[] Content)?> ReadArtifactBytesAsync(Guid artifactId, CancellationToken ct) =>
            Task.FromResult<(ArtifactRecord Artifact, byte[] Content)?>(_publishedArtifact?.ArtifactId == artifactId &&
                _publishedContent is { } content ? (_wrongPublishedArtifact ? _publishedArtifact with { ArtifactId = Guid.Empty } : _publishedArtifact, content) : null);

        public Task<CommitOperationSnapshot> EnsureCommitOperationAsync(BeginCommitOperationRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<ChunkReceiveResult> ReceiveChunkAsync(ReceiveSpectrumChunkRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<SealAndPublishResult> SealAndPublishAsync(SealAndPublishRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<CommitOperationSnapshot?> GetCommitOperationAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<ArtifactRecord?> GetArtifactByCommitOperationAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<ArtifactRecord?> GetArtifactAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<SpSpectrumDocument> ReadArtifactSpectrumAsync(Guid id, SpDecodeOptions? options, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<SpectrumChunkPoint>> ReadStagedSpectrumPointsAsync(Guid id, string streamId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<CloseFailedResult> CloseFailedAsync(CloseFailedRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<ReconciliationSummary> ReconcilePendingOperationsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<StagingCleanupResult> CleanupStagingAsync(StagingCleanupRequest request, CancellationToken ct) => throw new NotSupportedException();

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

        public static async Task<WorkflowRunTestStorage> CreateAsync(string connectionString)
        {
            var storage = new WorkflowRunTestStorage(connectionString);
            try
            {
                await storage.ApplyMigrationAsync("0007_workflow_definitions.sql");
                await storage.ApplyMigrationAsync("0008_workflow_runs.sql");
                await storage.ApplyMigrationAsync("0009_workflow_scan_execution.sql");
                await storage.ApplyMigrationAsync("0010_workflow_colour_results.sql");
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
                .Replace("samples.", _samplesSchema + ".", StringComparison.Ordinal)
                .Replace("EXISTS scientific_processing;", $"EXISTS {_processingSchema};", StringComparison.Ordinal)
                .Replace("scientific_processing.", _processingSchema + ".", StringComparison.Ordinal);
            await ExecuteAsync(sql);
        }

        public async Task<WebApplication> StartServerAsync(SimulatedScanBoundary? boundary = null, bool enableResults = false)
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _workflowSchema, Pooling = false };
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddWorkflowDefinitions(settings.ConnectionString);
            settings.SearchPath = _samplesSchema;
            builder.Services.AddSamplesPersistence(settings.ConnectionString);
            settings.SearchPath = _processingSchema;
            builder.Services.AddColourIntensityCalculations(settings.ConnectionString);
            if (enableResults && boundary is not null)
            {
                builder.Services.AddScientificDataModule();
                builder.Services.AddSingleton<IManagedSpectrumStorage>(boundary);
                builder.Services.AddHostedService<WorkflowResultCoordinator>();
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
            app.MapWorkflowApi();
            app.MapSamplesApi();
            app.MapWorkflowRunApi();
            app.MapAcquisitionApi();
            await app.StartAsync();
            return app;
        }

        public async ValueTask DisposeAsync() => await ExecuteAsync($"DROP SCHEMA IF EXISTS {_workflowSchema}, {_samplesSchema}, {_processingSchema} CASCADE;");

        private async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
