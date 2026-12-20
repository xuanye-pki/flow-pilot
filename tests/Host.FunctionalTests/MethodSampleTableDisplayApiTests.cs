using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    [Fact]
    public async Task SampleTableDisplayRoundTripsWithoutChangingRawRowsOrProcessingIdentity()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var number = Guid.NewGuid();
        var template = new JsonObject
        {
            ["rows"] = JsonSerializer.SerializeToNode(new[]
            {
                new { id = Guid.NewGuid(), sampleId = "Raw", type = "Sample", factor = (string?)"-1.1250000000000000000000001",
                    values = new Dictionary<Guid, string?> { [number] = "0.0250050000010000" } },
                new { id = Guid.NewGuid(), sampleId = "Positive zero", type = "Sample", factor = (string?)"+0.0000",
                    values = new Dictionary<Guid, string?>() },
                new { id = Guid.NewGuid(), sampleId = "Negative zero", type = "Sample", factor = (string?)"-0.0000",
                    values = new Dictionary<Guid, string?>() },
                new { id = Guid.NewGuid(), sampleId = "Missing", type = "Blank", factor = (string?)null,
                    values = new Dictionary<Guid, string?> { [number] = null } },
            }),
            ["columns"] = JsonSerializer.SerializeToNode(new[]
            {
                new { id = number, name = "Optical path", kind = "DataEntry", fieldType = "Number", unit = "mm", choices = Array.Empty<string>() },
            }),
        };
        var configuration = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        configuration["sampleTemplate"] = template;
        var rawRows = template["rows"]!.DeepClone();
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Original", configuration });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var original = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(original["configuration"]!["sampleTemplate"]!["display"]);
        var url = MethodsUrl + "/" + original["methodId"]!.GetValue<Guid>();

        var display = JsonNode.Parse($$"""
            { "columns": [
              { "columnId": "sampleId" }, { "columnId": "{{number:D}}", "precisionMode": "DecimalPlaces", "digits": 2 },
              { "columnId": "description", "hidden": true },
              { "columnId": "factor", "hidden": true, "precisionMode": "SignificantFigures", "digits": 9 }
            ] }
            """)!;
        template["display"] = display;
        using var validated = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Display only", configuration });
        Assert.Equal(HttpStatusCode.OK, validated.StatusCode);
        var validation = (await validated.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(validation["isValid"]!.GetValue<bool>(), validation.ToJsonString());
        using var updated = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = "Display only", configuration });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        await fixture.StopAsync();
        await using var restarted = await fixture.ReopenAsync();
        using var reopen = restarted.CreateClient();
        var reloaded = (await reopen.GetFromJsonAsync<JsonObject>(url))!;
        var reloadedTemplate = reloaded["configuration"]!["sampleTemplate"]!;
        Assert.True(JsonNode.DeepEquals(display, reloadedTemplate["display"]));
        var afterRows = reloadedTemplate["rows"]!.AsArray();
        Assert.Equal(rawRows.AsArray().Select(row => row!["id"]!.GetValue<Guid>()), afterRows.Select(row => row!["id"]!.GetValue<Guid>()));
        Assert.True(JsonNode.DeepEquals(original["configuration"]!["sampleTemplate"]!["rows"], reloadedTemplate["rows"]));
        Assert.Equal("-1.1250000000000000000000001", afterRows[0]!["factor"]!.GetValue<string>());
        Assert.Equal("+0.0000", afterRows[1]!["factor"]!.GetValue<string>());
        Assert.Equal("-0.0000", afterRows[2]!["factor"]!.GetValue<string>());
        Assert.Null(afterRows[3]!["factor"]);
        Assert.Equal("0.0250050000010000", afterRows[0]!["values"]![number.ToString()]!.GetValue<string>());
        Assert.True(afterRows[3]!["values"]!.AsObject().ContainsKey(number.ToString()));
        Assert.Null(afterRows[3]!["values"]![number.ToString()]);
        Assert.True(JsonNode.DeepEquals(original["configuration"]!["acquisition"], reloaded["configuration"]!["acquisition"]));
        Assert.True(JsonNode.DeepEquals(original["processingRevision"], reloaded["processingRevision"]));
        Assert.Equal(2, reloaded["draftVersion"]!.GetValue<int>());

        template["columns"] = new JsonArray();
        foreach (var row in template["rows"]!.AsArray())
            row!["values"] = new JsonObject();
        using var rejected = await reopen.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 2, name = "Stale", configuration });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var issues = (await rejected.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray();
        Assert.Contains(issues, issue => issue!["field"]!.GetValue<string>() == "configuration.sampleTemplate.display.columns[1].columnId");
        var after = (await reopen.GetFromJsonAsync<JsonObject>(url))!;
        Assert.True(JsonNode.DeepEquals(reloadedTemplate, after["configuration"]!["sampleTemplate"]));
        Assert.Equal(2, after["draftVersion"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("WavelengthProgram", """{"wavelengths":[{"id":"256cd25f-691e-46f0-a445-d811f32aac94","wavelengthNm":320.15}]}""")]
    [InlineData("ThermalDenaturation", """{"wavelengthNm":260.125,"ramp":[{"id":"256cd25f-691e-46f0-a445-d811f32aac94","startTemperatureC":25,"targetTemperatureC":45,"rampRateCPerMin":2,"intervalTemperatureC":1,"toleranceTemperatureC":0.1,"waitSeconds":0,"holdSeconds":0,"cycles":1}]}""")]
    public async Task SampleTableDisplayValidatesHiddenFactorInEligibleOfflineDrafts(string type, string fields)
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var configuration = JsonNode.Parse(fields)!.AsObject();
        configuration["methodType"] = type;
        configuration["schemaVersion"] = 1;
        configuration["instrumentModel"] = "Lambda 365+";
        configuration["sampleTemplate"] = JsonNode.Parse("""
            { "rows": [], "columns": [], "display": { "columns": [{ "columnId": "factor", "hidden": true }] } }
            """);
        using var validated = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = type, configuration });
        Assert.Equal(HttpStatusCode.OK, validated.StatusCode);
        var validation = (await validated.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(validation["isValid"]!.GetValue<bool>(), validation.ToJsonString());
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }

    [Fact]
    public async Task SampleTableDisplayRejectsIncompatibleIdentifiersMandatoryColumnsAndPrecision()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var wavelength = Guid.NewGuid();
        var required = Guid.NewGuid();
        var configuration = new
        {
            methodType = "WavelengthQuant", schemaVersion = 1, instrumentModel = "Lambda 365",
            wavelengths = new[] { new { id = wavelength, wavelengthNm = 270 } }, analyticalWavelengthId = wavelength,
            sampleTemplate = JsonNode.Parse($$"""
                {
                  "rows": [], "columns": [{ "id": "{{required:D}}", "name": "Required custom",
                                            "kind": "DataEntry", "fieldType": "Text", "required": true, "choices": [] }],
                  "display":{"columns":[
                    {"columnId":"concentration","hidden":true,"precisionMode":"SignificantFigures","digits":0},
                    {"columnId":"description","precisionMode":"DecimalPlaces","digits":10},
                    {"columnId":"sampleId","hidden":true},
                    {"columnId":"type","hidden":true},
                    {"columnId":"type"},
                    {"columnId":"factor"},
                    {"columnId":"{{required:D}}","hidden":true}
                  ]}
                }
                """),
        };
        using var validated = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Invalid display", configuration });
        Assert.Equal(HttpStatusCode.OK, validated.StatusCode);
        var validation = (await validated.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.False(validation["isValid"]!.GetValue<bool>());
        var fields = validation["issues"]!.AsArray().Select(x => x!["field"]!.GetValue<string>()).ToArray();
        foreach (var suffix in new[] { "[0].hidden", "[0].digits", "[1].precisionMode", "[1].digits", "[2].hidden",
                     "[3].hidden", "[4].columnId", "[5].columnId", "[6].hidden" })
            Assert.Contains("configuration.sampleTemplate.display.columns" + suffix, fields);

        using var failed = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Invalid display", configuration });
        Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }
}
