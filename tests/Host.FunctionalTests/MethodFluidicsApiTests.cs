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
}
