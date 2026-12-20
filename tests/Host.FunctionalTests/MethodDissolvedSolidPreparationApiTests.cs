using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    private const string PreparationHeader = "X-FlowPilot-Quant-Preparation";
    private const string PreparationModePath = "configuration.sampleTemplate.preparationMode";
    private const string PreparationUnsupported = "MethodPreparationClientUnsupported";

    private static JsonObject DissolvedInput(string? weight, string? volume) => new()
    {
        ["weightMg"] = weight, ["preparationVolumeMl"] = volume,
    };

    private static JsonObject DissolvedConfiguration(bool discrete, out Guid firstId, out Guid secondId)
    {
        var first = Std("77.000", "0.500");
        var second = Std("154.000", "1.000");
        firstId = first.RowId;
        secondId = second.RowId;
        var config = JsonSerializer.SerializeToNode(CalibrationConfig([first, second]))!.AsObject();
        config["analyticalWavelengthNm"] = 260;
        if (discrete)
        {
            config["methodType"] = "WavelengthQuant";
            config.Remove("acquisition");
            config.Remove("analyticalWavelengthNm");
            var firstWavelength = Guid.NewGuid();
            config["analyticalWavelengthId"] = firstWavelength;
            config["wavelengths"] = new JsonArray(
                new JsonObject { ["id"] = firstWavelength, ["wavelengthNm"] = 562 },
                new JsonObject { ["id"] = Guid.NewGuid(), ["wavelengthNm"] = 650 });
        }
        config["quant"] = new JsonObject
        {
            ["componentName"] = "Synthetic analyte", ["concentrationUnit"] = "mg/mL",
            ["ordinateMode"] = "Wavelength", ["baselineMode"] = "None",
        };
        if (!discrete) config["quant"]!["signalStartNm"] = "260";
        var sample = config["sampleTemplate"]!;
        sample["preparationMode"] = "DissolvedSolid";
        sample["rows"]![0]!["dissolvedSolid"] = DissolvedInput("0010.0000", "5.00");
        sample["rows"]![1]!["dissolvedSolid"] = DissolvedInput("20.0000", "5.0000");
        return config;
    }

    [FolderDeleteAcceptanceFact]
    public async Task DissolvedSolidPreparationBothQuantTypesUseTheSameConcentrationAndKeepRawAndStableIdsOnReopen()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var compatible = fixture.CreateClient();
        compatible.DefaultRequestHeaders.Add(PreparationHeader, "1");
        var ids = new List<(Guid Id, JsonNode Configuration)>();
        foreach (var discrete in new[] { false, true })
        {
            var config = DissolvedConfiguration(discrete, out var firstRow, out var secondRow);
            var prepared = await ReadPreparationAsync(compatible, config);
            var effective = prepared["effectiveSampleConcentrations"]!;
            Assert.Equal("2", (string?)effective[firstRow.ToString()]);
            Assert.Equal("4", (string?)effective[secondRow.ToString()]);
            Coefficients((JsonObject)prepared["calibrationPreview"]!, 0, 0.25);

            var pending = config.DeepClone();
            pending["calibration"]!["type"] = "SingleStandard";
            pending["calibration"]!["standardLevel"] = "4.00";
            pending["calibration"]!["standards"]![1]!["response"] = null;
            var pendingResult = await ReadPreparationAsync(compatible, pending);
            Assert.Equal("4", (string?)pendingResult["effectiveSampleConcentrations"]![secondRow.ToString()]);
            Assert.Equal("IncompleteStandards", (string?)pendingResult["calibrationPreview"]!["status"]);
            Assert.Empty(pendingResult["calibrationPreview"]!["points"]!.AsArray());
            pending["calibration"]!["standards"]![1]!["response"] = "1.000";
            var single = (await ReadPreparationAsync(compatible, pending))["calibrationPreview"]!.AsObject();
            Coefficients(single, 0, 0.25);
            Assert.Equal(secondRow, (Guid?)Assert.Single(single["points"]!.AsArray())!["rowId"]);

            using var created = await compatible.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = $"Prepared {discrete}", configuration = config });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var detail = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
            var id = detail["methodId"]!.GetValue<Guid>();
            var url = MethodsUrl + "/" + id;
            var normalized = detail["configuration"]!;
            var sample = normalized["sampleTemplate"]!;
            Assert.Equal("77.000", (string?)sample["rows"]![0]!["concentration"]);
            Assert.True(JsonNode.DeepEquals(config["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"], sample["rows"]![0]!["dissolvedSolid"]));
            using var saved = await compatible.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = $"Prepared {discrete} renamed", configuration = normalized });
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var current = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(JsonNode.DeepEquals(normalized, current["configuration"]));
            using var stale = await compatible.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = "Stale", configuration = normalized });
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var latest = (await stale.Content.ReadFromJsonAsync<JsonObject>())!["currentDraft"]!;
            Assert.True(JsonNode.DeepEquals(normalized, latest["configuration"]));
            using var publish = await compatible.PostAsJsonAsync(url + "/revisions", new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.BadRequest, publish.StatusCode);
            Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(id));
            var history = await fixture.ReadDraftVersionsAsync(id);
            Assert.Equal(new long[] { 1, 2 }, history.Select(x => x.Version));
            Assert.All(history, version => Assert.True(JsonNode.DeepEquals(normalized, JsonNode.Parse(version.Configuration))));
            ids.Add((id, normalized));
        }

        await using var restarted = await fixture.ReopenAsync();
        using var fresh = restarted.CreateClient();
        fresh.DefaultRequestHeaders.Add(PreparationHeader, "1");
        foreach (var (id, configuration) in ids)
        {
            var reopened = (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{id}"))!;
            Assert.True(JsonNode.DeepEquals(configuration, reopened["configuration"]));
            Coefficients((await ReadPreparationAsync(fresh, reopened["configuration"]!))["calibrationPreview"]!.AsObject(), 0, 0.25);
        }
    }

    [FolderDeleteAcceptanceFact]
    public async Task DissolvedSolidPreparationInvalidActiveFieldsNeverUseManualFallbackAndDormantTextSurvives()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        client.DefaultRequestHeaders.Add(PreparationHeader, "1");
        var good = DissolvedConfiguration(false, out var firstId, out var secondId);

        foreach (var (mass, volume, field, issue) in new (string?, string?, string, string)[] {
            (null, "5", "weightMg", "MissingSamplePreparationInput"),
            ("10", "", "preparationVolumeMl", "MissingSamplePreparationInput"),
            ("0", "5", "weightMg", "InvalidSamplePreparationInput"),
            ("-1", "5", "weightMg", "InvalidSamplePreparationInput"),
            ("NaN", "5", "weightMg", "InvalidSamplePreparationInput"),
            ("1e-29", "5", "weightMg", "InvalidSamplePreparationInput"),
            ("10", "Infinity", "preparationVolumeMl", "InvalidSamplePreparationInput"),
            ("10", "1000000", "preparationVolumeMl", "InvalidSamplePreparationInput"),
            ("79228162514264337593543950335", "1e-28", "preparationVolumeMl", "SamplePreparationConcentrationOutOfRange"),
            ("1e-28", "999999.99", "preparationVolumeMl", "SamplePreparationConcentrationOutOfRange"),
        })
        {
            var invalid = good.DeepClone();
            invalid["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"] = DissolvedInput(mass, volume);
            var result = await ReadPreparationAsync(client, invalid, valid: false);
            Assert.Null(result["calibrationPreview"]);
            Assert.Equal("4", (string?)result["effectiveSampleConcentrations"]![secondId.ToString()]);
            Assert.Null(result["effectiveSampleConcentrations"]![firstId.ToString()]);
            AssertIssue(result, issue, $"configuration.sampleTemplate.rows[0].dissolvedSolid.{field}");
        }

        var recurring = good.DeepClone();
        recurring["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"] = DissolvedInput("1", "3");
        recurring["sampleTemplate"]!["rows"]![1]!["dissolvedSolid"] = DissolvedInput("999999.99", "999999.99");
        var recurringResult = await ReadPreparationAsync(client, recurring);
        Assert.Equal("0.3333333333333333333333333333", (string?)recurringResult["effectiveSampleConcentrations"]![firstId.ToString()]);
        Assert.Equal("1", (string?)recurringResult["effectiveSampleConcentrations"]![secondId.ToString()]);

        var roleConfig = good.DeepClone();
        var roles = roleConfig["sampleTemplate"]!["rows"]!.AsArray();
        foreach (var type in new[] { "Blank", "Sample", "Control" })
            roles.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["sampleId"] = type, ["type"] = type, ["values"] = new JsonObject() });
        var rolesResult = await ReadPreparationAsync(client, roleConfig, valid: false);
        Assert.All(rolesResult["issues"]!.AsArray(), issue =>
            Assert.StartsWith("configuration.sampleTemplate.rows[4].dissolvedSolid.", (string?)issue!["field"]));
        Assert.Equal(2, rolesResult["issues"]!.AsArray().Count);

        var badUnit = good.DeepClone();
        badUnit["quant"]!["concentrationUnit"] = "ng/µL";
        var unitResult = await ReadPreparationAsync(client, badUnit, valid: false);
        AssertIssue(unitResult, "SamplePreparationUnitUnavailable", "configuration.quant.concentrationUnit");
        Assert.Null(unitResult["effectiveSampleConcentrations"]);
        Assert.Null(unitResult["calibrationPreview"]);

        var unknown = good.DeepClone();
        unknown["sampleTemplate"]!["preparationMode"] = "DissolvedAndDilution";
        AssertIssue(await ReadPreparationAsync(client, unknown, valid: false), "InvalidSamplePreparationMode", PreparationModePath);
        var withoutMarker = good.DeepClone();
        withoutMarker["sampleTemplate"]!.AsObject().Remove("preparationMode");
        AssertIssue(await ReadPreparationAsync(client, withoutMarker, valid: false), "InvalidSamplePreparationMode", PreparationModePath);

        // Draft raw manual text is dormant when derived; then manual clearly depends on that original value.
        var dormantManual = good.DeepClone();
        dormantManual["sampleTemplate"]!["rows"]![0]!["concentration"] = "unfinished";
        Coefficients((await ReadPreparationAsync(client, dormantManual))["calibrationPreview"]!.AsObject(), 0, 0.25);
        dormantManual["sampleTemplate"]!["preparationMode"] = "Concentration";
        AssertIssue(await ReadPreparationAsync(client, dormantManual, valid: false), "InvalidSampleConcentration",
            "configuration.sampleTemplate.rows[0].concentration");
        dormantManual["sampleTemplate"]!["rows"]![0]!["concentration"] = "77.000";
        dormantManual["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"] = DissolvedInput("unfinished", null);
        var manual = await ReadPreparationAsync(client, dormantManual);
        Assert.Null(manual["effectiveSampleConcentrations"]);
        Coefficients(manual["calibrationPreview"]!.AsObject(), 0, 0.5 / 77);

        using var activeInvalid = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Do not create", configuration = badUnit });
        Assert.Equal(HttpStatusCode.BadRequest, activeInvalid.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }

    [FolderDeleteAcceptanceFact]
    public async Task DissolvedSolidPreparationProtectsCompatibleDraftAndReceiptFromLegacyReaderOrWriter()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var compatible = ReceiptClient(fixture, "tenant-a");
        compatible.DefaultRequestHeaders.Add(PreparationHeader, "1");
        using var old = ReceiptClient(fixture, "tenant-a");
        var capabilities = (await old.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(1, (int?)capabilities["quantDissolvedSolidPreparationVersion"]);

        var prepared = DissolvedConfiguration(true, out _, out _);
        var manual = prepared.DeepClone();
        manual["sampleTemplate"]!.AsObject().Remove("preparationMode");
        foreach (var row in manual["sampleTemplate"]!["rows"]!.AsArray()) row!.AsObject().Remove("dissolvedSolid");
        using var oldCreate = await old.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Ordinary manual", configuration = manual });
        Assert.Equal(HttpStatusCode.Created, oldCreate.StatusCode);
        var ordinary = (await oldCreate.Content.ReadFromJsonAsync<JsonObject>())!;
        var ordinaryUrl = $"{MethodsUrl}/{ordinary["methodId"]!.GetValue<Guid>()}";
        using var ordinarySave = await old.PutAsJsonAsync(ordinaryUrl + "/draft", new { expectedDraftVersion = 1, name = "Ordinary manual renamed", configuration = manual });
        Assert.Equal(HttpStatusCode.OK, ordinarySave.StatusCode);

        // Required JSON property present with null keeps the existing normal validation boundary.
        var ordinaryId = ordinary["methodId"]!.GetValue<Guid>();
        foreach (var client in new[] { old, compatible })
        {
            var missing = new { name = "Explicit null", configuration = (JsonNode?)null };
            using var candidateWithNull = await client.PostAsJsonAsync(MethodsUrl + "/validate", missing);
            Assert.Equal(HttpStatusCode.OK, candidateWithNull.StatusCode);
            AssertIssue((await candidateWithNull.Content.ReadFromJsonAsync<JsonObject>())!, "MissingConfiguration", "configuration");
            using var savedWithNull = await client.PutAsJsonAsync($"{MethodsUrl}/{ordinaryId}/draft",
                new { expectedDraftVersion = 2, missing.name, missing.configuration });
            Assert.Equal(HttpStatusCode.BadRequest, savedWithNull.StatusCode);
            AssertIssue((await savedWithNull.Content.ReadFromJsonAsync<JsonObject>())!, "MissingConfiguration", "configuration");
            using var createdWithNull = await client.PostAsJsonAsync(MethodsUrl,
                new { requestId = Guid.NewGuid(), missing.name, missing.configuration });
            Assert.Equal(HttpStatusCode.BadRequest, createdWithNull.StatusCode);
            AssertIssue((await createdWithNull.Content.ReadFromJsonAsync<JsonObject>())!, "MissingConfiguration", "configuration");
            using var byIdWithNull = await client.PostAsJsonAsync($"{MethodsUrl}/{ordinaryId}/validate", missing);
            Assert.Equal(HttpStatusCode.OK, byIdWithNull.StatusCode);
            AssertIssue((await byIdWithNull.Content.ReadFromJsonAsync<JsonObject>())!, "MethodConfigurationIdentityMismatch", "configuration");
        }
        Assert.Equal(new long[] { 1, 2 }, (await fixture.ReadDraftVersionsAsync(ordinaryId)).Select(x => x.Version));
        Assert.Single((await old.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
        foreach (var operation in new[] { "Clone", "SaveAs" })
        {
            using var copy = await old.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Manual " + operation, configuration = manual,
                origin = new { operation, sourceMethodId = ordinary["methodId"]!.GetValue<Guid>(), sourceDraftVersion = 2 } });
            Assert.Equal(HttpStatusCode.Created, copy.StatusCode);
        }

        var requestId = Guid.NewGuid();
        object FirstSave(JsonNode cfg) => new { requestId, name = "Prepared guarded", configuration = cfg };
        using var deniedCreate = await old.PostAsJsonAsync(MethodsUrl, FirstSave(prepared));
        Assert.Equal(HttpStatusCode.BadRequest, deniedCreate.StatusCode);
        AssertIssue((await deniedCreate.Content.ReadFromJsonAsync<JsonObject>())!, PreparationUnsupported, PreparationModePath);
        using var created = await compatible.PostAsJsonAsync(MethodsUrl, FirstSave(prepared));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var v1 = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = v1["methodId"]!.GetValue<Guid>();
        var preparedUrl = $"{MethodsUrl}/{id}";
        await AssertCode(HttpStatusCode.Conflict, PreparationUnsupported, old.GetAsync(preparedUrl));
        await AssertCode(HttpStatusCode.Conflict, PreparationUnsupported, old.GetAsync($"{MethodsUrl}/commands/create/{requestId}"));
        Assert.True(JsonNode.DeepEquals(v1, await compatible.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}")));
        using var replay = await compatible.PostAsJsonAsync(MethodsUrl, FirstSave(prepared));
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(v1, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        var changedRaw = prepared.DeepClone();
        changedRaw["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!["weightMg"] = "10.0000";
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", compatible.PostAsJsonAsync(MethodsUrl, FirstSave(changedRaw)));

        var candidate = await ReadPreparationAsync(old, prepared, valid: false);
        AssertIssue(candidate, PreparationUnsupported, PreparationModePath);
        using var byId = await old.PostAsJsonAsync(preparedUrl + "/validate", new { name = "Legacy stripped", configuration = manual });
        AssertIssue((await byId.Content.ReadFromJsonAsync<JsonObject>())!, PreparationUnsupported, PreparationModePath);
        using var oldSave = await old.PutAsJsonAsync(preparedUrl + "/draft", new { expectedDraftVersion = 1, name = "Legacy stripped", configuration = manual });
        Assert.Equal(HttpStatusCode.BadRequest, oldSave.StatusCode);
        AssertIssue((await oldSave.Content.ReadFromJsonAsync<JsonObject>())!, PreparationUnsupported, PreparationModePath);
        using var clientStripped = await compatible.PutAsJsonAsync(preparedUrl + "/draft", new { expectedDraftVersion = 1, name = "Missing marker", configuration = manual });
        Assert.Equal(HttpStatusCode.BadRequest, clientStripped.StatusCode);
        AssertIssue((await clientStripped.Content.ReadFromJsonAsync<JsonObject>())!, "MissingSamplePreparationMode", PreparationModePath);
        foreach (var operation in new[] { "Clone", "SaveAs" })
        {
            using var copy = await old.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Stripped " + operation, configuration = manual,
                origin = new { operation, sourceMethodId = id, sourceDraftVersion = 1 }, newFolder = new { name = "Must not exist" } });
            Assert.Equal(HttpStatusCode.BadRequest, copy.StatusCode);
            AssertIssue((await copy.Content.ReadFromJsonAsync<JsonObject>())!, "MethodPreparedCopyUnavailable", "origin");
        }
        Assert.Empty((await old.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
        Assert.Single(await fixture.ReadDraftVersionsAsync(id));

        var dormant = v1["configuration"]!.DeepClone();
        dormant["sampleTemplate"]!["preparationMode"] = "Concentration";
        dormant["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"] = DissolvedInput("unfinished", null);
        using var disable = await compatible.PutAsJsonAsync(preparedUrl + "/draft", new { expectedDraftVersion = 1, name = "Dormant raw stays exact", configuration = dormant });
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        var v2 = (await disable.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(dormant, v2["configuration"]));
        await AssertCode(HttpStatusCode.Conflict, PreparationUnsupported, old.GetAsync(preparedUrl));
        await AssertCode(HttpStatusCode.Conflict, PreparationUnsupported, old.PutAsJsonAsync(preparedUrl + "/draft",
            new { expectedDraftVersion = 1, name = "Stale legacy", configuration = manual }));
        using var oldPublish = await old.PostAsJsonAsync(preparedUrl + "/revisions", new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, oldPublish.StatusCode);
        Assert.True(oldPublish.Headers.CacheControl?.NoStore);
        var oldPublishConflict = (await oldPublish.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(PreparationUnsupported, (string?)oldPublishConflict["code"]);
        Assert.Null(oldPublishConflict["currentDraft"]);
        using var modernStalePublish = await compatible.PostAsJsonAsync(preparedUrl + "/revisions",
            new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, modernStalePublish.StatusCode);
        Assert.True(JsonNode.DeepEquals(v2["configuration"],
            (await modernStalePublish.Content.ReadFromJsonAsync<JsonObject>())!["currentDraft"]!["configuration"]));
        using var modernPublish = await compatible.PostAsJsonAsync(preparedUrl + "/revisions",
            new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, modernPublish.StatusCode);
        Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(id));
        Coefficients((await ReadPreparationAsync(compatible, v2["configuration"]!))["calibrationPreview"]!.AsObject(), 0, 0.5 / 77);
        Assert.Equal(new long[] { 1, 2 }, (await fixture.ReadDraftVersionsAsync(id)).Select(x => x.Version));
    }

    private static async Task<JsonObject> ReadPreparationAsync(HttpClient client, JsonNode configuration, bool valid = true)
    {
        using var response = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Synthetic preparation preview", configuration });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(valid == result["isValid"]!.GetValue<bool>(), result.ToJsonString());
        return result;
    }

    private static void AssertIssue(JsonObject result, string code, string path) =>
        Assert.Contains(result["issues"]!.AsArray(), issue => (string?)issue!["code"] == code && (string?)issue["field"] == path);
}
