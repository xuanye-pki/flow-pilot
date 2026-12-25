using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Dapper;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Server;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Integration;
using FlowPilot.Server.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
public sealed class MethodRevisionSelectionApiTests
{
    private const string MethodsUrl = "/api/methods";
    private const string RevisionsUrl = "/api/methods/revisions";
    private const string AcquisitionsUrl = "/api/acquisitions";

    [Fact]
    public async Task PublishedRevisionsListIncludesAllNineParametersUnitsAndRejectsUnknownOrDraftIds()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await MethodRevisionFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "固定修订测试方法", description = "九项参数核对", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var method = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = method["methodId"]!.GetValue<Guid>();
        var methodCode = method["methodCode"]!.GetValue<string>();

        // Draft-only methodId must be rejected with 404 when queried as a revision.
        using var draftAsRevisionResp = await client.GetAsync($"{RevisionsUrl}/{methodId}");
        Assert.Equal(HttpStatusCode.NotFound, draftAsRevisionResp.StatusCode);
        var draftError = (await draftAsRevisionResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodRevisionNotFound", draftError["code"]!.GetValue<string>());

        // Unknown GUID must return 404.
        using var unknownResp = await client.GetAsync($"{RevisionsUrl}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, unknownResp.StatusCode);

        // Publish V1
        using var pub1Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub1Resp.StatusCode);
        var v1 = (await pub1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v1Id = v1["revisionId"]!.GetValue<Guid>();

        // Edit draft to single-lamp V2 and publish V2
        var v2Params = new JsonObject
        {
            ["startWavelengthNm"] = 720,
            ["endWavelengthNm"] = 360,
            ["intervalNm"] = 0.5,
            ["scanSpeedCode"] = 6,
            ["measurementMode"] = "Absorbance",
            ["slitBandwidthNm"] = 1.0,
            ["uvLampEnabled"] = false,
            ["visibleLampEnabled"] = true,
            ["lampSwitchWavelengthNm"] = 340,
        };
        using var saveV2Resp = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "固定修订测试方法",
            description = "单灯 V2",
            configuration = MethodTestBody.Scan(v2Params),
        });
        Assert.Equal(HttpStatusCode.OK, saveV2Resp.StatusCode);

