using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    private static JsonObject DiscreteQuantConfig(DiscreteQuantRow[] rows, Guid primary, object? quant = null, object? calibration = null)
    {
        var configuration = new JsonObject {
            ["methodType"] = "WavelengthQuant", ["schemaVersion"] = 1, ["instrumentModel"] = "Lambda 365+",
            ["wavelengths"] = JsonSerializer.SerializeToNode(rows, JsonSerializerOptions.Web),
            ["analyticalWavelengthId"] = primary,
        };
        if (quant is not null) configuration["quant"] = JsonSerializer.SerializeToNode(quant, JsonSerializerOptions.Web);
        if (calibration is not null)
        {
            var shared = JsonSerializer.SerializeToNode(calibration, JsonSerializerOptions.Web)!;
            configuration["sampleTemplate"] = shared["sampleTemplate"]?.DeepClone();
            configuration["calibration"] = shared["calibration"]?.DeepClone();
        }
        return configuration;
    }

    private sealed record DiscreteQuantRow(Guid Id, decimal WavelengthNm);

    private static object Bindings(Guid? end = null, Guid? baseline1 = null, Guid? baseline2 = null,
        string ordinate = "Wavelength", string baseline = "None") => new {
        componentName = "BSA Protein", concentrationUnit = "mg/mL", ordinateMode = ordinate, baselineMode = baseline,
        signalEndWavelengthId = end, basePoint1WavelengthId = baseline1, basePoint2WavelengthId = baseline2,
    };

    [FolderDeleteAcceptanceFact]
    public async Task WavelengthQuantStableOperandsSurviveReorderExactEditRestartAndExplicitRemap()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var signal = new DiscreteQuantRow(Guid.NewGuid(), 562.0000000000000000000000001m);
        var otherSignal = new DiscreteQuantRow(Guid.NewGuid(), 562.0000000000000000000000002m);
        var end = new DiscreteQuantRow(Guid.NewGuid(), 575m);
        var baseline = new DiscreteQuantRow(Guid.NewGuid(), 650m);
        var baseline2 = new DiscreteQuantRow(Guid.NewGuid(), 700m);
        var quant = Bindings(end.Id, baseline.Id, baseline2.Id, "PeakHeight", "TwoPoint");
        const string name = "Wavelength Quant exact ordered";
        var original = DiscreteQuantConfig([otherSignal, end, signal, baseline, baseline2], signal.Id, quant);
        var requestId = Guid.NewGuid();
        using var create = await client.PostAsJsonAsync(MethodsUrl, new { requestId, name, configuration = original });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = created["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{id}";
        var receipt = await fixture.ReadCreateReceiptAsync(id);
        Assert.DoesNotContain("wavelengthDecimalText", receipt);
        Assert.Equal(signal.Id, created["configuration"]!["analyticalWavelengthId"]!.GetValue<Guid>());

        var reordered = DiscreteQuantConfig([baseline2, signal with { WavelengthNm = 563m }, otherSignal with { WavelengthNm = 562m },
            end, baseline with { WavelengthNm = 660m }], signal.Id, quant);
        var exact = new[] { new { id = signal.Id, text = "563.0000000000000000000000001" },
            new { id = otherSignal.Id, text = "562.0000000000000000000000002" } };
        using var save = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name,
            configuration = reordered, wavelengthDecimalText = exact });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        using var removed = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 2, name,
            configuration = DiscreteQuantConfig([baseline2, otherSignal, end], signal.Id, quant) });
        Assert.Equal(HttpStatusCode.BadRequest, removed.StatusCode);
        var issueFields = (await removed.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray()
            .Select(issue => issue!["field"]!.GetValue<string>()).ToArray();
        Assert.Equal(new[] { "configuration.analyticalWavelengthId", "configuration.quant.basePoint1WavelengthId" }, issueFields);
        Assert.Equal(2, Assert.Single(await fixture.ReadDraftVersionsAsync(id)).Version);

        await using var restart = await fixture.ReopenAsync();
        using var fresh = restart.CreateClient();
        var reopened = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        var reconfig = reopened["configuration"]!;
        Assert.Equal("WavelengthQuant", reopened["methodType"]!.GetValue<string>());
        Assert.Null(reopened["acquisitionType"]);
        Assert.Null(reconfig["acquisition"]);
        Assert.Equal(new[] { baseline2.Id, signal.Id, otherSignal.Id, end.Id, baseline.Id },
            reconfig["wavelengths"]!.AsArray().Select(row => row!["id"]!.GetValue<Guid>()));
        var projected = reopened["wavelengthDecimalText"]!.AsArray().ToDictionary(row => row!["id"]!.GetValue<Guid>(), row => row!["text"]!.GetValue<string>());
        Assert.Equal("563.0000000000000000000000001", projected[signal.Id]);
        Assert.Equal("562.0000000000000000000000002", projected[otherSignal.Id]);
        Assert.Equal("660", projected[baseline.Id]);
        Assert.Equal(signal.Id, reconfig["analyticalWavelengthId"]!.GetValue<Guid>());
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(quant), reconfig["quant"]));
        Assert.Equal(receipt, await fixture.ReadCreateReceiptAsync(id));
        using var replay = await fresh.PostAsJsonAsync(MethodsUrl, new { requestId, name, configuration = original });
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(created, await replay.Content.ReadFromJsonAsync<JsonObject>()));

        var newBinding = Bindings(end.Id, baseline2.Id, null, "PeakArea", "OnePoint");
        var remedied = DiscreteQuantConfig([baseline2, otherSignal, end], otherSignal.Id, newBinding);
        using var remap = await fresh.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 2, name, configuration = remedied });
        Assert.Equal(HttpStatusCode.OK, remap.StatusCode);
        var changed = (await remap.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(otherSignal.Id, changed["configuration"]!["analyticalWavelengthId"]!.GetValue<Guid>());
        Assert.Equal(baseline2.Id, changed["configuration"]!["quant"]!["basePoint1WavelengthId"]!.GetValue<Guid>());
        using var publication = await fresh.PostAsJsonAsync(url + "/revisions", new { expectedDraftVersion = 3, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publication.StatusCode);
        Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(id));
        Assert.Empty(await fixture.ReadDraftVersionsAsync(id));
    }

    [FolderDeleteAcceptanceFact]
    public async Task WavelengthQuantOldSparseConfigurationIsNotNormalizedIntoOtherModeOnRename()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var p = new DiscreteQuantRow(Guid.NewGuid(), 562.0000000000000000000000001m);
        var b = new DiscreteQuantRow(Guid.NewGuid(), 650m);
        var config = DiscreteQuantConfig([b, p], p.Id);
        const string oldName = "Wavelength legacy sparse";
        using var create = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = oldName, configuration = config });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var prior = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = prior["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{id}";
        var malformed = DiscreteQuantConfig([b, p], p.Id, Bindings(baseline1: Guid.NewGuid()));
        using var inactive = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = oldName, configuration = malformed });
        Assert.Equal(HttpStatusCode.BadRequest, inactive.StatusCode);
        Assert.Contains("configuration.quant.basePoint1WavelengthId", await inactive.Content.ReadAsStringAsync());

        var foreign = new { startWavelengthNm = "200", endWavelengthNm = "400", intervalNm = "1", speedNmPerMin = "480", analyticalWavelengthNm = "255" };
        using var rejected = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = oldName,
            configuration = config, scanningQuantDecimalText = foreign });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("InvalidScanningQuantDecimalText", await rejected.Content.ReadAsStringAsync());
        using var swapped = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = oldName, configuration = QuantConfig() });
        Assert.Equal(HttpStatusCode.BadRequest, swapped.StatusCode);
        Assert.Contains("MethodConfigurationIdentityMismatch", await swapped.Content.ReadAsStringAsync());
        Assert.Single(await fixture.ReadDraftVersionsAsync(id));

        const string newName = "Wavelength legacy renamed";
        using var renamed = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = newName,
            configuration = DiscreteQuantConfig([b, p with { WavelengthNm = 562m }], p.Id), wavelengthDecimalText = prior["wavelengthDecimalText"] });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        await using var reopen = await fixture.ReopenAsync();
        using var fresh = reopen.CreateClient();
        var final = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal(newName, final["name"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(prior["configuration"], final["configuration"]));
        Assert.Null(final["configuration"]!["quant"]);
        Assert.Null(final["configuration"]!["calibration"]);

    }

    [FolderDeleteAcceptanceFact]
    public async Task WavelengthQuantSharesCalibrationPrerequisitesRepeatRankThresholdAndRestart()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var rows = new[] { new DiscreteQuantRow(Guid.NewGuid(), 562), new DiscreteQuantRow(Guid.NewGuid(), 650) };
        var quant = Bindings(baseline1: rows[1].Id, baseline: "OnePoint");
        var point = Std("2", "4.000000000000000000000000001");
        var repeat = Std("2.00", null);
        var other = Std("1", null);
        JsonObject Config(object cal) => DiscreteQuantConfig(rows, rows[0].Id, quant, cal);
        var incomplete = await ReadCalibrationAsync(client, Config(CalibrationConfig([point, repeat, other], type: "SingleStandard", standardLevel: "2.00")));
        Assert.Equal("IncompleteStandards", incomplete["status"]!.GetValue<string>());
        Assert.Null(incomplete["coefficients"]);
        Assert.Single(incomplete["points"]!.AsArray());
        var rank = await ReadCalibrationAsync(client, Config(CalibrationConfig([point, repeat with { Response = "6" }], curveType: "Quadratic")));
        Assert.Equal("InsufficientIndependentLevels", rank["status"]!.GetValue<string>());

        var weighted = new[] { Std("1", "2"), Std("1.00", "4"), Std("2", "6") };
        var weightedPreview = await ReadCalibrationAsync(client, Config(CalibrationConfig(weighted, r2Limit: "0.7500000000000000000000000001")));
        Coefficients(weightedPreview, 0, 3);
        Assert.Equal(0.75, weightedPreview["rSquared"]!.GetValue<double>());
        Assert.False(weightedPreview["rSquaredMeetsLimit"]!.GetValue<bool>());
        Coefficients(await ReadCalibrationAsync(client, Config(CalibrationConfig([], type: "Factor"))), 0, 0.02);
        Coefficients(await ReadCalibrationAsync(client, Config(CalibrationConfig([], type: "SlopeIntercept", slope: "-2", intercept: "-0.25"))), -0.25, -2);

        var single = Config(CalibrationConfig([point, repeat with { Response = "6" }, other], type: "SingleStandard", standardLevel: "2.00"));
        var curve = await ReadCalibrationAsync(client, single);
        Coefficients(curve, 0, 2.5);
        using var save = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Discrete protein calibration", configuration = single });
        Assert.Equal(HttpStatusCode.Created, save.StatusCode);
        var stored = (await save.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = stored["methodId"]!.GetValue<Guid>();
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = restarted.CreateClient();
        var reopened = (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{id}"))!;
        Assert.True(JsonNode.DeepEquals(stored["configuration"], reopened["configuration"]));
        Assert.Equal(point.Response, reopened["configuration"]!["calibration"]!["standards"]![0]!["response"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(curve, await ReadCalibrationAsync(fresh, reopened["configuration"]!)));
        Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(id));
    }

    [FolderDeleteAcceptanceFact]
    public async Task WavelengthQuantOpticsCyclesAndBaselineRoundTrip()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var rows = new[] { new DiscreteQuantRow(Guid.NewGuid(), 562), new DiscreteQuantRow(Guid.NewGuid(), 650) };
        var config = DiscreteQuantConfig(rows, rows[0].Id, Bindings(baseline1: rows[1].Id, baseline: "OnePoint"));
        config["optics"] = new JsonObject
        {
            ["measurementMode"] = "Absorbance", ["slitBandwidthNm"] = 2,
            ["uvLampEnabled"] = true, ["visibleLampEnabled"] = true, ["lampSwitchWavelengthNm"] = 319.2m,
        };
        config["cycles"] = new JsonObject { ["count"] = 2, ["mode"] = "Timed", ["interval"] = 15, ["unit"] = "s" };
        config["use100Baseline"] = true;
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "WQ optics", configuration = config });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var saved = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(saved["acquisitionType"]);
        Assert.Equal(2, saved["configuration"]!["cycles"]!["count"]!.GetValue<int>());
        Assert.Equal(319.2m, saved["effectiveLampSwitchWavelengthNm"]!.GetValue<decimal>());
    }
}
