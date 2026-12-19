using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    [FolderDeleteAcceptanceFact]
    public async Task ThermalRampRetainsStableIdentityOrderAndUnitsAfterReopenAndCannotPublish()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var heating = Stage(-5m, 100m, 100m, 105m, .1m, 3600m, 0m, 100);
        var cooling = Stage(100m, -5m, 2.375m, 1.125m, .375m, 30.625m, .98m, 2);
        var input = Thermal("Lambda 365+", heating.DeepClone(), cooling.DeepClone());

        using var rejectedModel = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Peak model denial", configuration = Thermal("Lambda 35 Peak", heating.DeepClone()),
        });
        await ThermalIssue(rejectedModel, "configuration.methodType", HttpStatusCode.BadRequest);

        using var created = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Offline temperature program", configuration = input,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var first = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(first["acquisitionType"]);
        Assert.True(JsonNode.DeepEquals(input, first["configuration"]));
        var method = first["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{method}";

        var later = Thermal("Lambda 365+", cooling.DeepClone(), heating.DeepClone());
        using var accepted = await client.PutAsJsonAsync(url + "/draft",
            new { expectedDraftVersion = 1, name = "Reordered offline program", configuration = later });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        await using var reopened = await fixture.ReopenAsync();
        using var freshClient = reopened.CreateClient();
        var after = (await freshClient.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal(2, after["draftVersion"]!.GetValue<long>());
        Assert.Null(after["acquisitionType"]);
        Assert.True(JsonNode.DeepEquals(later, after["configuration"]));
        Assert.Equal(cooling["id"]!.GetValue<Guid>(), after["configuration"]!["ramp"]![0]!["id"]!.GetValue<Guid>());
        Assert.Equal(30.625m, after["configuration"]!["ramp"]![0]!["waitSeconds"]!.GetValue<decimal>());
        Assert.Equal(.98m, after["configuration"]!["ramp"]![0]!["holdSeconds"]!.GetValue<decimal>());
        Assert.Equal(2, (await fixture.ReadDraftVersionsAsync(method)).Count);

        using var publication = await freshClient.PostAsJsonAsync(url + "/revisions",
            new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, publication.StatusCode);
        var refusal = (await publication.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Contains(refusal["issues"]!.AsArray(), item => item?["code"]?.GetValue<string>() == "MethodExecutionUnavailable");
        Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(method));
    }

    [FolderDeleteAcceptanceFact]
    public async Task ThermalRampDirectValidationRejectsReferenceViolationsWithoutWritingDrafts()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        (string Field, string Value)[] invalid =
        [
            ("startTemperatureC", "-5.001"), ("targetTemperatureC", "100.001"),
            ("rampRateCPerMin", "0"), ("rampRateCPerMin", "100.001"),
            ("intervalTemperatureC", "0"), ("intervalTemperatureC", "75.01"),
            ("toleranceTemperatureC", "0.099"), ("toleranceTemperatureC", "1"),
            ("waitSeconds", "-0.001"), ("holdSeconds", "3600.01"),
            ("cycles", "0"), ("cycles", "101"), ("startTemperatureC", "null"),
        ];

        foreach (var (field, value) in invalid)
        {
            var row = Stage(25, 100, 1, 1, .2m, 0, 0, 1);
            row[field] = JsonNode.Parse(value);
            using var response = await client.PostAsJsonAsync(MethodsUrl, new
            {
                requestId = Guid.NewGuid(), name = "Invalid temperature program", configuration = Thermal("Lambda 45", row),
            });
            await ThermalIssue(response, $"configuration.ramp[0].{field}", HttpStatusCode.BadRequest);
        }

        var repeated = Stage(50, 25, 1, 1, .1m, 0, 0, 1);
        using var duplicates = await client.PostAsJsonAsync(MethodsUrl + "/validate", new
        {
            name = "Duplicate stage", configuration = Thermal("Lambda 365", repeated, repeated.DeepClone()),
        });
        await ThermalIssue(duplicates, "configuration.ramp[1].id", HttpStatusCode.OK);
        using var equalEndpoints = await client.PostAsJsonAsync(MethodsUrl + "/validate", new
        {
            name = "Zero temperature span", configuration = Thermal("Lambda 365", Stage(25, 25, 1, 1, .1m, 0, 0, 1)),
        });
        await ThermalIssue(equalEndpoints, "configuration.ramp[0].intervalTemperatureC", HttpStatusCode.OK);

        using var noStages = await client.PostAsJsonAsync(MethodsUrl + "/validate", new
        {
            name = "No stages", configuration = Thermal("Lambda 365"),
        });
        await ThermalIssue(noStages, "configuration.ramp", HttpStatusCode.OK);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }

    private static JsonObject Thermal(string model, params JsonNode[] rows) => new()
    {
        ["methodType"] = "ThermalDenaturation", ["schemaVersion"] = 1,
        ["instrumentModel"] = model, ["wavelengthNm"] = 260.125m, ["ramp"] = new JsonArray(rows),
    };

    private static JsonObject Stage(decimal start, decimal end, decimal rate, decimal interval, decimal tolerance,
        decimal waitSeconds, decimal holdSeconds, int cycles) => new()
    {
        ["id"] = Guid.NewGuid(), ["startTemperatureC"] = start, ["targetTemperatureC"] = end,
        ["rampRateCPerMin"] = rate, ["intervalTemperatureC"] = interval, ["toleranceTemperatureC"] = tolerance,
        ["waitSeconds"] = waitSeconds, ["holdSeconds"] = holdSeconds, ["cycles"] = cycles,
    };

    private static async Task ThermalIssue(HttpResponseMessage response, string path, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Contains(error["issues"]!.AsArray(), issue => issue?["field"]?.GetValue<string>() == path);
    }
}
