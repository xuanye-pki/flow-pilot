using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using FlowPilot.Modules.Methods;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
public sealed class MethodApiTests
{
    private const string MethodsUrl = "/api/methods";
    private const string RevisionsUrl = "/api/methods/revisions";
    private const string CapabilitiesUrl = "/api/methods/capabilities/lambda35-peak";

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
        Assert.Equal(HttpStatusCode.BadRequest, publish.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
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
        Assert.Equal("ScanProfileNotModeled", (await unsupportedScan.Content.ReadFromJsonAsync<JsonObject>())!["issues"]![0]!["code"]!.GetValue<string>());
        using var publish = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, publish.StatusCode);
        Assert.Equal("MethodExecutionUnavailable", (await publish.Content.ReadFromJsonAsync<JsonObject>())!["issues"]![0]!["code"]!.GetValue<string>());
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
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
        Assert.Equal("M-001", method1Code);
        Assert.Equal(1L, method1["draftVersion"]!.GetValue<long>());
        Assert.Equal("Scan", method1["methodType"]!.GetValue<string>());
        Assert.True(method1["hasUnpublishedChanges"]!.GetValue<bool>());

        using var create2Resp = await clientA.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "快速紫外筛选", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, create2Resp.StatusCode);
        var method2 = (await create2Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("M-002", method2["methodCode"]!.GetValue<string>());

        var byName = (await clientA.GetFromJsonAsync<JsonArray>($"{MethodsUrl}?query={Uri.EscapeDataString("紫外")}"))!;
        var matchedByName = Assert.Single(byName)!;
        Assert.Equal("M-002", matchedByName["methodCode"]!.GetValue<string>());

        using var invalidType = await clientA.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Rejected", configuration = new { methodType = "Unknown", schemaVersion = 1, instrumentModel = "Lambda 35 Peak" } });
        Assert.Equal(HttpStatusCode.BadRequest, invalidType.StatusCode);

        var byCode = (await clientA.GetFromJsonAsync<JsonArray>($"{MethodsUrl}?query=m-001"))!;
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
            beforeDraftHistory: connection => connection.ExecuteAsync("""
                INSERT INTO wavelength_scan_methods (
                    method_id, method_code, acquisition_type, method_type, name, draft_version, draft_configuration,
                    create_request_id, create_request, create_response, created_at_utc, updated_at_utc
                )
                VALUES (
                    @MethodId, 'M-001', 'MpWavelengthScan', 'Scan', 'Current v4 draft', 4, CAST(@Configuration AS jsonb),
                    @RequestId, CAST(@Request AS jsonb), CAST(@Receipt AS jsonb), @Created, @Updated
                );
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
        Assert.True(JsonNode.DeepEquals(first["configuration"], JsonNode.Parse(initialSnapshot.Configuration)));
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
            snapshot => Assert.Equal(initialSnapshot, snapshot),
            snapshot =>
            {
                Assert.Equal(2, snapshot.Version);
                Assert.True(JsonNode.DeepEquals(second["configuration"], JsonNode.Parse(snapshot.Configuration)));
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
    [InlineData("mixed", "verified-primary-id")]
    [InlineData("display-only", "verified-primary-name")]
    [InlineData("blank", null)]
    [InlineData("anonymous-claims", null)]
    public async Task PublishTakesProvenanceOnlyFromTheFirstAuthenticatedIdentity(string scenario, string? expected)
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
            () => client.PostAsJsonAsync(methodUrl + "/revisions", command));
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

        // Idempotent publish retry for same draftVersion 1 returns V1.
        using var pub1Retry = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub1Retry.StatusCode);
        var v1Retry = (await pub1Retry.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(v1Id, v1Retry["revisionId"]!.GetValue<Guid>());

        // Save an invalid draft at draftVersion 2 (both lamps off) -> Publish fails with 400.
        Assert.Equal((1, 2), await fixture.CountPublicationRowsAsync(methodId));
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
        Assert.Equal((1, 2), await fixture.CountPublicationRowsAsync(methodId));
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
        Assert.Equal((2, 3), await fixture.CountPublicationRowsAsync(methodId));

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
        Assert.Equal((2, 3), await fixture.CountPublicationRowsAsync(methodId));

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
        Assert.Equal("M-001", saveCurrentDraft["methodCode"]!.GetValue<string>());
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
        Assert.Equal("M-002", newDraft["methodCode"]!.GetValue<string>());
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
        using var cyclic = await client.PutAsJsonAsync($"{foldersUrl}/{main}/parent", new { parentFolderId = grandchild });
        Assert.Equal(HttpStatusCode.Conflict, cyclic.StatusCode);
        using var rename = await client.PutAsJsonAsync($"{foldersUrl}/{child}", new { name = "QC Incoming" });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        using var moveFolder = await client.PutAsJsonAsync($"{foldersUrl}/{child}/parent", new { parentFolderId = other });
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
        using var move = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/folder", new { folderId = (Guid?)null });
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
            client.PutAsJsonAsync($"{foldersUrl}/{left}/parent", new { parentFolderId = right }),
            reverseClient.PutAsJsonAsync($"{foldersUrl}/{right}/parent", new { parentFolderId = left }));
        using var first = replies[0];
        using var second = replies[1];
        Assert.Contains(replies, reply => reply.StatusCode == HttpStatusCode.OK);
        Assert.Contains(replies, reply => reply.StatusCode == HttpStatusCode.Conflict);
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
        private readonly string _schema = "methods_test_" + Guid.NewGuid().ToString("N");
        private readonly string _connectionString;
        private readonly WebApplication _app;

        private MethodApiFixture(string connectionString, bool oneConnection)
        {
            _connectionString = connectionString;
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _schema, Pooling = oneConnection };
            if (oneConnection)
            {
                settings.MaxPoolSize = 1;
                settings.Timeout = 5;
            }
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddMethodsModule();
            builder.Services.AddFlowPilotOpenApi();
            builder.Services.AddMethodsPersistence(settings.ConnectionString);
            _app = builder.Build();
            // Synthetic identity at the test boundary; production continues to use its principal.
            _app.Use(async (context, next) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Publisher", out var publisher))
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
                _ => new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, scenario)], "TestPublisher")),
            };
        }

        public async Task SetReceiptInsertFailureAsync(bool fail)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.ExecuteAsync($"""
                ALTER TABLE {_schema}.wavelength_scan_method_publish_receipts
                    {(fail ? "ADD CONSTRAINT test_refuse_receipt CHECK (false) NOT VALID" : "DROP CONSTRAINT test_refuse_receipt")};
                """);
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public async Task<(int Revisions, int Receipts)> CountPublicationRowsAsync(Guid methodId)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            return await connection.QuerySingleAsync<(int, int)>($"""
                SELECT (SELECT count(*)::int FROM {_schema}.wavelength_scan_method_revisions WHERE method_id = @MethodId),
                       (SELECT count(*)::int FROM {_schema}.wavelength_scan_method_publish_receipts WHERE method_id = @MethodId);
                """, new { MethodId = methodId });
        }

        public async Task<IReadOnlyList<(long Version, string Configuration)>> ReadDraftVersionsAsync(Guid methodId)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            return (await connection.QueryAsync<(long, string)>($"""
                SELECT draft_version, draft_configuration::text
                FROM {_schema}.wavelength_scan_method_draft_versions
                WHERE method_id = @MethodId ORDER BY draft_version;
                """, new { MethodId = methodId })).ToArray();
        }

        public static async Task<MethodApiFixture> StartAsync(
            string connectionString, bool oneConnection = false, Func<NpgsqlConnection, Task>? beforeDraftHistory = null)
        {
            var fixture = new MethodApiFixture(connectionString, oneConnection);
            try
            {
                var assembly = typeof(MethodEndpoints).Assembly;
                foreach (var file in new[] { "0013_wavelength_scan_methods.sql", "0015_wavelength_scan_method_type.sql", "0022_method_library.sql", "0023_versioned_method_configuration.sql", "0024_method_draft_versions.sql", "0025_method_publication_receipts.sql" })
                {
                    if (file == "0024_method_draft_versions.sql" && beforeDraftHistory is not null)
                    {
                        var legacySettings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = fixture._schema, Pooling = false };
                        await using var legacyConnection = new NpgsqlConnection(legacySettings.ConnectionString);
                        await legacyConnection.OpenAsync();
                        await beforeDraftHistory(legacyConnection);
                    }

                    var migration = Assert.Single(assembly.GetManifestResourceNames(),
                        name => name.EndsWith($".Persistence.Migrations.{file}", StringComparison.Ordinal));
                    using var stream = assembly.GetManifestResourceStream(migration)!;
                    using var reader = new StreamReader(stream);
                    var sql = (await reader.ReadToEndAsync())
                        .Replace("EXISTS methods;", $"EXISTS {fixture._schema};", StringComparison.Ordinal)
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
}
