using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodWavelengthProgramApiTests : MethodApiTestBase
{
    private static JsonObject WavelengthProgramConfig(
        object[] wavelengths,
        string model = "Lambda 365+",
        object? optics = null,
        object? cycles = null,
        bool use100Baseline = false,
        bool use0Baseline = false,
        object? baselineCorrection = null,
        object? processing = null)
    {
        var configuration = new JsonObject
        {
            ["methodType"] = "WavelengthProgram",
            ["schemaVersion"] = 1,
            ["instrumentModel"] = model,
            ["wavelengths"] = JsonSerializer.SerializeToNode(wavelengths, JsonSerializerOptions.Web),
        };
        if (optics is not null) configuration["optics"] = JsonSerializer.SerializeToNode(optics, JsonSerializerOptions.Web);
        if (cycles is not null) configuration["cycles"] = JsonSerializer.SerializeToNode(cycles, JsonSerializerOptions.Web);
        if (use100Baseline) configuration["use100Baseline"] = true;
        if (use0Baseline) configuration["use0Baseline"] = true;
        if (baselineCorrection is not null) configuration["baselineCorrection"] = JsonSerializer.SerializeToNode(baselineCorrection, JsonSerializerOptions.Web);
        if (processing is not null) configuration["processing"] = JsonSerializer.SerializeToNode(processing, JsonSerializerOptions.Web);
        return configuration;
    }

    [FolderDeleteAcceptanceFact]
    public async Task WavelengthProgramRoundTripsOrderIdsOpticsCyclesBaselinesAndPublishesImmutableRevisions()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var w1 = new { id = Guid.NewGuid(), wavelengthNm = 260m };
        var w2 = new { id = Guid.NewGuid(), wavelengthNm = 280.125m };
        var w3 = new { id = Guid.NewGuid(), wavelengthNm = 320m };
        var optics = new { measurementMode = "Absorbance", slitBandwidthNm = 1m, uvLampEnabled = true, visibleLampEnabled = true, lampSwitchWavelengthNm = 319.2m };
        var cycles = new { count = 3, mode = "Timed", interval = 30d, unit = "s" };
        var baseline = new { collectionType = "AlwaysTaskStart", neverExpire = false, expireUnit = "hours", expireTime = 12 };

        var initialConfig = WavelengthProgramConfig([w1, w2, w3], optics: optics, cycles: cycles, use100Baseline: true, baselineCorrection: baseline);
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Discrete WP", configuration = initialConfig });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var original = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = original["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{id}";
        Assert.Equal("WavelengthProgram", original["methodType"]!.GetValue<string>());
        Assert.Null(original["acquisitionType"]);
        Assert.Equal(319.2m, original["effectiveLampSwitchWavelengthNm"]!.GetValue<decimal>());

        // Reorder rows while preserving IDs.
        var reordered = WavelengthProgramConfig([w3, w1, w2], optics: optics, cycles: cycles, use100Baseline: true, baselineCorrection: baseline);
        using var saved = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = "Discrete WP", configuration = reordered });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        await using var restart = await fixture.ReopenAsync();
        using var fresh = restart.CreateClient();
        var reopened = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal(new[] { w3.id, w1.id, w2.id },
            reopened["configuration"]!["wavelengths"]!.AsArray().Select(row => row!["id"]!.GetValue<Guid>()));
        Assert.Equal(3, reopened["configuration"]!["cycles"]!["count"]!.GetValue<int>());
        Assert.True(reopened["configuration"]!["use100Baseline"]!.GetValue<bool>());
        Assert.Equal(12, reopened["configuration"]!["baselineCorrection"]!["expireTime"]!.GetValue<int>());

        using var pub1 = await fresh.PostAsJsonAsync(url + "/revisions", new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub1.StatusCode);
        var rev1 = (await pub1.Content.ReadFromJsonAsync<JsonObject>())!;
        var rev1Id = rev1["revisionId"]!.GetValue<Guid>();
        Assert.Null(rev1["acquisitionType"]);
        Assert.Null(rev1["parameters"]);

        // Edit from V1 and publish V2; V1 remains immutable.
        var headAfterPub1 = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        using var editFromV1 = await fresh.PostAsJsonAsync(url + "/draft/from-revision", new
        {
            expectedLibraryVersion = headAfterPub1["libraryVersion"]!.GetValue<long>(),
            revisionId = rev1Id,
        });
        Assert.Equal(HttpStatusCode.NoContent, editFromV1.StatusCode);
        var v2Config = WavelengthProgramConfig([w1, w2], optics: optics, cycles: cycles, use100Baseline: true, baselineCorrection: baseline);
        var draftForV2 = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        using var saveV2 = await fresh.PutAsJsonAsync(url + "/draft", new
        {
            expectedDraftVersion = draftForV2["draftVersion"]!.GetValue<long>(),
            name = "Discrete WP V2",
            configuration = v2Config,
        });
        Assert.Equal(HttpStatusCode.OK, saveV2.StatusCode);
        var savedV2 = (await saveV2.Content.ReadFromJsonAsync<JsonObject>())!;
        using var pub2 = await fresh.PostAsJsonAsync(url + "/revisions", new
        {
            expectedDraftVersion = savedV2["draftVersion"]!.GetValue<long>(),
            requestId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.Created, pub2.StatusCode);

        var rev1After = (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/revisions/{rev1Id}"))!;
        Assert.Equal(3, rev1After["configuration"]!["wavelengths"]!.AsArray().Count);
        Assert.Equal("Discrete WP", rev1After["methodName"]!.GetValue<string>());
    }

    [FolderDeleteAcceptanceFact]
    public async Task WavelengthProgramRejectsInvalidWavelengthsOpticsCyclesEnergyBaselineAndProcessingSteps()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var dupId = Guid.NewGuid();

        foreach (var (name, config, expectedField) in new (string, JsonObject, string)[]
        {
            ("Empty wavelengths", WavelengthProgramConfig([]), "configuration.wavelengths"),
            ("Duplicate id", WavelengthProgramConfig([new { id = dupId, wavelengthNm = 260 }, new { id = dupId, wavelengthNm = 280 }]), "configuration.wavelengths[1].id"),
            ("Out of range", WavelengthProgramConfig([new { id = Guid.NewGuid(), wavelengthNm = 1200 }]), "configuration.wavelengths[0].wavelengthNm"),
            ("Invalid cycle", WavelengthProgramConfig([new { id = Guid.NewGuid(), wavelengthNm = 260 }], cycles: new { count = 2, mode = "Timed", interval = 0.5, unit = "s" }), "configuration.cycles.interval"),
            ("Energy baseline", WavelengthProgramConfig([new { id = Guid.NewGuid(), wavelengthNm = 260 }], optics: new { measurementMode = "E1", slitBandwidthNm = 1m, uvLampEnabled = true, visibleLampEnabled = true, lampSwitchWavelengthNm = 319.2m }, use100Baseline: true), "use100Baseline"),
            ("Disallowed pre step", WavelengthProgramConfig([new { id = Guid.NewGuid(), wavelengthNm = 260 }], processing: new { preProcessChain = new[] { new { id = Guid.NewGuid(), type = "Smooth", enabled = true, dependsOn = Array.Empty<Guid>(), parameters = new { width = "5", smoothType = "SavitzkyGolay", overRange = "false" } } }, postProcessChain = Array.Empty<object>() }), "configuration.processing.preProcessChain[0].type"),
            ("Disallowed post step", WavelengthProgramConfig([new { id = Guid.NewGuid(), wavelengthNm = 260 }], processing: new { preProcessChain = Array.Empty<object>(), postProcessChain = new[] { new { id = Guid.NewGuid(), type = "Equation", name = "Eq", enabled = true, dependsOn = Array.Empty<Guid>(), parameters = new { variableName = "r1" } } } }), "configuration.processing.postProcessChain[0].type"),
        })
        {
            using var response = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name, configuration = config });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Contains(body["issues"]!.AsArray(), issue => issue?["field"]?.GetValue<string>() == expectedField);
        }

        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }
}
