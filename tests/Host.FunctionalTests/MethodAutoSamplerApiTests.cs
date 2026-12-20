using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    private const string SamplerPath = "configuration.accessories.legacyAutoSampler";
    private const string RowSamplerPath = "configuration.sampleTemplate.rows[0].autoSampler";

    private static JsonObject SamplerSettings() => new()
    {
        ["enabled"] = true, ["model"] = "S23", ["trayPositions"] = 96, ["autozeroPosition"] = 1,
        ["probeDepthMm"] = 152m, ["flush"] = false, ["fillSeconds"] = 0m, ["purgeSeconds"] = 9999m,
        ["delaySeconds"] = 2m, ["description"] = "offline fixture",
    };

    private static JsonObject SampleSamplerRow(string name, JsonObject sampler) => new()
    {
        ["id"] = Guid.NewGuid(), ["sampleId"] = name, ["type"] = "Sample",
        ["autoSampler"] = sampler, ["values"] = new JsonObject(),
    };

    private static JsonObject SamplerConfiguration(JsonObject settings, params JsonObject[] rows)
    {
        var configuration = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        configuration["accessories"] = new JsonObject { ["legacyAutoSampler"] = settings };
        configuration["sampleTemplate"] = new JsonObject { ["columns"] = new JsonArray(), ["rows"] = new JsonArray(rows) };
        return configuration;
    }

    private static async Task<string[]> SamplerInvalidFields(HttpClient client, JsonObject configuration)
    {
        using var response = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Sampler draft", configuration });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray().Select(i => i!["field"]!.GetValue<string>()).ToArray();
    }

    [Fact]
    public async Task AutoSamplerReferenceMatrixRejectsUnknownTrayAndReservedPositionsAndCannotPublish()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();

        string[] capabilityUrls = [MethodsUrl + "/capabilities/lambda35-peak", ..
            new[] { "Lambda 365+", "Lambda 365", "Lambda 45" }.Select(model =>
                MethodsUrl + "/capabilities/reference-scan?instrumentModel=" + Uri.EscapeDataString(model))];
        foreach (var url in capabilityUrls)
        {
            var response = (await client.GetFromJsonAsync<JsonObject>(url))!;
            var cap = response["referenceAutoSampler"]!;
            Assert.Equal(152m, (decimal?)cap["maxProbeDepthMm"]);
            Assert.Equal(9999m, (decimal?)cap["maxDurationSeconds"]);
            Assert.Equal(new[] { "S23", "S25" }, cap["models"]!.AsArray().Select(model => (string?)model!["model"]));
            Assert.Equal(new[] { 21, 60, 90, 96 }, cap["models"]![0]!["trayPositions"]!.Deserialize<int[]>());
            Assert.Equal(new[] { 21, 60, 90 }, cap["models"]![1]!["trayPositions"]!.Deserialize<int[]>());
        }

        var settings = SamplerSettings();
        var rowPlacement = new JsonObject { ["position"] = 96, ["returnPosition"] = "95", ["probeDepthMmOverride"] = "0" };
        var configuration = SamplerConfiguration(settings, SampleSamplerRow("Calibrant", rowPlacement));
        Assert.Empty(await SamplerInvalidFields(client, configuration));

        settings["model"] = "S10";
        Assert.Contains(SamplerPath + ".model", await SamplerInvalidFields(client, configuration));
        settings["model"] = "S25";
        Assert.Contains(SamplerPath + ".trayPositions", await SamplerInvalidFields(client, configuration));
        settings["trayPositions"] = 60;
        var oldMapping = await SamplerInvalidFields(client, configuration);
        Assert.Contains(RowSamplerPath + ".position", oldMapping);
        Assert.Contains(RowSamplerPath + ".returnPosition", oldMapping);
        settings["autozeroPosition"] = 61;
        Assert.Contains(SamplerPath + ".autozeroPosition", await SamplerInvalidFields(client, configuration));
        settings["autozeroPosition"] = 1;
        rowPlacement["position"] = 1;
        rowPlacement["returnPosition"] = "1";
        var reserved = await SamplerInvalidFields(client, configuration);
        Assert.Contains(RowSamplerPath + ".position", reserved);
        Assert.Contains(RowSamplerPath + ".returnPosition", reserved);

        rowPlacement["position"] = 60;
        rowPlacement["returnPosition"] = "Original";
        settings["flush"] = true;
        settings["probeDepthMm"] = 152.01m;
        settings["fillSeconds"] = 10000m;
        rowPlacement["probeDepthMmOverride"] = "-0.1";
        var bad = await SamplerInvalidFields(client, configuration);
        Assert.Contains(SamplerPath + ".probeDepthMm", bad);
        Assert.Contains(SamplerPath + ".fillSeconds", bad);
        Assert.Contains(RowSamplerPath + ".probeDepthMmOverride", bad);
        Assert.Contains(RowSamplerPath + ".returnPosition", bad);
        settings["probeDepthMm"] = 152m;
        settings["fillSeconds"] = 0m;
        rowPlacement["probeDepthMmOverride"] = "0";
        rowPlacement["returnPosition"] = "Rinse Port";
        var accessories = configuration["accessories"]!.AsObject();
        accessories["linearCellChanger"] = new JsonObject
        {
            ["enabled"] = true, ["slotCount"] = 8, ["enabledSlots"] = new JsonArray(1, 2), ["autozeroEveryCell"] = true,
        };
        Assert.Contains("configuration.accessories.linearCellChanger.enabled", await SamplerInvalidFields(client, configuration));
        accessories.Remove("linearCellChanger");
        accessories["peltier"] = new JsonObject { ["enabled"] = true, ["kind"] = "PTCK" };
        Assert.Contains(SamplerPath + ".enabled", await SamplerInvalidFields(client, configuration));
        accessories.Remove("peltier");
        Assert.Empty(await SamplerInvalidFields(client, configuration));

        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Offline sampler", configuration });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var method = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(method["acquisitionType"]);
        var methodUrl = MethodsUrl + "/" + method["methodId"]!.GetValue<Guid>();
        using var publish = await client.PostAsJsonAsync(methodUrl + "/revisions", new { requestId = Guid.NewGuid(), expectedDraftVersion = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, publish.StatusCode);
        Assert.Contains("MethodAutoSamplerExecutionUnavailable", await publish.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AutoSamplerDraftKeepsExactMappingAndDormantValuesAfterRestart()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var settings = SamplerSettings();
        var placement = new JsonObject
        {
            ["position"] = 96, ["returnPosition"] = "95", ["probeDepthMmOverride"] = "108.001230000000",
            ["fillSecondsOverride"] = "0", ["purgeSecondsOverride"] = "0.000030", ["delaySecondsOverride"] = "9999",
        };
        var secondPlacement = new JsonObject { ["position"] = 42 };
        var first = SampleSamplerRow("First", placement);
        var second = SampleSamplerRow("Second", secondPlacement);
        var configuration = SamplerConfiguration(settings, first, second);
        const string name = "Validate exact settings";
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name, configuration });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var url = MethodsUrl + "/" + createdBody["methodId"]!.GetValue<Guid>();
        settings["model"] = "S25";
        settings["trayPositions"] = 60;
        using var stale = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name, configuration });
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        Assert.Contains(RowSamplerPath + ".position", await stale.Content.ReadAsStringAsync());
        Assert.Equal(1, (int?)(await client.GetFromJsonAsync<JsonObject>(url))!["draftVersion"]);

        placement["position"] = 4;
        placement["returnPosition"] = "Original";
        foreach (var outside in new[] { "152.00000000000000000000000000001", "-1e-45" })
        {
            placement["probeDepthMmOverride"] = outside;
            Assert.Contains(RowSamplerPath + ".probeDepthMmOverride", await SamplerInvalidFields(client, configuration));
        }
        placement["probeDepthMmOverride"] = "1.520000000000000000000000000000e2";
        Assert.Empty(await SamplerInvalidFields(client, configuration));
        placement["probeDepthMmOverride"] = "108.001230000000";
        using var switched = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name, configuration });
        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        settings["enabled"] = false;
        placement["probeDepthMmOverride"] = "unfinished";
        secondPlacement["returnPosition"] = "invalid\0";
        Assert.Contains("configuration.sampleTemplate.rows[1].autoSampler.returnPosition", await SamplerInvalidFields(client, configuration));
        secondPlacement.Remove("returnPosition");
        Assert.Empty(await SamplerInvalidFields(client, configuration));
        using var disabled = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 2, name, configuration });
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);

        await using var restarted = await fixture.ReopenAsync();
        using var fresh = restarted.CreateClient();
        var reopened = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        var reopenedConfig = reopened["configuration"]!;
        Assert.Equal(3, (int?)reopened["draftVersion"]);
        Assert.True(JsonNode.DeepEquals(settings, reopenedConfig["accessories"]?["legacyAutoSampler"]));
        Assert.True(JsonNode.DeepEquals(placement, reopenedConfig["sampleTemplate"]?["rows"]?[0]?["autoSampler"]));
        Assert.Equal((Guid?)first["id"], (Guid?)reopenedConfig["sampleTemplate"]?["rows"]?[0]?["id"]);
        Assert.True(JsonNode.DeepEquals(secondPlacement, reopenedConfig["sampleTemplate"]?["rows"]?[1]?["autoSampler"]));

        settings["enabled"] = true;
        using var rejected = await fresh.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 3, name, configuration });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains(RowSamplerPath + ".probeDepthMmOverride", await rejected.Content.ReadAsStringAsync());
    }

    [FolderDeleteAcceptanceFact]
    public async Task AutoSamplerDecimalTextPreservesExactDraftHistoryStaleAndReceipt()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        const string firstDepth = "130.0000000000000000000000001";
        const string secondDepth = "130.0000000000000000000000002";
        const string rowOverride = "108.001230000000000000000000000";
        var settings = SamplerSettings();
        settings["probeDepthMm"] = 130m;
        settings["fillSeconds"] = 2m;
        settings["purgeSeconds"] = 3m;
        settings["delaySeconds"] = 4m;
        var sample = SampleSamplerRow("Precision control", new JsonObject {
            ["position"] = 2, ["returnPosition"] = "Original", ["probeDepthMmOverride"] = rowOverride,
        });
        var configuration = SamplerConfiguration(settings, sample);
        var first = new JsonObject { ["probeDepthMm"] = firstDepth, ["fillSeconds"] = "2.000000000000000000000000001",
            ["purgeSeconds"] = "3.000000000000000000000000001", ["delaySeconds"] = "4.000000000000000000000000001" };
        var second = first.DeepClone().AsObject();
        second["probeDepthMm"] = secondDepth;
        var requestId = Guid.NewGuid();
        object Create(JsonObject text) => new { requestId, name = "Exact sampler", configuration, autoSamplerDecimalText = text };
        using var created = await client.PostAsJsonAsync(MethodsUrl, Create(first));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var v1 = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = v1["methodId"]!.GetValue<Guid>();
        var url = MethodsUrl + "/" + id;
        Assert.True(JsonNode.DeepEquals(first, v1["autoSamplerDecimalText"]));
        Task<HttpResponseMessage> Save(int version, JsonObject text) =>
            client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = version,
                name = "Only rename, then edit the depth", configuration, autoSamplerDecimalText = text });
        using var rename = await Save(1, first);
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var v2 = (await rename.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(v1["configuration"], v2["configuration"]));
        using var changed = await Save(2, second);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var v3 = (await changed.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(second, v3["autoSamplerDecimalText"]));
        using var stale = await Save(2, first);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.True(JsonNode.DeepEquals(second, (await stale.Content.ReadFromJsonAsync<JsonObject>())!["currentDraft"]!["autoSamplerDecimalText"]));
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a-renamed");
        Assert.True(JsonNode.DeepEquals(v3, await fresh.GetFromJsonAsync<JsonObject>(url)));
        Assert.True(JsonNode.DeepEquals(v1, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}")));
        using var replay = await fresh.PostAsJsonAsync(MethodsUrl, Create(first));
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(v1, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", fresh.PostAsJsonAsync(MethodsUrl, Create(second)));
        Assert.DoesNotContain("autoSamplerDecimalText", await restarted.ReadCreateReceiptAsync(id));
        var versions = await restarted.ReadDraftVersionsAsync(id);
        Assert.Equal(new long[] { 1, 2, 3 }, versions.Select(row => row.Version));
        var configs = versions.Select(row => JsonNode.Parse(row.Configuration)!).ToArray();
        Assert.Equal(new[] { 130.0000000000000000000000001m, 130.0000000000000000000000001m, 130.0000000000000000000000002m },
            configs.Select(config => config["accessories"]!["legacyAutoSampler"]!["probeDepthMm"]!.GetValue<decimal>()));
        var firstRow = v1["configuration"]!["sampleTemplate"]!["rows"]![0]!;
        Assert.Equal((Guid?)sample["id"], (Guid?)firstRow["id"]);
        Assert.True(JsonNode.DeepEquals(sample["autoSampler"], firstRow["autoSampler"]));
        foreach (var config in configs)
            Assert.True(JsonNode.DeepEquals(firstRow, config["sampleTemplate"]!["rows"]![0]));
    }

    [FolderDeleteAcceptanceFact]
    public async Task WavelengthProgramS23CloneKeepsExactDefaultsAndRowIdentityAfterRestart()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");

        var wavelengthId = Guid.NewGuid();
        const string rowOverride = "108.001230000000000000000000000";
        var row = SampleSamplerRow("Synthetic sample", new JsonObject
        {
            ["position"] = 2, ["returnPosition"] = "Original", ["probeDepthMmOverride"] = rowOverride,
        });
        var settings = SamplerSettings();
        settings["probeDepthMm"] = 130m;
        settings["fillSeconds"] = 2m;
        settings["purgeSeconds"] = 3m;
        settings["delaySeconds"] = 4m;
        var configuration = new JsonObject
        {
            ["methodType"] = "WavelengthProgram", ["schemaVersion"] = 1, ["instrumentModel"] = "Lambda 365+",
            ["wavelengths"] = new JsonArray(new JsonObject { ["id"] = wavelengthId, ["wavelengthNm"] = 270m }),
            ["sampleTemplate"] = new JsonObject { ["columns"] = new JsonArray(), ["rows"] = new JsonArray(row) },
            ["accessories"] = new JsonObject { ["legacyAutoSampler"] = settings },
        };
        var wavelengthDecimalText = new[] { new { id = wavelengthId, text = "270.00000000000000000000000001" } };
        var autoSamplerDecimalText = new
        {
            probeDepthMm = "130.0000000000000000000000001", fillSeconds = "2.000000000000000000000000001",
            purgeSeconds = "3.000000000000000000000000001", delaySeconds = "4.000000000000000000000000001",
        };
        using var createdSource = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Precise S23 source", configuration, wavelengthDecimalText, autoSamplerDecimalText,
        });
        Assert.True(createdSource.StatusCode == HttpStatusCode.Created, await createdSource.Content.ReadAsStringAsync());
        var sourceId = (await createdSource.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        using var renamed = await client.PutAsJsonAsync($"{MethodsUrl}/{sourceId}/draft", new
        {
            expectedDraftVersion = 1, name = "Precise S23 source V2", configuration, wavelengthDecimalText, autoSamplerDecimalText,
        });
        Assert.True(renamed.StatusCode == HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync());
        var source = (await renamed.Content.ReadFromJsonAsync<JsonObject>())!;
        var command = new
        {
            requestId = Guid.NewGuid(), name = "Precise S23 clone", configuration, wavelengthDecimalText, autoSamplerDecimalText,
            origin = new { operation = "Clone", sourceMethodId = sourceId, sourceDraftVersion = 2 },
            newFolder = new { name = "S23 staged destination" },
        };
        await AssertCode(HttpStatusCode.Conflict, "MethodCloneSourceChanged", client.PostAsJsonAsync(MethodsUrl, command with
        {
            requestId = Guid.NewGuid(), origin = command.origin with { sourceDraftVersion = 1 },
        }));
        using var invalid = await client.PostAsJsonAsync(MethodsUrl, command with
        {
            requestId = Guid.NewGuid(), autoSamplerDecimalText = autoSamplerDecimalText with { probeDepthMm = "131" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("InvalidAutoSamplerDecimalText", await invalid.Content.ReadAsStringAsync());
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
        Assert.Equal(2L, clone["origin"]!["sourceDraftVersion"]!.GetValue<long>());
        Assert.Empty(clone["revisions"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(source["configuration"], clone["configuration"]));
        Assert.True(JsonNode.DeepEquals(source["wavelengthDecimalText"], clone["wavelengthDecimalText"]));
        Assert.True(JsonNode.DeepEquals(source["autoSamplerDecimalText"], clone["autoSamplerDecimalText"]));
        var cloneConfiguration = clone["configuration"]!;
        Assert.Equal(130.0000000000000000000000001m,
            cloneConfiguration["accessories"]!["legacyAutoSampler"]!["probeDepthMm"]!.GetValue<decimal>());
        var clonedRow = cloneConfiguration["sampleTemplate"]!["rows"]![0]!;
        Assert.Equal((Guid?)row["id"], (Guid?)clonedRow["id"]);
        Assert.Equal(rowOverride, (string?)clonedRow["autoSampler"]!["probeDepthMmOverride"]);

        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a-renamed");
        Assert.True(JsonNode.DeepEquals(source, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
        Assert.True(JsonNode.DeepEquals(clone, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{cloneId}")));
        using var replay = await fresh.PostAsJsonAsync(MethodsUrl, command);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(clone, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Equal(new long[] { 1, 2 }, (await restarted.ReadDraftVersionsAsync(sourceId)).Select(v => v.Version));
        Assert.Single(await restarted.ReadDraftVersionsAsync(cloneId));
        Assert.Single((await fresh.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
    }

    [FolderDeleteAcceptanceFact]
    public async Task AutoSamplerDecimalTextValidatesActiveBoundsAndRetainsSparseOldNumericDefaults()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var settings = SamplerSettings();
        var configuration = SamplerConfiguration(settings);
        var exact = new JsonObject { ["probeDepthMm"] = "152", ["fillSeconds"] = "0", ["purgeSeconds"] = "9999", ["delaySeconds"] = "2" };
        async Task<JsonArray> Issues(JsonObject companion)
        {
            using var response = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Validate AutoSampler", configuration, autoSamplerDecimalText = companion });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray();
        }
        Assert.Empty(await Issues(exact));
        foreach (var (field, raw) in new (string Field, string? Text)[] {
            ("probeDepthMm", null), ("purgeSeconds", "09999"), ("delaySeconds", "2.0"),
            ("probeDepthMm", "130"), ("fillSeconds", "0.00000000000000000000000000001"),
        })
        {
            var bad = exact.DeepClone().AsObject();
            bad[field] = raw;
            var issue = Assert.Single(await Issues(bad))!;
            Assert.Equal("InvalidAutoSamplerDecimalText", (string?)issue["code"]);
            Assert.Equal(SamplerPath + "." + field, (string?)issue["field"]);
        }
        var above = exact.DeepClone().AsObject();
        above["probeDepthMm"] = "152.0000000000000000000000001";
        Assert.Equal("InvalidLegacyAutoSampler", (string?)Assert.Single(await Issues(above))!["code"]);
        var unknown = exact.DeepClone().AsObject();
        unknown["autozeroPosition"] = "1";
        using var invalid = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Invalid precision", configuration, autoSamplerDecimalText = unknown });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);

        settings.Clear();
        settings["enabled"] = false;
        settings["model"] = "S99";
        settings["probeDepthMm"] = decimal.MinValue;
        settings["fillSeconds"] = 0m;
        var dormant = new JsonObject { ["probeDepthMm"] = "-79228162514264337593543950335", ["fillSeconds"] = "0" };
        Assert.Empty(await Issues(dormant));
        using var legacy = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Old dormant sparse numeric", configuration });
        Assert.Equal(HttpStatusCode.Created, legacy.StatusCode);
        var body = (await legacy.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(dormant, body["autoSamplerDecimalText"]));
        Assert.Null(body["configuration"]!["accessories"]!["legacyAutoSampler"]!["purgeSeconds"]);
        Assert.Null(body["configuration"]!["accessories"]!["legacyAutoSampler"]!["delaySeconds"]);
        settings.Remove("probeDepthMm");
        settings.Remove("fillSeconds");
        using var empty = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Empty dormant sparse sampler", configuration });
        Assert.Equal(HttpStatusCode.Created, empty.StatusCode);
        Assert.Null((await empty.Content.ReadFromJsonAsync<JsonObject>())!["autoSamplerDecimalText"]);
        Assert.Equal(SamplerPath.TrimEnd('.'), (string?)Assert.Single(await Issues(dormant))!["field"]);
    }
}
