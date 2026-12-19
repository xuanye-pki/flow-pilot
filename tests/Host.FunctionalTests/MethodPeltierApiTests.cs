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
        configuration["sampleTemplate"] = new JsonObject
        {
            ["rows"] = new JsonArray(zero, exact, incomplete, Row("Default")),
            ["columns"] = new JsonArray(),
        };

        const string name = "Routine targets";
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name, configuration });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var url = MethodsUrl + "/" + createdBody["methodId"]!.GetValue<Guid>();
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
        Assert.False(rows[3]!.AsObject().ContainsKey("targetTemperatureCOverride"));
        Assert.Equal(incomplete["id"]!.GetValue<Guid>(), rows[2]!["id"]!.GetValue<Guid>());
    }
}
