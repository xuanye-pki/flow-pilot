using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    private sealed record CalStandard(Guid RowId, string Concentration, string? Response, bool Excluded = false);

    private static object CalibrationConfig(CalStandard[] standards, string type = "MultiStandard", string curveType = "Linear",
        bool forceZero = false, string? standardLevel = null, string factor = "50", string slope = "1", string intercept = "0",
        int recalDays = 7, string r2Limit = "0.995", string standardTolerance = "5", string controlTolerance = "10",
        bool checkR2 = true, Guid? substituteResponseId = null, bool duplicateResponse = false)
    {
        var entries = standards.Select((row, i) => new {
            rowId = i == 0 && substituteResponseId.HasValue ? substituteResponseId.Value : row.RowId, response = row.Response, excluded = row.Excluded,
        }).ToList();
        if (duplicateResponse) entries.Add(entries[0]);
        return new {
            methodType = "ScanningQuant", schemaVersion = 1, instrumentModel = "Lambda 365+",
            acquisition = new { startWavelengthNm = 200, endWavelengthNm = 400, intervalNm = 1, speedNmPerMin = 480 },
            analyticalWavelengthNm = 255,
            sampleTemplate = new { rows = standards.Select((row, i) => new {
                id = row.RowId, sampleId = "STD_" + (i + 1), type = "Standard", concentration = row.Concentration, values = new { }
            }), columns = Array.Empty<object>() },
            calibration = new {
                type, curveType, forceZero, factor, slope, intercept, forceRecalibration = true, recalDays,
                checkR2, r2Limit, checkStandardTolerance = true, standardTolerance, checkControlTolerance = true,
                controlTolerance, allowExtrapolation = false, standardLevel, standards = entries,
            },
        };
    }

    private static CalStandard Std(string concentration, string? response, bool excluded = false) =>
        new(Guid.NewGuid(), concentration, response, excluded);

    private static Task<HttpResponseMessage> ValidateCalibrationAsync(HttpClient client, object configuration) =>
        client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Calibration draft", configuration });

    private static async Task<JsonObject> ReadCalibrationAsync(HttpClient client, object configuration)
    {
        using var response = await ValidateCalibrationAsync(client, configuration);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(body["isValid"]!.GetValue<bool>());
        return (JsonObject)body["calibrationPreview"]!;
    }

    private static void Coefficients(JsonObject preview, params double[] expected)
    {
        Assert.Equal("Ready", preview["status"]!.GetValue<string>());
        var values = preview["coefficients"]!.AsArray().Select(node => node!.GetValue<double>()).ToArray();
        Assert.Equal(expected.Length, values.Length);
        for (var i = 0; i < expected.Length; i++) Assert.Equal(expected[i], values[i], 10);
        Assert.Equal(101, preview["curve"]!.AsArray().Count);
    }

    [FolderDeleteAcceptanceFact]
    public async Task ScanningQuantCalibrationKnownVectorsAndConfiguredModelsStayPreviewOnly()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();

        var weighted = new[] { Std("1", "2"), Std("1.00", "4"), Std("2", "6"), Std("2", null, true) };
        var linear = await ReadCalibrationAsync(client, CalibrationConfig(weighted));
        Coefficients(linear, 0, 3);
        Assert.Equal(0.75, linear["rSquared"]!.GetValue<double>(), 10);
        Assert.False(linear["rSquaredMeetsLimit"]!.GetValue<bool>());
        var equalThreshold = await ReadCalibrationAsync(client, CalibrationConfig(weighted, r2Limit: "0.7500000000000000000000000000"));
        var slightlyHigher = await ReadCalibrationAsync(client, CalibrationConfig(weighted, r2Limit: "0.7500000000000000000000000001"));
        Assert.Equal(0.75, equalThreshold["rSquared"]!.GetValue<double>());
        Assert.Equal(0.75, slightlyHigher["rSquared"]!.GetValue<double>());
        Assert.True(equalThreshold["rSquaredMeetsLimit"]!.GetValue<bool>());
        Assert.False(slightlyHigher["rSquaredMeetsLimit"]!.GetValue<bool>());
        var negative = await ReadCalibrationAsync(client, CalibrationConfig(
            [Std("1", "2"), Std("2", "2.1")], forceZero: true, r2Limit: "0.0000000000000000000000000001"));
        Assert.True(negative["rSquared"]!.GetValue<double>() < 0);
        Assert.False(negative["rSquaredMeetsLimit"]!.GetValue<bool>());
        Assert.Equal(weighted.Take(3).Select(item => item.RowId), linear["points"]!.AsArray()
            .Select(point => point!["rowId"]!.GetValue<Guid>()));
        Assert.Null((await ReadCalibrationAsync(client, CalibrationConfig(weighted, checkR2: false)))["rSquaredMeetsLimit"]);

        Coefficients(await ReadCalibrationAsync(client, CalibrationConfig(
            [Std("1", "3.5"), Std("2", "7"), Std("3", "11.5")], curveType: "Quadratic")), 1, 2, 0.5);
        Coefficients(await ReadCalibrationAsync(client, CalibrationConfig(
            [Std("1", "3.75"), Std("2", "9"), Std("3", "18.25"), Std("4", "33")], curveType: "Cubic")), 1, 2, 0.5, 0.25);
        Coefficients(await ReadCalibrationAsync(client, CalibrationConfig(
            [Std("1", "2.5"), Std("2", "6")], curveType: "Quadratic", forceZero: true)), 0, 2, 0.5);

        Coefficients(await ReadCalibrationAsync(client, CalibrationConfig([], type: "Factor")), 0, 0.02);
        var direct = await ReadCalibrationAsync(client, CalibrationConfig([], type: "SlopeIntercept", slope: "-2", intercept: "-0.25"));
        Coefficients(direct, -0.25, -2);
        Assert.Null(direct["rSquared"]);
        Assert.Equal(-2.25, direct["curve"]!.AsArray()[100]!["response"]!.GetValue<double>(), 10);

        var methodList = await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "?query=Calibration%20draft");
        Assert.Empty(methodList!);
    }

    [FolderDeleteAcceptanceFact]
    public async Task ScanningQuantCalibrationRequiresCompleteSelectedReplicatesAndEnoughIndependentLevels()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var complete = Std("2", "4");
        var missing = Std("2.00", null);
        var unselected = Std("1", null);
        var all = new[] { complete, missing, unselected };
        var pending = await ReadCalibrationAsync(client, CalibrationConfig(all, type: "SingleStandard", standardLevel: "2.0"));
        Assert.Equal("IncompleteStandards", pending["status"]!.GetValue<string>());
        Assert.Null(pending["coefficients"]);
        Assert.Single(pending["points"]!.AsArray());
        var completeSet = all.Select(row => row.RowId == missing.RowId ? row with { Response = "6" } : row).ToArray();
        var fit = await ReadCalibrationAsync(client, CalibrationConfig(completeSet, type: "SingleStandard", curveType: "Cubic", standardLevel: "2"));
        Coefficients(fit, 0, 2.5);
        Assert.Equal(new[] { -1d, 1d }, fit["points"]!.AsArray().Select(point => Math.Round(point!["residual"]!.GetValue<double>(), 10)));
        Coefficients(await ReadCalibrationAsync(client, CalibrationConfig(completeSet, type: "SingleStandard", standardLevel: "8")), 0, 2.5);
        var noPositive = await ReadCalibrationAsync(client, CalibrationConfig([Std("0", "7"), Std("-1", "6")], type: "SingleStandard"));
        Assert.Equal("NoPositiveLevel", noPositive["status"]!.GetValue<string>());
        var rank = await ReadCalibrationAsync(client, CalibrationConfig([Std("2", "3"), Std("2.00", "4"), Std("2e0", "5")], curveType: "Quadratic"));
        Assert.Equal("InsufficientIndependentLevels", rank["status"]!.GetValue<string>());
        Assert.Empty(rank["curve"]!.AsArray());
    }

    [FolderDeleteAcceptanceFact]
    public async Task ScanningQuantCalibrationValidationRejectsMalformedOrForeignFieldsWithoutWritingAndRestartsExactly()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var exact = Std("2.000000000000000000000000001", "4.000000000000000000000000001");
        var missing = Std(exact.Concentration, null);
        var configuration = CalibrationConfig([exact, missing], type: "SingleStandard", standardLevel: exact.Concentration,
            r2Limit: "0.9950000000000000000000000001", standardTolerance: "5.000", controlTolerance: "10.000");
        var pending = await ReadCalibrationAsync(client, configuration);
        Assert.Equal("IncompleteStandards", pending["status"]!.GetValue<string>());

        async Task Invalid(object config, params string[] expected)
        {
            using var checkedDraft = await ValidateCalibrationAsync(client, config);
            var body = (await checkedDraft.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.False(body["isValid"]!.GetValue<bool>());
            Assert.Null(body["calibrationPreview"]);
            Assert.Equal(expected.Select(field => "configuration.calibration." + field),
                body["issues"]!.AsArray().Select(issue => issue!["field"]!.GetValue<string>()));
        }
        await Invalid(CalibrationConfig([exact with { Response = "4." }]), $"standards.{exact.RowId}.response");
        await Invalid(CalibrationConfig([exact with { Response = "1e-29" }]), $"standards.{exact.RowId}.response");
        await Invalid(CalibrationConfig([exact with { Response = "4\0" }]), $"standards.{exact.RowId}.response");
        await Invalid(CalibrationConfig([exact], type: "Factor", factor: "0", recalDays: 366, r2Limit: "1.0000000000000000000000000001",
            standardTolerance: "0", controlTolerance: "-0.1"), "factor", "recalDays", "r2Limit", "standardTolerance", "controlTolerance");
        await Invalid(CalibrationConfig([exact], type: "SlopeIntercept", slope: "-0"), "slope");
        await Invalid(CalibrationConfig([exact], substituteResponseId: Guid.NewGuid()), "standards");
        await Invalid(CalibrationConfig([exact], duplicateResponse: true), "standards");

        using var create = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Persistent calibration draft", configuration });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode); // Missing responses are an incomplete preview, not a form error.
        var created = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = created["methodId"]!.GetValue<Guid>();
        using var invalid = await client.PutAsJsonAsync(MethodsUrl + $"/{id}/draft", new {
            expectedDraftVersion = 1, name = "Must not replace exact drafts", configuration = CalibrationConfig([exact], duplicateResponse: true)
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Single(await fixture.ReadDraftVersionsAsync(id));

        await using var restart = await fixture.ReopenAsync();
        using var fresh = restart.CreateClient();
        var reopened = (await fresh.GetFromJsonAsync<JsonObject>(MethodsUrl + $"/{id}"))!;
        Assert.True(JsonNode.DeepEquals(created["configuration"], reopened["configuration"]));
        var stored = reopened["configuration"]!["calibration"]!;
        Assert.Equal(exact.Concentration, stored["standardLevel"]!.GetValue<string>());
        Assert.Equal(exact.Response, stored["standards"]![0]!["response"]!.GetValue<string>());
        Assert.Equal(10.000m, decimal.Parse(stored["controlTolerance"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("10.000", stored["controlTolerance"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(pending, await ReadCalibrationAsync(fresh, reopened["configuration"]!)));
        using var publication = await fresh.PostAsJsonAsync(MethodsUrl + $"/{id}/revisions", new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publication.StatusCode);
        Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(id));
        Assert.Empty(await fixture.ReadDraftVersionsAsync(id));
    }

    [FolderDeleteAcceptanceFact]
    public async Task OrdinaryQuantCopyMayOmitResponsesAndPreserveStandardState()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var pairs = new List<(Guid SourceId, JsonObject Source, Guid CopyId, JsonObject Copy)>();
        foreach (var discrete in new[] { false, true })
        {
            var kind = discrete ? "WavelengthQuant" : "ScanningQuant";
            var standards = new[] { Std("1.000", "4.000000000000000000000000001"), Std("2", "8.00"), Std("3", "9.00", true) };
            object config = CalibrationConfig(standards);
            if (discrete)
            {
                var wave = new[] { new DiscreteQuantRow(Guid.NewGuid(), 562), new DiscreteQuantRow(Guid.NewGuid(), 650) };
                config = DiscreteQuantConfig(wave, wave[0].Id, Bindings(baseline1: wave[1].Id, baseline: "OnePoint"), config);
            }
            using var seed = await client.PostAsJsonAsync(MethodsUrl,
                new { requestId = Guid.NewGuid(), name = "Source " + kind, configuration = config });
            Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
            var source = (await seed.Content.ReadFromJsonAsync<JsonObject>())!;
            var sourceId = source["methodId"]!.GetValue<Guid>();
            var projected = source["configuration"]!.DeepClone();
            foreach (var entry in projected["calibration"]!["standards"]!.AsArray()) entry!["response"] = null;
            var request = new {
                requestId = Guid.NewGuid(), name = "Copy " + kind, configuration = projected,
                scanningQuantDecimalText = source["scanningQuantDecimalText"], wavelengthDecimalText = source["wavelengthDecimalText"],
                origin = new { operation = "SaveAs", sourceMethodId = sourceId, sourceDraftVersion = 1L },
            };
            using var post = await client.PostAsJsonAsync(MethodsUrl, request);
            Assert.True(post.StatusCode == HttpStatusCode.Created, kind + ": " + await post.Content.ReadAsStringAsync());
            var copy = (await post.Content.ReadFromJsonAsync<JsonObject>())!;
            var copyId = copy["methodId"]!.GetValue<Guid>();
            Assert.NotEqual(sourceId, copyId);
            var expected = projected.DeepClone();
            var actual = copy["configuration"]!.DeepClone();
            foreach (var entry in expected["calibration"]!["standards"]!.AsArray()) entry!.AsObject().Remove("response");
            Assert.All(actual["calibration"]!["standards"]!.AsArray(), entry => {
                Assert.Null(entry!["response"]);
                entry!.AsObject().Remove("response");
            });
            Assert.True(JsonNode.DeepEquals(expected, actual), kind);
            Assert.True(copy["configuration"]!["calibration"]!["standards"]![2]!["excluded"]!.GetValue<bool>());
            using var replay = await client.PostAsJsonAsync(MethodsUrl, request);
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            pairs.Add((sourceId, source, copyId, copy));
        }
        await using var reopened = await fixture.ReopenAsync();
        using var fresh = reopened.CreateClient();
        foreach (var (sourceId, source, copyId, copy) in pairs)
        {
            Assert.True(JsonNode.DeepEquals(source["configuration"], (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}"))!["configuration"]));
            Assert.True(JsonNode.DeepEquals(copy["configuration"], (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{copyId}"))!["configuration"]));
            Assert.Single(await fixture.ReadDraftVersionsAsync(sourceId));
            Assert.Single(await fixture.ReadDraftVersionsAsync(copyId));
        }
    }
}
