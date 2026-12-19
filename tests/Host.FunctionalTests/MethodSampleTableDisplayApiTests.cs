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
                new { id = Guid.NewGuid(), sampleId = "Raw", type = "Sample", factor = "1.1250",
                    values = new Dictionary<Guid, string?> { [number] = "0.0250050000010000" } },
                new { id = Guid.NewGuid(), sampleId = "Missing", type = "Blank", factor = "1",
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
              { "columnId": "factor", "precisionMode": "SignificantFigures", "digits": 9 }
            ] }
            """)!;
        template["display"] = display;
        using var updated = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = "Display only", configuration });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        using var reopen = fixture.CreateClient();
        var reloaded = (await reopen.GetFromJsonAsync<JsonObject>(url))!;
        var reloadedTemplate = reloaded["configuration"]!["sampleTemplate"]!;
        Assert.True(JsonNode.DeepEquals(display, reloadedTemplate["display"]));
        var afterRows = reloadedTemplate["rows"]!.AsArray();
        Assert.Equal(rawRows.AsArray().Select(row => row!["id"]!.GetValue<Guid>()), afterRows.Select(row => row!["id"]!.GetValue<Guid>()));
        Assert.Equal("1.1250", afterRows[0]!["factor"]!.GetValue<string>());
        Assert.Equal("0.0250050000010000", afterRows[0]!["values"]![number.ToString()]!.GetValue<string>());
        Assert.True(afterRows[1]!["values"]!.AsObject().ContainsKey(number.ToString()));
        Assert.Null(afterRows[1]!["values"]![number.ToString()]);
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
        var after = (await client.GetFromJsonAsync<JsonObject>(url))!;
        Assert.True(JsonNode.DeepEquals(reloadedTemplate, after["configuration"]!["sampleTemplate"]));
        Assert.Equal(2, after["draftVersion"]!.GetValue<int>());
    }

    [Fact]
    public async Task SampleTableDisplayRejectsIncompatibleIdentifiersMandatoryColumnsAndPrecision()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var wavelength = Guid.NewGuid();
        var configuration = new
        {
            methodType = "WavelengthQuant", schemaVersion = 1, instrumentModel = "Lambda 365",
            wavelengths = new[] { new { id = wavelength, wavelengthNm = 270 } }, analyticalWavelengthId = wavelength,
            sampleTemplate = JsonNode.Parse("""
                {
                  "rows": [], "columns": [],
                  "display":{"columns":[
                    {"columnId":"concentration","hidden":true,"precisionMode":"SignificantFigures","digits":0},
                    {"columnId":"description","precisionMode":"DecimalPlaces","digits":10},
                    {"columnId":"sampleId","hidden":true},
                    {"columnId":"type","hidden":true},
                    {"columnId":"type"},
                    {"columnId":"factor"}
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
                     "[3].hidden", "[4].columnId", "[5].columnId" })
            Assert.Contains("configuration.sampleTemplate.display.columns" + suffix, fields);

        using var failed = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Invalid display", configuration });
        Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }
}
