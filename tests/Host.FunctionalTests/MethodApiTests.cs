using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
public sealed partial class MethodApiTests
{
    private const string MethodsUrl = "/api/methods";
    private const string RevisionsUrl = "/api/methods/revisions";
    private const string CapabilitiesUrl = "/api/methods/capabilities/lambda35-peak";

    [FolderDeleteAcceptanceFact]
    public async Task NewLibraryStartsEmptyAndReopensWithOnlyUserContent()
    {
        await using var host = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = host.CreateClient();
        Assert.Empty((await client.GetFromJsonAsync<MethodFolderSummary[]>(MethodsUrl + "/folders"))!);
        Assert.Empty((await client.GetFromJsonAsync<WavelengthScanMethodSummary[]>(MethodsUrl))!);

        var folder = await CreateTestFolder(client, "Examples");
        var method = await CreateTestFolderMethod(client, folder);

        await using var restarted = await host.ReopenAsync();
        using var fresh = restarted.CreateClient();
        var folders = await fresh.GetFromJsonAsync<MethodFolderSummary[]>(MethodsUrl + "/folders");
        var methods = await fresh.GetFromJsonAsync<WavelengthScanMethodSummary[]>(MethodsUrl);
        Assert.Equal(folder, Assert.Single(folders!).FolderId);
        Assert.Equal(method, Assert.Single(methods!).MethodId);
    }

