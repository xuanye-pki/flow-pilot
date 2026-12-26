using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class ThermalRampApiTests : MethodApiTestBase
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
        Assert.Equal(2, Assert.Single(await fixture.ReadDraftVersionsAsync(method)).Version);

        using var publication = await freshClient.PostAsJsonAsync(url + "/revisions",
            new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publication.StatusCode);
        Assert.Null((await publication.Content.ReadFromJsonAsync<JsonObject>())!["parameters"]);
        Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(method));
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
                requestId = Guid.NewGuid(), name = "Invalid temperature program", configuration = Thermal("Lambda 365", row),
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

    [FolderDeleteAcceptanceFact]
    public async Task ThermalDecimalCompanionKeepsExactRowsAcrossRenameRestartAndCommandReplay()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        var requestId = Guid.NewGuid();
        var a = Stage(25m, 95m, 2.375m, 1m, .2m, 30.625m, 0.0000000000000000000000000001m, 1);
        var b = Stage(25m, 90m, 2.375m, 1m, .2m, 30.625m, 0m, 1);
        var configuration = Thermal("Lambda 365+", a, b);
        var textA = ExactThermalStage(a, "2.3750000000000000000000001", "30.6250000000000000000000001",
            "0.0000000000000000000000000001");
        var textB = ExactThermalStage(b, "2.3750000000000000000000002", "30.6250000000000000000000002", "0");
        const string exactWavelength = "260.125000000000000000000001";
        var precision = new JsonObject { ["wavelengthNm"] = exactWavelength, ["ramp"] = new JsonArray(textB, textA) };
        object Create(JsonObject text) => new { requestId, name = "Exact thermal fixture", configuration, thermalDecimalText = text };
        using var create = await client.PostAsJsonAsync(MethodsUrl, Create(precision));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var original = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = original["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{methodId}";
        Assert.Equal(260.125000000000000000000001m, original["configuration"]!["wavelengthNm"]!.GetValue<decimal>());
        Assert.True(JsonNode.DeepEquals(textA, original["thermalDecimalText"]!["ramp"]![0]));
        Assert.True(JsonNode.DeepEquals(textB, original["thermalDecimalText"]!["ramp"]![1]));

        using var save = await client.PutAsJsonAsync(url + "/draft", new
        {
            expectedDraftVersion = 1, name = "Only rename", configuration, thermalDecimalText = precision,
        });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var updated = (await save.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(original["configuration"], updated["configuration"]));
        Assert.True(JsonNode.DeepEquals(original["thermalDecimalText"], updated["thermalDecimalText"]));

        using var stale = await client.PutAsJsonAsync(url + "/draft", new
        {
            expectedDraftVersion = 1, name = "Stale", configuration, thermalDecimalText = precision,
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var conflict = (await stale.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(updated["thermalDecimalText"], conflict["currentDraft"]!["thermalDecimalText"]));

        await using var reopened = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(reopened, "tenant-a-renamed");
        var after = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        Assert.True(JsonNode.DeepEquals(updated, after));
        var receipt = (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}"))!;
        Assert.True(JsonNode.DeepEquals(original, receipt));
        using var replay = await fresh.PostAsJsonAsync(MethodsUrl, Create(precision));
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(receipt, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        var different = precision.DeepClone().AsObject();
        different["ramp"]![1]!["rampRateCPerMin"] = "2.3750000000000000000000003";
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", fresh.PostAsJsonAsync(MethodsUrl, Create(different)));
        Assert.Equal(new long[] { 2 }, (await reopened.ReadDraftVersionsAsync(methodId)).Select(row => row.Version));
    }

    [FolderDeleteAcceptanceFact]
    public async Task ThermalDecimalCompanionRejectsMalformedValuesAndLeavesLegacyNumericClientsUnchanged()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var a = Stage(0.0000000000000000000000000001m, 100m, 100m, 100m, .2m, 0m, 0m, 1);
        var b = Stage(25m, 95m, 100m, 1m, .2m, 0m, 0m, 1);
        var configuration = Thermal("Lambda 365+", a, b);
        var text = new JsonObject { ["wavelengthNm"] = "260.125", ["ramp"] = new JsonArray(
            ExactThermalStage(a, "100", "0", "0"), ExactThermalStage(b, "100", "0", "0")) };
        using var valid = await client.PostAsJsonAsync(MethodsUrl + "/validate", new
        {
            name = "Exact CLR subtraction boundary", configuration, thermalDecimalText = text,
        });
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        Assert.True((await valid.Content.ReadFromJsonAsync<JsonObject>())!["isValid"]!.GetValue<bool>());

        foreach (var (field, input, path) in new[]
        {
            ("id", Guid.NewGuid().ToString(), "configuration.ramp[1].id"),
            ("id", a["id"]!.GetValue<Guid>().ToString(), "configuration.ramp"),
            ("rampRateCPerMin", "99", "configuration.ramp[1].rampRateCPerMin"),
            ("rampRateCPerMin", "100.000000000000000000000001", "configuration.ramp[1].rampRateCPerMin"),
            ("waitSeconds", "0.00000000000000000000000000001", "configuration.ramp[1].waitSeconds"),
            ("startTemperatureC", null, "configuration.ramp[1].startTemperatureC"),
        })
        {
            var malformed = text.DeepClone().AsObject();
            malformed["ramp"]![1]![field] = input;
            using var bad = await client.PostAsJsonAsync(MethodsUrl, new
            {
                requestId = Guid.NewGuid(), name = "Rejected thermal text", configuration, thermalDecimalText = malformed,
            });
            await ThermalIssue(bad, path, HttpStatusCode.BadRequest);
        }
        using var wrongType = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Wrong type", configuration = MethodTestBody.Scan(ValidParameters()), thermalDecimalText = text,
        });
        await ThermalIssue(wrongType, "configuration.ramp", HttpStatusCode.BadRequest);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);

        var sparse = new JsonObject { ["id"] = Guid.NewGuid(), ["targetTemperatureC"] = 95.125m, ["rampRateCPerMin"] = 2.375m,
            ["holdSeconds"] = null };
        var legacy = Thermal("Lambda 365+", sparse);
        using var create = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Legacy numeric", configuration = legacy });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var detail = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(legacy, detail["configuration"]));
        var projected = detail["thermalDecimalText"]!["ramp"]![0]!.AsObject();
        Assert.Equal("95.125", projected["targetTemperatureC"]!.GetValue<string>());
        Assert.False(projected.ContainsKey("holdSeconds"));
        Assert.False(projected.ContainsKey("startTemperatureC"));
        Assert.False(projected.ContainsKey("cycles"));
        using var save = await client.PutAsJsonAsync($"{MethodsUrl}/{detail["methodId"]!.GetValue<Guid>()}/draft",
            new { expectedDraftVersion = 1, name = "Legacy numeric rename", configuration = legacy });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        Assert.True(JsonNode.DeepEquals(legacy, (await save.Content.ReadFromJsonAsync<JsonObject>())!["configuration"]));
    }

    [FolderDeleteAcceptanceFact]
    public async Task ThermalMultiWavelengthAndOpticsRoundTripAndRejectCycles()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var w1 = new JsonObject { ["id"] = Guid.NewGuid(), ["wavelengthNm"] = 260.125m };
        var w2 = new JsonObject { ["id"] = Guid.NewGuid(), ["wavelengthNm"] = 280.5m };
        var config = Thermal("Lambda 365+", Stage(25, 95, 1, 1, .2m, 10, 20, 2));
        config["wavelengths"] = new JsonArray(w1, w2);
        config["optics"] = new JsonObject
        {
            ["measurementMode"] = "Absorbance", ["slitBandwidthNm"] = 1m,
            ["uvLampEnabled"] = true, ["visibleLampEnabled"] = true, ["lampSwitchWavelengthNm"] = 319.2m,
        };
        config["baselineCorrection"] = new JsonObject
        {
            ["collectionType"] = "AlwaysTaskStart", ["neverExpire"] = true, ["expireUnit"] = "hours",
        };
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Thermal multi-wl", configuration = config });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var saved = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2, saved["configuration"]!["wavelengths"]!.AsArray().Count);
        Assert.Equal(2, saved["thermalDecimalText"]!["wavelengths"]!.AsArray().Count);
        Assert.Equal(319.2m, saved["effectiveLampSwitchWavelengthNm"]!.GetValue<decimal>());

        var withCycles = config.DeepClone().AsObject();
        withCycles["cycles"] = new JsonObject { ["count"] = 2, ["mode"] = "Immediate" };
        using var rejected = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Thermal cycles", configuration = withCycles });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }

    private static JsonObject ExactThermalStage(JsonObject row, string rate, string wait, string hold) => new()
    {
        ["id"] = row["id"]!.DeepClone(), ["startTemperatureC"] = row["startTemperatureC"]!.ToJsonString(),
        ["targetTemperatureC"] = row["targetTemperatureC"]!.ToJsonString(),
        ["rampRateCPerMin"] = rate, ["intervalTemperatureC"] = row["intervalTemperatureC"]!.ToJsonString(),
        ["toleranceTemperatureC"] = row["toleranceTemperatureC"]!.ToJsonString(), ["waitSeconds"] = wait, ["holdSeconds"] = hold,
    };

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