        using var pub2Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub2Resp.StatusCode);
        var v2 = (await pub2Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v2Id = v2["revisionId"]!.GetValue<Guid>();

        // List published revisions includes full parameters, effective switch point, speed nm/min, and unit.
        var revisions = (await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!;
        Assert.Equal(2, revisions.Count);

        var listedV1 = Assert.Single(revisions, r => r!["revisionId"]!.GetValue<Guid>() == v1Id)!;
        Assert.Equal(methodId, listedV1["methodId"]!.GetValue<Guid>());
        Assert.Equal(methodCode, listedV1["methodCode"]!.GetValue<string>());
        Assert.Equal("固定修订测试方法", listedV1["methodName"]!.GetValue<string>());
        Assert.Equal(1, listedV1["revisionNumber"]!.GetValue<int>());
        Assert.NotNull(listedV1["publishedAtUtc"]);
        Assert.Equal(480.0, listedV1["scanSpeedNmPerMin"]!.GetValue<double>());
        Assert.Equal("A", listedV1["resultUnit"]!.GetValue<string>());
        Assert.Equal(340, listedV1["effectiveLampSwitchWavelengthNm"]!.GetValue<int>());
        Assert.Equal(201, listedV1["expectedPointCount"]!.GetValue<int>());

        var listedV1Params = listedV1["parameters"]!.AsObject();
        Assert.Equal(600, listedV1Params["startWavelengthNm"]!.GetValue<double>());
        Assert.Equal(400, listedV1Params["endWavelengthNm"]!.GetValue<double>());
        Assert.Equal(1.0, listedV1Params["intervalNm"]!.GetValue<double>());
        Assert.Equal(7, listedV1Params["scanSpeedCode"]!.GetValue<int>());
        Assert.Equal("Absorbance", listedV1Params["measurementMode"]!.GetValue<string>());
        Assert.Equal(2.0, listedV1Params["slitBandwidthNm"]!.GetValue<double>());
        Assert.True(listedV1Params["uvLampEnabled"]!.GetValue<bool>());
        Assert.True(listedV1Params["visibleLampEnabled"]!.GetValue<bool>());
        Assert.Equal(340, listedV1Params["lampSwitchWavelengthNm"]!.GetValue<int>());

        var listedV2 = Assert.Single(revisions, r => r!["revisionId"]!.GetValue<Guid>() == v2Id)!;
        Assert.Equal(2, listedV2["revisionNumber"]!.GetValue<int>());
        Assert.Equal(300.0, listedV2["scanSpeedNmPerMin"]!.GetValue<double>());
        Assert.Equal("A", listedV2["resultUnit"]!.GetValue<string>());
        Assert.Null(listedV2["effectiveLampSwitchWavelengthNm"]);

        // V1 readback via GET /api/methods/revisions/{v1Id} remains unchanged after V2 publish.
        var readV1 = (await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{v1Id}"))!;
        Assert.True(JsonNode.DeepEquals(v1, readV1));
    }

    [PostgresRequiredFact]
    public async Task MethodCheckAndStartAcquisitionValidateFrozenPublicationConfigurationAndKeepLegacyFallback()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!;

        await using var fixture = await FullServerFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        using var createResp = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(),
            name = "Frozen Config Check",
            configuration = MethodTestBody.Scan(),
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var methodId = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();

        using var pubResp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new
        {
            expectedDraftVersion = 1L,
            requestId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.Created, pubResp.StatusCode);
        var revisionId = (await pubResp.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();

        string originalPublicationJson;
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync();
            originalPublicationJson = await conn.ExecuteScalarAsync<string?>(
                "SELECT publication::text FROM methods.method_revisions WHERE revision_id = @RevisionId;",
                new { RevisionId = revisionId }) ?? throw new InvalidOperationException("Expected publication JSON.");
        }

        var originalId = revisionId;
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await Assert.ThrowsAsync<PostgresException>(() => conn.ExecuteAsync(
                "UPDATE methods.method_revisions SET publication = publication WHERE revision_id = @originalId", new { originalId }));
        }

        async Task AppendPublicationAsync(string publicationJson)
        {
            await using var conn = new NpgsqlConnection(connectionString);
            revisionId = Guid.NewGuid();
            await conn.ExecuteAsync("""
                INSERT INTO methods.method_revisions (revision_id, method_id, method_name, instrument_model, method_type,
                    revision_number, draft_version, configuration, semantic_digest, acquisition_type, parameters,
                    effective_lamp_switch_wavelength_nm, expected_point_count, publication)
                SELECT @revisionId, method_id, method_name, instrument_model, method_type,
                    n, n, configuration, semantic_digest, acquisition_type, parameters,
                    effective_lamp_switch_wavelength_nm, expected_point_count, CAST(@publicationJson AS jsonb)
                FROM methods.method_revisions CROSS JOIN
                    (SELECT max(revision_number) + 1 AS n FROM methods.method_revisions WHERE method_id = @methodId) numbers
                WHERE revision_id = @originalId;
                """, new { revisionId, publicationJson, originalId, methodId });
        }

        string CheckUrl() => $"{AcquisitionsUrl}/method-check?methodRevisionId={revisionId}&instrumentId={fixture.InstrumentId}";

        var invalidCases = new (string Name, Action<JsonObject> Mutate, string[] ExpectedCodes)[]
        {
            ("wrong-instrument-model", cfg => cfg["instrumentModel"] = "Lambda 365", ["InstrumentModelIncompatible"]),
            ("wrong-schema-version", cfg => cfg["schemaVersion"] = 2, ["UnsupportedSchemaVersion"]),
            ("use-100-baseline", cfg => cfg["use100Baseline"] = true, ["MethodExecutionUnavailable"]),
            ("use-0-baseline", cfg => cfg["use0Baseline"] = true, ["MethodExecutionUnavailable"]),
            ("multiple-cycles", cfg => cfg["cycles"] = new JsonObject { ["count"] = 2, ["mode"] = "Fixed", ["interval"] = 10, ["unit"] = "Seconds" }, ["MethodCycleExecutionUnavailable"]),
            ("active-linear-cell-changer", cfg => cfg["accessories"] = new JsonObject
            {
                ["linearCellChanger"] = new JsonObject
                {
                    ["enabled"] = true, ["slotCount"] = 8, ["enabledSlots"] = new JsonArray(1), ["autozeroEveryCell"] = false,
                },
            }, ["MethodAccessoryExecutionUnavailable"]),
            ("active-peltier", cfg => cfg["accessories"] = new JsonObject
            {
                ["peltier"] = new JsonObject { ["enabled"] = true, ["kind"] = "PTCK" },
            }, ["MethodTemperatureExecutionUnavailable"]),
            ("active-processing-step", cfg => cfg["processing"] = new JsonObject
            {
                ["preProcessChain"] = new JsonArray(new JsonObject
                {
                    ["id"] = Guid.NewGuid(), ["type"] = "Smooth", ["name"] = "Smooth",
                    ["enabled"] = true, ["dependsOn"] = new JsonArray(),
                    ["parameters"] = new JsonObject { ["points"] = "5" },
                }),
                ["postProcessChain"] = new JsonArray(),
            }, ["MethodProcessingExecutionUnavailable"]),
            ("peak-threshold-pair", cfg => cfg["processing"] = new JsonObject
            {
                ["preProcessChain"] = new JsonArray(new JsonObject
                {
                    ["id"] = Guid.NewGuid(), ["type"] = "PeakTable", ["name"] = "Peak",
                    ["enabled"] = false, ["dependsOn"] = new JsonArray(),
                    ["parameters"] = new JsonObject { ["thresholdA"] = "0.1" },
                }),
                ["postProcessChain"] = new JsonArray(),
            }, ["MethodPeakThresholdsExecutionUnavailable"]),
            ("peak-threshold-and-active-processing", cfg => cfg["processing"] = new JsonObject
            {
                ["preProcessChain"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = Guid.NewGuid(), ["type"] = "PeakTable", ["name"] = "Peak",
                        ["enabled"] = false, ["dependsOn"] = new JsonArray(),
                        ["parameters"] = new JsonObject { ["thresholdA"] = "0.1" },
                    },
                    new JsonObject
                    {
                        ["id"] = Guid.NewGuid(), ["type"] = "Smooth", ["name"] = "Smooth",
                        ["enabled"] = true, ["dependsOn"] = new JsonArray(),
                        ["parameters"] = new JsonObject { ["points"] = "5" },
                    }),
                ["postProcessChain"] = new JsonArray(),
            }, ["MethodPeakThresholdsExecutionUnavailable", "MethodProcessingExecutionUnavailable"]),
            ("non-executable-method-type", cfg =>
            {
                cfg.Clear();
                cfg["methodType"] = "WavelengthProgram";
                cfg["schemaVersion"] = 1;
                cfg["instrumentModel"] = "Lambda 35 Peak";
                cfg["wavelengths"] = new JsonArray(new JsonObject { ["id"] = Guid.NewGuid(), ["wavelengthNm"] = 500 });
            }, ["MethodExecutionUnavailable"]),
            ("non-executable-measurement-mode", cfg => cfg["acquisition"]!["measurementMode"] = "E1", ["MethodExecutionUnavailable"]),
        };

        foreach (var (name, mutate, expectedCodes) in invalidCases)
        {
            var mutated = JsonNode.Parse(originalPublicationJson)!.AsObject();
            mutate(mutated["configuration"]!.AsObject());
            await AppendPublicationAsync(mutated.ToJsonString());

            var check = (await client.GetFromJsonAsync<JsonObject>(CheckUrl()))!;
            Assert.False(check["isCompatible"]!.GetValue<bool>(), $"Expected incompatible for {name}");
            Assert.False(check["canStartAcquisition"]!.GetValue<bool>(), $"Expected blocked start for {name}");
            foreach (var expectedCode in expectedCodes)
            {
                Assert.Contains(check["compatibilityIssues"]!.AsArray(),
                    issue => issue!["code"]!.GetValue<string>() == expectedCode);
            }

            using var startResp = await client.PostAsJsonAsync(AcquisitionsUrl, new
            {
                idempotencyKey = $"frozen-incompatible-{name}",
                instrumentId = fixture.InstrumentId,
                methodRevisionId = revisionId,
                startWavelengthNm = 600.0,
                endWavelengthNm = 400.0,
                intervalNm = 1.0,
                scanSpeedCode = 7u,
            });
            Assert.Equal(HttpStatusCode.BadRequest, startResp.StatusCode);
            Assert.Equal("MethodIncompatible", (await startResp.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
        }

        Assert.Equal(0, await fixture.CountRowsAsync("measurement.acquisitions"));
        Assert.Equal(0, await fixture.CountRowsAsync("measurement.acquisition_requests"));
        Assert.Equal(0, await fixture.CountRowsAsync("instruments.instrument_operations"));
        Assert.Equal(0, fixture.Gateway.DispatchCount);

        // The valid original remains selectable and unchanged.
        revisionId = originalId;
        var legacyCheck = (await client.GetFromJsonAsync<JsonObject>(CheckUrl()))!;
        Assert.True(legacyCheck["isCompatible"]!.GetValue<bool>());
        Assert.True(legacyCheck["canStartAcquisition"]!.GetValue<bool>());
        Assert.Empty(legacyCheck["compatibilityIssues"]!.AsArray());
    }

    [Fact]
    public async Task StartAcquisitionRejectsUnknownOrDraftMethodRevisionWithZeroAcquisitionsAndZeroPhysicalCommands()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await FullServerFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        // Create an unpublished draft method.
        using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "未发布草稿方法", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var draftMethod = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var draftMethodId = draftMethod["methodId"]!.GetValue<Guid>();

        // 1. Unknown random revisionId -> 404 MethodRevisionNotFound
        using var unknownResp = await client.PostAsJsonAsync(AcquisitionsUrl, new
        {
            idempotencyKey = "unknown-rev-1",
            instrumentId = fixture.InstrumentId,
            startWavelengthNm = 600.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7u,
            methodRevisionId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.NotFound, unknownResp.StatusCode);
        var unknownErr = (await unknownResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodRevisionNotFound", unknownErr["code"]!.GetValue<string>());

        // 2. Empty GUID revisionId -> 404 MethodRevisionNotFound
        using var emptyResp = await client.PostAsJsonAsync(AcquisitionsUrl, new
        {
            idempotencyKey = "empty-rev-1",
            instrumentId = fixture.InstrumentId,
            startWavelengthNm = 600.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7u,
            methodRevisionId = Guid.Empty,
        });
        Assert.Equal(HttpStatusCode.NotFound, emptyResp.StatusCode);

        // 3. Draft-only methodId -> 400 MethodRevisionNotPublished
        using var draftResp = await client.PostAsJsonAsync(AcquisitionsUrl, new
        {
            idempotencyKey = "draft-rev-1",
            instrumentId = fixture.InstrumentId,
            startWavelengthNm = 600.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7u,
            methodRevisionId = draftMethodId,
        });
        Assert.Equal(HttpStatusCode.BadRequest, draftResp.StatusCode);
        var draftErr = (await draftResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodRevisionNotPublished", draftErr["code"]!.GetValue<string>());

        // Zero acquisitions, zero requests, zero instrument operations, zero physical dispatches.
        Assert.Equal(0, await fixture.CountRowsAsync("measurement.acquisitions"));
        Assert.Equal(0, await fixture.CountRowsAsync("measurement.acquisition_requests"));
        Assert.Equal(0, await fixture.CountRowsAsync("instruments.instrument_operations"));
        Assert.Equal(0, fixture.Gateway.DispatchCount);
    }

    [PostgresRequiredFact]
    public async Task StartPublishedMethodRechecksClosedProcessGateWithoutConsumingTheRequestKey()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!;

        await using var fixture = await FullServerFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        using var create = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Published method gate recheck", configuration = MethodTestBody.Scan(),
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var methodId = (await create.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        using var publish = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new
        {
            expectedDraftVersion = 1L, requestId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        var revisionId = (await publish.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
        var checkUrl = $"{AcquisitionsUrl}/method-check?methodRevisionId={revisionId}&instrumentId={fixture.InstrumentId}";
        var readyCheck = (await client.GetFromJsonAsync<JsonObject>(checkUrl))!;
        Assert.True(readyCheck["canStartAcquisition"]!.GetValue<bool>());

        const string gateReason = "Process gate closed before instrument state catches up.";
        fixture.ProcessGate.TripCommunicationGate(gateReason, requiresOperatorConfirmation: false);
        Assert.True(fixture.Gateway.GetSessionSnapshot().CanExecuteNewScan);
        var closedCheck = (await client.GetFromJsonAsync<JsonObject>(checkUrl))!;
        Assert.True(closedCheck["isCompatible"]!.GetValue<bool>());
        Assert.False(closedCheck["canStartAcquisition"]!.GetValue<bool>());
        Assert.Contains(closedCheck["readinessBlockingReasons"]!.AsArray(),
            issue => issue!["code"]!.GetValue<string>() == "ServerGateClosed" &&
                     issue["message"]!.GetValue<string>() == gateReason);

        var start = new
        {
            idempotencyKey = "published-method-process-gate",
            instrumentId = fixture.InstrumentId,
            methodRevisionId = revisionId,
            startWavelengthNm = 600.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7u,
        };
        using var rejected = await client.PostAsJsonAsync(AcquisitionsUrl, start);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        var rejection = (await rejected.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("GateClosed", rejection["code"]!.GetValue<string>());
        Assert.Equal(gateReason, rejection["message"]!.GetValue<string>());
        await AssertNoAcquisitionOrDispatchAsync(fixture);

        // Communication recovery does not clear a still-required confirmation.
        fixture.ProcessGate.TripCommunicationGate(gateReason, requiresOperatorConfirmation: true);
        fixture.ProcessGate.NotifyCommunicationRecovered();
        using var confirmationBlocked = await client.PostAsJsonAsync(AcquisitionsUrl, start);
        Assert.Equal(HttpStatusCode.Conflict, confirmationBlocked.StatusCode);
        var confirmationReason = (await confirmationBlocked.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("GateClosed", confirmationReason["code"]!.GetValue<string>());
        Assert.Contains("待人工核对确认", confirmationReason["message"]!.GetValue<string>());
        await AssertNoAcquisitionOrDispatchAsync(fixture);

        Assert.True(fixture.ProcessGate.ApplyOperatorConfirmation("test-operator", "fixture local gate recovery"));
        using var accepted = await client.PostAsJsonAsync(AcquisitionsUrl, start);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var receipt = await accepted.Content.ReadFromJsonAsync<JsonObject>();
        Assert.NotNull(receipt);

        fixture.ProcessGate.TripCommunicationGate(gateReason, requiresOperatorConfirmation: false);
        using var replay = await client.PostAsJsonAsync(AcquisitionsUrl, start);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(accepted.Headers.Location, replay.Headers.Location);
        Assert.True(JsonNode.DeepEquals(receipt, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Equal(1, await fixture.CountRowsAsync("measurement.acquisition_requests"));
        Assert.Equal(1, await fixture.CountRowsAsync("measurement.acquisitions"));
        Assert.Equal(1, await fixture.CountRowsAsync("instruments.instrument_operations"));
        Assert.Equal(0, fixture.Gateway.DispatchCount);
    }

    [Fact]
    public async Task ArchivedMethodRejectsFreshStartButReturnsPreviouslyAcceptedStandaloneReceipt()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await FullServerFixture.StartAsync(connectionString, includeWorkflow: true, libraryAdministrator: true);
        using var client = fixture.CreateClient();
        using var create = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Archive replay", configuration = MethodTestBody.Scan(),
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var methodId = (await create.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        var methodUrl = $"{MethodsUrl}/{methodId}";
        using var publish = await client.PostAsJsonAsync($"{methodUrl}/revisions", new
        {
            expectedDraftVersion = 1L, requestId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        var revisionId = (await publish.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
        Task<HttpResponseMessage> Start(string key) => client.PostAsJsonAsync(AcquisitionsUrl, new
        {
            idempotencyKey = key,
            instrumentId = fixture.InstrumentId,
            methodRevisionId = revisionId,
            startWavelengthNm = 600.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7u,
        });

        const string acceptedKey = "standalone-before-archive";
        using var accepted = await Start(acceptedKey);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var armed = (await accepted.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(1, await fixture.AdvancePendingAcquisitionsOnceAsync());
        Assert.Equal(1, fixture.Gateway.DispatchCount);
        var before = (await client.GetFromJsonAsync<JsonObject>(accepted.Headers.Location))!;
        Assert.Equal(armed["requestId"]!.GetValue<Guid>(), before["requestId"]!.GetValue<Guid>());
        Assert.Equal(armed["operationId"]!.GetValue<Guid>(), before["operationId"]!.GetValue<Guid>());

        var preview = (await client.GetFromJsonAsync<JsonObject>($"{methodUrl}/archive-preview"))!;
        using var archive = await ConfirmArchive(client, methodUrl, preview);
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        Assert.NotNull((await client.GetFromJsonAsync<JsonObject>(methodUrl))!["archivedAtUtc"]);

        using var replay = await Start(acceptedKey);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(accepted.Headers.Location, replay.Headers.Location);
        Assert.True(JsonNode.DeepEquals(before, await replay.Content.ReadFromJsonAsync<JsonObject>()));

        using var fresh = await Start("standalone-after-archive");
        Assert.Equal(HttpStatusCode.BadRequest, fresh.StatusCode);
        var failure = (await fresh.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodIncompatible", failure["code"]!.GetValue<string>());
        Assert.Contains("已归档", failure["message"]!.GetValue<string>());

        Assert.True(JsonNode.DeepEquals(before, await client.GetFromJsonAsync<JsonObject>(accepted.Headers.Location)));
        Assert.Equal(1, await fixture.CountRowsAsync("measurement.acquisition_requests"));
        Assert.Equal(1, await fixture.CountRowsAsync("measurement.acquisitions"));
        Assert.Equal(1, await fixture.CountRowsAsync("instruments.instrument_operations"));
        Assert.Equal(1, fixture.Gateway.DispatchCount);
    }

    [Fact]
    public async Task MethodCheckRejectsUnknownOrDraftRevisionsAndPinsV1AfterV2Published()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await FullServerFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "兼容性核对方法", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = created["methodId"]!.GetValue<Guid>();

        // Unknown GUID -> 404
        using var unknownCheck = await client.GetAsync($"{AcquisitionsUrl}/method-check?methodRevisionId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, unknownCheck.StatusCode);

        // Draft-only methodId -> 400 MethodRevisionNotPublished
        using var draftCheck = await client.GetAsync($"{AcquisitionsUrl}/method-check?methodRevisionId={methodId}");
        Assert.Equal(HttpStatusCode.BadRequest, draftCheck.StatusCode);
        var draftErr = (await draftCheck.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodRevisionNotPublished", draftErr["code"]!.GetValue<string>());

        // Publish V1
        using var pub1Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub1Resp.StatusCode);
        var v1 = (await pub1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v1Id = v1["revisionId"]!.GetValue<Guid>();

        // Edit and publish V2
        var v2Params = new JsonObject
        {
            ["startWavelengthNm"] = 760,
            ["endWavelengthNm"] = 320,
            ["intervalNm"] = 2.0,
            ["scanSpeedCode"] = 8,
            ["measurementMode"] = "Absorbance",
            ["slitBandwidthNm"] = 4.0,
            ["uvLampEnabled"] = false,
            ["visibleLampEnabled"] = true,
            ["lampSwitchWavelengthNm"] = 340,
        };
        using var saveV2 = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "兼容性核对方法",
            description = "V2",
            configuration = MethodTestBody.Scan(v2Params),
        });
        Assert.Equal(HttpStatusCode.OK, saveV2.StatusCode);
        using var pub2Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub2Resp.StatusCode);

        // Check V1 -> still returns V1 parameters, compatible & ready against Lambda 35 Peak
        using var checkV1Resp = await client.GetAsync($"{AcquisitionsUrl}/method-check?methodRevisionId={v1Id}&instrumentId={fixture.InstrumentId}");
        Assert.Equal(HttpStatusCode.OK, checkV1Resp.StatusCode);
        var checkV1 = (await checkV1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(checkV1["isCompatible"]!.GetValue<bool>());
        Assert.True(checkV1["canStartAcquisition"]!.GetValue<bool>());
        Assert.Empty(checkV1["compatibilityIssues"]!.AsArray());
        Assert.Empty(checkV1["readinessBlockingReasons"]!.AsArray());
        Assert.Equal("Lambda 35 Peak #1", checkV1["targetInstrument"]!["displayName"]!.GetValue<string>());
        Assert.Equal("Lambda 35 Peak", checkV1["targetInstrument"]!["model"]!.GetValue<string>());
        Assert.Equal("SIM-L35-7001", checkV1["targetInstrument"]!["serialNumber"]!.GetValue<string>());
        Assert.Equal(1, checkV1["revision"]!["revisionNumber"]!.GetValue<int>());
        Assert.Equal(600, checkV1["revision"]!["parameters"]!["startWavelengthNm"]!.GetValue<double>());
        Assert.Equal(480.0, checkV1["revision"]!["scanSpeedNmPerMin"]!.GetValue<double>());
        Assert.Equal("A", checkV1["revision"]!["resultUnit"]!.GetValue<string>());
    }

    [Fact]
    public async Task MethodCheckReportsIncompatibleInstrumentModelAndDisconnectedReadinessBlockingReasons()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        // 1. Incompatible model
        await using (var incompatFixture = await FullServerFixture.StartAsync(
            connectionString,
            connected: true,
            hardwareModel: "OTHER-900",
            registeredModel: "OtherSpectro"))
        {
            using var client = incompatFixture.CreateClient();
            using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "机型不兼容检查", configuration = MethodTestBody.Scan() });
            var created = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
            var methodId = created["methodId"]!.GetValue<Guid>();
            using var pubResp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
            var v1 = (await pubResp.Content.ReadFromJsonAsync<JsonObject>())!;
            var v1Id = v1["revisionId"]!.GetValue<Guid>();

            using var checkResp = await client.GetAsync($"{AcquisitionsUrl}/method-check?methodRevisionId={v1Id}");
            Assert.Equal(HttpStatusCode.OK, checkResp.StatusCode);
            var check = (await checkResp.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.False(check["isCompatible"]!.GetValue<bool>());
            Assert.False(check["canStartAcquisition"]!.GetValue<bool>());
            Assert.Contains(check["compatibilityIssues"]!.AsArray(),
                issue => issue!["code"]!.GetValue<string>() == "InstrumentModelIncompatible");

            using var rejected = await StartRejectedMethodAsync(client, incompatFixture.InstrumentId, v1Id);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal("MethodIncompatible", (await rejected.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
            await AssertNoAcquisitionOrDispatchAsync(incompatFixture);
        }

        // 2. Compatible model, disconnected DeviceHost -> isCompatible=true, canStartAcquisition=false with blocking reasons
        await using (var offlineFixture = await FullServerFixture.StartAsync(
            connectionString,
            connected: false,
            hardwareModel: "GA",
            registeredModel: "Lambda 35 Peak",
            openGate: false))
        {
            using var client = offlineFixture.CreateClient();
            using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "离线阻断检查", configuration = MethodTestBody.Scan() });
            var created = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
            var methodId = created["methodId"]!.GetValue<Guid>();
            using var pubResp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
            var v1 = (await pubResp.Content.ReadFromJsonAsync<JsonObject>())!;
            var v1Id = v1["revisionId"]!.GetValue<Guid>();

            using var checkResp = await client.GetAsync($"{AcquisitionsUrl}/method-check?methodRevisionId={v1Id}");
            Assert.Equal(HttpStatusCode.OK, checkResp.StatusCode);
            var check = (await checkResp.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(check["isCompatible"]!.GetValue<bool>());
            Assert.False(check["canStartAcquisition"]!.GetValue<bool>());
            Assert.Empty(check["compatibilityIssues"]!.AsArray());
            Assert.Contains(check["readinessBlockingReasons"]!.AsArray(),
                issue => issue!["code"]!.GetValue<string>() == "DeviceHostDisconnected");

            using var rejected = await StartRejectedMethodAsync(client, offlineFixture.InstrumentId, v1Id);
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            Assert.Equal("GateClosed", (await rejected.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
            await AssertNoAcquisitionOrDispatchAsync(offlineFixture);
        }
    }

    private static Task<HttpResponseMessage> StartRejectedMethodAsync(HttpClient client, string instrumentId, Guid revisionId) =>
        client.PostAsJsonAsync(AcquisitionsUrl, new
        {
            idempotencyKey = Guid.NewGuid().ToString("N"), instrumentId, methodRevisionId = revisionId,
            startWavelengthNm = 600.0, endWavelengthNm = 400.0, intervalNm = 1.0, scanSpeedCode = 7u,
        });

    private static async Task AssertNoAcquisitionOrDispatchAsync(FullServerFixture fixture)
    {
        Assert.Equal(0, await fixture.CountRowsAsync("measurement.acquisition_requests"));
        Assert.Equal(0, await fixture.CountRowsAsync("measurement.acquisitions"));
        Assert.Equal(0, await fixture.CountRowsAsync("instruments.instrument_operations"));
        Assert.Equal(0, fixture.Gateway.DispatchCount);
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

    private sealed class PostgresB4FactAttribute : FactAttribute
    {
        public PostgresB4FactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FLOWPILOT_POSTGRES_ACCEPTANCE") != "1" ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES_SECOND")))
            {
                Skip = "The disposable PostgreSQL acceptance harness and its second database are required.";
            }
        }
    }

    [PostgresB4Fact]
    public async Task WorkflowKeepsPublishedV1AcquisitionAndIndependentProcessingAcrossV2AndServerRestarts()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES_SECOND")!;
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal("127.0.0.1", settings.Host);
        Assert.InRange(settings.Port, 1025, 65535);
        Assert.NotEqual(55432, settings.Port);
        Assert.Matches("^fp_accept_[0-9a-f]{24}$", settings.Username ?? "");
        Assert.Equal(settings.Username + "_second", settings.Database);
        const string workflow = "/api/workflows/chianti";
        var v1Configuration = MethodTestBody.Scan(new
        {
            startWavelengthNm = 780.0, endWavelengthNm = 380.0, intervalNm = 1.0, scanSpeedCode = 7,
            measurementMode = "Absorbance", slitBandwidthNm = 1.0, uvLampEnabled = true,
            visibleLampEnabled = true, lampSwitchWavelengthNm = 350,
        });
        Guid methodId;
        await using (var initial = await FullServerFixture.StartAsync(connectionString, requireEmptyDatabase: true))
        using (var client = initial.CreateClient())
        {
            using var created = await client.PostAsJsonAsync(MethodsUrl, new
            {
                requestId = Guid.NewGuid(),
                name = "Pinned Scan V1",
                description = "V1 acquisition description",
                configuration = v1Configuration,
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            methodId = (await created.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
            Assert.Empty((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
        }

        Guid revisionId;
        Guid workflowRevisionId;
        Guid runId;
        Guid waitId;
        JsonObject v1;
        JsonObject publishedWorkflow;
        var unknownId = Guid.NewGuid();
        await using (var editor = await FullServerFixture.StartAsync(connectionString, reuseDatabase: true, includeWorkflow: true, libraryAdministrator: true))
        using (var client = editor.CreateClient())
        {
            var draft = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!;
            Assert.Equal("Pinned Scan V1", draft["name"]!.GetValue<string>());
            Assert.Equal(350, draft["configuration"]!["acquisition"]!["lampSwitchWavelengthNm"]!.GetValue<int>());
            using var publish = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions",
                new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
            v1 = (await publish.Content.ReadFromJsonAsync<JsonObject>())!;
            revisionId = v1["revisionId"]!.GetValue<Guid>();

            var workflowDraft = (await client.GetFromJsonAsync<JsonObject>($"{workflow}/draft"))!;
            var definition = workflowDraft["definition"]!.AsObject();
            var nodes = definition["nodes"]!.AsArray();
            var scan = nodes.Single(node => node!["typeId"]!.GetValue<string>() == "measurement.scan")!["config"]!;
            foreach (var invalid in new[] { methodId, unknownId })
            {
                scan["methodRevisionId"] = invalid.ToString();
                using var rejected = await client.PostAsJsonAsync($"{workflow}/validate", definition);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                Assert.Contains("MethodRevisionNotFound", await rejected.Content.ReadAsStringAsync());
            }
            Assert.Equal(0, await editor.CountRowsAsync("measurement.acquisitions"));
            Assert.Equal(0, editor.Gateway.DispatchCount);

            scan["methodRevisionId"] = revisionId.ToString();
            nodes.Single(node => node!["typeId"]!.GetValue<string>() == "processing.scientific")!["config"] =
                JsonNode.Parse(WorkflowFormulaFixtures.Colour);
            using var savedWorkflow = await client.PutAsJsonAsync($"{workflow}/draft", new
            {
                expectedVersion = workflowDraft["version"]!.GetValue<long>(),
                definition,
                positions = workflowDraft["positions"],
            });
            Assert.Equal(HttpStatusCode.OK, savedWorkflow.StatusCode);
            var workflowVersion = (await savedWorkflow.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>();
            using var publishWorkflow = await client.PostAsJsonAsync($"{workflow}/revisions", new { expectedVersion = workflowVersion });
            Assert.Equal(HttpStatusCode.Created, publishWorkflow.StatusCode);
            publishedWorkflow = (await publishWorkflow.Content.ReadFromJsonAsync<JsonObject>())!;
            workflowRevisionId = publishedWorkflow["revisionId"]!.GetValue<Guid>();
            var plan = publishedWorkflow["plan"]!["steps"]!.AsArray();
            var frozenScan = plan.Single(step => step!["id"]!.GetValue<string>() == "scan")!["scan"]!;
            var processing = plan.Single(step => step!["typeId"]!.GetValue<string>() == "processing.scientific")!["processing"]!["processingConfigSnapshot"]!;
            Assert.Equal(revisionId, frozenScan["methodRevisionId"]!.GetValue<Guid>());
            Assert.Equal("A", frozenScan["resultUnit"]!.GetValue<string>());
            Assert.Equal("workflow/chianti-colour-analysis/colour", processing["configId"]!.GetValue<string>());
            Assert.NotEqual(revisionId.ToString(), processing["formulaRevision"]!.GetValue<string>());
            Assert.Null(processing["methodRevisionId"]);
            Assert.Equal("Abs", processing["spectrum"]!["unit"]!.GetValue<string>());

            using var saveV2 = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/draft", new
            {
                expectedDraftVersion = 1L,
                name = "Different Scan V2",
                description = "V2 changes the acquisition inputs and unit",
                configuration = MethodTestBody.Scan(new
                {
                    startWavelengthNm = 700.0, endWavelengthNm = 400.0, intervalNm = 2.0, scanSpeedCode = 8,
                    measurementMode = "PercentTransmittance", slitBandwidthNm = 4.0, uvLampEnabled = false,
                    visibleLampEnabled = true, lampSwitchWavelengthNm = 340,
                }),
            });
            Assert.Equal(HttpStatusCode.OK, saveV2.StatusCode);
            using var publishV2 = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions",
                new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.Created, publishV2.StatusCode);
            var v2 = (await publishV2.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.NotEqual(revisionId, v2["revisionId"]!.GetValue<Guid>());
            Assert.Equal("%T", v2["resultUnit"]!.GetValue<string>());
            var archiveUrl = $"{MethodsUrl}/{methodId}";
            var previewUrl = archiveUrl + "/archive-preview";
            var reviewedV2 = (await client.GetFromJsonAsync<JsonObject>(previewUrl))!;
            Assert.Equal(workflowRevisionId, Assert.Single(reviewedV2["references"]!["publishedWorkflowRevisionIds"]!.AsArray())!.GetValue<Guid>());
            Assert.Equal(workflowVersion, Assert.Single(reviewedV2["references"]!["drafts"]!.AsArray())!["version"]!.GetValue<long>());

            using var laterDraft = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/draft", new
            {
                expectedDraftVersion = 2L,
                name = "Unpublished Scan V3",
                configuration = v1Configuration,
            });
            Assert.Equal(HttpStatusCode.OK, laterDraft.StatusCode);
            using var staleVersion = await ConfirmArchive(client, archiveUrl, reviewedV2);
            Assert.Equal(HttpStatusCode.Conflict, staleVersion.StatusCode);
            Assert.Contains("MethodArchiveVersionChanged", await staleVersion.Content.ReadAsStringAsync());

            var oldPlacement = (await client.GetFromJsonAsync<JsonObject>(previewUrl))!;
            var oldLibraryVersion = oldPlacement["version"]!["libraryVersion"]!.GetValue<long>();
            using var createdTemporaryFolder = await client.PostAsJsonAsync(MethodsUrl + "/folders", new { name = "Archive CAS trial" });
            Assert.Equal(HttpStatusCode.Created, createdTemporaryFolder.StatusCode);
            var tempFolder = (await createdTemporaryFolder.Content.ReadFromJsonAsync<JsonObject>())!["folderId"]!.GetValue<Guid>();
            using var moved = await client.PutAsJsonAsync(archiveUrl + "/folder", new { folderId = tempFolder, expectedLibraryVersion = oldLibraryVersion });
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
            using var movedBack = await client.PutAsJsonAsync(archiveUrl + "/folder", new { folderId = oldPlacement["version"]!["folderId"], expectedLibraryVersion = oldLibraryVersion + 1 });
            Assert.Equal(HttpStatusCode.OK, movedBack.StatusCode);
            using var rejectedOldPlacement = await ConfirmArchive(client, archiveUrl, oldPlacement);
            Assert.Equal(HttpStatusCode.Conflict, rejectedOldPlacement.StatusCode);
            Assert.Contains("MethodArchiveVersionChanged", await rejectedOldPlacement.Content.ReadAsStringAsync());

            var reviewedV3 = (await client.GetFromJsonAsync<JsonObject>(previewUrl))!;
            using var newerWorkflowDraft = await client.PutAsJsonAsync($"{workflow}/draft", new
            {
                expectedVersion = workflowVersion, definition, positions = workflowDraft["positions"],
            });
            Assert.Equal(HttpStatusCode.OK, newerWorkflowDraft.StatusCode);
            using var staleReferences = await ConfirmArchive(client, archiveUrl, reviewedV3);
            Assert.Equal(HttpStatusCode.Conflict, staleReferences.StatusCode);
            Assert.Contains("MethodArchiveReferencesChanged", await staleReferences.Content.ReadAsStringAsync());
            Assert.Null((await client.GetFromJsonAsync<JsonObject>(archiveUrl))!["archivedAtUtc"]);

            var reviewed = (await client.GetFromJsonAsync<JsonObject>(previewUrl))!;
            await using (var anonymous = await FullServerFixture.StartAsync(connectionString, reuseDatabase: true, includeWorkflow: true, useTestPrincipal: false))
            using (var anonymousClient = anonymous.CreateClient())
            {
                using var inaccessiblePreview = await anonymousClient.GetAsync(previewUrl);
                Assert.Equal(HttpStatusCode.Unauthorized, inaccessiblePreview.StatusCode);
                using var unauthorizedArchive = await ConfirmArchive(anonymousClient, archiveUrl, reviewed);
                Assert.Equal(HttpStatusCode.Unauthorized, unauthorizedArchive.StatusCode);
            }
            await using (var ordinary = await FullServerFixture.StartAsync(connectionString, reuseDatabase: true, includeWorkflow: true))
            using (var ordinaryClient = ordinary.CreateClient())
            {
                using var forbiddenPreview = await ordinaryClient.GetAsync(previewUrl);
                Assert.Equal(HttpStatusCode.Forbidden, forbiddenPreview.StatusCode);
                using var forbiddenArchive = await ConfirmArchive(ordinaryClient, archiveUrl, reviewed);
                Assert.Equal(HttpStatusCode.Forbidden, forbiddenArchive.StatusCode);
            }
            var competing = await Task.WhenAll(ConfirmArchive(client, archiveUrl, reviewed), ConfirmArchive(client, archiveUrl, reviewed));
            try
            {
                Assert.Single(competing, response => response.StatusCode == HttpStatusCode.OK);
                Assert.Single(competing, response => response.StatusCode == HttpStatusCode.Conflict);
                var receipt = (await competing.Single(response => response.IsSuccessStatusCode).Content.ReadFromJsonAsync<JsonObject>())!;
                Assert.Equal("b4-test-operator", receipt["archivedBy"]!.GetValue<string>());
                Assert.NotNull(receipt["archivedAtUtc"]);
            }
            finally
            {
                foreach (var response in competing) response.Dispose();
            }
            Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
            Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "?query=Unpublished"))!);
            var library = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/library"))!;
            Assert.Empty(library["items"]!.AsArray());
            Assert.Empty(library["folderCounts"]!.AsArray());
            Assert.Equal(0, library["totalCount"]!.GetValue<int>());
            var archived = (await client.GetFromJsonAsync<JsonObject>(archiveUrl))!;
            Assert.Equal(3L, archived["draftVersion"]!.GetValue<long>());
            Assert.Equal("Unpublished Scan V3", archived["name"]!.GetValue<string>());
            Assert.NotNull(archived["archivedAtUtc"]);
            Assert.True(JsonNode.DeepEquals(v1, await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{revisionId}")));
            var standaloneCheck = (await client.GetFromJsonAsync<JsonObject>(
                $"{AcquisitionsUrl}/method-check?methodRevisionId={revisionId}&instrumentId={editor.InstrumentId}"))!;
            Assert.False(standaloneCheck["isCompatible"]!.GetValue<bool>());
            Assert.False(standaloneCheck["canStartAcquisition"]!.GetValue<bool>());
            Assert.Contains(standaloneCheck["compatibilityIssues"]!.AsArray(),
                issue => issue!["code"]!.GetValue<string>() == "MethodArchived");
            using var rejectedStandaloneStart = await client.PostAsJsonAsync(AcquisitionsUrl, new
            {
                idempotencyKey = Guid.NewGuid().ToString("N"),
                instrumentId = editor.InstrumentId,
                methodRevisionId = revisionId,
                startWavelengthNm = 780.0,
                endWavelengthNm = 380.0,
                intervalNm = 1.0,
                scanSpeedCode = 7,
            });
            Assert.Equal(HttpStatusCode.BadRequest, rejectedStandaloneStart.StatusCode);
            var archiveRejection = (await rejectedStandaloneStart.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("MethodIncompatible", archiveRejection["code"]!.GetValue<string>());
            Assert.Contains("已归档", archiveRejection["message"]!.GetValue<string>());
            Assert.Equal(0, await editor.CountRowsAsync("measurement.acquisition_requests"));
            Assert.Equal(0, await editor.CountRowsAsync("measurement.acquisitions"));
            Assert.Equal(0, await editor.CountRowsAsync("instruments.instrument_operations"));
            Assert.Equal(0, editor.Gateway.DispatchCount);
            var archivedRevisions = (await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!;
            Assert.Equal(2, archivedRevisions.Count);
            Assert.All(archivedRevisions, revision => Assert.True(revision!["isArchived"]!.GetValue<bool>()));
            Assert.Equal("A", Assert.Single(archivedRevisions, revision =>
                revision!["revisionId"]!.GetValue<Guid>() == revisionId)!["resultUnit"]!.GetValue<string>());
            Assert.True(JsonNode.DeepEquals(v2, await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{v2["revisionId"]!.GetValue<Guid>()}")));
            using var blockedSave = await client.PutAsJsonAsync($"{archiveUrl}/draft", new
            {
                expectedDraftVersion = 3L, name = "Blocked write", configuration = v1Configuration,
            });
            Assert.Equal(HttpStatusCode.Conflict, blockedSave.StatusCode);
            Assert.Contains("MethodArchived", await blockedSave.Content.ReadAsStringAsync());
            using var blockedPublish = await client.PostAsJsonAsync($"{archiveUrl}/revisions", new { expectedDraftVersion = 3L, requestId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.Conflict, blockedPublish.StatusCode);
            Assert.Contains("MethodArchived", await blockedPublish.Content.ReadAsStringAsync());
            using var blockedMove = await client.PutAsJsonAsync($"{archiveUrl}/folder", new { folderId = (Guid?)null, expectedLibraryVersion = reviewed["version"]!["libraryVersion"]!.GetValue<long>() });
            Assert.Equal(HttpStatusCode.Conflict, blockedMove.StatusCode);
            Assert.Contains("MethodArchived", await blockedMove.Content.ReadAsStringAsync());

            using var newSample = await client.PostAsJsonAsync("/api/samples", new { name = "Synthetic reference sample" });
            Assert.Equal(HttpStatusCode.Created, newSample.StatusCode);
            var sampleId = (await newSample.Content.ReadFromJsonAsync<JsonObject>())!["sampleId"]!.GetValue<Guid>();
            using var startRun = await client.PostAsJsonAsync($"{workflow}/runs", new { sampleId, revisionId = workflowRevisionId });
            Assert.Equal(HttpStatusCode.Created, startRun.StatusCode);
            var run = (await startRun.Content.ReadFromJsonAsync<JsonObject>())!;
            runId = run["runId"]!.GetValue<Guid>();
            waitId = run["preparation"]!["waitId"]!.GetValue<Guid>();

            using var beginEarly = await client.PostAsJsonAsync($"{workflow}/runs/{runId}/scan", new { instrumentId = editor.InstrumentId });
            Assert.Equal(HttpStatusCode.Conflict, beginEarly.StatusCode);
            Assert.Equal(0, await editor.CountRowsAsync("measurement.acquisitions"));
            Assert.Equal(0, await editor.CountRowsAsync("instruments.instrument_operations"));
            Assert.Equal(0, editor.Gateway.DispatchCount);
        }

        Guid acquisitionId;
        JsonNode snapshot;
        var responseKey = Guid.NewGuid();
        var confirmation = $"{workflow}/runs/{runId}/waits/{waitId}/confirm";
        await using (var executor = await FullServerFixture.StartAsync(connectionString, reuseDatabase: true, includeWorkflow: true))
        using (var client = executor.CreateClient())
        {
            var reopened = await client.GetFromJsonAsync<JsonObject>($"{workflow}/revisions/{workflowRevisionId}");
            Assert.True(JsonNode.DeepEquals(publishedWorkflow, reopened));
            var retired = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!;
            var sourceDraft = retired["configuration"]!.DeepClone();
            foreach (var operation in new[] { "Clone", "SaveAs" })
            {
                using var copy = await client.PostAsJsonAsync(MethodsUrl, new
                {
                    requestId = Guid.NewGuid(),
                    name = "Recover archived draft",
                    configuration = sourceDraft,
                    origin = new { operation, sourceMethodId = methodId, sourceDraftVersion = 3L },
                });
                Assert.Equal(operation == "Clone" ? HttpStatusCode.Conflict : HttpStatusCode.Created, copy.StatusCode);
                var payload = (await copy.Content.ReadFromJsonAsync<JsonObject>())!;
                if (operation == "Clone")
                    Assert.Equal("MethodCloneSourceArchived", payload["code"]!.GetValue<string>());
                else
                {
                    Assert.NotEqual(methodId, payload["methodId"]!.GetValue<Guid>());
                    Assert.Equal(methodId, payload["origin"]!["sourceMethodId"]!.GetValue<Guid>());
                    Assert.Null(payload["archivedAtUtc"]);
                }
            }
            var archiveCatalogueAfterRestart = (await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!;
            Assert.All(archiveCatalogueAfterRestart, revision => Assert.True(revision!["isArchived"]!.GetValue<bool>()));
            Assert.True(JsonNode.DeepEquals(v1, await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{revisionId}")));
            var run = (await client.GetFromJsonAsync<JsonObject>($"{workflow}/runs/{runId}"))!;
            Assert.Equal("WaitingForPreparation", run["status"]!.GetValue<string>());
            var confirmationBody = new { responseKey, operatorName = "Synthetic Operator", instrumentId = executor.InstrumentId };
            using var accepted = await client.PostAsJsonAsync(confirmation, confirmationBody);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            var acquisitions = (await client.GetFromJsonAsync<JsonObject>(AcquisitionsUrl))!;
            var acquisition = Assert.Single(acquisitions["items"]!.AsArray())!;
            acquisitionId = acquisition["acquisitionId"]!.GetValue<Guid>();
            snapshot = acquisition["methodSnapshot"]!;
            Assert.Equal("PublishedMethod", snapshot["sourceKind"]!.GetValue<string>());
            Assert.Equal(methodId, snapshot["methodId"]!.GetValue<Guid>());
            Assert.Equal(revisionId, snapshot["methodRevisionId"]!.GetValue<Guid>());
            Assert.Equal("Pinned Scan V1", snapshot["methodName"]!.GetValue<string>());
            Assert.Equal(1, snapshot["methodRevisionNumber"]!.GetValue<int>());
            Assert.Equal(780.0, snapshot["startWavelengthNm"]!.GetValue<double>());
            Assert.Equal(380.0, snapshot["endWavelengthNm"]!.GetValue<double>());
            Assert.Equal(1.0, snapshot["intervalNm"]!.GetValue<double>());
            Assert.Equal(401, snapshot["expectedPointCount"]!.GetValue<int>());
            Assert.Equal(7, snapshot["scanSpeedCode"]!.GetValue<int>());
            Assert.Equal(480.0, snapshot["scanSpeedNmPerMin"]!.GetValue<double>());
            Assert.Equal("Absorbance", snapshot["measurementMode"]!.GetValue<string>());
            Assert.Equal("A", snapshot["resultUnit"]!.GetValue<string>());
            Assert.Equal(1.0, snapshot["slitBandwidthNm"]!.GetValue<double>());
            Assert.True(snapshot["uvLampEnabled"]!.GetValue<bool>());
            Assert.True(snapshot["visibleLampEnabled"]!.GetValue<bool>());
            Assert.Equal(350, snapshot["lampSwitchWavelengthNm"]!.GetValue<int>());
            Assert.Equal(350, snapshot["effectiveLampSwitchWavelengthNm"]!.GetValue<int>());

            var publication = snapshot["methodPublication"]!;
            Assert.Equal(v1["draftVersion"]!.GetValue<long>(), publication["draftVersion"]!.GetValue<long>());
            Assert.Equal(v1["publishedAtUtc"]!.GetValue<DateTimeOffset>(), publication["publishedAtUtc"]!.GetValue<DateTimeOffset>());
            Assert.Equal(v1["semanticDigest"]!.GetValue<string>(), publication["sourceSemanticDigest"]!.GetValue<string>());
            Assert.Equal("V1 acquisition description", publication["methodDescription"]!.GetValue<string>());
            Assert.Equal(v1["acquisitionType"]!.GetValue<string>(), publication["acquisitionType"]!.GetValue<string>());
            var receipt = v1["publication"]!;
            Assert.Equal(receipt["slitPositionIndex"]!.GetValue<int>(), snapshot["slitPositionIndex"]!.GetValue<int>());
            Assert.Equal(receipt["slitPositionIndex"]!.GetValue<int>(), publication["publishedSlitPositionIndex"]!.GetValue<int>());
            Assert.Equal(receipt["configuration"]!["schemaVersion"]!.GetValue<int>(), publication["configurationSchemaVersion"]!.GetValue<int>());
            Assert.Equal(receipt["configuration"]!["instrumentModel"]!.GetValue<string>(), publication["instrumentModel"]!.GetValue<string>());
            Assert.Equal(receipt["capabilityVersion"]!.GetValue<string>(), publication["capabilityVersion"]!.GetValue<string>());
            Assert.Equal(receipt["validationVersion"]!.GetValue<string>(), publication["validationVersion"]!.GetValue<string>());
            Assert.Equal("b4-test-operator", receipt["publishedBy"]!.GetValue<string>());
            Assert.Equal(receipt["publishedBy"]!.GetValue<string>(), publication["publishedBy"]!.GetValue<string>());
            Assert.Null(snapshot["processingConfigSnapshot"]);
            Assert.Equal(0, executor.Gateway.DispatchCount);
        }

        await using var reader = await FullServerFixture.StartAsync(connectionString, reuseDatabase: true, includeWorkflow: true);
        using var reopenedClient = reader.CreateClient();
        var frozen = (await reopenedClient.GetFromJsonAsync<JsonObject>($"{AcquisitionsUrl}/{acquisitionId}"))!;
        Assert.True(JsonNode.DeepEquals(snapshot, frozen["methodSnapshot"]));
        using var replayed = await reopenedClient.PostAsJsonAsync(confirmation,
            new { responseKey, operatorName = "Synthetic Operator", instrumentId = reader.InstrumentId });
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        Assert.Equal(1, await reader.CountRowsAsync("measurement.acquisitions"));
        Assert.Equal(1, await reader.CountRowsAsync("measurement.acquisition_requests"));
        Assert.Equal(0, reader.Gateway.DispatchCount);
    }

    private static async Task<HttpResponseMessage> ConfirmArchive(HttpClient client, string url, JsonObject preview)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, url)
        {
            Content = JsonContent.Create(new
            {
                expectedMethodId = preview["methodId"],
                expectedVersion = preview["version"],
                expectedReferences = preview["references"],
            }),
        };
        return await client.SendAsync(request);
    }

    private sealed class MethodRevisionFixture : IAsyncDisposable
    {
        private readonly string _schema = "methods_sel_test_" + Guid.NewGuid().ToString("N");
        private readonly string _connectionString;
        private readonly WebApplication _app;

        private MethodRevisionFixture(string connectionString)
        {
            _connectionString = connectionString;
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _schema, Pooling = false };
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddMethodsModule();
            builder.Services.AddScientificProcessingModule();
            builder.Services.AddSingleton<IWorkflowMethodReferenceReader, EmptyWorkflowMethodReferenceReader>();
            builder.Services.AddMethodsPersistence(new MethodsPersistenceOptions
            {
                ConnectionString = settings.ConnectionString,
            });
            _app = builder.Build();
            _app.MapMethodApi();
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public static async Task<MethodRevisionFixture> StartAsync(string connectionString)
        {
            var fixture = new MethodRevisionFixture(connectionString);
            try
            {
                var assembly = typeof(MethodEndpoints).Assembly;
                foreach (var file in new[] { "0002_methods.sql" })
                {
                    var migration = Assert.Single(assembly.GetManifestResourceNames(),
                        name => name.EndsWith($".Persistence.Migrations.{file}", StringComparison.Ordinal));
                    using var stream = assembly.GetManifestResourceStream(migration)!;
                    using var reader = new StreamReader(stream);
                    var sql = (await reader.ReadToEndAsync())
                        .Replace("SCHEMA methods;", $"SCHEMA {fixture._schema};", StringComparison.Ordinal)
                        .Replace("methods.", fixture._schema + ".", StringComparison.Ordinal);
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
            await connection.ExecuteAsync(sql);
        }
    }

    private sealed class FullServerFixture : IAsyncDisposable
    {
        private readonly string _tempDir;
        private readonly string _connectionString;
        private readonly WebApplication _app;

        public string InstrumentId { get; } = "inst-phoenix-1";
        public SpyDeviceHostGateway Gateway { get; }
        public RuntimeGateState ProcessGate => _app.Services.GetRequiredService<RuntimeGateState>();

        private FullServerFixture(string tempDir, string connectionString, WebApplication app, SpyDeviceHostGateway gateway)
        {
            _tempDir = tempDir;
            _connectionString = connectionString;
            _app = app;
            Gateway = gateway;
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public Task<int> AdvancePendingAcquisitionsOnceAsync() =>
            _app.Services.GetRequiredService<IMeasurementAcquisitionService>().AdvancePendingAcquisitionsOnceAsync();

        public async Task<int> CountRowsAsync(string table)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            return await conn.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {table};");
        }

        public static async Task<FullServerFixture> StartAsync(
            string connectionString,
            bool connected = true,
            string hardwareModel = "GA",
            string registeredModel = "Lambda 35 Peak",
            bool instrumentEnabled = true,
            bool openGate = true,
            bool reuseDatabase = false,
            bool includeWorkflow = false,
            bool requireEmptyDatabase = false,
            bool useTestPrincipal = true,
            bool libraryAdministrator = false)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"fp-meth-sel-{Guid.NewGuid():N}");
            var storageRoot = Path.Combine(tempDir, "storage");
            var lockDir = Path.Combine(tempDir, "mig-lock");
            Directory.CreateDirectory(storageRoot);
            Directory.CreateDirectory(lockDir);

            if (requireEmptyDatabase)
            {
                await using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync();
                Assert.Equal(0, await conn.ExecuteScalarAsync<int>("""
                    SELECT count(*) FROM pg_catalog.pg_tables
                    WHERE schemaname NOT IN ('pg_catalog', 'information_schema');
                    """));
            }
            else if (!reuseDatabase)
            {
                await using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync();
                await conn.ExecuteAsync(
                    """
                    DROP SCHEMA IF EXISTS methods CASCADE;
                    DROP SCHEMA IF EXISTS measurement CASCADE;
                    DROP SCHEMA IF EXISTS instruments CASCADE;
                    DROP SCHEMA IF EXISTS scientific_data CASCADE;
                    DROP SCHEMA IF EXISTS scientific_processing CASCADE;
                    DROP SCHEMA IF EXISTS workflow CASCADE;
                    DROP SCHEMA IF EXISTS samples CASCADE;
                    DROP TABLE IF EXISTS public.schema_migrations;
                    """);
            }

            using (var migrationLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
            {
                LockName = SingleInstanceLockIdentity.ServerLockName,
                LockDirectory = lockDir,
            }))
            {
                await DatabaseMigrationRunner.MigrateAsync(migrationLock, connectionString);
            }

            // Seed instrument matching requested test scenario. Restart must not replace saved state.
            if (!reuseDatabase)
            {
                await using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync();
                await conn.ExecuteAsync(
                    """
                    INSERT INTO instruments.host_registrations (device_host_id, transport_mode)
                    VALUES ('host-1', 'uds') ON CONFLICT DO NOTHING;

                    INSERT INTO instruments.instruments
                        (instrument_id, device_host_id, display_name, model, protocol_model, serial_number, host, port, is_enabled, device_source, tier, verified_at_utc)
                    VALUES
                        ('inst-phoenix-1', 'host-1', 'Lambda 35 Peak #1', @RegisteredModel, @HardwareModel, 'SIM-L35-7001', '127.0.0.1', 5025, @Enabled, 'simulator', 'mid-range', NOW());

                    INSERT INTO instruments.instrument_runtime
                        (instrument_id, gate_state, gate_reason, authority_epoch, host_generation, connection_generation, requires_operator_confirmation, version)
                    VALUES
                        ('inst-phoenix-1', @GateState, @GateReason, 1, 1, 1, false, 1);

                    INSERT INTO instruments.workstation_selection (singleton, active_instrument_id, last_instrument_id, default_instrument_id)
                    VALUES (true, 'inst-phoenix-1', 'inst-phoenix-1', 'inst-phoenix-1')
                    ON CONFLICT (singleton) DO UPDATE SET
                        active_instrument_id = EXCLUDED.active_instrument_id,
                        last_instrument_id = EXCLUDED.last_instrument_id,
                        default_instrument_id = EXCLUDED.default_instrument_id;
                    """,
                    new
                    {
                        RegisteredModel = registeredModel,
                        HardwareModel = hardwareModel,
                        Enabled = instrumentEnabled,
                        GateState = openGate ? InstrumentGateStates.Open : InstrumentGateStates.BlockedCommunication,
                        GateReason = openGate ? (string?)null : "DeviceHost offline in test",
                    });
            }

            var gateway = new SpyDeviceHostGateway(connected, hardwareModel);
            var gateState = new RuntimeGateState();
            gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);
            if (connected)
            {
                gateState.NotifyCommunicationRecovered();
            }
            else
            {
                gateState.TripCommunicationGate("Disconnected in test", requiresOperatorConfirmation: false);
            }

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();

            builder.Services.AddSingleton(gateState);
            builder.Services.AddSingleton<IDeviceHostGateway>(gateway);
            builder.Services.AddSingleton<IDeviceHostInstrumentTarget, StubDeviceHostTarget>();
            builder.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
            {
                ConnectionString = connectionString,
                DefaultDeviceHostId = "host-1",
                DefaultInstrumentId = "inst-phoenix-1",
                DefaultInstrumentModel = hardwareModel,
                DefaultInstrumentSerialNumber = "SIM-L35-7001",
                UseManagedInstrumentSelection = includeWorkflow,
                TransportMode = "uds",
            });
            builder.Services.AddMethodsModule();
            builder.Services.AddScientificProcessingModule();
            builder.Services.AddMethodsPersistence(new MethodsPersistenceOptions
            {
                ConnectionString = connectionString,
            });
            builder.Services.AddSingleton<IMethodRevisionLookupPort, MethodRevisionLookupPortAdapter>();
            builder.Services.AddSamplesPersistence(new SamplesPersistenceOptions
            {
                ConnectionString = connectionString,
            });
            builder.Services.AddScientificDataModule();
            builder.Services.AddScientificDataManagedStorage(new ManagedStorageOptions
            {
                ConnectionString = connectionString,
                StorageRoot = storageRoot,
            }, allowDevelopmentUnverifiedWindowsPublication: true);
            builder.Services.AddServerIntegration();
            builder.Services.AddMeasurementPersistence(
                new MeasurementPersistenceOptions
                {
                    ConnectionString = connectionString,
                    DefaultInstrumentId = "inst-phoenix-1",
                },
                new MeasurementAdvancementOptions { EnableBackgroundWorker = false });

            if (includeWorkflow)
            {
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
                builder.Services.AddSingleton<IWorkflowSampleInputStore, WorkflowSampleInputStoreAdapter>();
                builder.Services.AddWorkflowPersistence(new WorkflowPersistenceOptions
                {
                    ConnectionString = connectionString,
                });
                builder.Services.AddSingleton<IWorkflowMethodReferenceReader, WorkflowMethodReferenceReaderAdapter>();
                builder.Services.AddSingleton<IMethodInstrumentCatalog, MethodInstrumentCatalogAdapter>();
                builder.Services.AddSingleton<WorkflowScanCoordinator>();
            }

            var app = builder.Build();
            if (includeWorkflow)
            {
                await app.Services.GetRequiredService<IWorkstationInstrumentService>().InitializeAsync(CancellationToken.None);
                if (useTestPrincipal)
                {
                    app.Use((context, next) =>
                    {
                        var identity = new ClaimsIdentity(
                            [new Claim(ClaimTypes.NameIdentifier, "b4-test-operator")], "SyntheticTest");
                        if (libraryAdministrator)
                            identity.AddClaim(new Claim(ClaimTypes.Role, "MethodLibraryAdministrator"));
                        context.User = new ClaimsPrincipal(identity);
                        return next(context);
                    });
                }
                app.MapSamplesApi();
                app.MapWorkflowApi();
                app.MapWorkflowRunApi();
            }
            app.MapAcquisitionApi();
            app.MapMethodApi();
            app.MapInstrumentApi();

            await app.StartAsync();
            return new FullServerFixture(tempDir, connectionString, app, gateway);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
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
    }

    private sealed class StubDeviceHostTarget : IDeviceHostInstrumentTarget
    {
        public Task<(DeviceHardwareIdentity? Identity, string? Detail)> TestConnectionAsync(string host, int port, CancellationToken cancellationToken) =>
            Task.FromResult<(DeviceHardwareIdentity?, string?)>((null, null));

        public Task<RebuildInstrumentSessionResult> ChangeTargetAsync(RegisteredInstrument? target, long authorityEpoch, bool recoverTarget, CancellationToken cancellationToken) =>
            Task.FromResult(new RebuildInstrumentSessionResult(true, true, "cs-1", 1, InstrumentLinkState.Connected, null));
    }

    private sealed class SpyDeviceHostGateway(bool connected, string hardwareModel) : IDeviceHostGateway
    {
        private int _dispatchCount;
        private PassiveScanCommandRequest? _dispatched;
        public int DispatchCount => Volatile.Read(ref _dispatchCount);

        public DeviceHostSessionSnapshot GetSessionSnapshot() => new(
            DeviceHostId: "host-1",
            HostSessionId: "hs-1",
            HostGeneration: 1,
            ConnectionSessionId: "cs-1",
            ConnectionGeneration: 1,
            AccessGeneration: 1,
            AuthorityEpoch: 1,
            ControlStreamConnected: connected,
            SpectrumStreamConnected: connected,
            ControlConnectionId: connected ? "ctrl-1" : null,
            SpectrumConnectionId: connected ? "spec-1" : null,
            CanAcceptNewOrdinaryWork: connected,
            RequiresReconciliation: false,
            RequiresOperatorConfirmation: false,
            HardwareIdentity: new DeviceHardwareIdentity("SIM-L35-7001", hardwareModel, "0.4.5.18", "1.0"),
            LastGateReason: connected ? null : "Disconnected in test",
            AccessSessionId: "as-1",
            InstrumentLinkState: connected ? InstrumentLinkState.Connected : InstrumentLinkState.OfflineRetrying,
            InstrumentState: connected ? "Idle" : "Unknown",
            InstrumentErrorCode: 0,
            CanExecuteNewScan: connected,
            BlockingReasons: connected
                ? []
                : [new HostBlockingReason(HostBlockingReasonCode.InstrumentOffline, "仪器离线", "检查连接")],
            SelectedInstrumentId: "inst-phoenix-1");

        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeviceHostLiveSessionState(connected, connected, 0, null));

        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default)
        {
            _dispatched = request;
            Interlocked.Increment(ref _dispatchCount);
            return Task.FromResult(new DeviceCommandDispatchResult(
                request.OperationId, request.DeviceCommandId, DeviceCommandStatus.Accepted, 1, 1, DeviceOperationState.InFlight, 0, null));
        }

        public Task<DeviceCommandDispatchResult> DispatchAutoZeroAsync(AutoZeroCommandRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default)
        {
            var operation = _dispatched is { } issued && issued.OperationId == operationId ? issued : null;
            return Task.FromResult(new DeviceOperationQueryResult(
                operationId, operation is not null, operation?.DeviceCommandId, operation?.SemanticDigest,
                1, 1, operation is null ? DeviceOperationState.NotExecuted : DeviceOperationState.InFlight,
                0, 0, false, null));
        }

        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public void MarkReconciliationRequired(string reason) { }

        public Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(string? reason = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
