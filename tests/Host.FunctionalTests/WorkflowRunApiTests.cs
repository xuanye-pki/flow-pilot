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
[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class WorkflowRunApiTests : WorkflowRunApiTestBase
{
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

    [PostgresRequiredFact]
    public async Task PublishedRevisionAndPreparationWaitSurviveReopeningAndServerRestart()
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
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

    [PostgresRequiredFact]
    public async Task ConcurrentPreparationResponseSettlesOnceAndReplaysAfterRestart()
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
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

    [PostgresRequiredTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentManagedConfirmationReplaysReceiptAfterTargetBecomesUnavailable(bool selectionChanged)
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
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

    [PostgresRequiredFact]
    public async Task StaleScanTargetLeavesPreparationWaiting()
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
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

    [PostgresRequiredFact]
    public async Task LateAdmissionRejectionSettlesTheOriginalUncertainScan()
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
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

    [PostgresRequiredFact]
    public async Task ScanBindsOneAcquisitionOnlyAfterTheFormalSpectrumIsReadable()
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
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

}
