using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    private const string DilutionHeader = "X-FlowPilot-Quant-Dilution";

    private static void EnableDilution(HttpClient client)
    {
        client.DefaultRequestHeaders.Add(PreparationHeader, "1");
        client.DefaultRequestHeaders.Add(DilutionHeader, "1");
    }

    private static JsonObject DilutionInput(string? aliquot, string? final) => new()
    {
        ["aliquotVolumeMl"] = aliquot, ["finalVolumeMl"] = final,
    };

    private static JsonObject DilutedConfiguration(bool discrete, out Guid firstId, out Guid secondId)
    {
        var config = DissolvedConfiguration(discrete, out firstId, out secondId);
        var template = config["sampleTemplate"]!;
        template["preparationMode"] = "DissolvedAndDilution";
        template["rows"]![0]!["dissolvedSolid"]!["dilution"] = DilutionInput("002.50000", "5.0000");
        template["rows"]![1]!["dissolvedSolid"]!["dilution"] = DilutionInput("2.5", "5.0");
        return config;
    }

    [FolderDeleteAcceptanceFact]
    public async Task DissolvedAndDilutionBothQuantTypesFitTheSameDerivedLevelsButKeepOriginalMeasurementTextAndReceipt()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        using var v1 = ReceiptClient(fixture, "tenant-a");
        v1.DefaultRequestHeaders.Add(PreparationHeader, "1");
        var caps = (await v1.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/capabilities/lambda35-peak"))!;
        Assert.Equal(1, (int?)caps["quantDissolvedSolidPreparationVersion"]);
        Assert.Equal(1, (int?)caps["quantDissolvedAndDilutionPreparationVersion"]);

        var expected = new List<(string Url, JsonNode Configuration)>();
        foreach (var discrete in new[] { false, true })
        {
            var combined = DilutedConfiguration(discrete, out var first, out var second);
            var firstSave = await ReadPreparationAsync(client, combined);
            Assert.Equal("1", (string?)firstSave["effectiveSampleConcentrations"]![first.ToString()]);
            Assert.Equal("2", (string?)firstSave["effectiveSampleConcentrations"]![second.ToString()]);
            Coefficients(firstSave["calibrationPreview"]!.AsObject(), 0, 0.5);

            var direct = combined.DeepClone();
            direct["sampleTemplate"]!["preparationMode"] = "DissolvedSolid";
            foreach (var row in direct["sampleTemplate"]!["rows"]!.AsArray())
                row!["dissolvedSolid"]!.AsObject().Remove("dilution");
            Coefficients((await ReadPreparationAsync(v1, direct))["calibrationPreview"]!.AsObject(), 0, 0.25);
            Coefficients((await ReadPreparationAsync(client, direct))["calibrationPreview"]!.AsObject(), 0, 0.25);

            var single = combined.DeepClone();
            single["calibration"]!["type"] = "SingleStandard";
            single["calibration"]!["standardLevel"] = "2.000";
            single["calibration"]!["standards"]![1]!["response"] = null;
            var pending = await ReadPreparationAsync(client, single);
            Assert.Equal("2", (string?)pending["effectiveSampleConcentrations"]![second.ToString()]);
            Assert.Equal("IncompleteStandards", (string?)pending["calibrationPreview"]!["status"]);
            Assert.Empty(pending["calibrationPreview"]!["points"]!.AsArray());

            var requestId = Guid.NewGuid();
            var name = "Synthetic dilution " + discrete;
            object Create(JsonNode payload) => new { requestId, name, configuration = payload };
            using var created = await client.PostAsJsonAsync(MethodsUrl, Create(combined));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var v1OfMethod = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
            var id = v1OfMethod["methodId"]!.GetValue<Guid>();
            var config = v1OfMethod["configuration"]!;
            var url = $"{MethodsUrl}/{id}";
            var receiptUrl = $"{MethodsUrl}/commands/create/{requestId}";

            Assert.Equal("77.000", (string?)config["sampleTemplate"]!["rows"]![0]!["concentration"]);
            Assert.True(JsonNode.DeepEquals(combined["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"],
                config["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]));
            Assert.Equal(new[] { first, second },
                config["sampleTemplate"]!["rows"]!.AsArray().Select(row => row!["id"]!.GetValue<Guid>()));
            await AssertCode(HttpStatusCode.Conflict, PreparationUnsupported, v1.GetAsync(receiptUrl));
            Assert.True(JsonNode.DeepEquals(v1OfMethod, await client.GetFromJsonAsync<JsonObject>(receiptUrl)));
            using var replay = await client.PostAsJsonAsync(MethodsUrl, Create(combined));
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(v1OfMethod, await replay.Content.ReadFromJsonAsync<JsonObject>()));

            var changed = combined.DeepClone();
            changed["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!["dilution"]!["aliquotVolumeMl"] = "2.5";
            await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", client.PostAsJsonAsync(MethodsUrl, Create(changed)));

            using var renamed = await client.PutAsJsonAsync($"{url}/draft", new { expectedDraftVersion = 1, name = name + " renamed", configuration = config });
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
            Assert.True(JsonNode.DeepEquals(config, (await renamed.Content.ReadFromJsonAsync<JsonObject>())!["configuration"]));
            var drafts = await fixture.ReadDraftVersionsAsync(id);
            Assert.Equal(2, Assert.Single(drafts).Version);
            Assert.All(drafts, row => Assert.True(JsonNode.DeepEquals(config["sampleTemplate"], JsonNode.Parse(row.Configuration)!["sampleTemplate"])));
            using var disallowed = await client.PostAsJsonAsync($"{url}/revisions", new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.Created, disallowed.StatusCode);
            Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(id));
            Assert.Empty(await fixture.ReadDraftVersionsAsync(id));
            expected.Add((url, config));
        }
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a");
        EnableDilution(fresh);
        foreach (var (url, config) in expected)
        {
            var detail = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
            Assert.True(JsonNode.DeepEquals(config, detail["configuration"]));
            Coefficients((await ReadPreparationAsync(fresh, detail["configuration"]!))["calibrationPreview"]!.AsObject(), 0, 0.5);
        }
    }

    [FolderDeleteAcceptanceFact]
    public async Task DissolvedAndDilutionUsesOneRoundingAndRejectsUnsafeFinalConcentrationAndInvalidLeaf()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        EnableDilution(client);
        var config = DilutedConfiguration(false, out var first, out var second);
        const string max = "79228162514264337593543950335";
        const string smallest = "0.0000000000000000000000000001";

        (JsonNode candidate, JsonObject input) Raw(string? mass, string? preparation, string? aliquot, string? final)
        {
            var candidate = config.DeepClone();
            var input = DissolvedInput(mass, preparation);
            input["dilution"] = DilutionInput(aliquot, final);
            candidate["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"] = input;
            return (candidate, input);
        }
        foreach (var (mass, preparation, aliquot, final, want) in new[] {
            (max, ".001", ".001", "1", max),
            ("1e-28", "2", "2", "1", smallest),
            ("3e-28", "4", "1", "1", smallest),
            ("1", "3", "1", "1", "0.3333333333333333333333333333"),
            ("3e-28", "1", "1", "2", "0.0000000000000000000000000002"),
            ("10", "5", "999999.99", "999999.99", "2"),
        })
        {
            var result = await ReadPreparationAsync(client, Raw(mass, preparation, aliquot, final).candidate);
            Assert.Equal(want, (string?)result["effectiveSampleConcentrations"]![first.ToString()]);
        }
        foreach (var (mass, preparation, aliquot, final, leaf, code) in new (string?, string?, string?, string?, string, string)[] {
            (max, "1", "2", "1", "finalVolumeMl", "SamplePreparationConcentrationOutOfRange"),
            ("1e-28", "1", "1", "2", "finalVolumeMl", "SamplePreparationConcentrationOutOfRange"),
            ("1e-28", "1", "1", "4", "finalVolumeMl", "SamplePreparationConcentrationOutOfRange"),
            ("10", "5", null, "5", "aliquotVolumeMl", "MissingSamplePreparationInput"),
            ("10", "5", "5", "", "finalVolumeMl", "MissingSamplePreparationInput"),
            ("10", "5", "-1", "1", "aliquotVolumeMl", "InvalidSamplePreparationInput"),
            ("10", "5", "1000000", "1", "aliquotVolumeMl", "InvalidSamplePreparationInput"),
            ("10", "5", "1", "Infinity", "finalVolumeMl", "InvalidSamplePreparationInput"),
            ("10", "5", "1", "1e-29", "finalVolumeMl", "InvalidSamplePreparationInput"),
        })
        {
            var result = await ReadPreparationAsync(client, Raw(mass, preparation, aliquot, final).candidate, valid: false);
            AssertIssue(result, code, $"configuration.sampleTemplate.rows[0].dissolvedSolid.dilution.{leaf}");
            Assert.False(result["effectiveSampleConcentrations"]!.AsObject().ContainsKey(first.ToString()));
            Assert.Equal("2", (string?)result["effectiveSampleConcentrations"]![second.ToString()]);
            Assert.Null(result["calibrationPreview"]);
        }
        // 0.75e-28 rounds once to the smallest positive Decimal and has a fit point.
        // 0.5e-28 is an exact tie to zero and must neither fit nor replace that stored draft.
        var roundsUp = Raw("3e-28", "4", "1", "1").candidate;
        var smallPreview = await ReadPreparationAsync(client, roundsUp);
        Coefficients(smallPreview["calibrationPreview"]!.AsObject(), 0.5, 0.25);
        var smallPoint = smallPreview["calibrationPreview"]!["points"]!.AsArray().Single(point => (Guid?)point!["rowId"] == first);
        // The authority's projected concentration text above is exact; plot points are doubles.
        Assert.InRange(smallPoint!["concentration"]!.GetValue<double>() / 1e-28, 1 - 1e-15, 1 + 1e-15);
        using var savedSmall = await client.PostAsJsonAsync(MethodsUrl,
            new { requestId = Guid.NewGuid(), name = "Positive rounded boundary", configuration = roundsUp });
        Assert.Equal(HttpStatusCode.Created, savedSmall.StatusCode);
        var smallDetail = (await savedSmall.Content.ReadFromJsonAsync<JsonObject>())!;
        var smallId = smallDetail["methodId"]!.GetValue<Guid>();
        var rawSmall = smallDetail["configuration"]!["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!;
        Assert.Equal("3e-28", (string?)rawSmall["weightMg"]);
        Assert.Equal("4", (string?)rawSmall["preparationVolumeMl"]);
        using var zeroTie = await client.PutAsJsonAsync($"{MethodsUrl}/{smallId}/draft",
            new { expectedDraftVersion = 1, name = "Not a positive concentration", configuration = Raw("1e-28", "1", "1", "2").candidate });
        Assert.Equal(HttpStatusCode.BadRequest, zeroTie.StatusCode);
        AssertIssue((await zeroTie.Content.ReadFromJsonAsync<JsonObject>())!, "SamplePreparationConcentrationOutOfRange",
            "configuration.sampleTemplate.rows[0].dissolvedSolid.dilution.finalVolumeMl");
        Assert.Single(await fixture.ReadDraftVersionsAsync(smallId));
        var persistedSmall = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{smallId}"))!;
        Assert.True(JsonNode.DeepEquals(rawSmall, persistedSmall["configuration"]!["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]));

        var foreign = Raw("10", "5", "1", "2");
        foreign.input["dilution"]!["unrecognized"] = "1";
        using var unknown = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Foreign input", configuration = foreign.candidate });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        var incomplete = config.DeepClone();
        incomplete["sampleTemplate"]!["rows"]!.AsArray().Add(new JsonObject { ["id"] = Guid.NewGuid(), ["sampleId"] = "Blank", ["type"] = "Blank", ["values"] = new JsonObject() });
        incomplete["sampleTemplate"]!["rows"]!.AsArray().Add(new JsonObject { ["id"] = Guid.NewGuid(), ["sampleId"] = "Sample", ["type"] = "Sample", ["values"] = new JsonObject() });
        await ReadPreparationAsync(client, incomplete);
        incomplete["sampleTemplate"]!["rows"]!.AsArray().Add(new JsonObject {
            ["id"] = Guid.NewGuid(), ["sampleId"] = "Control", ["type"] = "Control", ["values"] = new JsonObject(),
            ["dissolvedSolid"] = DissolvedInput("1", "1"),
        });
        var missingControl = await ReadPreparationAsync(client, incomplete, valid: false);
        Assert.Equal(2, missingControl["issues"]!.AsArray().Count);
        AssertIssue(missingControl, "MissingSamplePreparationInput", "configuration.sampleTemplate.rows[4].dissolvedSolid.dilution.aliquotVolumeMl");
    }

    [FolderDeleteAcceptanceFact]
    public async Task DissolvedAndDilutionOlderV1CannotReadOrOverwriteEvenDormantDilutionAndOriginalV1ReceiptRemainsReadable()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var v2 = ReceiptClient(fixture, "tenant-a");
        EnableDilution(v2);
        using var v1 = ReceiptClient(fixture, "tenant-a");
        v1.DefaultRequestHeaders.Add(PreparationHeader, "1");
        using var dilutionOnly = ReceiptClient(fixture, "tenant-a");
        dilutionOnly.DefaultRequestHeaders.Add(DilutionHeader, "1");

        var combined = DilutedConfiguration(true, out _, out _);
        var pure = combined.DeepClone();
        pure["sampleTemplate"]!["preparationMode"] = "DissolvedSolid";
        foreach (var row in pure["sampleTemplate"]!["rows"]!.AsArray())
            row!["dissolvedSolid"]!.AsObject().Remove("dilution");

        AssertIssue(await ReadPreparationAsync(v1, combined, valid: false), PreparationUnsupported, PreparationModePath);
        AssertIssue(await ReadPreparationAsync(dilutionOnly, combined, valid: false), PreparationUnsupported, PreparationModePath);
        using var refusedCreate = await v1.PostAsJsonAsync(MethodsUrl,
            new { requestId = Guid.NewGuid(), name = "V1 cannot create V2", configuration = combined });
        Assert.Equal(HttpStatusCode.BadRequest, refusedCreate.StatusCode);
        AssertIssue((await refusedCreate.Content.ReadFromJsonAsync<JsonObject>())!, PreparationUnsupported, PreparationModePath);

        var originalRequest = new { requestId = Guid.NewGuid(), name = "Earlier V1 draft", configuration = pure };
        using var original = await v1.PostAsJsonAsync(MethodsUrl, originalRequest);
        Assert.Equal(HttpStatusCode.Created, original.StatusCode);
        var v1Detail = (await original.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = v1Detail["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{id}";
        var v1ReceiptPath = $"{MethodsUrl}/commands/create/{originalRequest.requestId}";
        Assert.False(v1Detail["configuration"]!["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!.AsObject().ContainsKey("dilution"));
        Assert.True(JsonNode.DeepEquals(v1Detail, await v1.GetFromJsonAsync<JsonObject>(url)));

        var dormant = pure.DeepClone();
        dormant["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!["dilution"] = DilutionInput(null, null);
        AssertIssue(await ReadPreparationAsync(v1, dormant, valid: false), PreparationUnsupported, PreparationModePath);
        Coefficients((await ReadPreparationAsync(v2, dormant))["calibrationPreview"]!.AsObject(), 0, 0.25);
        using var optIn = await v2.PutAsJsonAsync($"{url}/draft",
            new { expectedDraftVersion = 1, name = "Pure Solid with dormant typed dilution", configuration = dormant });
        Assert.Equal(HttpStatusCode.OK, optIn.StatusCode);
        var dormantDetail = (await optIn.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("DissolvedSolid", (string?)dormantDetail["configuration"]!["sampleTemplate"]!["preparationMode"]);
        var rawDormant = dormantDetail["configuration"]!["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!["dilution"];
        Assert.True(JsonNode.DeepEquals(DilutionInput(null, null), rawDormant));
        Assert.True(JsonNode.DeepEquals(v1Detail, await v1.GetFromJsonAsync<JsonObject>(v1ReceiptPath)));
        using var replay = await v1.PostAsJsonAsync(MethodsUrl, originalRequest);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(v1Detail, await replay.Content.ReadFromJsonAsync<JsonObject>()));

        foreach (var expectation in new[] { 2L, 1L })
        {
            using var save = await v1.PutAsJsonAsync($"{url}/draft",
                new { expectedDraftVersion = expectation, name = "Old marked overwrite", configuration = pure });
            var body = (await save.Content.ReadFromJsonAsync<JsonObject>())!;
            if (expectation == 2)
            {
                Assert.Equal(HttpStatusCode.BadRequest, save.StatusCode);
                AssertIssue(body, PreparationUnsupported, PreparationModePath);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
                Assert.True(save.Headers.CacheControl?.NoStore);
                Assert.Equal(PreparationUnsupported, (string?)body["code"]);
                Assert.False(body.ContainsKey("currentDraft"));
            }
        }
        using var get = await v1.GetAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, get.StatusCode);
        Assert.True(get.Headers.CacheControl?.NoStore);
        Assert.False((await get.Content.ReadFromJsonAsync<JsonObject>())!.ContainsKey("configuration"));
        using var guardedValidation = await v1.PostAsJsonAsync($"{url}/validate", new { name = "Old prepared candidate", configuration = pure });
        Assert.Equal(HttpStatusCode.OK, guardedValidation.StatusCode);
        AssertIssue((await guardedValidation.Content.ReadFromJsonAsync<JsonObject>())!, PreparationUnsupported, PreparationModePath);
        using var stalePublish = await v1.PostAsJsonAsync($"{url}/revisions", new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, stalePublish.StatusCode);
        Assert.True(stalePublish.Headers.CacheControl?.NoStore);
        var refusedPublish = (await stalePublish.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(PreparationUnsupported, (string?)refusedPublish["code"]);
        Assert.False(refusedPublish.ContainsKey("currentDraft"));
        Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(id));

        var manualDormant = dormantDetail["configuration"]!.DeepClone();
        manualDormant["sampleTemplate"]!["preparationMode"] = "Concentration";
        manualDormant["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!["dilution"]!["finalVolumeMl"] = "unfinished";
        using var manual = await v2.PutAsJsonAsync($"{url}/draft",
            new { expectedDraftVersion = 2, name = "Manual with dormant raw text", configuration = manualDormant });
        Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
        Assert.True(JsonNode.DeepEquals(manualDormant, (await manual.Content.ReadFromJsonAsync<JsonObject>())!["configuration"]));
        await AssertCode(HttpStatusCode.Conflict, PreparationUnsupported, v1.GetAsync(url));
        Coefficients((await ReadPreparationAsync(v2, manualDormant))["calibrationPreview"]!.AsObject(), 0, 0.5 / 77);
        Assert.Equal(new long[] { 3 }, (await fixture.ReadDraftVersionsAsync(id)).Select(row => row.Version));
    }
}
