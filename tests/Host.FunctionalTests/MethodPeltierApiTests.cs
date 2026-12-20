using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    private static JsonObject TemperatureProgram(string model) => new()
    {
        ["methodType"] = "WavelengthProgram",
        ["schemaVersion"] = 1,
        ["instrumentModel"] = model,
        ["wavelengths"] = new JsonArray(new JsonObject { ["id"] = Guid.NewGuid(), ["wavelengthNm"] = 270 }),
    };

    private static async Task<string[]> TemperatureInvalidFields(HttpClient client, JsonObject configuration)
    {
        using var response = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Peltier", configuration });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray()
            .Select(issue => issue!["field"]!.GetValue<string>()).ToArray();
    }

    [Fact]
    public async Task PtckUsesFrozenModelMatrixAndCoupledHolderButCannotBePublished()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        foreach (var (model, kind) in new[] { ("Lambda 365+", "PTCK"), ("Lambda 365", "PTCK"), ("Lambda 45", "Routine") })
        {
            var profile = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/reference-scan?instrumentModel=" + Uri.EscapeDataString(model)))!;
            Assert.Equal(kind, (string?)profile["referenceTemperature"]?["controllerKind"]);
            Assert.Equal(kind == "PTCK" ? new[] { 1, 6 } : Array.Empty<int>(),
                profile["referenceTemperature"]!["linkedCellChangerSlotCounts"]!.AsArray().Select(x => x!.GetValue<int>()));
        }
        var peak = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Null(peak["referenceTemperature"]);

        var correction = new JsonObject
        {
            ["startC"] = -5m, ["endC"] = 100m, ["intervalC"] = 105m, ["errorRangeC"] = 2m,
            ["probe"] = "Probe 2", ["precise"] = false, ["rateCPerMin"] = -5m, ["holdMinutes"] = 1001m, ["waitMinutes"] = -1m,
        };
        var ptck = new JsonObject
        {
            ["errorRangeC"] = .25m, ["monitor"] = "unsupported dormant channel", ["predicted"] = true,
            ["displayBlock"] = true, ["displayProbe2"] = true, ["correction"] = correction,
        };
        var peltier = new JsonObject { ["enabled"] = true, ["kind"] = "PTCK", ["targetTemperatureC"] = 100m, ["ptck"] = ptck };
        var holder = new JsonObject
        {
            ["enabled"] = true, ["slotCount"] = 6, ["enabledSlots"] = new JsonArray(1, 3, 6),
            ["autozeroEveryCell"] = false, ["autozeroCell"] = 2,
        };
        var configuration = TemperatureProgram("Lambda 365+");
        configuration["accessories"] = new JsonObject { ["peltier"] = peltier, ["linearCellChanger"] = holder };
        var wrongModel = TemperatureProgram("Lambda 35 Peak");
        wrongModel["accessories"] = new JsonObject { ["peltier"] = peltier.DeepClone() };
        const string path = "configuration.accessories.peltier.";
        Assert.Contains(path + "enabled", await TemperatureInvalidFields(client, wrongModel));
        Assert.Empty(await TemperatureInvalidFields(client, configuration));

        ptck["monitor"] = "dormant NUL\0";
        Assert.Contains(path + "ptck.monitor", await TemperatureInvalidFields(client, configuration));
        ptck["monitor"] = "unsupported dormant channel";
        holder["enabled"] = false;
        Assert.Contains(path + "enabled", await TemperatureInvalidFields(client, configuration));
        holder["enabled"] = true;
        holder["slotCount"] = 8;
        Assert.Contains("configuration.accessories.linearCellChanger.slotCount", await TemperatureInvalidFields(client, configuration));
        holder["slotCount"] = 6;
        holder["autozeroCell"] = 7;
        Assert.Contains("configuration.accessories.linearCellChanger.autozeroCell", await TemperatureInvalidFields(client, configuration));
        holder["autozeroCell"] = 2;
        correction["precise"] = true;
        var preciseIssues = await TemperatureInvalidFields(client, configuration);
        Assert.Contains(path + "ptck.correction.rateCPerMin", preciseIssues);
        Assert.Contains(path + "ptck.correction.holdMinutes", preciseIssues);
        Assert.Contains(path + "ptck.correction.waitMinutes", preciseIssues);
        correction["precise"] = false;
        correction["intervalC"] = 105.01m;
        Assert.Contains(path + "ptck.correction.intervalC", await TemperatureInvalidFields(client, configuration));
        correction["intervalC"] = 105m;
        ptck["predicted"] = false;
        Assert.Contains(path + "ptck.monitor", await TemperatureInvalidFields(client, configuration));
        ptck["predicted"] = true;

        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "PTCK six slots", configuration });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var record = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(record["acquisitionType"]);
        var url = MethodsUrl + "/" + record["methodId"]!.GetValue<Guid>();
        using var denied = await client.PostAsJsonAsync(url + "/revisions", new { requestId = Guid.NewGuid(), expectedDraftVersion = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        Assert.Contains("MethodTemperatureExecutionUnavailable", await denied.Content.ReadAsStringAsync());
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = restarted.CreateClient();
        var reopened = (await fresh.GetFromJsonAsync<JsonObject>(url))!["configuration"]!["accessories"]!;
        Assert.Equal("PTCK", (string?)reopened["peltier"]?["kind"]);
        Assert.Equal(2, (int?)reopened["linearCellChanger"]?["autozeroCell"]);
        Assert.Equal(105m, (decimal?)reopened["peltier"]?["ptck"]?["correction"]?["intervalC"]);
        Assert.Equal(-5m, (decimal?)reopened["peltier"]?["ptck"]?["correction"]?["rateCPerMin"]);
    }

    [Fact]
    public async Task RoutinePreservesDormantRawAndPrecisionButRejectsInvalidAfterReenable()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var configuration = TemperatureProgram("Lambda 45");
        var routine = new JsonObject { ["temperatureControl"] = true, ["externalProbe"] = true };
        var peltier = new JsonObject { ["enabled"] = true, ["kind"] = "Routine", ["targetTemperatureC"] = -5m, ["routine"] = routine };
        configuration["accessories"] = new JsonObject { ["peltier"] = peltier };
        JsonObject Row(string name) => new() { ["id"] = Guid.NewGuid(), ["sampleId"] = name, ["type"] = "Sample", ["values"] = new JsonObject() };
        var zero = Row("Zero");
        zero["targetTemperatureCOverride"] = "0";
        var exact = Row("Precise");
        const string exactText = "37.123456789012345678901230000";
        exact["targetTemperatureCOverride"] = exactText;
        var incomplete = Row("Incomplete");
        const string rowTemperature = "targetTemperatureCOverride";
        const string lowerBoundary = "-0.5000000000000000000000000000e1";
        const string innerUpper = "99.999999999999999999999999999999";
        const string outsideLower = "-5.000000000000000000000000000001";
        const string outsideUpper = "1.000000000000000000000000000001e2";
        var lower = Row("Exact lower bound");
        lower[rowTemperature] = lowerBoundary;
        var upper = Row("Inside upper bound");
        upper[rowTemperature] = innerUpper;
        configuration["sampleTemplate"] = new JsonObject
        {
            ["rows"] = new JsonArray(zero, exact, incomplete, Row("Default"), lower, upper),
            ["columns"] = new JsonArray(),
        };

        const string name = "Routine targets";
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name, configuration });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var url = MethodsUrl + "/" + createdBody["methodId"]!.GetValue<Guid>();
        const string precisePath = "configuration.sampleTemplate.rows[1].targetTemperatureCOverride";
        foreach (var outside in new[] { outsideLower, outsideUpper })
        {
            exact[rowTemperature] = outside;
            Assert.Contains(precisePath, await TemperatureInvalidFields(client, configuration));
            using var outsideSave = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name, configuration });
            Assert.Equal(HttpStatusCode.BadRequest, outsideSave.StatusCode);
        }
        exact[rowTemperature] = exactText;
        routine["temperatureControl"] = false;
        peltier["targetTemperatureC"] = 999m;
        const string incompleteText = "37 invalid";
        const string overridePath = "configuration.sampleTemplate.rows[2].targetTemperatureCOverride";
        foreach (var unsafeText in new[] { "invalid\0", new string('x', 65) })
        {
            incomplete["targetTemperatureCOverride"] = unsafeText;
            Assert.Contains(overridePath, await TemperatureInvalidFields(client, configuration));
        }
        incomplete["targetTemperatureCOverride"] = incompleteText;
        upper[rowTemperature] = outsideUpper; // Dormant exact bytes still round-trip.
        Assert.Empty(await TemperatureInvalidFields(client, configuration));
        using var disabled = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name, configuration });
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        peltier["targetTemperatureC"] = 20m;
        routine["temperatureControl"] = true;
        exact["targetTemperatureCOverride"] = "100.01";
        using var rejected = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 2, name, configuration });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var rejection = await rejected.Content.ReadAsStringAsync();
        Assert.Contains("configuration.sampleTemplate.rows[1].targetTemperatureCOverride", rejection);
        Assert.Contains(overridePath, rejection);
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = restarted.CreateClient();
        var reopened = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal(2, (int?)reopened["draftVersion"]);
        var sampleConfig = reopened["configuration"]!;
        Assert.Equal(999m, (decimal?)sampleConfig["accessories"]?["peltier"]?["targetTemperatureC"]);
        var rows = sampleConfig["sampleTemplate"]!["rows"]!.AsArray();
        Assert.Equal("0", (string?)rows[0]!["targetTemperatureCOverride"]);
        Assert.Equal(exactText, (string?)rows[1]!["targetTemperatureCOverride"]);
        Assert.Equal(incompleteText, (string?)rows[2]!["targetTemperatureCOverride"]);
        Assert.False(rows[3]!.AsObject().ContainsKey(rowTemperature));
        Assert.Equal(lowerBoundary, (string?)rows[4]![rowTemperature]);
        Assert.Equal(outsideUpper, (string?)rows[5]![rowTemperature]);
        Assert.Equal(incomplete["id"]!.GetValue<Guid>(), rows[2]!["id"]!.GetValue<Guid>());
    }

    private static JsonObject ExactPtckConfiguration()
    {
        var configuration = TemperatureProgram("Lambda 365+");
        configuration["accessories"] = new JsonObject
        {
            ["peltier"] = new JsonObject { ["enabled"] = true, ["kind"] = "PTCK", ["targetTemperatureC"] = 55m,
                ["ptck"] = new JsonObject { ["errorRangeC"] = .5m, ["predicted"] = true, ["monitor"] = "Probe 1",
                    ["correction"] = new JsonObject { ["startC"] = 30m, ["endC"] = 90m, ["intervalC"] = 5m,
                        ["errorRangeC"] = .25m, ["probe"] = "Probe 1", ["precise"] = true, ["rateCPerMin"] = decimal.MaxValue,
                        ["holdMinutes"] = 3m, ["waitMinutes"] = 0m } } },
            ["linearCellChanger"] = new JsonObject { ["enabled"] = true, ["slotCount"] = 6,
                ["enabledSlots"] = new JsonArray(1, 3, 6), ["autozeroEveryCell"] = false, ["autozeroCell"] = 2 }
        };
        return configuration;
    }

    private static JsonObject ExactPtckText() => new()
    {
        ["targetTemperatureC"] = "55.0000000000000000000000001",
        ["ptck"] = new JsonObject { ["errorRangeC"] = "0.5000000000000000000000000001",
            ["correction"] = new JsonObject { ["startC"] = "30.0000000000000000000000001", ["endC"] = "90.0000000000000000000000001",
                ["intervalC"] = "5.000000000000000000000000001", ["errorRangeC"] = "0.2500000000000000000000000001",
                ["rateCPerMin"] = "79228162514264337593543950335", ["holdMinutes"] = "3.000000000000000000000000001",
                ["waitMinutes"] = "0" } },
    };

    [FolderDeleteAcceptanceFact]
    public async Task PeltierDecimalTextKeepsExactLinkedPtckHistoryReceiptAndCurrentConflict()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        var configuration = ExactPtckConfiguration();
        var exact = ExactPtckText();
        var edited = exact.DeepClone().AsObject();
        edited["ptck"]!["correction"]!["errorRangeC"] = "0.2500000000000000000000000002";
        var requestId = Guid.NewGuid();
        object Create(JsonObject text) => new { requestId, name = "Exact PTCK", configuration, peltierDecimalText = text };
        using var create = await client.PostAsJsonAsync(MethodsUrl, Create(exact));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var v1 = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(exact, v1["peltierDecimalText"]));
        var id = v1["methodId"]!.GetValue<Guid>();
        var url = MethodsUrl + "/" + id;
        Task<HttpResponseMessage> Save(int version, JsonObject text) =>
            client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = version,
                name = "Only rename, then edit tolerance", configuration, peltierDecimalText = text });
        using var rename = await Save(1, exact);
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var v2 = (await rename.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(v1["configuration"], v2["configuration"]));
        using var changed = await Save(2, edited);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var v3 = (await changed.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(edited, v3["peltierDecimalText"]));
        using var stale = await Save(2, exact);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.True(JsonNode.DeepEquals(edited, (await stale.Content.ReadFromJsonAsync<JsonObject>())!["currentDraft"]!["peltierDecimalText"]));
        await using var resumed = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(resumed, "tenant-a-renamed");
        Assert.True(JsonNode.DeepEquals(v3, await fresh.GetFromJsonAsync<JsonObject>(url)));
        Assert.True(JsonNode.DeepEquals(v1, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}")));
        using var replay = await fresh.PostAsJsonAsync(MethodsUrl, Create(exact));
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(v1, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", fresh.PostAsJsonAsync(MethodsUrl, Create(edited)));
        Assert.DoesNotContain("peltierDecimalText", await resumed.ReadCreateReceiptAsync(id));
        var versions = await resumed.ReadDraftVersionsAsync(id);
        Assert.Equal(new long[] { 1, 2, 3 }, versions.Select(row => row.Version));
        var accessories = versions.Select(row => JsonNode.Parse(row.Configuration)!["accessories"]!).ToArray();
        Assert.Equal(new[] { 0.2500000000000000000000000001m, 0.2500000000000000000000000001m, 0.2500000000000000000000000002m },
            accessories.Select(row => row["peltier"]!["ptck"]!["correction"]!["errorRangeC"]!.GetValue<decimal>()));
        Assert.All(accessories, values =>
        {
            Assert.True(JsonNode.DeepEquals(v1["configuration"]!["accessories"]!["linearCellChanger"], values["linearCellChanger"]));
            Assert.Equal(decimal.MaxValue, values["peltier"]!["ptck"]!["correction"]!["rateCPerMin"]!.GetValue<decimal>());
        });
    }

    [FolderDeleteAcceptanceFact]
    public async Task WavelengthProgramPtckCloneAndSaveAsPreserveExactCompanionsAfterRestart()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        var config = ExactPtckConfiguration();
        var waveId = config["wavelengths"]![0]!["id"]!.GetValue<Guid>();
        var wavelengthDecimalText = new[] { new { id = waveId, text = "270.00000000000000000000000001" } };
        var precise = ExactPtckText();
        using var seed = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Linked PTCK source",
            configuration = config, wavelengthDecimalText, peltierDecimalText = precise });
        Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
        var sourceId = (await seed.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        using var rename = await client.PutAsJsonAsync($"{MethodsUrl}/{sourceId}/draft", new { name = "Linked PTCK source V2",
            expectedDraftVersion = 1, configuration = config, wavelengthDecimalText, peltierDecimalText = precise });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var source = (await rename.Content.ReadFromJsonAsync<JsonObject>())!;

        var clone = new { name = "Linked PTCK clone", requestId = Guid.NewGuid(), configuration = config,
            wavelengthDecimalText, peltierDecimalText = precise,
            origin = new { operation = "Clone", sourceMethodId = sourceId, sourceDraftVersion = 2 },
            newFolder = new { name = "PTCK copies" } };
        await AssertCode(HttpStatusCode.Conflict, "MethodCloneSourceChanged", client.PostAsJsonAsync(MethodsUrl, clone with
        {
            requestId = Guid.NewGuid(), origin = clone.origin with { sourceDraftVersion = 1 },
        }));
        var mismatch = precise.DeepClone().AsObject();
        mismatch["ptck"]!["correction"]!["errorRangeC"] = "0.26";
        using var invalid = await client.PostAsJsonAsync(MethodsUrl, clone with
        {
            requestId = Guid.NewGuid(), peltierDecimalText = mismatch,
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("InvalidPeltierDecimalText", await invalid.Content.ReadAsStringAsync());
        var noHolder = config.DeepClone().AsObject();
        noHolder["accessories"]!.AsObject().Remove("linearCellChanger");
        using var disabled = await client.PostAsJsonAsync(MethodsUrl, clone with
        {
            requestId = Guid.NewGuid(), configuration = noHolder,
        });
        Assert.Equal(HttpStatusCode.BadRequest, disabled.StatusCode);
        Assert.Contains("PtckRequiresCellChanger", await disabled.Content.ReadAsStringAsync());
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);

        using var created = await client.PostAsJsonAsync(MethodsUrl, clone);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var copy = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var copyId = copy["methodId"]!.GetValue<Guid>();
        Assert.NotEqual(sourceId, copyId);
        Assert.Equal("Clone", (string?)copy["origin"]!["operation"]);
        Assert.Equal(sourceId, copy["origin"]!["sourceMethodId"]!.GetValue<Guid>());
        Assert.Equal(2L, copy["origin"]!["sourceDraftVersion"]!.GetValue<long>());
        Assert.Equal(1L, copy["draftVersion"]!.GetValue<long>());
        Assert.Empty(copy["revisions"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(source["configuration"], copy["configuration"]));
        Assert.True(JsonNode.DeepEquals(source["wavelengthDecimalText"], copy["wavelengthDecimalText"]));
        Assert.True(JsonNode.DeepEquals(precise, copy["peltierDecimalText"]));

        var edited = precise.DeepClone().AsObject();
        edited["ptck"]!["correction"]!["errorRangeC"] = "0.2500000000000000000000000002";
        var saveAs = new { name = "PTCK edited copy", requestId = Guid.NewGuid(), configuration = config, wavelengthDecimalText,
            peltierDecimalText = edited, origin = clone.origin with { operation = "SaveAs" }, folderId = copy["folderId"]!.GetValue<Guid>() };
        using var saved = await client.PostAsJsonAsync(MethodsUrl, saveAs);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        var duplicate = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
        var duplicateId = duplicate["methodId"]!.GetValue<Guid>();
        Assert.NotEqual(copyId, duplicateId);
        Assert.Equal("SaveAs", (string?)duplicate["origin"]!["operation"]);
        Assert.True(JsonNode.DeepEquals(edited, duplicate["peltierDecimalText"]));
        Assert.True(JsonNode.DeepEquals(precise, source["peltierDecimalText"]));
        var correction = duplicate["configuration"]!["accessories"]!["peltier"]!["ptck"]!["correction"]!;
        Assert.Equal(decimal.MaxValue, correction["rateCPerMin"]!.GetValue<decimal>());
        Assert.Equal(0m, correction["waitMinutes"]!.GetValue<decimal>());

        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a-renamed");
        foreach (var item in new[] { (sourceId, source), (copyId, copy), (duplicateId, duplicate) })
            Assert.True(JsonNode.DeepEquals(item.Item2, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{item.Item1}")));
        using var replay = await fresh.PostAsJsonAsync(MethodsUrl, saveAs);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(duplicate, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", fresh.PostAsJsonAsync(MethodsUrl, saveAs with
        {
            peltierDecimalText = precise,
        }));
        Assert.Single((await fresh.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
        Assert.Equal(new long[] { 1, 2 }, (await restarted.ReadDraftVersionsAsync(sourceId)).Select(row => row.Version));
    }

    [FolderDeleteAcceptanceFact]
    public async Task WavelengthProgramRoutineCloneKeepsExactTargetAndSampleOverrideAfterRestart()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        var config = TemperatureProgram("Lambda 45");
        var waveId = config["wavelengths"]![0]!["id"]!.GetValue<Guid>();
        const string exact = "-4.000000000000000000000000001";
        const string rowOverride = "37.123456789012345678901230000";
        var rowId = Guid.NewGuid();
        config["accessories"] = new JsonObject { ["peltier"] = new JsonObject {
            ["kind"] = "Routine", ["enabled"] = true, ["targetTemperatureC"] = -4m,
            ["routine"] = new JsonObject { ["temperatureControl"] = true, ["externalProbe"] = false },
        } };
        config["sampleTemplate"] = new JsonObject { ["columns"] = new JsonArray(), ["rows"] = new JsonArray(new JsonObject
        {
            ["id"] = rowId, ["sampleId"] = "Routine row", ["type"] = "Sample", ["values"] = new JsonObject(),
            ["targetTemperatureCOverride"] = rowOverride,
        }) };
        var wavelengthDecimalText = new[] { new { id = waveId, text = "270" } };
        var peltierDecimalText = new { targetTemperatureC = exact };
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Routine source",
            configuration = config, wavelengthDecimalText, peltierDecimalText });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var sourceId = (await created.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        using var rename = await client.PutAsJsonAsync($"{MethodsUrl}/{sourceId}/draft", new { expectedDraftVersion = 1, name = "Routine V2",
            configuration = config, wavelengthDecimalText, peltierDecimalText });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var source = (await rename.Content.ReadFromJsonAsync<JsonObject>())!;

        var payload = new { requestId = Guid.NewGuid(), name = "Routine copy", configuration = config, wavelengthDecimalText,
            peltierDecimalText, origin = new { operation = "Clone", sourceMethodId = sourceId, sourceDraftVersion = 2 },
            newFolder = new { name = "Routine copies" } };
        await AssertCode(HttpStatusCode.Conflict, "MethodCloneSourceChanged", client.PostAsJsonAsync(MethodsUrl, payload with
        {
            requestId = Guid.NewGuid(), origin = payload.origin with { sourceDraftVersion = 1 },
        }));
        using var bad = await client.PostAsJsonAsync(MethodsUrl, payload with
        {
            requestId = Guid.NewGuid(), peltierDecimalText = new { targetTemperatureC = "-6" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("InvalidPeltierDecimalText", await bad.Content.ReadAsStringAsync());
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);

        using var cloned = await client.PostAsJsonAsync(MethodsUrl, payload);
        Assert.Equal(HttpStatusCode.Created, cloned.StatusCode);
        var copy = (await cloned.Content.ReadFromJsonAsync<JsonObject>())!;
        var copyId = copy["methodId"]!.GetValue<Guid>();
        Assert.NotEqual(sourceId, copyId);
        Assert.Equal(1L, copy["draftVersion"]!.GetValue<long>());
        Assert.Equal(2L, copy["origin"]!["sourceDraftVersion"]!.GetValue<long>());
        Assert.Empty(copy["revisions"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(source["configuration"], copy["configuration"]));
        Assert.True(JsonNode.DeepEquals(source["wavelengthDecimalText"], copy["wavelengthDecimalText"]));
        Assert.Equal(exact, (string?)copy["peltierDecimalText"]!["targetTemperatureC"]);
        Assert.Equal(-4.000000000000000000000000001m,
            copy["configuration"]!["accessories"]!["peltier"]!["targetTemperatureC"]!.GetValue<decimal>());
        var row = copy["configuration"]!["sampleTemplate"]!["rows"]![0]!;
        Assert.Equal(rowId, row["id"]!.GetValue<Guid>());
        Assert.Equal(rowOverride, (string?)row["targetTemperatureCOverride"]);

        await using var resumed = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(resumed, "tenant-a-renamed");
        Assert.True(JsonNode.DeepEquals(source, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
        Assert.True(JsonNode.DeepEquals(copy, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{copyId}")));
        using var replay = await fresh.PostAsJsonAsync(MethodsUrl, payload);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Single((await fresh.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
    }

    [FolderDeleteAcceptanceFact]
    public async Task PeltierDecimalTextRequiresNestedPresenceAndKeepsRoutineAndDormantLegacyCompatible()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var configuration = ExactPtckConfiguration();
        var exact = ExactPtckText();
        async Task<JsonArray> Issues(JsonObject companion)
        {
            using var response = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Validate Peltier", configuration, peltierDecimalText = companion });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray();
        }
        Assert.Empty(await Issues(exact));
        const string path = "configuration.accessories.peltier";
        var noPtck = exact.DeepClone().AsObject();
        noPtck.Remove("ptck");
        Assert.Equal(path + ".ptck", (string?)Assert.Single(await Issues(noPtck))!["field"]);
        var noCorrection = exact.DeepClone().AsObject();
        noCorrection["ptck"]!.AsObject().Remove("correction");
        Assert.Equal(path + ".ptck.correction", (string?)Assert.Single(await Issues(noCorrection))!["field"]);
        var wrongError = exact.DeepClone().AsObject();
        wrongError["ptck"]!["correction"]!["errorRangeC"] = "0.5";
        var correctionIssue = Assert.Single(await Issues(wrongError))!;
        Assert.Equal("InvalidPeltierDecimalText", (string?)correctionIssue["code"]);
        Assert.Equal(path + ".ptck.correction.errorRangeC", (string?)correctionIssue["field"]);

        configuration["accessories"]!["peltier"]!["ptck"]!["errorRangeC"] = 2m;
        var above = exact.DeepClone().AsObject();
        above["ptck"]!["errorRangeC"] = "2.000000000000000000000000001";
        var rangeIssue = Assert.Single(await Issues(above))!;
        Assert.Equal("InvalidPeltierSetting", (string?)rangeIssue["code"]);
        Assert.Equal(path + ".ptck.errorRangeC", (string?)rangeIssue["field"]);
        configuration["accessories"]!["peltier"]!["ptck"]!["errorRangeC"] = .5m;
        configuration["accessories"]!["linearCellChanger"]!["enabled"] = false;
        Assert.Equal("PtckRequiresCellChanger", (string?)Assert.Single(await Issues(exact))!["code"]);

        var routine = TemperatureProgram("Lambda 45");
        routine["accessories"] = new JsonObject { ["peltier"] = new JsonObject { ["enabled"] = true, ["kind"] = "Routine",
            ["targetTemperatureC"] = -4.000000000000000000000000001m,
            ["routine"] = new JsonObject { ["temperatureControl"] = true, ["externalProbe"] = false } } };
        const string rowOverride = "37.123456789012345678901230000";
        routine["sampleTemplate"] = new JsonObject { ["columns"] = new JsonArray(), ["rows"] = new JsonArray(new JsonObject {
            ["id"] = Guid.NewGuid(), ["sampleId"] = "Routine row", ["type"] = "Sample", ["values"] = new JsonObject(),
            ["targetTemperatureCOverride"] = rowOverride }) };
        using var legacy = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Routine old numeric client", configuration = routine });
        Assert.Equal(HttpStatusCode.Created, legacy.StatusCode);
        var legacyDetail = (await legacy.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("-4.000000000000000000000000001", (string?)legacyDetail["peltierDecimalText"]?["targetTemperatureC"]);
        Assert.Null(legacyDetail["peltierDecimalText"]?["ptck"]);
        Assert.Equal(rowOverride, (string?)legacyDetail["configuration"]?["sampleTemplate"]?["rows"]?[0]?["targetTemperatureCOverride"]);

        var dormant = TemperatureProgram("Lambda 365+");
        dormant["accessories"] = new JsonObject { ["peltier"] = new JsonObject { ["enabled"] = false, ["kind"] = "PTCK",
            ["ptck"] = new JsonObject { ["correction"] = new JsonObject { ["waitMinutes"] = 0m } } } };
        using var sparse = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Dormant sparse PTCK", configuration = dormant });
        Assert.Equal(HttpStatusCode.Created, sparse.StatusCode);
        var sparseDetail = (await sparse.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"ptck":{"correction":{"waitMinutes":"0"}}}"""), sparseDetail["peltierDecimalText"]));
        Assert.Null(sparseDetail["configuration"]?["accessories"]?["peltier"]?["ptck"]?["correction"]?["holdMinutes"]);
    }
}
