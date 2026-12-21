using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    private const string SipperPath = "configuration.accessories.sipper.";
    private const string StirrerPath = "configuration.accessories.stirrer.";
    private const string SipperRowPath = "configuration.sampleTemplate.rows[0].sipper.";
    private static JsonObject SipperSetup() => new()
    {
        ["enabled"] = true, ["flush"] = true, ["promptBeforeFlushing"] = false,
        ["pumpSpeedRpm"] = 0.01m, ["fillSeconds"] = 0m, ["purgeSeconds"] = 9999m, ["delaySeconds"] = 2m,
    };

    private static JsonObject FluidicsProgram(string model, JsonObject sipper, JsonObject stirrer, JsonObject row) => new()
    {
        ["methodType"] = "WavelengthProgram", ["schemaVersion"] = 1, ["instrumentModel"] = model,
        ["wavelengths"] = new JsonArray(new JsonObject { ["id"] = Guid.NewGuid(), ["wavelengthNm"] = 270 }),
        ["accessories"] = new JsonObject { ["sipper"] = sipper, ["stirrer"] = stirrer },
        ["sampleTemplate"] = new JsonObject { ["rows"] = new JsonArray(row), ["columns"] = new JsonArray() },
    };

    private static JsonObject FluidicsRow(JsonObject sipper) => new()
    {
        ["id"] = Guid.NewGuid(), ["sampleId"] = "Sample fluidics", ["type"] = "Sample",
        ["values"] = new JsonObject(), ["sipper"] = sipper,
    };

    private static async Task<string[]> FluidicInvalidFields(HttpClient client, JsonObject configuration)
    {
        using var response = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "fluidics", configuration });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray()
            .Select(i => i!["field"]!.GetValue<string>()).ToArray();
    }

    [Fact]
    public async Task FluidicCapabilitiesIndependentlyGatePumpAndStirrerWithoutInventingPairConflicts()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        foreach (var (model, hasSipper, hasSpeed, hasStirrer) in new[]
        {
            ("Lambda 365+", true, true, true), ("Lambda 365", true, true, false),
            ("Lambda 45", true, false, false), ("Lambda 35 Peak", false, false, false),
        })
        {
            var response = await client.GetFromJsonAsync<JsonObject>(MethodsUrl + (hasSipper
                ? "/capabilities/reference-scan?instrumentModel=" + Uri.EscapeDataString(model) : "/capabilities/lambda35-peak"));
            var cap = response!["referenceFluidics"]!;
            Assert.Equal(hasSipper, cap["sipperAvailable"]!.GetValue<bool>());
            var pump = cap["sipperPumpSpeed"];
            Assert.Equal(hasSpeed, pump is not null);
            if (hasSpeed)
            {
                Assert.Equal(0.01m, pump!["minRpm"]!.GetValue<decimal>());
                Assert.Equal(100m, pump["maxRpm"]!.GetValue<decimal>());
            }
            Assert.Equal(hasStirrer ? ["Stop", "Low", "Medium", "High"] : Array.Empty<string>(),
                cap["stirrerSpeeds"]!.AsArray().Select(value => value!.GetValue<string>()));
        }

        var sipper = SipperSetup();
        var stirrer = new JsonObject { ["enabled"] = true, ["speed"] = "High" };
        var sample = new JsonObject { ["fillSecondsOverride"] = "0", ["delaySecondsOverride"] = "1.2300000000000000000" };
        var row = FluidicsRow(sample);
        var profile = FluidicsProgram("Lambda 365+", sipper, stirrer, row);
        var accessories = profile["accessories"]!.AsObject();
        var sampler = SamplerSettings();
        accessories["legacyAutoSampler"] = sampler;
        row["autoSampler"] = new JsonObject { ["position"] = 2 };
        Assert.Empty(await FluidicInvalidFields(client, profile));

        var holder = new JsonObject { ["enabled"] = true, ["slotCount"] = 1, ["enabledSlots"] = new JsonArray(1), ["autozeroEveryCell"] = true };
        accessories["linearCellChanger"] = holder;
        accessories["peltier"] = new JsonObject
        {
            ["enabled"] = true, ["kind"] = "PTCK", ["targetTemperatureC"] = 25m,
            ["ptck"] = new JsonObject { ["errorRangeC"] = .5m, ["monitor"] = "Block" },
        };
        row["cell"] = 1;
        var conflict = await FluidicInvalidFields(client, profile);
        Assert.Contains("configuration.accessories.linearCellChanger.enabled", conflict);
        Assert.Contains("configuration.accessories.legacyAutoSampler.enabled", conflict);
        sampler["enabled"] = false;
        Assert.Empty(await FluidicInvalidFields(client, profile)); // Sipper+Stirrer may coexist with linked PTCK/holder.
        accessories.Remove("peltier");
        holder["enabled"] = false;

        sipper["pumpSpeedRpm"] = 200m;
        stirrer["speed"] = "Turbo";
        Assert.Contains(SipperPath + "pumpSpeedRpm", await FluidicInvalidFields(client, profile));
        Assert.Contains(StirrerPath + "speed", await FluidicInvalidFields(client, profile));
        profile["instrumentModel"] = "Lambda 45";
        Assert.Equal([StirrerPath + "enabled"], await FluidicInvalidFields(client, profile)); // Hidden RPM is retained, not an active requirement.
        stirrer["enabled"] = false;
        Assert.Empty(await FluidicInvalidFields(client, profile));
        profile["instrumentModel"] = "Lambda 365";
        Assert.Equal([SipperPath + "pumpSpeedRpm"], await FluidicInvalidFields(client, profile));
        profile["instrumentModel"] = "Lambda 35 Peak";
        Assert.Equal([SipperPath + "enabled"], await FluidicInvalidFields(client, profile));

        profile["instrumentModel"] = "Lambda 365+";
        sipper["pumpSpeedRpm"] = 100m;
        sipper["fillSeconds"] = 9999.01m;
        sipper["delaySeconds"] = -.01m;
        sample["purgeSecondsOverride"] = "9999.00000000000000000000000000001";
        var fields = await FluidicInvalidFields(client, profile);
        Assert.Contains(SipperPath + "fillSeconds", fields);
        Assert.Contains(SipperPath + "delaySeconds", fields);
        Assert.Contains(SipperRowPath + "purgeSecondsOverride", fields);
        sample["purgeSecondsOverride"] = "-1e-45";
        Assert.Contains(SipperRowPath + "purgeSecondsOverride", await FluidicInvalidFields(client, profile));
        sample["purgeSecondsOverride"] = "9.999000000000000000000000000000e3";
        sipper["fillSeconds"] = 0m;
        sipper["delaySeconds"] = 2m;
        sipper["promptBeforeFlushing"] = null;
        Assert.Equal([SipperPath + "promptBeforeFlushing"], await FluidicInvalidFields(client, profile));
        sipper["flush"] = false;
        Assert.Empty(await FluidicInvalidFields(client, profile));
    }

    [Fact]
    public async Task SipperAndStirrerStayOfflineAndPreserveDormantRawSettingsAcrossRestart()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var sipper = SipperSetup();
        var stirrer = new JsonObject { ["enabled"] = true, ["speed"] = "Low" };
        var sample = new JsonObject
        {
            ["fillSecondsOverride"] = "0", ["delaySecondsOverride"] = "1.2300000000000000000",
        };
        var row = FluidicsRow(sample);
        var profile = FluidicsProgram("Lambda 365+", sipper, stirrer, row);
        const string name = "Sipper and stirrer offline";
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name, configuration = profile });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(body["acquisitionType"]);
        var url = MethodsUrl + "/" + body["methodId"]!.GetValue<Guid>();
        using var denied = await client.PostAsJsonAsync(url + "/revisions", new { requestId = Guid.NewGuid(), expectedDraftVersion = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        Assert.Contains("MethodFluidicsExecutionUnavailable", await denied.Content.ReadAsStringAsync());

        sipper["enabled"] = false;
        sipper["pumpSpeedRpm"] = 200m;
        stirrer["enabled"] = false;
        stirrer["speed"] = "dormant label";
        sample["purgeSecondsOverride"] = "unfinished";
        Assert.Empty(await FluidicInvalidFields(client, profile));
        sample["purgeSecondsOverride"] = "invalid\0";
        Assert.Contains(SipperRowPath + "purgeSecondsOverride", await FluidicInvalidFields(client, profile));
        sample["purgeSecondsOverride"] = "unfinished";
        using var saved = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name, configuration = profile });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        await using var restarted = await fixture.ReopenAsync();
        using var fresh = restarted.CreateClient();
        var reopened = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal(2, (int?)reopened["draftVersion"]);
        var config = reopened["configuration"]!;
        Assert.Equal(200m, (decimal?)config["accessories"]?["sipper"]?["pumpSpeedRpm"]);
        Assert.Equal("dormant label", (string?)config["accessories"]?["stirrer"]?["speed"]);
        Assert.Equal((Guid?)row["id"], (Guid?)config["sampleTemplate"]?["rows"]?[0]?["id"]);
        Assert.True(JsonNode.DeepEquals(sample, config["sampleTemplate"]?["rows"]?[0]?["sipper"]));

        sipper["enabled"] = true;
        sipper["pumpSpeedRpm"] = 0.01m;
        using var rejected = await fresh.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 2, name, configuration = profile });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains(SipperRowPath + "purgeSecondsOverride", await rejected.Content.ReadAsStringAsync());
        Assert.Equal(2, (int?)(await fresh.GetFromJsonAsync<JsonObject>(url))!["draftVersion"]);
    }

    [FolderDeleteAcceptanceFact]
    public async Task DisabledWavelengthProgramSipperPreservesExactValuesAndCloneOriginAcrossRestart()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        const string firstPump = "25.0000000000000000000000001";
        var settings = new JsonObject { ["enabled"] = true, ["flush"] = false,
            ["fillSeconds"] = 2m, ["purgeSeconds"] = 3m, ["delaySeconds"] = 4m, ["pumpSpeedRpm"] = 25m };
        var configuration = FluidicsProgram("Lambda 365+", settings, new JsonObject { ["enabled"] = false },
            FluidicsRow(new JsonObject { ["fillSecondsOverride"] = "1.23000" }));
        var first = new JsonObject { ["fillSeconds"] = "2.000000000000000000000000001",
            ["purgeSeconds"] = "3.000000000000000000000000001", ["delaySeconds"] = "4.000000000000000000000000001", ["pumpSpeedRpm"] = firstPump };
        var requestId = Guid.NewGuid();
        object Create(JsonObject text) => new { requestId, name = "Exact Sipper", configuration, sipperDecimalText = text };
        using var created = await client.PostAsJsonAsync(MethodsUrl, Create(first));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var v1 = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = v1["methodId"]!.GetValue<Guid>();
        var url = MethodsUrl + "/" + id;
        Assert.True(JsonNode.DeepEquals(first, v1["sipperDecimalText"]));
        Task<HttpResponseMessage> Save(int version, JsonObject text) =>
            client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = version,
                name = "Only rename, then edit pump", configuration, sipperDecimalText = text });
        settings["enabled"] = false;
        using var disabled = await Save(1, first);
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        var v2 = (await disabled.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(first, v2["sipperDecimalText"]));
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a");
        var reopened = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        Assert.False((bool)reopened["configuration"]!["accessories"]!["sipper"]!["enabled"]!);
        Assert.True(JsonNode.DeepEquals(first, reopened["sipperDecimalText"]));
        using var clone = await fresh.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Dormant Sipper copy", configuration,
            sipperDecimalText = first, origin = new { operation = "Clone", sourceMethodId = id, sourceDraftVersion = 2 },
            newFolder = new { name = "Copied Sipper" } });
        Assert.True(clone.StatusCode == HttpStatusCode.Created, await clone.Content.ReadAsStringAsync());
        var copy = (await clone.Content.ReadFromJsonAsync<JsonObject>())!;
        var copyId = copy["methodId"]!.GetValue<Guid>();
        Assert.NotEqual(id, copyId);
        Assert.True(JsonNode.DeepEquals(first, copy["sipperDecimalText"]));
        Assert.False(copy["configuration"]!["accessories"]!["sipper"]!["enabled"]!.GetValue<bool>());
        Assert.True(JsonNode.DeepEquals(v2["configuration"], copy["configuration"]));
        Assert.Equal("Clone", (string?)copy["origin"]!["operation"]);
        Assert.Equal(id, copy["origin"]!["sourceMethodId"]!.GetValue<Guid>());
        Assert.Equal(2L, copy["origin"]!["sourceDraftVersion"]!.GetValue<long>());
        await using var afterCopy = await restarted.ReopenAsync();
        using var reopenedClient = ReceiptClient(afterCopy, "tenant-a");
        Assert.True(JsonNode.DeepEquals(copy, await reopenedClient.GetFromJsonAsync<JsonObject>(MethodsUrl + "/" + copyId)));
        Assert.True(JsonNode.DeepEquals(v2, await reopenedClient.GetFromJsonAsync<JsonObject>(url)));
    }

    [FolderDeleteAcceptanceFact]
    public async Task SipperDecimalTextPreservesRenameExactHistoryStaleAndReceipt()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        const string firstPump = "25.0000000000000000000000001";
        const string secondPump = "25.0000000000000000000000002";
        var settings = new JsonObject { ["enabled"] = true, ["flush"] = false,
            ["fillSeconds"] = 2m, ["purgeSeconds"] = 3m, ["delaySeconds"] = 4m, ["pumpSpeedRpm"] = 25m };
        var configuration = FluidicsProgram("Lambda 365+", settings, new JsonObject { ["enabled"] = false },
            FluidicsRow(new JsonObject { ["fillSecondsOverride"] = "1.23000" }));
        var first = new JsonObject { ["fillSeconds"] = "2.000000000000000000000000001",
            ["purgeSeconds"] = "3.000000000000000000000000001", ["delaySeconds"] = "4.000000000000000000000000001", ["pumpSpeedRpm"] = firstPump };
        var second = first.DeepClone().AsObject();
        second["pumpSpeedRpm"] = secondPump;
        var requestId = Guid.NewGuid();
        object Create(JsonObject text) => new { requestId, name = "Exact Sipper", configuration, sipperDecimalText = text };
        using var created = await client.PostAsJsonAsync(MethodsUrl, Create(first));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var v1 = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = v1["methodId"]!.GetValue<Guid>();
        var url = MethodsUrl + "/" + id;
        Assert.True(JsonNode.DeepEquals(first, v1["sipperDecimalText"]));
        Task<HttpResponseMessage> Save(int version, JsonObject text) =>
            client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = version,
                name = "Only rename, then edit pump", configuration, sipperDecimalText = text });
        using var rename = await Save(1, first);
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var v2 = (await rename.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(v1["configuration"], v2["configuration"]));
        using var changed = await Save(2, second);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var v3 = (await changed.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(second, v3["sipperDecimalText"]));
        using var stale = await Save(2, first);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.True(JsonNode.DeepEquals(second, (await stale.Content.ReadFromJsonAsync<JsonObject>())!["currentDraft"]!["sipperDecimalText"]));
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a-renamed");
        Assert.True(JsonNode.DeepEquals(v3, await fresh.GetFromJsonAsync<JsonObject>(url)));
        Assert.True(JsonNode.DeepEquals(v1, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}")));
        using var replay = await fresh.PostAsJsonAsync(MethodsUrl, Create(first));
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(v1, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", fresh.PostAsJsonAsync(MethodsUrl, Create(second)));
        Assert.DoesNotContain("sipperDecimalText", await restarted.ReadCreateReceiptAsync(id));
        var versions = await restarted.ReadDraftVersionsAsync(id);
        Assert.Equal(new long[] { 1, 2, 3 }, versions.Select(row => row.Version));
        Assert.Equal(new[] { 25.0000000000000000000000001m, 25.0000000000000000000000001m, 25.0000000000000000000000002m },
            versions.Select(row => JsonNode.Parse(row.Configuration)!["accessories"]!["sipper"]!["pumpSpeedRpm"]!.GetValue<decimal>()));
    }

    [FolderDeleteAcceptanceFact]
    public async Task ScanningQuantSipperCloneKeepsBothExactCompanionsAndOriginAfterRestart()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        var caps = await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/reference-scan?instrumentModel=Lambda%20365%2B");
        Assert.True(caps!["referenceFluidics"]!["sipperAvailable"]!.GetValue<bool>());
        var configuration = new
        {
            methodType = "ScanningQuant", schemaVersion = 1, instrumentModel = "Lambda 365+",
            acquisition = new { startWavelengthNm = 200m, endWavelengthNm = 400m, intervalNm = 1m, speedNmPerMin = 480m },
            analyticalWavelengthNm = 255.25m,
            quant = new { componentName = "dsDNA", concentrationUnit = "ng/µL", ordinateMode = "PeakHeight",
                signalStartNm = "255.25", signalEndNm = "265", baselineMode = "TwoPoint", basePoint1Nm = "230", basePoint2Nm = "320" },
            accessories = new { sipper = new { enabled = true, flush = false, fillSeconds = 2m, purgeSeconds = 3m, delaySeconds = 4m, pumpSpeedRpm = 25m } },
        };
        var scanningQuantDecimalText = new { startWavelengthNm = "200", endWavelengthNm = "400", intervalNm = "1",
            speedNmPerMin = "480", analyticalWavelengthNm = "255.25" };
        var sipperDecimalText = new { fillSeconds = "2.000000000000000000000000001", purgeSeconds = "3.000000000000000000000000001",
            delaySeconds = "4.000000000000000000000000001", pumpSpeedRpm = "25.0000000000000000000000001" };
        using var sourceResponse = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Precise Quant Sipper source", configuration, scanningQuantDecimalText, sipperDecimalText,
        });
        Assert.True(sourceResponse.StatusCode == HttpStatusCode.Created, await sourceResponse.Content.ReadAsStringAsync());
        var source = (await sourceResponse.Content.ReadFromJsonAsync<JsonObject>())!;
        var sourceId = source["methodId"]!.GetValue<Guid>();
        var command = new
        {
            requestId = Guid.NewGuid(), name = "Precise Quant Sipper clone", configuration, scanningQuantDecimalText, sipperDecimalText,
            origin = new { operation = "Clone", sourceMethodId = sourceId, sourceDraftVersion = 1 },
            newFolder = new { name = "Quant Sipper destination" },
        };
        using var invalid = await client.PostAsJsonAsync(MethodsUrl, command with
        {
            requestId = Guid.NewGuid(), sipperDecimalText = sipperDecimalText with { pumpSpeedRpm = "26" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("InvalidSipperDecimalText", await invalid.Content.ReadAsStringAsync());
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);

        using var created = await client.PostAsJsonAsync(MethodsUrl, command);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var clone = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var cloneId = clone["methodId"]!.GetValue<Guid>();
        Assert.NotEqual(sourceId, cloneId);
        Assert.Equal(1L, clone["draftVersion"]!.GetValue<long>());
        Assert.Equal("Clone", (string?)clone["origin"]!["operation"]);
        Assert.Equal(sourceId, clone["origin"]!["sourceMethodId"]!.GetValue<Guid>());
        Assert.Equal(1L, clone["origin"]!["sourceDraftVersion"]!.GetValue<long>());
        Assert.Empty(clone["revisions"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(source["configuration"], clone["configuration"]));
        Assert.True(JsonNode.DeepEquals(source["scanningQuantDecimalText"], clone["scanningQuantDecimalText"]));
        Assert.True(JsonNode.DeepEquals(source["sipperDecimalText"], clone["sipperDecimalText"]));
        Assert.Equal(25.0000000000000000000000001m, clone["configuration"]!["accessories"]!["sipper"]!["pumpSpeedRpm"]!.GetValue<decimal>());

        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a-renamed");
        Assert.True(JsonNode.DeepEquals(source, await fresh.GetFromJsonAsync<JsonObject>(MethodsUrl + "/" + sourceId)));
        Assert.True(JsonNode.DeepEquals(clone, await fresh.GetFromJsonAsync<JsonObject>(MethodsUrl + "/" + cloneId)));
        using var replay = await fresh.PostAsJsonAsync(MethodsUrl, command);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(clone, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Equal(2, (await fresh.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);
        Assert.Single((await fresh.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
    }

    [FolderDeleteAcceptanceFact]
    public async Task SipperDecimalTextChecksBoundsShapeAndExposesHiddenOldNumericValues()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var sipper = SipperSetup();
        var configuration = FluidicsProgram("Lambda 365+", sipper, new JsonObject { ["enabled"] = false }, FluidicsRow(new JsonObject()));
        var exact = new JsonObject { ["fillSeconds"] = "0", ["purgeSeconds"] = "9999", ["delaySeconds"] = "2", ["pumpSpeedRpm"] = "0.01" };
        async Task<JsonArray> Issues(JsonObject companion)
        {
            using var response = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Validate Sipper", configuration, sipperDecimalText = companion });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray();
        }
        Assert.Empty(await Issues(exact));
        foreach (var (field, raw) in new (string Field, string? Text)[] {
            ("fillSeconds", null), ("purgeSeconds", "09999"), ("delaySeconds", "2.0"),
            ("pumpSpeedRpm", "0.02"), ("pumpSpeedRpm", "0.0100000000000000000000000000001"),
        })
        {
            var bad = exact.DeepClone().AsObject();
            bad[field] = raw;
            var issue = Assert.Single(await Issues(bad))!;
            Assert.Equal("InvalidSipperDecimalText", (string?)issue["code"]);
            Assert.Equal(SipperPath + field, (string?)issue["field"]);
        }
        var below = exact.DeepClone().AsObject();
        below["pumpSpeedRpm"] = "0.0099999999999999999999999999";
        Assert.Equal("InvalidFluidicSetting", (string?)Assert.Single(await Issues(below))!["code"]);
        var unknown = exact.DeepClone().AsObject();
        unknown["temperatureC"] = "25";
        using var invalid = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Invalid precision", configuration, sipperDecimalText = unknown });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
        configuration["instrumentModel"] = "Lambda 45";
        sipper["pumpSpeedRpm"] = decimal.MaxValue;
        var hidden = exact.DeepClone().AsObject();
        hidden["pumpSpeedRpm"] = "79228162514264337593543950335";
        Assert.Empty(await Issues(hidden));
        using var legacy = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Legacy hidden numeric", configuration });
        Assert.Equal(HttpStatusCode.Created, legacy.StatusCode);
        Assert.True(JsonNode.DeepEquals(hidden, (await legacy.Content.ReadFromJsonAsync<JsonObject>())!["sipperDecimalText"]));
        sipper.Clear();
        sipper["enabled"] = false;
        using var absent = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Sparse legacy Sipper", configuration });
        Assert.Equal(HttpStatusCode.Created, absent.StatusCode);
        Assert.Null((await absent.Content.ReadFromJsonAsync<JsonObject>())!["sipperDecimalText"]);
        Assert.Equal(SipperPath.TrimEnd('.'), (string?)Assert.Single(await Issues(hidden))!["field"]);
    }
}