    [FolderDeleteAcceptanceFact]
    public async Task MethodLifecycleIsIndependentOfSavesAndPublicationAndProtectsControlledMethods()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var id = await CreateTestFolderMethod(client, null);
        var url = $"{MethodsUrl}/{id}";
        var initial = await client.GetFromJsonAsync<WavelengthScanMethodDetail>(url);
        Assert.Equal("draft", initial!.LifecycleStatus);
        Assert.Equal(1, initial.MethodVersion);
        var configuration = MethodTestBody.Scan(ValidParameters());
        using var save = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = "Saved", configuration });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        Assert.Equal(1, (await save.Content.ReadFromJsonAsync<WavelengthScanMethodDetail>())!.MethodVersion);
        using var invalid = await client.GetAsync(MethodsUrl + "/library?LifecycleStatus=published");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        foreach (var status in new[] { "locked", "reviewed", "approved" })
        {
            await fixture.SetLifecycleAsync(id, status, 1);
            var page = await client.GetFromJsonAsync<MethodLibraryPage>($"{MethodsUrl}/library?LifecycleStatus={status}&Status=draft");
            Assert.Equal(status, Assert.Single(page!.Items).Method.LifecycleStatus);
            Assert.Empty((await client.GetFromJsonAsync<MethodLibraryPage>(MethodsUrl + "/library?LifecycleStatus=draft"))!.Items);
            using var rejected = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 2, name = "Blocked", configuration });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Contains("MethodReadOnly", await rejected.Content.ReadAsStringAsync());
            Assert.Equal(MethodLibraryError.MethodReadOnly, (await fixture.Archive.PreviewArchiveAsync(id)).Error);
            Assert.Equal(MethodLibraryError.MethodReadOnly,
                (await fixture.Archive.ArchiveMethodAsync(id, new(2, 1, null, null), new([], []), "admin")).Error);
            var current = await client.GetFromJsonAsync<WavelengthScanMethodDetail>(url);
            Assert.Equal(status, current!.LifecycleStatus);
            Assert.Equal("Saved", current.Name);
            Assert.Equal(2, current.DraftVersion);
        }
        using var copy = await client.PostAsJsonAsync(MethodsUrl, new {
            requestId = Guid.NewGuid(), name = "New copy", configuration,
            origin = new { operation = "SaveAs", sourceMethodId = id, sourceDraftVersion = 2 }
        });
        Assert.Equal(HttpStatusCode.Created, copy.StatusCode);
        var copied = await copy.Content.ReadFromJsonAsync<WavelengthScanMethodDetail>();
        Assert.NotEqual(id, copied!.MethodId);
        Assert.Equal("draft", copied.LifecycleStatus);
        Assert.Equal(1, copied.MethodVersion);
        await fixture.SetLifecycleAsync(id, "unlocked", 2);
        using var edit = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 2, name = "Edited", configuration });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var edited = await edit.Content.ReadFromJsonAsync<WavelengthScanMethodDetail>();
        Assert.Equal("unlocked", edited!.LifecycleStatus);
        Assert.Equal(2, edited.MethodVersion);
        Assert.Equal(3, edited.DraftVersion);
    }

    [FolderDeleteAcceptanceFact]
    public async Task MethodLifecycleTransitionsRecordAuditEventsAndEnforceConcurrencyAndIdempotency()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var id = await CreateTestFolderMethod(client, null);
        var url = $"{MethodsUrl}/{id}";

        // Missing actorName in pre-security mode is rejected.
        using var missingActor = await client.PostAsJsonAsync(url + "/lifecycle", new
        {
            action = "lock",
            expectedMethodVersion = 1,
            expectedDraftVersion = 1,
            reason = "Initial lock",
        });
        Assert.Equal(HttpStatusCode.BadRequest, missingActor.StatusCode);

        // Illegal transition draft -> approve is rejected with conflict.
        using var illegal = await client.PostAsJsonAsync(url + "/lifecycle", new
        {
            action = "approve",
            expectedMethodVersion = 1,
            expectedDraftVersion = 1,
            reason = "Skip lock",
            actorName = "Alice",
        });
        Assert.Equal(HttpStatusCode.Conflict, illegal.StatusCode);
        Assert.Contains("MethodLifecycleInvalidTransition", await illegal.Content.ReadAsStringAsync());

        // Lock with requestId and replay idempotently.
        var lockReqId = Guid.NewGuid();
        var lockBody = new
        {
            action = "lock",
            expectedMethodVersion = 1,
            expectedDraftVersion = 1,
            reason = "Ready for review",
            actorName = "Alice",
            requestId = lockReqId,
        };
        using var lockResp = await client.PostAsJsonAsync(url + "/lifecycle", lockBody);
        Assert.Equal(HttpStatusCode.OK, lockResp.StatusCode);
        var locked = await lockResp.Content.ReadFromJsonAsync<MethodLifecycleTransitionResponse>();
        Assert.Equal("locked", locked!.Method.LifecycleStatus);
        Assert.Equal(1, locked.Method.MethodVersion);
        Assert.Equal("pre_security", locked.Event.AuthMode);
        Assert.Equal("Alice", locked.Event.ActorName);

        using var replayResp = await client.PostAsJsonAsync(url + "/lifecycle", lockBody);
        Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
        var replayed = await replayResp.Content.ReadFromJsonAsync<MethodLifecycleTransitionResponse>();
        Assert.Equal(locked.Event.EventId, replayed!.Event.EventId);

        using var conflictResp = await client.PostAsJsonAsync(url + "/lifecycle", new
        {
            action = "lock",
            expectedMethodVersion = 1,
            expectedDraftVersion = 1,
            reason = "Different reason",
            actorName = "Alice",
            requestId = lockReqId,
        });
        Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);
        Assert.Contains("MethodLifecycleRequestConflict", await conflictResp.Content.ReadAsStringAsync());

        // Review -> Approve -> Unlock (version increments to 2).
        using var reviewResp = await client.PostAsJsonAsync(url + "/lifecycle", new
        {
            action = "review",
            expectedMethodVersion = 1,
            expectedDraftVersion = 1,
            reason = "Reviewed parameters",
            actorName = "Bob",
        });
        Assert.Equal(HttpStatusCode.OK, reviewResp.StatusCode);

        using var approveResp = await client.PostAsJsonAsync(url + "/lifecycle", new
        {
            action = "approve",
            expectedMethodVersion = 1,
            expectedDraftVersion = 1,
            reason = "Approved for QC",
            actorName = "Carol",
        });
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);

        using var staleUnlock = await client.PostAsJsonAsync(url + "/lifecycle", new
        {
            action = "unlock",
            expectedMethodVersion = 1,
            expectedDraftVersion = 99,
            reason = "Wrong draft version",
            actorName = "Carol",
        });
        Assert.Equal(HttpStatusCode.Conflict, staleUnlock.StatusCode);
        Assert.Contains("MethodLifecycleVersionConflict", await staleUnlock.Content.ReadAsStringAsync());

        using var unlockResp = await client.PostAsJsonAsync(url + "/lifecycle", new
        {
            action = "unlock",
            expectedMethodVersion = 1,
            expectedDraftVersion = 1,
            reason = "Need interval change",
            actorName = "Carol",
        });
        Assert.Equal(HttpStatusCode.OK, unlockResp.StatusCode);
        var unlocked = await unlockResp.Content.ReadFromJsonAsync<MethodLifecycleTransitionResponse>();
        Assert.Equal("unlocked", unlocked!.Method.LifecycleStatus);
        Assert.Equal(2, unlocked.Method.MethodVersion);

        var events = await client.GetFromJsonAsync<IReadOnlyList<MethodLifecycleEvent>>(url + "/lifecycle-events");
        Assert.Equal(4, events!.Count);
        Assert.Equal(["unlock", "approve", "review", "lock"], events.Select(e => e.Action).ToArray());

        using var missingEvents = await client.GetAsync($"{MethodsUrl}/{Guid.NewGuid()}/lifecycle-events");
        Assert.Equal(HttpStatusCode.NotFound, missingEvents.StatusCode);
    }

    [FolderDeleteAcceptanceFact]
    public async Task ScanCopyCanKeepOrOmitBaselineSwitchesWithoutChangingSourceOrEnablingCorrectionExecution()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var configured = JsonSerializer.SerializeToNode(MethodTestBody.Scan(ValidParameters()),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        configured["use100Baseline"] = true;
        configured["use0Baseline"] = true;
        using var seed = await client.PostAsJsonAsync(MethodsUrl, new {
            requestId = Guid.NewGuid(), name = "Scan with saved baseline switches", configuration = configured
        });
        Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
        var source = (await seed.Content.ReadFromJsonAsync<JsonObject>())!;
        var sourceId = source["methodId"]!.GetValue<Guid>();
        var original = source["configuration"]!.AsObject();
        Assert.True(original["use100Baseline"]!.GetValue<bool>());
        Assert.True(original["use0Baseline"]!.GetValue<bool>());

        var copies = new List<JsonObject>();
        foreach (var omit in new[] { false, true })
        {
            var working = original.DeepClone().AsObject();
            if (omit)
            {
                working["use100Baseline"] = false;
                working["use0Baseline"] = false;
            }
            var request = new {
                requestId = Guid.NewGuid(), name = omit ? "No baseline switches" : "Retained baseline switches",
                configuration = working,
                origin = new { operation = "SaveAs", sourceMethodId = sourceId, sourceDraftVersion = 1L }
            };
            using var response = await client.PostAsJsonAsync(MethodsUrl, request);
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
            var copy = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            var copyId = copy["methodId"]!.GetValue<Guid>();
            Assert.NotEqual(sourceId, copyId);
            Assert.Equal(sourceId, copy["origin"]!["sourceMethodId"]!.GetValue<Guid>());
            if (omit)
            {
                working.Remove("use100Baseline");
                working.Remove("use0Baseline");
            }
            Assert.True(JsonNode.DeepEquals(working, copy["configuration"]));
            copies.Add(copy);

            if (!omit)
            {
                using var publish = await client.PostAsJsonAsync($"{MethodsUrl}/{copyId}/revisions", new {
                    requestId = Guid.NewGuid(), expectedDraftVersion = 1L
                });
                Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
                Assert.Null((await publish.Content.ReadFromJsonAsync<JsonObject>())!["parameters"]);
            }
        }
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = restarted.CreateClient();
        foreach (var draft in copies.Append(source))
        {
            var id = draft["methodId"]!.GetValue<Guid>();
            var reopened = (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{id}"))!;
            Assert.True(JsonNode.DeepEquals(draft["configuration"], reopened["configuration"]));
            Assert.Equal(reopened["hasUnpublishedChanges"]!.GetValue<bool>(), (await fixture.ReadDraftVersionsAsync(id)).Any());
        }
    }

    [Fact]
    public async Task FirstSaveKeepsAnInvalidScanDraftEditableButDoesNotMakeItPublishable()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var parameters = ValidParameters();
        parameters["uvLampEnabled"] = false;
        parameters["visibleLampEnabled"] = false;
        var configuration = MethodTestBody.Scan(parameters);
        var payload = new { requestId = Guid.NewGuid(), name = "灯尚未配置", configuration };
        using var saved = await client.PostAsJsonAsync(MethodsUrl, payload);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        var draft = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = draft["methodId"]!.GetValue<Guid>();
        using var validation = await client.PostAsync($"{MethodsUrl}/{methodId}/validate", null);
        Assert.False((await validation.Content.ReadFromJsonAsync<JsonObject>())!["isValid"]!.GetValue<bool>());
        using var published = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, published.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }

    [Theory]
    [InlineData("ScanningQuant", """{"acquisition":{"startWavelengthNm":201.25,"endWavelengthNm":500.75,"intervalNm":0.25,"speedNmPerMin":257.125},"analyticalWavelengthNm":260.15}""")]
    [InlineData("WavelengthProgram", """{"wavelengths":[{"id":"256cd25f-691e-46f0-a445-d811f32aac94","wavelengthNm":320.15},{"id":"32600665-b912-4adf-a1f7-d94033218b29","wavelengthNm":260.125}]}""")]
    [InlineData("TimeDrive", """{"wavelengthNm":340.125,"durationSeconds":600.5,"intervalSeconds":10.25,"responseSeconds":0.375}""")]
    [InlineData("ThermalDenaturation", """{"wavelengthNm":260.225,"ramp":[{"id":"256cd25f-691e-46f0-a445-d811f32aac94","targetTemperatureC":45.625,"rampRateCPerMin":0.325,"holdSeconds":null},{"id":"32600665-b912-4adf-a1f7-d94033218b29","targetTemperatureC":93.125,"rampRateCPerMin":1.25,"holdSeconds":30.625}]}""")]
    public async Task OfflineConfigurationRoundTripsItsOwnShapeWithoutBecomingAnExecutableScan(string methodType, string fields)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var configuration = JsonNode.Parse(fields)!.AsObject();
        // Put the discriminator last as PostgreSQL JSONB read order may differ from request order.
        configuration["schemaVersion"] = 1;
        configuration["instrumentModel"] = "Lambda 365";
        configuration["methodType"] = methodType;
        using var create = await client.PostAsJsonAsync(MethodsUrl,
            new { requestId = Guid.NewGuid(), name = methodType, configuration });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var first = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(methodType, first["methodType"]!.GetValue<string>());
        Assert.Null(first["acquisitionType"]);
        Assert.True(JsonNode.DeepEquals(configuration, first["configuration"]));
        var id = first["methodId"]!.GetValue<Guid>();
        var reloaded = await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{id}");
        Assert.True(JsonNode.DeepEquals(first, reloaded));
        using var publish = await client.PostAsJsonAsync($"{MethodsUrl}/{id}/revisions", new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        var revision = (await publish.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(revision["parameters"]);
        Assert.Null(revision["acquisitionType"]);
        Assert.Equal(methodType, revision["configuration"]!["methodType"]!.GetValue<string>());
        Assert.Empty(await fixture.ReadDraftVersionsAsync(id));
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
    }

    [Fact]
    public async Task TypedNonScanConfigurationPreservesStableOrderButCannotPublishAsScan()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var at280 = Guid.NewGuid();
        var at220 = Guid.NewGuid();
        var configuration = new
        {
            methodType = "WavelengthQuant",
            schemaVersion = 1,
            instrumentModel = "Lambda 35 Peak",
            wavelengths = new[] { new { id = at280, wavelengthNm = 280.09m }, new { id = at220, wavelengthNm = 220.01m } },
            analyticalWavelengthId = at280,
        };
        using var firstSave = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Typed quant draft", configuration,
        });
        Assert.Equal(HttpStatusCode.Created, firstSave.StatusCode);
        var created = (await firstSave.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = created["methodId"]!.GetValue<Guid>();
        Assert.Null(created["acquisitionType"]);
        var saved = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!;
        Assert.Equal(new[] { at280, at220 }, saved["configuration"]!["wavelengths"]!.AsArray().Select(row => row!["id"]!.GetValue<Guid>()));
        Assert.Equal(280.09m, saved["configuration"]!["wavelengths"]![0]!["wavelengthNm"]!.GetValue<decimal>());

        using var badShape = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Wrong fields",
            configuration = new { methodType = "TimeDrive", schemaVersion = 1, instrumentModel = "Lambda 365", wavelengths = new[] { 260 } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, badShape.StatusCode);
        using var legacy = await client.PostAsJsonAsync(MethodsUrl, new { name = "Legacy", methodType = "Timedrive" });
        Assert.Equal(HttpStatusCode.BadRequest, legacy.StatusCode);

        using var missingDiscriminator = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "No discriminator",
            configuration = new { schemaVersion = 1, instrumentModel = "Lambda 35 Peak" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, missingDiscriminator.StatusCode);

        using var unsupported = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Unsupported",
            configuration = new { methodType = "ThermalDenaturation", schemaVersion = 1, instrumentModel = "Lambda 35 Peak", wavelengthNm = 260, ramp = Array.Empty<object>() },
        });
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        var offlineScan = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        offlineScan["instrumentModel"] = "Lambda 365";
        using var unsupportedScan = await client.PostAsJsonAsync(MethodsUrl,
            new { requestId = Guid.NewGuid(), name = "No guessed scan speed code", configuration = offlineScan });
        Assert.Equal(HttpStatusCode.BadRequest, unsupportedScan.StatusCode);
        Assert.Equal("InvalidScanProfile", (await unsupportedScan.Content.ReadFromJsonAsync<JsonObject>())!["issues"]![0]!["code"]!.GetValue<string>());
        using var publish = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        Assert.Null((await publish.Content.ReadFromJsonAsync<JsonObject>())!["parameters"]);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }

    [Theory]
    [InlineData("Lambda 365+", 5, 5)]
    [InlineData("Lambda 365", 5, 5)]
    public async Task ReferenceScanSettingsSurviveReloadWithoutBecomingExecutable(string model, int speeds, int slits)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var caps = (await client.GetFromJsonAsync<JsonObject>(
            $"{MethodsUrl}/capabilities/reference-scan?instrumentModel={Uri.EscapeDataString(model)}"))!;
        Assert.Equal(model, caps["targetModel"]!.GetValue<string>());
        Assert.Equal(speeds, caps["speeds"]!.AsArray().Count);
        Assert.Equal(slits, caps["slits"]!.AsArray().Count);
        var acquisition = caps["defaults"]!.DeepClone().AsObject();
        Assert.Equal(480m, acquisition["speedNmPerMin"]!.GetValue<decimal>());
        Assert.Equal(319.2m, acquisition["lampSwitchWavelengthNm"]!.GetValue<decimal>());
        var configuration = new JsonObject
        {
            ["methodType"] = "Scan",
            ["schemaVersion"] = 1,
            ["instrumentModel"] = model,
            ["use100Baseline"] = true,
            ["referenceAcquisition"] = acquisition,
        };

        using var first = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = model, configuration });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var method = (await first.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(method["acquisitionType"]);
        Assert.Equal(319.2m, method["effectiveLampSwitchWavelengthNm"]!.GetValue<decimal>());
        Assert.True(JsonNode.DeepEquals(configuration, method["configuration"]));
        var methodId = method["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{methodId}";

        acquisition["measurementMode"] = "E2";
        using var incompatibleBaseline = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = model, configuration });
        Assert.Equal(HttpStatusCode.BadRequest, incompatibleBaseline.StatusCode);
        Assert.Equal("use100Baseline", (await incompatibleBaseline.Content.ReadFromJsonAsync<JsonObject>())!["issues"]![0]!["field"]!.GetValue<string>());

        configuration.Remove("use100Baseline");
        acquisition["intervalNm"] = 0.05m;
        using var invalidInterval = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = model, configuration });
        Assert.Equal(HttpStatusCode.BadRequest, invalidInterval.StatusCode);
        Assert.Equal("intervalNm", (await invalidInterval.Content.ReadFromJsonAsync<JsonObject>())!["issues"]![0]!["field"]!.GetValue<string>());
        acquisition["intervalNm"] = 1m;
        acquisition["visibleLampEnabled"] = false;
        acquisition["lampSwitchWavelengthNm"] = 405.5m; // Inactive; keep raw setpoint without reporting it.
        using var singleLamp = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = model, configuration });
        Assert.Equal(HttpStatusCode.OK, singleLamp.StatusCode);
        using var reader = fixture.CreateClient();
        var reopened = (await reader.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal(2L, reopened["draftVersion"]!.GetValue<long>());
        Assert.True(JsonNode.DeepEquals(configuration, reopened["configuration"]));
        Assert.Null(reopened["effectiveLampSwitchWavelengthNm"]);
        using var checkedDraft = await reader.PostAsync(url + "/validate", null);
        var validation = (await checkedDraft.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(validation["isValid"]!.GetValue<bool>());
        Assert.Equal(201, validation["expectedPointCount"]!.GetValue<int>());
        Assert.Empty(validation["issues"]!.AsArray());

        using var publish = await client.PostAsJsonAsync(url + "/revisions", new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
        Assert.Empty(await fixture.ReadDraftVersionsAsync(methodId));
    }

    [Fact]
    public async Task EnergyPublicationKeepsNativeRevisionWithoutProjectingScanParameters()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        using var created = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Native scan", configuration = MethodTestBody.Scan(),
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var url = $"{MethodsUrl}/{(await created.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>()}";
        using var initial = await client.PostAsJsonAsync(url + "/revisions", new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, initial.StatusCode);
        var published = (await initial.Content.ReadFromJsonAsync<JsonObject>())!;

        var native = ValidParameters();
        native["measurementMode"] = "E1";
        using var saved = await client.PutAsJsonAsync(url + "/draft", new
        {
            expectedDraftVersion = 1, name = "Energy scan", configuration = MethodTestBody.Scan(native),
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var energy = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(energy["acquisitionType"]);
        Assert.Equal("E1", energy["configuration"]!["acquisition"]!["measurementMode"]!.GetValue<string>());
        using var blocked = await client.PostAsJsonAsync(url + "/revisions", new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, blocked.StatusCode);
        Assert.Null((await blocked.Content.ReadFromJsonAsync<JsonObject>())!["parameters"]);
        Assert.True(JsonNode.DeepEquals(published,
            await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{published["revisionId"]!.GetValue<Guid>()}")));
        Assert.Equal(2, (await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!.Count);

        using var restored = await client.PutAsJsonAsync(url + "/draft", new
        {
            expectedDraftVersion = 2, name = "Native scan again", configuration = MethodTestBody.Scan(),
        });
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.Equal("MpWavelengthScan", (await restored.Content.ReadFromJsonAsync<JsonObject>())!["acquisitionType"]!.GetValue<string>());
    }

    [Fact]
    public async Task CapabilitiesEndpointReturnsLambda35PeakSpeedsSlitsAndBounds()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        var caps = (await client.GetFromJsonAsync<JsonObject>(CapabilitiesUrl))!;
        Assert.Equal("Lambda 35 Peak", caps["targetModel"]!.GetValue<string>());
        Assert.Equal("MpWavelengthScan", caps["acquisitionType"]!.GetValue<string>());
        Assert.Equal(11, caps["speeds"]!.AsArray().Count);
        Assert.Equal(4, caps["slits"]!.AsArray().Count);
        Assert.Equal(340, caps["defaultLampSwitchWavelengthNm"]!.GetValue<int>());
    }

    [Fact]
    public async Task CreateListSearchSaveDraftAndRejectStaleAndInvalidDrafts()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var clientA = fixture.CreateClient();
        using var clientB = fixture.CreateClient();

        var emptyList = (await clientA.GetFromJsonAsync<JsonArray>(MethodsUrl))!;
        Assert.Empty(emptyList);

        using var create1Resp = await clientA.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "吸光度基准方法", description = "标准双灯扫描", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, create1Resp.StatusCode);
        var method1 = (await create1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var method1Id = method1["methodId"]!.GetValue<Guid>();
        var method1Code = method1["methodCode"]!.GetValue<string>();
        Assert.Equal(method1Id.ToString(), method1Code);
        Assert.Equal(1L, method1["draftVersion"]!.GetValue<long>());
        Assert.Equal("Scan", method1["methodType"]!.GetValue<string>());
        Assert.True(method1["hasUnpublishedChanges"]!.GetValue<bool>());

        using var create2Resp = await clientA.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "快速紫外筛选", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, create2Resp.StatusCode);
        var method2 = (await create2Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(method2["methodId"]!.GetValue<string>(), method2["methodCode"]!.GetValue<string>());

        var byName = (await clientA.GetFromJsonAsync<JsonArray>($"{MethodsUrl}?query={Uri.EscapeDataString("紫外")}"))!;
        var matchedByName = Assert.Single(byName)!;
        Assert.Equal(method2["methodId"]!.GetValue<string>(), matchedByName["methodCode"]!.GetValue<string>());

        using var invalidType = await clientA.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Rejected", configuration = new { methodType = "Unknown", schemaVersion = 1, instrumentModel = "Lambda 35 Peak" } });
        Assert.Equal(HttpStatusCode.BadRequest, invalidType.StatusCode);

        var byCode = (await clientA.GetFromJsonAsync<JsonArray>($"{MethodsUrl}?query={method1Id}"))!;
        var matchedByCode = Assert.Single(byCode)!;
        Assert.Equal(method1Id, matchedByCode["methodId"]!.GetValue<Guid>());

        // Save updated draft (clientA) and verify reopen.
        var updatedParams = ValidParameters();
        updatedParams["startWavelengthNm"] = 780;
        updatedParams["endWavelengthNm"] = 220;
        updatedParams["intervalNm"] = 0.5;
        updatedParams["scanSpeedCode"] = 6;
        updatedParams["slitBandwidthNm"] = 1.0;

        using var saveResp = await clientA.PutAsJsonAsync($"{MethodsUrl}/{method1Id}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "吸光度基准方法-已编辑",
            description = "更新说明",
            configuration = MethodTestBody.Scan(updatedParams),
        });
        Assert.Equal(HttpStatusCode.OK, saveResp.StatusCode);
        var saved = (await saveResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2L, saved["draftVersion"]!.GetValue<long>());
        Assert.Equal("吸光度基准方法-已编辑", saved["name"]!.GetValue<string>());

        // Stale save from clientB returns 409 with full currentDraft.
        using var staleResp = await clientB.PutAsJsonAsync($"{MethodsUrl}/{method1Id}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "过时覆盖",
            description = "不应成功",
            configuration = MethodTestBody.Scan(ValidParameters()),
        });
        Assert.Equal(HttpStatusCode.Conflict, staleResp.StatusCode);
        var conflict = (await staleResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodDraftVersionConflict", conflict["code"]!.GetValue<string>());
        Assert.Equal(2L, conflict["currentDraftVersion"]!.GetValue<long>());
        Assert.Equal("吸光度基准方法-已编辑", conflict["currentDraft"]!["name"]!.GetValue<string>());

        // Null character rejected with 400 and does not mutate stored draft.
        using var nullResp = await clientA.PutAsJsonAsync($"{MethodsUrl}/{method1Id}/draft", new
        {
            expectedDraftVersion = 2L,
            name = "Bad\0Name",
            description = "x",
            configuration = MethodTestBody.Scan(updatedParams),
        });
        Assert.Equal(HttpStatusCode.BadRequest, nullResp.StatusCode);

        var reopened = (await clientB.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{method1Id}"))!;
        Assert.Equal(2L, reopened["draftVersion"]!.GetValue<long>());
        Assert.Equal("吸光度基准方法-已编辑", reopened["name"]!.GetValue<string>());
        Assert.Equal(780, reopened["configuration"]!["acquisition"]!["startWavelengthNm"]!.GetValue<double>());
    }

    [Fact]
    public async Task VersionUpgradeKeepsOriginalFirstSaveReceiptEvenWhenOldInputIsNowRejected()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        var methodId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        const string name = "Accepted by the 0023 draft rules";
        var oldParameters = ValidParameters();
        oldParameters["startWavelengthNm"] = 712.351;
        var originalConfiguration = MethodTestBody.Scan(oldParameters);
        var currentConfiguration = MethodTestBody.Scan();
        var time = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
        var webJson = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var originalRequest = new
        {
            name, Description = (string?)null, configuration = originalConfiguration, FolderId = (Guid?)null, Actor = (string?)null,
        };
        var originalResponse = new
        {
            methodId, MethodCode = "M-001", name, Description = (string?)null, AcquisitionType = "MpWavelengthScan",
            DraftVersion = 1, configuration = originalConfiguration, EffectiveLampSwitchWavelengthNm = 340,
            HasUnpublishedChanges = true, LatestPublishedRevision = (object?)null, Revisions = Array.Empty<object>(),
            CreatedAtUtc = time, UpdatedAtUtc = time, MethodType = "Scan", FolderId = (Guid?)null, UpdatedBy = (string?)null,
        };
        var serializedReceipt = JsonSerializer.Serialize(originalResponse, webJson);
        await using var fixture = await MethodApiFixture.StartAsync(connectionString,
            seedCurrentDraft: connection => connection.ExecuteAsync("""
                INSERT INTO methods (method_id, instrument_model, acquisition_type, method_type, name, draft_version, created_at_utc, updated_at_utc)
                VALUES (@MethodId, 'Lambda 35 Peak', 'MpWavelengthScan', 'Scan', 'Current v4 draft', 4, @Created, @Updated);
                INSERT INTO method_create_receipts (create_request_id, create_request, create_response)
                VALUES (@RequestId, CAST(@Request AS jsonb), CAST(@Receipt AS jsonb));
                INSERT INTO method_drafts (method_id, draft_version, configuration)
                VALUES (@MethodId, 4, (CAST(@Configuration AS jsonb) - 'instrumentModel') ||
                    '{"processing":{"preProcessChain":[],"postProcessChain":[]}}'::jsonb);
                """, new
                {
                    MethodId = methodId, RequestId = requestId, Request = JsonSerializer.Serialize(originalRequest, webJson),
                    Receipt = serializedReceipt, Configuration = JsonSerializer.Serialize(currentConfiguration, webJson),
                    Created = time, Updated = time.AddDays(1),
                }));
        using var client = fixture.CreateClient();
        var url = $"{MethodsUrl}/{methodId}";
        var before = await client.GetFromJsonAsync<JsonObject>(url);
        Assert.Equal(4, before!["draftVersion"]!.GetValue<int>());
        var beforeHistory = Assert.Single(await fixture.ReadDraftVersionsAsync(methodId));
        Assert.Equal(4, beforeHistory.Version);

        using var replay = await client.PostAsJsonAsync(MethodsUrl, new { requestId, name = $" {name} ", configuration = originalConfiguration });
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.EndsWith(url, replay.Headers.Location?.ToString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(serializedReceipt), await replay.Content.ReadFromJsonAsync<JsonObject>()));

        using var changed = await client.PostAsJsonAsync(MethodsUrl, new { requestId, name = "Changed\0Name", configuration = originalConfiguration });
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal("MethodCreateRequestConflict", (await changed.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
        using var fresh = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name, configuration = originalConfiguration });
        Assert.Equal(HttpStatusCode.BadRequest, fresh.StatusCode);
        Assert.Equal("WavelengthPrecisionExceeded", (await fresh.Content.ReadFromJsonAsync<JsonObject>())!["issues"]![0]!["code"]!.GetValue<string>());

        var overflowJson = JsonSerializer.Serialize(new
        {
            requestId = Guid.NewGuid(), name, configuration = originalConfiguration,
        }, webJson).Replace("712.351", "1e999", StringComparison.Ordinal);
        using var overflowBody = new StringContent(overflowJson, Encoding.UTF8, "application/json");
        using var overflow = await client.PostAsync(MethodsUrl, overflowBody);
        Assert.Equal(HttpStatusCode.BadRequest, overflow.StatusCode);

        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
        Assert.True(JsonNode.DeepEquals(before, await client.GetFromJsonAsync<JsonObject>(url)));
        Assert.Equal(beforeHistory, Assert.Single(await fixture.ReadDraftVersionsAsync(methodId)));
    }

    [Fact]
    public async Task ScanValidationAndVersionedDraftSavesUseTheSameFieldRules()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connectionString, oneConnection: true);
        using var client = fixture.CreateClient();
        const string name = "B2 precision scan";
        var valid = ValidParameters();
        valid["startWavelengthNm"] = 712.35;
        valid["endWavelengthNm"] = 212.10;
        valid["intervalNm"] = 0.25;
        valid["lampSwitchWavelengthNm"] = 345;
        var candidate = MethodTestBody.Scan(valid);

        using var noIdResponse = await client.PostAsJsonAsync($"{MethodsUrl}/validate", new { name, configuration = candidate });
        noIdResponse.EnsureSuccessStatusCode();
        var noIdValidation = (await noIdResponse.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(noIdValidation["isValid"]!.GetValue<bool>());
        Assert.Equal(2002, noIdValidation["expectedPointCount"]!.GetValue<int>());
        Assert.Equal(345, noIdValidation["effectiveLampSwitchWavelengthNm"]!.GetValue<int>());
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);

        using var create = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name, configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var first = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = first["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{methodId}";
        var initialSnapshot = Assert.Single(await fixture.ReadDraftVersionsAsync(methodId));
        Assert.Equal(1, initialSnapshot.Version);
        var initialStored = JsonNode.Parse(initialSnapshot.Configuration)!;
        Assert.Null(initialStored["instrumentModel"]);
        Assert.True(JsonNode.DeepEquals(first["configuration"]!["acquisition"], initialStored["acquisition"]));
        var invalid = valid.DeepClone().AsObject();
        invalid["startWavelengthNm"] = 712.351;
        invalid["endWavelengthNm"] = 1100.01;
        var rejectedConfiguration = MethodTestBody.Scan(invalid);
        using var validationA = await client.PostAsJsonAsync($"{MethodsUrl}/validate", new { name, configuration = rejectedConfiguration });
        using var validationB = await client.PostAsJsonAsync($"{url}/validate", new { name, configuration = rejectedConfiguration });
        validationA.EnsureSuccessStatusCode();
        validationB.EnsureSuccessStatusCode();
        var rejected = (await validationA.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(rejected, await validationB.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.False(rejected["isValid"]!.GetValue<bool>());
        Assert.Null(rejected["expectedPointCount"]);
        Assert.Collection(rejected["issues"]!.AsArray(),
            issue => AssertIssue(issue!, "startWavelengthNm", "WavelengthPrecisionExceeded"),
            issue => AssertIssue(issue!, "endWavelengthNm", "WavelengthOutOfRange"));

        using var rejectSave = await client.PutAsJsonAsync($"{url}/draft",
            new { name, expectedDraftVersion = 1, configuration = rejectedConfiguration });
        Assert.Equal(HttpStatusCode.BadRequest, rejectSave.StatusCode);
        var saveError = (await rejectSave.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(rejected["issues"], saveError["issues"]));
        Assert.True(JsonNode.DeepEquals(first, await client.GetFromJsonAsync<JsonObject>(url)));
        Assert.Equal(initialSnapshot, Assert.Single(await fixture.ReadDraftVersionsAsync(methodId)));

        using var save = await client.PutAsJsonAsync($"{url}/draft",
            new { name, expectedDraftVersion = 1, configuration = candidate });
        save.EnsureSuccessStatusCode();
        var second = (await save.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2, second["draftVersion"]!.GetValue<int>());
        using var stale = await client.PutAsJsonAsync($"{url}/draft",
            new { name, expectedDraftVersion = 1, configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var conflict = (await stale.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(second, conflict["currentDraft"]));
        using var missing = await client.PutAsJsonAsync($"{MethodsUrl}/{Guid.NewGuid()}/draft",
            new { name, expectedDraftVersion = 1, configuration = candidate });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.True(JsonNode.DeepEquals(second, await client.GetFromJsonAsync<JsonObject>(url)));
        Assert.Collection(await fixture.ReadDraftVersionsAsync(methodId),
            snapshot =>
            {
                Assert.Equal(2, snapshot.Version);
                var stored = JsonNode.Parse(snapshot.Configuration)!.AsObject();
                Assert.False(stored.ContainsKey("instrumentModel"));
                Assert.Equal("Scan", stored["methodType"]!.GetValue<string>());
            });

        using var storedValidation = await client.PostAsync($"{url}/validate", null);
        storedValidation.EnsureSuccessStatusCode();
        Assert.True(JsonNode.DeepEquals(noIdValidation, await storedValidation.Content.ReadFromJsonAsync<JsonObject>()));

        static void AssertIssue(JsonNode issue, string field, string code)
        {
            Assert.Equal(field, issue["field"]!.GetValue<string>());
            Assert.Equal(code, issue["code"]!.GetValue<string>());
            Assert.Equal("error", issue["severity"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task ValidationReportsFieldLevelIssuesAndSingleLampSwitchPointInactiveState()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "校验测试方法", configuration = MethodTestBody.Scan() });
        var created = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = created["methodId"]!.GetValue<Guid>();

        // Validate unsaved payload with speed-interval mismatch + unmapped slit + bad switch point.
        var badParams = ValidParameters();
        badParams["scanSpeedCode"] = 8; // 960 nm/min requires >= 0.4
        badParams["intervalNm"] = 0.2;
        badParams["slitBandwidthNm"] = 1.5;
        badParams["lampSwitchWavelengthNm"] = 270;

        using var badValResp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/validate", new
        {
            name = "校验测试方法",
            description = (string?)null,
            configuration = MethodTestBody.Scan(badParams),
        });
        Assert.Equal(HttpStatusCode.OK, badValResp.StatusCode);
        var badVal = (await badValResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.False(badVal["isValid"]!.GetValue<bool>());
        var fields = badVal["issues"]!.AsArray().Select(i => i!["field"]!.GetValue<string>()).ToArray();
        Assert.Contains("intervalNm", fields);
        Assert.Contains("slitBandwidthNm", fields);
        Assert.Contains("lampSwitchWavelengthNm", fields);

        // Single-lamp mode clears effectiveLampSwitchWavelengthNm and does not block.
        var singleLamp = ValidParameters();
        singleLamp["uvLampEnabled"] = false;
        singleLamp["visibleLampEnabled"] = true;
        singleLamp["lampSwitchWavelengthNm"] = 200;

        using var singleResp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/validate", new
        {
            name = "单灯验证",
            description = (string?)null,
            configuration = MethodTestBody.Scan(singleLamp),
        });
        Assert.Equal(HttpStatusCode.OK, singleResp.StatusCode);
        var singleVal = (await singleResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(singleVal["isValid"]!.GetValue<bool>());
        Assert.Null(singleVal["effectiveLampSwitchWavelengthNm"]);

        // Empty-body validate checks saved draft.
        using var savedValResp = await client.PostAsync($"{MethodsUrl}/{methodId}/validate", null);
        Assert.Equal(HttpStatusCode.OK, savedValResp.StatusCode);
        var savedVal = (await savedValResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(savedVal["isValid"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("mixed", "verified-primary-id", true)]
    [InlineData("display-only", null, false)]
    [InlineData("blank", null, false)]
    [InlineData("anonymous-claims", null, true)]
    public async Task PublishTakesProvenanceOnlyFromTheFirstAuthenticatedIdentity(string scenario, string? expected, bool allowed)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        using var create = await client.PostAsJsonAsync(MethodsUrl,
            new { requestId = Guid.NewGuid(), name = scenario, configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var methodId = (await create.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        client.DefaultRequestHeaders.Add("X-Test-Publisher", scenario);

        using var publish = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions",
            new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        if (!allowed)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, publish.StatusCode);
            Assert.Equal("MethodCommandRequiresVerifiedIdentity",
                (await publish.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
            Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(methodId));
            return;
        }
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        var revision = (await publish.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(expected, revision["publication"]!["publishedBy"]?.GetValue<string>());
    }

    [Fact]
    public async Task PublishRollsBackRevisionAndPointerWhenReceiptInsertFails()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        using var create = await client.PostAsJsonAsync(MethodsUrl,
            new { requestId = Guid.NewGuid(), name = "原修订", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var methodId = (await create.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        var methodUrl = $"{MethodsUrl}/{methodId}";
        using var publishV1 = await client.PostAsJsonAsync(methodUrl + "/revisions",
            new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publishV1.StatusCode);
        var v1 = (await publishV1.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();

        using var change = await client.PutAsJsonAsync(methodUrl + "/draft",
            new { expectedDraftVersion = 1L, name = "新草稿", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        var command = new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() };

        await fixture.SetReceiptInsertFailureAsync(true);
        var failure = await Assert.ThrowsAsync<PostgresException>(
            () => fixture.Drafts.PublishAsync(methodId, new(command.expectedDraftVersion, command.requestId)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
        Assert.Equal("test_refuse_receipt", failure.ConstraintName);

        Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(methodId));
        var rolledBack = (await client.GetFromJsonAsync<JsonObject>(methodUrl))!;
        Assert.Equal(v1, rolledBack["latestPublishedRevision"]!["revisionId"]!.GetValue<Guid>());

        await fixture.SetReceiptInsertFailureAsync(false);
        using var retry = await client.PostAsJsonAsync(methodUrl + "/revisions", command);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        var v2 = (await retry.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2, v2["revisionNumber"]!.GetValue<int>());
        Assert.Equal((2, 2), await fixture.CountPublicationRowsAsync(methodId));
        var recovered = (await client.GetFromJsonAsync<JsonObject>(methodUrl))!;
        Assert.Equal(v2["revisionId"]!.GetValue<Guid>(), recovered["latestPublishedRevision"]!["revisionId"]!.GetValue<Guid>());
    }

    [Fact]
    public async Task ExplicitPublishProducesImmutableV1AndV2AndRejectsStaleOrInvalidPublish()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "可发布方法", description = "V1 说明", configuration = MethodTestBody.Scan() });
        var created = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = created["methodId"]!.GetValue<Guid>();
        Assert.Equal("Scan", created["methodType"]!.GetValue<string>());
        Assert.Equal("MpWavelengthScan", created["acquisitionType"]!.GetValue<string>());

        var publishUrl = $"{MethodsUrl}/{methodId}/revisions";
        var v1Command = new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() };
        client.DefaultRequestHeaders.Add("X-Test-Publisher", "analyst-a");

        // Closing the confirmation (no POST) or saving alone leaves one draft and no publication.
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
        using var missingRequest = await client.PostAsJsonAsync(publishUrl, new { expectedDraftVersion = 1L });
        Assert.Equal(HttpStatusCode.BadRequest, missingRequest.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);

        // Two concurrent attempts of exactly the same command must produce one revision.
        var v1Parallel = await Task.WhenAll(client.PostAsJsonAsync(publishUrl, v1Command), client.PostAsJsonAsync(publishUrl, v1Command));
        using var pub1Resp = v1Parallel[0];
        using var concurrent = v1Parallel[1];
        Assert.Equal(HttpStatusCode.Created, pub1Resp.StatusCode);
        var v1 = (await pub1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v1Id = v1["revisionId"]!.GetValue<Guid>();
        Assert.Equal(1, v1["revisionNumber"]!.GetValue<int>());
        Assert.Equal("可发布方法", v1["methodName"]!.GetValue<string>());
        Assert.Equal("Scan", v1["methodType"]!.GetValue<string>());
        Assert.Equal(600, v1["parameters"]!["startWavelengthNm"]!.GetValue<double>());
        Assert.Equal(HttpStatusCode.Created, concurrent.StatusCode);
        Assert.True(JsonNode.DeepEquals(v1, await concurrent.Content.ReadFromJsonAsync<JsonObject>()));
        var publication1 = v1["publication"]!.AsObject();
        Assert.True(JsonNode.DeepEquals(created["configuration"], publication1["configuration"]));
        Assert.Equal(480, publication1["scanSpeedNmPerMin"]!.GetValue<double>());
        Assert.Equal("A", publication1["resultUnit"]!.GetValue<string>());
        Assert.Equal("lambda35-peak-mp-scan-capabilities-v1", publication1["capabilityVersion"]!.GetValue<string>());
        Assert.Equal("lambda35-peak-mp-scan-validation-v1", publication1["validationVersion"]!.GetValue<string>());
        Assert.Equal("analyst-a", publication1["publishedBy"]!.GetValue<string>());
        Assert.Empty(publication1["resourceReferences"]!.AsArray());
        Assert.Null(publication1["processingAlgorithmVersion"]);

        // A different request cannot publish the consumed draft.
        using var pub1Retry = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, pub1Retry.StatusCode);
        Assert.Empty(await fixture.ReadDraftVersionsAsync(methodId));

        // Save an invalid draft at draftVersion 2 (both lamps off) -> Publish fails with 400.
        Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(methodId));
        var invalidParams = ValidParameters();
        invalidParams["uvLampEnabled"] = false;
        invalidParams["visibleLampEnabled"] = false;
        using var saveInvalid = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "可发布方法-无效草稿",
            description = "无灯",
            configuration = MethodTestBody.Scan(invalidParams),
        });
        Assert.Equal(HttpStatusCode.OK, saveInvalid.StatusCode);

        using var invalidPub = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, invalidPub.StatusCode);
        Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(methodId));
        var invalidDraft = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!;
        Assert.Equal(v1Id, invalidDraft["latestPublishedRevision"]!["revisionId"]!.GetValue<Guid>());

        // Save valid draft at draftVersion 3.
        var v2Params = ValidParameters();
        v2Params["startWavelengthNm"] = 700;
        v2Params["endWavelengthNm"] = 300;
        v2Params["slitBandwidthNm"] = 4.0;
        v2Params["uvLampEnabled"] = false;
        v2Params["scanSpeedCode"] = 5;
        v2Params["measurementMode"] = "PercentTransmittance";
        v2Params["visibleLampEnabled"] = true;
        using var saveV2 = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/draft", new
        {
            expectedDraftVersion = 2L,
            name = "可发布方法-V2",
            description = "单灯 V2",
            configuration = MethodTestBody.Scan(v2Params),
        });
        Assert.Equal(HttpStatusCode.OK, saveV2.StatusCode);

        // Stale publish for unpublished draftVersion 2 returns 409 Conflict with currentDraft.
        using var stalePub = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, stalePub.StatusCode);
        var conflict = (await stalePub.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(3L, conflict["currentDraftVersion"]!.GetValue<long>());

        // Publish V2 at draftVersion 3, under a different authenticated identity.
        client.DefaultRequestHeaders.Remove("X-Test-Publisher");
        client.DefaultRequestHeaders.Add("X-Test-Publisher", "analyst-b");
        using var pub2Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 3L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub2Resp.StatusCode);
        var v2 = (await pub2Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v2Id = v2["revisionId"]!.GetValue<Guid>();
        Assert.Equal(2, v2["revisionNumber"]!.GetValue<int>());
        Assert.Equal("Scan", v2["methodType"]!.GetValue<string>());
        Assert.Null(v2["effectiveLampSwitchWavelengthNm"]);
        Assert.Equal(240, v2["scanSpeedNmPerMin"]!.GetValue<double>());
        Assert.Equal("%T", v2["resultUnit"]!.GetValue<string>());
        Assert.Equal("analyst-b", v2["publication"]!["publishedBy"]!.GetValue<string>());
        Assert.NotEqual(v1["semanticDigest"]!.GetValue<string>(), v2["semanticDigest"]!.GetValue<string>());
        Assert.Equal((2, 2), await fixture.CountPublicationRowsAsync(methodId));

        // The same UUID is scoped to the principal. B has no receipt for A's command.
        using var wrongPrincipal = await client.PostAsJsonAsync(publishUrl, v1Command);
        Assert.Equal(HttpStatusCode.Conflict, wrongPrincipal.StatusCode);
        Assert.Equal("MethodDraftVersionConflict",
            (await wrongPrincipal.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
        client.DefaultRequestHeaders.Remove("X-Test-Publisher");
        client.DefaultRequestHeaders.Add("X-Test-Publisher", "analyst-a");
        using var lateReplay = await client.PostAsJsonAsync(publishUrl, v1Command);
        Assert.Equal(HttpStatusCode.Created, lateReplay.StatusCode);
        Assert.True(JsonNode.DeepEquals(v1, await lateReplay.Content.ReadFromJsonAsync<JsonObject>()));
        using var changed = await client.PostAsJsonAsync(publishUrl, new { expectedDraftVersion = 3L, v1Command.requestId });
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal("MethodPublishRequestConflict",
            (await changed.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
        Assert.Equal((2, 2), await fixture.CountPublicationRowsAsync(methodId));

        // Readback V1 remains completely unchanged!
        var readV1 = (await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{v1Id}"))!;
        Assert.True(JsonNode.DeepEquals(v1, readV1));
        Assert.Equal("可发布方法", readV1["methodName"]!.GetValue<string>());
        Assert.Equal(600, readV1["parameters"]!["startWavelengthNm"]!.GetValue<double>());

        var allRevisions = (await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!;
        Assert.Equal([v2Id, v1Id], allRevisions.Select(r => r!["revisionId"]!.GetValue<Guid>()));
        Assert.All(allRevisions, r => Assert.Equal("Scan", r!["methodType"]!.GetValue<string>()));

        var detail = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!;
        Assert.Equal("Scan", detail["methodType"]!.GetValue<string>());
        Assert.False(detail["hasUnpublishedChanges"]!.GetValue<bool>());
        Assert.Equal(2, detail["revisions"]!.AsArray().Count);
    }

    [Fact]
    public async Task ConcurrentSessionsConflictOnSaveAndPublishAndSaveAsNewDraftPreservesOriginal()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var sessionA = fixture.CreateClient();
        using var sessionB = fixture.CreateClient();

        using var createResp = await sessionA.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(),
            name = "双会话竞争基准方法",
            description = "初始基准说明",
            configuration = MethodTestBody.Scan(ValidParameters()),
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = created["methodId"]!.GetValue<Guid>();
        var baseVersion = created["draftVersion"]!.GetValue<long>();
        Assert.Equal(1L, baseVersion);

        // Session A publishes V1 at draftVersion 1, then saves draftVersion 2.
        using var pub1Resp = await sessionA.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub1Resp.StatusCode);
        var v1 = (await pub1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v1Id = v1["revisionId"]!.GetValue<Guid>();

        var sessionAParams = ValidParameters();
        sessionAParams["startWavelengthNm"] = 750;
        sessionAParams["scanSpeedCode"] = 8;
        sessionAParams["intervalNm"] = 0.5;
        using var saveAResp = await sessionA.PutAsJsonAsync($"{MethodsUrl}/{methodId}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "双会话竞争基准方法-A更新",
            description = "会话 A 已更新至草稿 2",
            configuration = MethodTestBody.Scan(sessionAParams),
        });
        Assert.Equal(HttpStatusCode.OK, saveAResp.StatusCode);
        var savedA = (await saveAResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2L, savedA["draftVersion"]!.GetValue<long>());

        // Session B (still at base draftVersion 1) attempts stale save -> 409 with full currentDraft snapshot.
        var sessionBParams = ValidParameters();
        sessionBParams["startWavelengthNm"] = 800;
        sessionBParams["slitBandwidthNm"] = 4.0;
        using var staleSaveResp = await sessionB.PutAsJsonAsync($"{MethodsUrl}/{methodId}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "双会话竞争基准方法-B工作副本",
            description = "会话 B 修改",
            configuration = MethodTestBody.Scan(sessionBParams),
        });
        Assert.Equal(HttpStatusCode.Conflict, staleSaveResp.StatusCode);
        var saveConflict = (await staleSaveResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodDraftVersionConflict", saveConflict["code"]!.GetValue<string>());
        Assert.Equal(2L, saveConflict["currentDraftVersion"]!.GetValue<long>());
        var saveCurrentDraft = saveConflict["currentDraft"]!.AsObject();
        Assert.Equal(methodId, saveCurrentDraft["methodId"]!.GetValue<Guid>());
        Assert.Equal(methodId.ToString(), saveCurrentDraft["methodCode"]!.GetValue<string>());
        Assert.Equal("双会话竞争基准方法-A更新", saveCurrentDraft["name"]!.GetValue<string>());
        Assert.Equal("会话 A 已更新至草稿 2", saveCurrentDraft["description"]!.GetValue<string>());
        Assert.Equal(2L, saveCurrentDraft["draftVersion"]!.GetValue<long>());
        Assert.Equal(1, saveCurrentDraft["latestPublishedRevision"]!["revisionNumber"]!.GetValue<int>());
        Assert.Equal(750, saveCurrentDraft["configuration"]!["acquisition"]!["startWavelengthNm"]!.GetValue<double>());
        Assert.False(string.IsNullOrWhiteSpace(saveCurrentDraft["updatedAtUtc"]!.GetValue<string>()));

        // Session B (still at base draftVersion 1) attempts stale publish -> 409 with full currentDraft snapshot.
        using var stalePublishResp = await sessionB.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new
        {
            expectedDraftVersion = 1L, requestId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.Conflict, stalePublishResp.StatusCode);
        var pubConflict = (await stalePublishResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodDraftVersionConflict", pubConflict["code"]!.GetValue<string>());
        Assert.Equal(2L, pubConflict["currentDraftVersion"]!.GetValue<long>());
        Assert.Equal(750, pubConflict["currentDraft"]!["configuration"]!["acquisition"]!["startWavelengthNm"]!.GetValue<double>());

        // Session B resolves conflict via "Save as new draft" -> independent M-002 with working copy.
        using var saveAsNewResp = await sessionB.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(),
            name = "双会话竞争基准方法-B工作副本",
            description = "会话 B 修改",
            configuration = MethodTestBody.Scan(sessionBParams),
        });
        Assert.Equal(HttpStatusCode.Created, saveAsNewResp.StatusCode);
        var newDraft = (await saveAsNewResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var newMethodId = newDraft["methodId"]!.GetValue<Guid>();
        Assert.NotEqual(methodId, newMethodId);
        Assert.Equal(newDraft["methodId"]!.GetValue<string>(), newDraft["methodCode"]!.GetValue<string>());
        Assert.Equal(1L, newDraft["draftVersion"]!.GetValue<long>());
        Assert.Null(newDraft["latestPublishedRevision"]);
        Assert.Equal(800, newDraft["configuration"]!["acquisition"]!["startWavelengthNm"]!.GetValue<double>());
        Assert.Equal(4.0, newDraft["configuration"]!["acquisition"]!["slitBandwidthNm"]!.GetValue<double>());

        // Verify original M-001 draft and published V1 remain completely intact.
        var originalAfter = (await sessionA.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!;
        Assert.Equal(2L, originalAfter["draftVersion"]!.GetValue<long>());
        Assert.Equal("双会话竞争基准方法-A更新", originalAfter["name"]!.GetValue<string>());
        Assert.Equal(750, originalAfter["configuration"]!["acquisition"]!["startWavelengthNm"]!.GetValue<double>());
        var readV1 = (await sessionA.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{v1Id}"))!;
        Assert.Equal(600, readV1["parameters"]!["startWavelengthNm"]!.GetValue<double>());

        var listAfter = (await sessionB.GetFromJsonAsync<JsonArray>(MethodsUrl))!;
        Assert.Equal(2, listAfter.Count);
    }

    [Fact]
    public async Task MethodLibraryPersistsNestedFoldersAndMovesMethodsWithoutChangingPublishedRevisions()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        const string foldersUrl = MethodsUrl + "/folders";
        async Task<Guid> CreateFolder(string name, Guid? parentFolderId = null)
        {
            using var reply = await client.PostAsJsonAsync(foldersUrl, new { name, parentFolderId });
            Assert.Equal(HttpStatusCode.Created, reply.StatusCode);
            var payload = (await reply.Content.ReadFromJsonAsync<JsonObject>())!;
            return payload["folderId"]!.GetValue<Guid>();
        }

        var main = await CreateFolder("Materials");
        var child = await CreateFolder("Incoming", main);
        var grandchild = await CreateFolder("Archive", child);
        var other = await CreateFolder("Other");
        using var duplicate = await client.PostAsJsonAsync(foldersUrl, new { name = " materials " });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var cyclic = await client.PutAsJsonAsync($"{foldersUrl}/{main}/parent", new { parentFolderId = grandchild, expectedLibraryVersion = 1 });
        Assert.Equal(HttpStatusCode.Conflict, cyclic.StatusCode);
        using var rename = await client.PutAsJsonAsync($"{foldersUrl}/{child}", new { name = "QC Incoming", expectedLibraryVersion = 1 });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        using var moveFolder = await client.PutAsJsonAsync($"{foldersUrl}/{child}/parent", new { parentFolderId = other, expectedLibraryVersion = 2 });
        Assert.Equal(HttpStatusCode.OK, moveFolder.StatusCode);
        var hierarchy = (await client.GetFromJsonAsync<JsonArray>(foldersUrl))!;
        var childRow = Assert.Single(hierarchy, item => item!["folderId"]!.GetValue<Guid>() == child)!;
        Assert.Equal(other, childRow["parentFolderId"]!.GetValue<Guid>());
        Assert.Equal("QC Incoming", childRow["name"]!.GetValue<string>());
        var grandchildRow = Assert.Single(hierarchy, item => item!["folderId"]!.GetValue<Guid>() == grandchild)!;
        Assert.Equal(child, grandchildRow["parentFolderId"]!.GetValue<Guid>());

        using var invalidCreate = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Invalid destination", folderId = Guid.NewGuid(), configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.BadRequest, invalidCreate.StatusCode);
        using var create = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "A QC method", folderId = grandchild, configuration = MethodTestBody.Scan(ValidParameters()) });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var draft = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = draft["methodId"]!.GetValue<Guid>();
        Assert.Equal(grandchild, draft["folderId"]!.GetValue<Guid>());
        Assert.Null(draft["updatedBy"]);
        using var publish = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        var published = (await publish.Content.ReadFromJsonAsync<JsonObject>())!;
        var revisionId = published["revisionId"]!.GetValue<Guid>();
        using var unspecified = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/folder", new { });
        Assert.Equal(HttpStatusCode.BadRequest, unspecified.StatusCode);
        var unchanged = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!;
        Assert.Equal(grandchild, unchanged["folderId"]!.GetValue<Guid>());
        using var move = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/folder", new { folderId = (Guid?)null, expectedLibraryVersion = 2 });
        Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        var moved = (await move.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(moved["folderId"]);
        Assert.Equal(1L, moved["draftVersion"]!.GetValue<long>());
        Assert.Equal(revisionId, moved["latestPublishedRevisionId"]!.GetValue<Guid>());
        Assert.False(moved["hasUnpublishedChanges"]!.GetValue<bool>());
        Assert.True(JsonNode.DeepEquals(published, await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{revisionId}")));

        var left = await CreateFolder("Concurrent left");
        var right = await CreateFolder("Concurrent right");
        using var reverseClient = fixture.CreateClient();
        var replies = await Task.WhenAll(
            client.PutAsJsonAsync($"{foldersUrl}/{left}/parent", new { parentFolderId = right, expectedLibraryVersion = 1 }),
            reverseClient.PutAsJsonAsync($"{foldersUrl}/{right}/parent", new { parentFolderId = left, expectedLibraryVersion = 1 }));
        using var first = replies[0];
        using var second = replies[1];
        Assert.Contains(replies, reply => reply.StatusCode == HttpStatusCode.OK);
        Assert.Contains(replies, reply => reply.StatusCode == HttpStatusCode.Conflict);
    }

    [FolderDeleteAcceptanceFact]
    public async Task FolderDeleteAndItsPreviewRequireAnAuthenticatedAdministratorIdentity()
    {
        var connectionString = GuardedFolderDeleteTestConnection();
        await using var fixture = await MethodApiFixture.StartAsync(connectionString, trustedUser: FolderAdmin());
        using var administrator = fixture.CreateClient();
        var source = await CreateTestFolder(administrator, "Access-controlled");
        var method = await CreateTestFolderMethod(administrator, source);
        var preview = await ReadDeleteImpact(administrator, source);
        var command = new DeleteMethodFolderRequest(null, preview);
        const string permissionUrl = MethodsUrl + "/folders/permissions";
        var previewUrl = FolderUrl(source) + "/deletion-preview";

        await using var anonymousHost = await fixture.ReopenAsync();
        using var anonymous = anonymousHost.CreateClient();
        Assert.False((await anonymous.GetFromJsonAsync<MethodFolderPermissions>(permissionUrl))!.CanDelete);
        await AssertCode(HttpStatusCode.Unauthorized, "MethodFolderAuthenticationRequired", anonymous.GetAsync(previewUrl));
        await AssertCode(HttpStatusCode.Unauthorized, "MethodFolderAuthenticationRequired", DeleteFolder(anonymous, source, command));

        var nonAdmin = new ClaimsPrincipal([
            new ClaimsIdentity([new Claim(ClaimTypes.Name, "Ordinary operator")], "FunctionalTest"),
            new ClaimsIdentity([new Claim(ClaimTypes.Role, "MethodLibraryAdministrator")]),
        ]);
        await using var ordinaryHost = await fixture.ReopenAsync(nonAdmin);
        using var ordinary = ordinaryHost.CreateClient();
        Assert.False((await ordinary.GetFromJsonAsync<MethodFolderPermissions>(permissionUrl))!.CanDelete);
        await AssertCode(HttpStatusCode.Forbidden, "MethodFolderAdministrationRequired", ordinary.GetAsync(previewUrl));
        await AssertCode(HttpStatusCode.Forbidden, "MethodFolderAdministrationRequired", DeleteFolder(ordinary, source, command));
        Assert.Equal(source, await ReadMethodFolder(administrator, method));

        Assert.True((await administrator.GetFromJsonAsync<MethodFolderPermissions>(permissionUrl))!.CanDelete);
        using var blocked = await DeleteFolder(administrator, source, command);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(source, await ReadMethodFolder(administrator, method));
        using var moved = await administrator.PostAsJsonAsync(MethodsUrl + "/move",
            new { targets = new[] { new { methodId = method, expectedLibraryVersion = 1 } }, folderId = (Guid?)null });
        Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
        using var success = await DeleteFolder(administrator, source,
            new DeleteMethodFolderRequest(null, await ReadDeleteImpact(administrator, source)));
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        Assert.Null(await ReadMethodFolder(administrator, method));
    }

    private static ClaimsPrincipal FolderAdmin() => new(new ClaimsIdentity([
        new Claim(ClaimTypes.NameIdentifier, "method-admin-subject"),
        new Claim(ClaimTypes.Name, "Methods administrator"),
        new Claim(ClaimTypes.Role, "MethodLibraryAdministrator"),
    ], "FunctionalTest"));

    [FolderDeleteAcceptanceFact]
    public async Task DeleteNestedMethodFoldersRequiresExactPreviewAndNeverAltersDraftHistoryOrPublishedRevision()
    {
        var connectionString = GuardedFolderDeleteTestConnection();

        await using var fixture = await MethodApiFixture.StartAsync(connectionString, trustedUser: FolderAdmin());
        using var client = fixture.CreateClient();
        var root = await CreateTestFolder(client, "Source");
        var child = await CreateTestFolder(client, "Nested", root);
        var grandchild = await CreateTestFolder(client, "Deeply nested", child);
        var target = await CreateTestFolder(client, "Destination");
        var targetChild = await CreateTestFolder(client, "Nested", target);
        await AssertCode(HttpStatusCode.Conflict, "FolderNameConflict",
            client.PostAsJsonAsync(MethodsUrl + "/folders", new { name = " NESTED ", parentFolderId = target }));
        await AssertCode(HttpStatusCode.Conflict, "FolderNameConflict",
            client.PutAsJsonAsync(FolderUrl(child) + "/parent", new { parentFolderId = target, expectedLibraryVersion = 1 }));
        await AssertCode(HttpStatusCode.Conflict, "InvalidFolderMove",
            client.PutAsJsonAsync(FolderUrl(root) + "/parent", new { parentFolderId = root, expectedLibraryVersion = 1 }));

        var method = await CreateTestFolderMethod(client, root);
        var nestedMethod = await CreateTestFolderMethod(client, grandchild);
        var unaffected = await CreateTestFolderMethod(client, targetChild);
        using var publish = await client.PostAsJsonAsync($"{MethodsUrl}/{nestedMethod}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        var revision = (await publish.Content.ReadFromJsonAsync<JsonObject>())!;
        var revisionId = revision["revisionId"]!.GetValue<Guid>();
        var history = await fixture.ReadDraftVersionsAsync(nestedMethod);

        var impact = await ReadDeleteImpact(client, root);
        Assert.Equal(new[] { root, child, grandchild }.Order(), impact.FolderIds.Order());
        Assert.Equal(new[] { method, nestedMethod }.Order(), impact.MethodIds.Order());
        using var missingDestination = await DeleteFolder(client, root, new { expectedImpact = impact });
        Assert.Equal(HttpStatusCode.BadRequest, missingDestination.StatusCode);
        await AssertCode(HttpStatusCode.Conflict, "InvalidFolderMove", DeleteFolder(client, root, new DeleteMethodFolderRequest(root, impact)));
        await AssertCode(HttpStatusCode.Conflict, "InvalidFolderMove", DeleteFolder(client, root, new DeleteMethodFolderRequest(grandchild, impact)));
        await AssertCode(HttpStatusCode.NotFound, "DestinationFolderNotFound", DeleteFolder(client, root, new DeleteMethodFolderRequest(Guid.NewGuid(), impact)));

        // Same counts, different IDs: the operator must confirm the new affected set.
        using var movedOut = await client.PutAsJsonAsync($"{MethodsUrl}/{method}/folder", new { folderId = target, expectedLibraryVersion = 1 });
        Assert.Equal(HttpStatusCode.OK, movedOut.StatusCode);
        var newMethod = await CreateTestFolderMethod(client, root);
        await AssertCode(HttpStatusCode.Conflict, "FolderDeleteImpactChanged", DeleteFolder(client, root, new DeleteMethodFolderRequest(target, impact)));
        Assert.Equal(grandchild, await ReadMethodFolder(client, nestedMethod));
        Assert.Equal(root, await ReadMethodFolder(client, newMethod));

        using var removed = await DeleteFolder(client, root, new DeleteMethodFolderRequest(target, await ReadDeleteImpact(client, root)));
        Assert.Equal(HttpStatusCode.Conflict, removed.StatusCode);
        await using var reopened = await fixture.ReopenAsync(FolderAdmin());
        using var reloaded = reopened.CreateClient();
        Assert.Equal(root, await ReadMethodFolder(reloaded, newMethod));
        Assert.Equal(grandchild, await ReadMethodFolder(reloaded, nestedMethod));
        Assert.Equal(targetChild, await ReadMethodFolder(reloaded, unaffected));
        Assert.Equal(history, await fixture.ReadDraftVersionsAsync(nestedMethod));
        Assert.True(JsonNode.DeepEquals(revision, await reloaded.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{revisionId}")));
    }

    [FolderDeleteAcceptanceFact]
    public async Task FolderDeleteRollsBackMethodReassignmentsWhenFinalDeleteFails()
    {
        var connectionString = GuardedFolderDeleteTestConnection();

        await using var fixture = await MethodApiFixture.StartAsync(connectionString, trustedUser: FolderAdmin());
        using var client = fixture.CreateClient();
        var root = await CreateTestFolder(client, "Rollback tree");
        var nested = await CreateTestFolder(client, "Nested", root);
        var destination = await CreateTestFolder(client, "Destination");
        var first = await CreateTestFolderMethod(client, root);
        var second = await CreateTestFolderMethod(client, nested);
        var impact = await ReadDeleteImpact(client, root);
        using var failed = await client.PostAsJsonAsync(MethodsUrl + "/move", new
        {
            targets = new[] { new { methodId = first, expectedLibraryVersion = 1 },
                new { methodId = second, expectedLibraryVersion = 99 } }, folderId = destination,
        });
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        await fixture.BlockFolderDeletionAsync(destination);
        var failure = await Assert.ThrowsAsync<PostgresException>(() =>
            fixture.Library.DeleteFolderAsync(destination, new(null, new([destination], []))));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, failure.SqlState);
        Assert.Equal("test_retains_folder_folder_id_fkey", failure.ConstraintName);

        using var reloaded = fixture.CreateClient();
        Assert.Equal(root, await ReadMethodFolder(reloaded, first));
        Assert.Equal(nested, await ReadMethodFolder(reloaded, second));
        var unchanged = await ReadDeleteImpact(reloaded, root);
        Assert.Equal(impact.FolderIds, unchanged.FolderIds);
        Assert.Equal(impact.MethodIds, unchanged.MethodIds);
    }

    [FolderDeleteAcceptanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FolderDeleteSerializesWithConcurrentNewOrMovedMethods(bool moveExisting)
    {
        var connectionString = GuardedFolderDeleteTestConnection();

        await using var fixture = await MethodApiFixture.StartAsync(connectionString, trustedUser: FolderAdmin());
        using var client = fixture.CreateClient();
        using var other = fixture.CreateClient();
        var root = await CreateTestFolder(client, "Race tree");
        var nested = await CreateTestFolder(client, "Nested", root);
        var existing = moveExisting ? await CreateTestFolderMethod(client, null) : Guid.Empty;
        var impact = await ReadDeleteImpact(client, root);
        Assert.Empty(impact.MethodIds);

        var replies = await Task.WhenAll(
            DeleteFolder(client, root, new DeleteMethodFolderRequest(null, impact)),
            moveExisting
                ? other.PutAsJsonAsync($"{MethodsUrl}/{existing}/folder", new { folderId = nested, expectedLibraryVersion = 1 })
                : other.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Racing method", folderId = nested, configuration = MethodTestBody.Scan(ValidParameters()) }));
        using var deletion = replies[0];
        using var assignment = replies[1];
        if (deletion.StatusCode == HttpStatusCode.OK)
        {
            Assert.Equal(moveExisting ? HttpStatusCode.NotFound : HttpStatusCode.BadRequest, assignment.StatusCode);
            using var after = await client.GetAsync(FolderUrl(root) + "/deletion-preview");
            Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
            if (moveExisting) Assert.Null(await ReadMethodFolder(client, existing));
        }
        else
        {
            Assert.Equal(HttpStatusCode.Conflict, deletion.StatusCode);
            Assert.Equal(moveExisting ? HttpStatusCode.OK : HttpStatusCode.Created, assignment.StatusCode);
            var methodId = (await assignment.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
            Assert.Equal(nested, await ReadMethodFolder(client, methodId));
            Assert.Equal(methodId, Assert.Single((await ReadDeleteImpact(client, root)).MethodIds));
        }
    }

    private static string? FolderDeleteAcceptanceSkip =>
        Environment.GetEnvironmentVariable("FLOWPILOT_POSTGRES_ACCEPTANCE") == "1" &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES"))
            ? null : "Run the isolated PostgreSQL acceptance lane for folder reassignment.";

    private sealed class FolderDeleteAcceptanceFactAttribute : FactAttribute
    {
        public FolderDeleteAcceptanceFactAttribute() => Skip = FolderDeleteAcceptanceSkip;
    }

    private sealed class FolderDeleteAcceptanceTheoryAttribute : TheoryAttribute
    {
        public FolderDeleteAcceptanceTheoryAttribute() => Skip = FolderDeleteAcceptanceSkip;
    }

    private static string GuardedFolderDeleteTestConnection()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!;
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal("127.0.0.1", settings.Host);
        Assert.InRange(settings.Port, 1025, 65535);
        Assert.NotEqual(55432, settings.Port);
        Assert.Matches("^fp_accept_[a-f0-9]{24}$", settings.Database!);
        Assert.Equal(settings.Database, settings.Username);
        return connectionString;
    }

    private static string FolderUrl(Guid folderId) => $"{MethodsUrl}/folders/{folderId}";
    private static async Task<Guid> CreateTestFolder(HttpClient client, string name, Guid? parentFolderId = null)
    {
        using var response = await client.PostAsJsonAsync(MethodsUrl + "/folders", new { name, parentFolderId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MethodFolderSummary>())!.FolderId;
    }

    private static async Task<Guid> CreateTestFolderMethod(HttpClient client, Guid? folderId)
    {
        using var response = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Method for deletion test", folderId, configuration = MethodTestBody.Scan(ValidParameters()),
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
    }

    private static async Task<Guid?> ReadMethodFolder(HttpClient client, Guid methodId) =>
        (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!["folderId"]?.GetValue<Guid>();

    private static async Task<MethodFolderDeleteImpact> ReadDeleteImpact(HttpClient client, Guid folderId) =>
        (await client.GetFromJsonAsync<MethodFolderDeleteImpact>(FolderUrl(folderId) + "/deletion-preview"))!;

    private static async Task<HttpResponseMessage> DeleteFolder(HttpClient client, Guid folderId, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, FolderUrl(folderId)) { Content = JsonContent.Create(body) };
        return await client.SendAsync(request);
    }

    private static async Task AssertCode(HttpStatusCode status, string code, Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task C5CloneRejectsStaleSourcesAndFirstSaveReplaysWithoutDuplicatingTheMethodOrStagedFolder()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var config = MethodTestBody.Scan(ValidParameters());
        using var sourceResponse = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Source", configuration = config });
        Assert.Equal(HttpStatusCode.Created, sourceResponse.StatusCode);
        var sourceId = (await sourceResponse.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        var sourcePath = $"{MethodsUrl}/{sourceId}";
        using var publish = await client.PostAsJsonAsync(sourcePath + "/revisions", new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        var published = (await publish.Content.ReadFromJsonAsync<JsonObject>())!;
        var revisionId = published["revisionId"]!.GetValue<Guid>();
        var nextParams = ValidParameters();
        nextParams["startWavelengthNm"] = 660.25m;
        var nextConfig = MethodTestBody.Scan(nextParams);
        using var saved = await client.PutAsJsonAsync(sourcePath + "/draft", new { name = "Source v2", expectedDraftVersion = 1, configuration = nextConfig });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var frozen = (await client.GetFromJsonAsync<JsonObject>(sourcePath))!;

        using var stale = await client.PostAsJsonAsync(MethodsUrl, new {
            requestId = Guid.NewGuid(), name = "Stale clone", configuration = config,
            origin = new { operation = "Clone", sourceMethodId = sourceId, sourceDraftVersion = 1 },
            newFolder = new { name = "Must not exist" },
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("MethodCloneSourceChanged", (await stale.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);

        var request = new {
            requestId = Guid.NewGuid(), name = "Independent clone", description = "From an exact committed draft", configuration = nextConfig,
            origin = new { operation = "Clone", sourceMethodId = sourceId, sourceDraftVersion = 2 },
            newFolder = new { name = "Staged target" },
        };
        using var reply = await client.PostAsJsonAsync(MethodsUrl, request);
        Assert.Equal(HttpStatusCode.Created, reply.StatusCode);
        var copy = (await reply.Content.ReadFromJsonAsync<JsonObject>())!;
        var copyId = copy["methodId"]!.GetValue<Guid>();
        Assert.NotEqual(sourceId, copyId);
        Assert.Equal(1, copy["draftVersion"]!.GetValue<long>());
        Assert.Empty(copy["revisions"]!.AsArray());
        Assert.Equal(sourceId, copy["origin"]!["sourceMethodId"]!.GetValue<Guid>());
        Assert.Equal(2, copy["origin"]!["sourceDraftVersion"]!.GetValue<long>());
        Assert.True(JsonNode.DeepEquals(frozen, await client.GetFromJsonAsync<JsonObject>(sourcePath)));
        Assert.True(JsonNode.DeepEquals(published, await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{revisionId}")));
        Assert.Equal(copy["folderId"]!.GetValue<Guid>(),
            Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!)!["folderId"]!.GetValue<Guid>());
        Assert.True(JsonNode.DeepEquals(copy, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{copyId}")));

        using var later = await client.PutAsJsonAsync(sourcePath + "/draft", new { name = "Source v3", expectedDraftVersion = 2, configuration = nextConfig });
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        using var replay = await client.PostAsJsonAsync(MethodsUrl, request);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Equal(2, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
    }

    [Fact]
    public async Task C5SaveAsCanUseAnOlderVerifiedBaseAndRollsBackAnAlreadyInsertedFolderOnFailure()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var config = MethodTestBody.Scan(ValidParameters());
        using var sourceResponse = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Original", configuration = config });
        Assert.Equal(HttpStatusCode.Created, sourceResponse.StatusCode);
        var sourceId = (await sourceResponse.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        var sourcePath = $"{MethodsUrl}/{sourceId}";
        using var later = await client.PutAsJsonAsync(sourcePath + "/draft", new { name = "Server changed", expectedDraftVersion = 1, configuration = config });
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        var serverDraft = (await client.GetFromJsonAsync<JsonObject>(sourcePath))!;
        var copyParams = ValidParameters();
        copyParams["startWavelengthNm"] = 701.25m;
        var candidate = new {
            requestId = Guid.NewGuid(), name = "Working copy", description = "Keep source unchanged",
            configuration = MethodTestBody.Scan(copyParams),
            origin = new { operation = "SaveAs", sourceMethodId = sourceId, sourceDraftVersion = 2 },
            newFolder = new { name = "Atomic destination" },
        };

        await fixture.BlockNewDraftVersionsAsync(true);
        var command = JsonSerializer.Deserialize<CreateMethodDraftRequest>(JsonSerializer.Serialize(candidate, JsonSerializerOptions.Web),
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { AllowOutOfOrderMetadataProperties = true })!;
        await Assert.ThrowsAsync<PostgresException>(() => fixture.Drafts.CreateAsync(command));
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
        await fixture.BlockNewDraftVersionsAsync(false);
        using var copyReply = await client.PostAsJsonAsync(MethodsUrl, candidate);
        Assert.Equal(HttpStatusCode.Created, copyReply.StatusCode);
        var copy = (await copyReply.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("SaveAs", copy["origin"]!["operation"]!.GetValue<string>());
        Assert.Equal(2, copy["origin"]!["sourceDraftVersion"]!.GetValue<long>());
        Assert.Equal(701.25m, copy["configuration"]!["acquisition"]!["startWavelengthNm"]!.GetValue<decimal>());
        using var collision = await client.PostAsJsonAsync(MethodsUrl, candidate with { requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        Assert.Equal("MethodDestinationFolderConflict", (await collision.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(serverDraft, await client.GetFromJsonAsync<JsonObject>(sourcePath)));
        Assert.Equal(2, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
    }

    [Theory]
    [InlineData("Lambda 35 Peak")]
    [InlineData("Lambda 365")]
    [InlineData("Lambda 365+")]
    public async Task DiscreteProgramValidatesRowsAndPersistsOrderAndExactPrecision(string model)
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var thirdId = Guid.NewGuid();
        object Config(params (Guid Id, decimal Nm)[] rows) => new
        {
            methodType = "WavelengthProgram", schemaVersion = 1, instrumentModel = model,
            wavelengths = rows.Select(row => new { id = row.Id, wavelengthNm = row.Nm }).ToArray(),
        };
        var createdConfig = Config((firstId, 260.125m));
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Discrete program", configuration = createdConfig });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var original = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var url = $"{MethodsUrl}/{original["methodId"]!.GetValue<Guid>()}";
        Assert.Null(original["acquisitionType"]);

        using var bad = await client.PutAsJsonAsync(url + "/draft", new {
            expectedDraftVersion = 1, name = "Discrete program", configuration = Config((firstId, 189.999m), (firstId, 1100.001m)),
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var diagnostics = (await bad.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray();
        Assert.Equal(new[] { "configuration.wavelengths[0].wavelengthNm", "configuration.wavelengths[1].id", "configuration.wavelengths[1].wavelengthNm" },
            diagnostics.Select(issue => issue!["field"]!.GetValue<string>()));
        Assert.True(JsonNode.DeepEquals(original, await client.GetFromJsonAsync<JsonObject>(url)));

        var finalConfig = Config((firstId, 260.125m), (secondId, 1100m), (thirdId, 190m));
        using var saved = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = "Discrete program", configuration = finalConfig });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var restartedReader = fixture.CreateClient();
        var reopened = (await restartedReader.GetFromJsonAsync<JsonObject>(url))!;
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(finalConfig), reopened["configuration"]));
        Assert.Equal(new[] { firstId, secondId, thirdId }, reopened["configuration"]!["wavelengths"]!.AsArray().Select(row => row!["id"]!.GetValue<Guid>()));
        Assert.Equal(260.125m, reopened["configuration"]!["wavelengths"]![0]!["wavelengthNm"]!.GetValue<decimal>());
        using var publish = await client.PostAsJsonAsync(url + "/revisions", new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
    }

    [Fact]
    public async Task DiscreteProgramKeepsLegacyPrecisionAndRejectsAmbiguousCompanions()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        const decimal exactValue = 260.1234567890123456789m;
        const string exactText = "260.1234567890123456789";
        const decimal browserProjection = 260.1234567890123m;
        var exactId = Guid.NewGuid();
        var neighborId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        object Config(decimal value, decimal neighbor) => new
        {
            methodType = "WavelengthProgram", schemaVersion = 1, instrumentModel = "Lambda 365+",
            wavelengths = new[] { new { id = exactId, wavelengthNm = value }, new { id = neighborId, wavelengthNm = neighbor } },
        };
        var legacy = new { requestId, name = "Legacy authored exact decimal", configuration = Config(exactValue, 320.15m) };
        using var first = await client.PostAsJsonAsync(MethodsUrl, legacy);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var original = (await first.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = original["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{methodId}";
        Assert.Equal(exactText, original["wavelengthDecimalText"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(exactValue, original["configuration"]!["wavelengths"]![0]!["wavelengthNm"]!.GetValue<decimal>());

        var receipts = await fixture.ReadCreateReceiptAsync(methodId);
        Assert.DoesNotContain("wavelengthDecimalText", receipts);

        var good = new[] { new { id = exactId, text = exactText } };
        var invalidCompanions = new[]
        {
            new[] { new { id = exactId, text = "270.125" } },
            new[] { new { id = exactId, text = exactText }, new { id = exactId, text = exactText } },
            new[] { new { id = Guid.NewGuid(), text = exactText } },
            new[] { new { id = exactId, text = exactText + "1111111111111" } },
        };
        foreach (var companion in invalidCompanions)
        {
            using var rejected = await client.PutAsJsonAsync(url + "/draft", new {
                expectedDraftVersion = 1, name = "Must not change", configuration = Config(browserProjection, 320.15m),
                wavelengthDecimalText = companion,
            });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal("InvalidWavelengthDecimalText",
                (await rejected.Content.ReadFromJsonAsync<JsonObject>())!["issues"]![0]!["code"]!.GetValue<string>());
        }
        Assert.True(JsonNode.DeepEquals(original, await client.GetFromJsonAsync<JsonObject>(url)));

        using var checkedDraft = await client.PostAsJsonAsync(url + "/validate", new {
            name = "Renamed", configuration = Config(browserProjection, 320.15m), wavelengthDecimalText = good,
        });
        Assert.True((await checkedDraft.Content.ReadFromJsonAsync<JsonObject>())!["isValid"]!.GetValue<bool>());
        using var renamed = await client.PutAsJsonAsync(url + "/draft", new {
            expectedDraftVersion = 1, name = "Renamed", configuration = Config(browserProjection, 320.15m), wavelengthDecimalText = good,
        });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        using var edited = await client.PutAsJsonAsync(url + "/draft", new {
            expectedDraftVersion = 2, name = "Renamed", configuration = Config(browserProjection, 320.875m), wavelengthDecimalText = good,
        });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var saved = (await client.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal(exactValue, saved["configuration"]!["wavelengths"]![0]!["wavelengthNm"]!.GetValue<decimal>());
        Assert.Equal(320.875m, saved["configuration"]!["wavelengths"]![1]!["wavelengthNm"]!.GetValue<decimal>());
        Assert.Equal(receipts, await fixture.ReadCreateReceiptAsync(methodId));
        var versions = await fixture.ReadDraftVersionsAsync(methodId);
        Assert.Equal(new long[] { 3 }, versions.Select(version => version.Version));
        Assert.All(versions, version => Assert.Equal(exactValue, JsonNode.Parse(version.Configuration)!["wavelengths"]![0]!["wavelengthNm"]!.GetValue<decimal>()));

        using var oldRetry = await client.PostAsJsonAsync(MethodsUrl, legacy);
        Assert.Equal(HttpStatusCode.Created, oldRetry.StatusCode);
        Assert.True(JsonNode.DeepEquals(original, await oldRetry.Content.ReadFromJsonAsync<JsonObject>()));
        using var asCopy = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Precision as copy", configuration = Config(browserProjection, 320.875m),
            wavelengthDecimalText = good,
            origin = new { operation = "SaveAs", sourceMethodId = methodId, sourceDraftVersion = 3L },
        });
        Assert.Equal(HttpStatusCode.Created, asCopy.StatusCode);
        var copy = (await asCopy.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.NotEqual(methodId, copy["methodId"]!.GetValue<Guid>());
        Assert.Equal(exactValue, copy["configuration"]!["wavelengths"]![0]!["wavelengthNm"]!.GetValue<decimal>());
        Assert.Equal(methodId, copy["origin"]!["sourceMethodId"]!.GetValue<Guid>());
        Assert.True(JsonNode.DeepEquals(saved, await client.GetFromJsonAsync<JsonObject>(url)));
    }

    private static JsonObject ValidParameters() => new()
    {
        ["startWavelengthNm"] = 600,
        ["endWavelengthNm"] = 400,
        ["intervalNm"] = 1.0,
        ["scanSpeedCode"] = 7,
        ["measurementMode"] = "Absorbance",
        ["slitBandwidthNm"] = 2.0,
        ["uvLampEnabled"] = true,
        ["visibleLampEnabled"] = true,
        ["lampSwitchWavelengthNm"] = 340,
    };

    private sealed class MethodApiFixture : IAsyncDisposable
    {
        private readonly string _schema;
        private readonly bool _ownsSchema;
        private readonly string _connectionString;
        private readonly WebApplication _app;

        public IMethodQueries Queries => _app.Services.GetRequiredService<IMethodQueries>();
        public IMethodDrafts Drafts => _app.Services.GetRequiredService<IMethodDrafts>();
        public IMethodArchive Archive => _app.Services.GetRequiredService<IMethodArchive>();
        public IMethodLibrary Library => _app.Services.GetRequiredService<IMethodLibrary>();

        public async Task SetLifecycleAsync(Guid id, string status, int version)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            Assert.Equal(1, await connection.ExecuteAsync($"""
                UPDATE {_schema}.methods SET lifecycle_status = @status, method_version = @version
                WHERE method_id = @id;
                """, new { id, status, version }));
        }

        private MethodApiFixture(string connectionString, bool oneConnection, string? reopenSchema = null, ClaimsPrincipal? trustedUser = null)
        {
            _schema = reopenSchema ?? "methods_test_" + Guid.NewGuid().ToString("N");
            _ownsSchema = reopenSchema is null;
            _connectionString = connectionString;
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _schema, Pooling = oneConnection, ApplicationName = _schema };
            if (oneConnection)
            {
                settings.MaxPoolSize = 1;
                settings.Timeout = 5;
            }
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddMethodsModule();
            builder.Services.AddScientificProcessingModule();
            builder.Services.AddFlowPilotOpenApi();
            builder.Services.AddSingleton<IWorkflowMethodReferenceReader, EmptyWorkflowMethodReferenceReader>();
            builder.Services.AddSingleton<IMethodInstrumentCatalog, FlowPilot.Server.Integration.MethodInstrumentCatalogAdapter>();
            builder.Services.AddMethodsPersistence(new MethodsPersistenceOptions
            {
                ConnectionString = settings.ConnectionString,
            });
            _app = builder.Build();
            // Synthetic identity at the test boundary; production continues to use its principal.
            _app.Use(async (context, next) =>
            {
                if (trustedUser is not null)
                    context.User = trustedUser;
                else if (context.Request.Headers.TryGetValue("X-Test-Publisher", out var publisher))
                    context.User = CreateTestPrincipal(publisher.ToString());
                await next(context);
            });
            _app.MapMethodApi();
        }

        private static ClaimsPrincipal CreateTestPrincipal(string scenario)
        {
            var anonymous = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "untrusted-id")]);
            var later = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "other-authenticated-id")], "TestPublisher");
            return scenario switch
            {
                "anonymous-claims" => new ClaimsPrincipal(anonymous),
                "mixed" => new ClaimsPrincipal([anonymous, new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, "verified-primary-id")], "TestPublisher"), later]),
                "display-only" => new ClaimsPrincipal([anonymous, new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, " "), new Claim(ClaimTypes.Name, "verified-primary-name")],
                    "TestPublisher"), later]),
                "blank" => new ClaimsPrincipal([anonymous, new ClaimsIdentity(
                    [new Claim(ClaimTypes.Name, " ")], "TestPublisher"), later]),
                "tenant-a" => ReceiptPrincipal("issuer-a", "shared-subject", "First display"),
                "tenant-a-renamed" => ReceiptPrincipal("issuer-a", "shared-subject", "Renamed display"),
                "tenant-a-matching-alias" => ReceiptPrincipal("issuer-a", "shared-subject", "verified-primary-name"),
                "tenant-b" => ReceiptPrincipal("issuer-b", "shared-subject", "First display"),
                "tenant-a-other" => ReceiptPrincipal("issuer-a", "other-subject", "First display"),
                _ => new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, scenario)], "TestPublisher")),
            };
        }

        private static ClaimsPrincipal ReceiptPrincipal(string issuer, string subject, string display) =>
            new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, subject, ClaimValueTypes.String, issuer),
                new Claim(ClaimTypes.Name, display)], "TestPublisher"));

        public Task BlockNewDraftVersionsAsync(bool blocked) => ExecuteAsync($"""
            ALTER TABLE {_schema}.method_drafts
                {(blocked ? "ADD CONSTRAINT test_refuse_new_draft CHECK (false) NOT VALID" : "DROP CONSTRAINT test_refuse_new_draft")};
            """);

        public async Task MarkHistoricalDisplayReceiptsAsync(Guid requestId, string display)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            var rows = await connection.ExecuteAsync($"""
                UPDATE {_schema}.method_create_receipts
                    SET create_request = jsonb_set(create_request, ARRAY['actor'], to_jsonb(CAST(@Display AS text)))
                    WHERE create_request_id = @RequestId AND create_issuer IS NULL;
                UPDATE {_schema}.method_publish_receipts
                    SET actor_key = 'principal:' || @Display
                    WHERE request_id = @RequestId AND actor_key = 'anonymous';
                """, new { RequestId = requestId, Display = display });
            Assert.Equal(2, rows);
        }

        public async Task SetReceiptInsertFailureAsync(bool fail)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.ExecuteAsync($"""
                ALTER TABLE {_schema}.method_publish_receipts
                    {(fail ? "ADD CONSTRAINT test_refuse_receipt CHECK (false) NOT VALID" : "DROP CONSTRAINT test_refuse_receipt")};
                """);
        }

        public Task StopAsync() => _app.StopAsync();

        public async Task<MethodApiFixture> ReopenAsync(ClaimsPrincipal? trustedUser = null)
        {
            var reopened = new MethodApiFixture(_connectionString, oneConnection: false, reopenSchema: _schema, trustedUser: trustedUser);
            await reopened._app.StartAsync();
            return reopened;
        }

        public async Task BlockFolderDeletionAsync(Guid folderId)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.ExecuteAsync($"""
                CREATE TABLE {_schema}.test_retains_folder (folder_id uuid REFERENCES {_schema}.method_folders(folder_id));
                INSERT INTO {_schema}.test_retains_folder VALUES (@FolderId);
                """, new { FolderId = folderId });
        }

        public async Task<HttpResponseMessage[]> RaceWritesAsync(
            string lockSql, Func<CancellationToken, Task<HttpResponseMessage>> first, Func<CancellationToken, Task<HttpResponseMessage>> second)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var ct = timeout.Token;
            await using var blocker = new NpgsqlConnection(_connectionString);
            await blocker.OpenAsync(ct);
            await using var tx = await blocker.BeginTransactionAsync(ct);
            await blocker.ExecuteAsync(new CommandDefinition(lockSql.Replace("methods.", _schema + ".", StringComparison.Ordinal),
                transaction: tx, cancellationToken: ct));

            var one = first(ct);
            var two = second(ct);
            await using var observer = new NpgsqlConnection(_connectionString);
            await observer.OpenAsync(ct);
            while (await observer.QuerySingleAsync<int>(new CommandDefinition("""
                SELECT count(*)::int FROM pg_stat_activity
                WHERE datname = current_database() AND application_name = @App AND wait_event_type = 'Lock';
                """, new { App = _schema }, cancellationToken: ct)) < 2)
            {
                if (one.IsCompleted || two.IsCompleted)
                    throw new InvalidOperationException("A request ended before both PostgreSQL writes waited on the lock.");
                await Task.Delay(20, ct);
            }
            await tx.CommitAsync(ct);
            return await Task.WhenAll(one, two);
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public async Task<(int Revisions, int Receipts)> CountPublicationRowsAsync(Guid methodId)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            return await connection.QuerySingleAsync<(int, int)>($"""
                SELECT (SELECT count(*)::int FROM {_schema}.method_revisions WHERE method_id = @MethodId),
                       (SELECT count(*)::int FROM {_schema}.method_publish_receipts WHERE method_id = @MethodId);
                """, new { MethodId = methodId });
        }

        public async Task<string> ReadCreateReceiptAsync(Guid methodId)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            return await connection.QuerySingleAsync<string>($"""
                SELECT create_request::text || create_response::text
                FROM {_schema}.method_create_receipts WHERE (create_response->>'methodId')::uuid = @MethodId;
                """, new { MethodId = methodId });
        }

        public async Task<IReadOnlyList<(long Version, string Configuration)>> ReadDraftVersionsAsync(Guid methodId)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            return (await connection.QueryAsync<(long, string)>($"""
                SELECT draft_version, configuration::text
                FROM {_schema}.method_drafts
                WHERE method_id = @MethodId ORDER BY draft_version;
                """, new { MethodId = methodId })).ToArray();
        }

        public static async Task<MethodApiFixture> StartAsync(
            string connectionString, bool oneConnection = false, Func<NpgsqlConnection, Task>? seedCurrentDraft = null,
            ClaimsPrincipal? trustedUser = null)
        {
            var fixture = new MethodApiFixture(connectionString, oneConnection, trustedUser: trustedUser);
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
                    if (seedCurrentDraft is not null)
                    {
                        var legacySettings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = fixture._schema, Pooling = false };
                        await using var legacyConnection = new NpgsqlConnection(legacySettings.ConnectionString);
                        await legacyConnection.OpenAsync();
                        await seedCurrentDraft(legacyConnection);
                    }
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
            if (_ownsSchema)
                await ExecuteAsync($"DROP SCHEMA IF EXISTS {_schema} CASCADE;");
        }

        private async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync();
            await connection.ExecuteAsync(sql);
        }
    }
}
