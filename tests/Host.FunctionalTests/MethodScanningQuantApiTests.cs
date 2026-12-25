using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    private static object QuantConfig(decimal start = 200, decimal end = 400, decimal interval = 1,
        decimal speed = 480, decimal analytical = 255, object? quant = null)
    {
        var type = new { methodType = "ScanningQuant", schemaVersion = 1, instrumentModel = "Lambda 365+" };
        var acquisition = new { startWavelengthNm = start, endWavelengthNm = end, intervalNm = interval, speedNmPerMin = speed };
        return quant is null
            ? new { type.methodType, type.schemaVersion, type.instrumentModel, acquisition, analyticalWavelengthNm = analytical }
            : new { type.methodType, type.schemaVersion, type.instrumentModel, acquisition, analyticalWavelengthNm = analytical, quant };
    }

    [FolderDeleteAcceptanceFact]
    public async Task ScanningQuantSeparatesAcquisitionAndTypedAnalysisAndKeepsValidBoundaryInputs()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        const string signal = "255.0000000000000000000000001";
        var quant = new { componentName = "dsDNA", concentrationUnit = "ng/µL", ordinateMode = "PeakHeight",
            signalStartNm = signal, signalEndNm = "400", baselineMode = "TwoPoint", basePoint1Nm = "200.00", basePoint2Nm = "320" };
        var configuration = QuantConfig(quant: quant);
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Typed Quant", configuration });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var original = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = original["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{id}";

        using var bad = await client.PutAsJsonAsync(url + "/draft",
            new { expectedDraftVersion = 1, name = "Typed Quant", configuration = QuantConfig(start: 260, end: 399, quant: quant) });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var issues = (await bad.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray();
        Assert.Equal(new[] { "configuration.quant.signalStartNm", "configuration.quant.signalEndNm", "configuration.quant.basePoint1Nm" },
            issues.Select(issue => issue!["field"]!.GetValue<string>()));
        Assert.Single(await fixture.ReadDraftVersionsAsync(id));
        using var restored = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = "Typed Quant", configuration });
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);

        await using var restart = await fixture.ReopenAsync();
        using var fresh = restart.CreateClient();
        var after = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal("ScanningQuant", after["methodType"]!.GetValue<string>());
        Assert.Null(after["acquisitionType"]);
        Assert.Equal(signal, after["configuration"]!["quant"]!["signalStartNm"]!.GetValue<string>());
        Assert.Equal("200.00", after["configuration"]!["quant"]!["basePoint1Nm"]!.GetValue<string>());
        using var publication = await fresh.PostAsJsonAsync(url + "/revisions", new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publication.StatusCode);
        Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(id));
        Assert.Empty(await fixture.ReadDraftVersionsAsync(id));
    }

    [FolderDeleteAcceptanceFact]
    public async Task ScanningQuantRejectsStorageInvalidComponentNameWithoutWritingDraft()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        object Configuration(string componentName) => QuantConfig(quant: new {
            componentName, concentrationUnit = "ng/µL", ordinateMode = "Wavelength", signalStartNm = "255", baselineMode = "None",
        });
        const string rejectedName = "Must not create invalid name";
        var invalid = Configuration("DNA\0label");

        using var validationResponse = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = rejectedName, configuration = invalid });
        Assert.Equal(HttpStatusCode.OK, validationResponse.StatusCode);
        var validation = (await validationResponse.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.False(validation["isValid"]!.GetValue<bool>());
        Assert.Equal("configuration.quant.componentName", Assert.Single(validation["issues"]!.AsArray())!["field"]!.GetValue<string>());

        var requestId = Guid.NewGuid();
        using var rejected = await client.PostAsJsonAsync(MethodsUrl, new { requestId, name = rejectedName, configuration = invalid });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("configuration.quant.componentName", await rejected.Content.ReadAsStringAsync());
        var empty = await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "?query=" + Uri.EscapeDataString(rejectedName));
        Assert.Empty(empty!);

        const string validName = "  总 DNA · 样品  ";
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId, name = rejectedName, configuration = Configuration(validName) });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var saved = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = saved["methodId"]!.GetValue<Guid>();
        Assert.Equal(validName, saved["configuration"]!["quant"]!["componentName"]!.GetValue<string>());
        using var badUpdate = await client.PutAsJsonAsync(MethodsUrl + $"/{id}/draft",
            new { expectedDraftVersion = 1, name = "Must not rename", configuration = invalid });
        Assert.Equal(HttpStatusCode.BadRequest, badUpdate.StatusCode);
        Assert.Contains("configuration.quant.componentName", await badUpdate.Content.ReadAsStringAsync());
        Assert.Single(await fixture.ReadDraftVersionsAsync(id));
        var unchanged = await client.GetFromJsonAsync<JsonObject>(MethodsUrl + $"/{id}");
        Assert.True(JsonNode.DeepEquals(saved, unchanged));
    }

    [FolderDeleteAcceptanceFact]
    public async Task ScanningQuantPredecessorDecimalsSurviveRenameNeighborEditAndRestart()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var legacy = new { requestId = Guid.NewGuid(), name = "Predecessor numeric",
            configuration = QuantConfig(201.2500000000000000000000001m, 500.7500000000000000000000001m,
                0.2500000000000000000000001m, 257.1250000000000000000000001m, 260.1500000000000000000000001m) };
        using var first = await client.PostAsJsonAsync(MethodsUrl, legacy);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var original = (await first.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = original["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{id}";
        var receiptBytes = await fixture.ReadCreateReceiptAsync(id);
        Assert.DoesNotContain("scanningQuantDecimalText", receiptBytes);
        var exact = (JsonObject)original["scanningQuantDecimalText"]!.DeepClone();
        Assert.Equal("201.2500000000000000000000001", exact["startWavelengthNm"]!.GetValue<string>());
        Assert.Equal("500.7500000000000000000000001", exact["endWavelengthNm"]!.GetValue<string>());
        Assert.Equal("0.2500000000000000000000001", exact["intervalNm"]!.GetValue<string>());
        Assert.Equal("257.1250000000000000000000001", exact["speedNmPerMin"]!.GetValue<string>());
        Assert.Equal("260.1500000000000000000000001", exact["analyticalWavelengthNm"]!.GetValue<string>());
        var browser = QuantConfig(201.25m, 500.75m, 0.25m, 257.125m, 260.15m);

        var invalid = exact.DeepClone();
        invalid["speedNmPerMin"] = "258";
        using var rejection = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1,
            name = "Must not rename", configuration = browser, scanningQuantDecimalText = invalid });
        Assert.Equal(HttpStatusCode.BadRequest, rejection.StatusCode);
        Assert.Contains("configuration.acquisition.speedNmPerMin", await rejection.Content.ReadAsStringAsync());
        var unknown = exact.DeepClone();
        unknown["other"] = "1";
        using var extra = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1,
            name = "Must not rename", configuration = browser, scanningQuantDecimalText = unknown });
        Assert.Equal(HttpStatusCode.BadRequest, extra.StatusCode);
        Assert.Single(await fixture.ReadDraftVersionsAsync(id));
        using var renamed = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1,
            name = "Renamed", configuration = browser, scanningQuantDecimalText = exact });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.True(JsonNode.DeepEquals(original["configuration"], (await renamed.Content.ReadFromJsonAsync<JsonObject>())!["configuration"]));
        exact["speedNmPerMin"] = "257.1250000000000000000000002";
        using var edited = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 2,
            name = "Renamed", configuration = browser, scanningQuantDecimalText = exact });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        await using var restart = await fixture.ReopenAsync();
        using var fresh = restart.CreateClient();
        var reopened = (await fresh.GetFromJsonAsync<JsonObject>(url))!;
        Assert.True(JsonNode.DeepEquals(exact, reopened["scanningQuantDecimalText"]));
        Assert.Equal(257.1250000000000000000000002m, reopened["configuration"]!["acquisition"]!["speedNmPerMin"]!.GetValue<decimal>());
        Assert.Equal(260.1500000000000000000000001m, reopened["configuration"]!["analyticalWavelengthNm"]!.GetValue<decimal>());
        Assert.Null(reopened["configuration"]!["quant"]);
        Assert.Equal(receiptBytes, await fixture.ReadCreateReceiptAsync(id));
        using var legacyRetry = await fresh.PostAsJsonAsync(MethodsUrl, legacy);
        Assert.Equal(HttpStatusCode.Created, legacyRetry.StatusCode);
        Assert.True(JsonNode.DeepEquals(original, await legacyRetry.Content.ReadFromJsonAsync<JsonObject>()));
    }

    [FolderDeleteAcceptanceFact]
    public async Task VerifiedQuantReceiptReturnsPrecisionRejectsSameFloatChangeAndForeignCompanion()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var owner = ReceiptClient(fixture, "tenant-a");
        var requestId = Guid.NewGuid();
        var configuration = QuantConfig();
        object Precision(string exact) => new { startWavelengthNm = "200", endWavelengthNm = "400", intervalNm = "1",
            speedNmPerMin = exact, analyticalWavelengthNm = "255" };
        object Command(string exact) => new { requestId, name = "Verified exact quant", configuration, scanningQuantDecimalText = Precision(exact) };
        const string speed = "480.0000000000000000000000001";
        using var first = await owner.PostAsJsonAsync(MethodsUrl, Command(speed));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var original = (await first.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = original["methodId"]!.GetValue<Guid>();

        await using var restart = await fixture.ReopenAsync();
        using var same = ReceiptClient(restart, "tenant-a-renamed");
        using var other = ReceiptClient(restart, "tenant-b");
        var receiptUrl = $"{MethodsUrl}/commands/create/{requestId}";
        var receipt = (await same.GetFromJsonAsync<JsonObject>(receiptUrl))!;
        Assert.Equal(speed, receipt["scanningQuantDecimalText"]!["speedNmPerMin"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(original, receipt));
        using var retry = await same.PostAsJsonAsync(MethodsUrl, Command(speed));
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.True(JsonNode.DeepEquals(original, await retry.Content.ReadFromJsonAsync<JsonObject>()));
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", same.PostAsJsonAsync(MethodsUrl, Command("480.0000000000000000000000002")));
        using var hidden = await other.GetAsync(receiptUrl);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        var waveId = Guid.NewGuid();
        var programCompanion = new[] { new { id = waveId, text = "260.125" } };
        await AssertCode(HttpStatusCode.BadRequest, "InvalidMethodDraft", same.PutAsJsonAsync($"{MethodsUrl}/{id}/draft", new
        {
            expectedDraftVersion = 1, name = "Verified exact quant", configuration,
            scanningQuantDecimalText = Precision(speed), wavelengthDecimalText = programCompanion,
        }));
        Assert.Single(await fixture.ReadDraftVersionsAsync(id));
        var program = new { methodType = "WavelengthProgram", schemaVersion = 1, instrumentModel = "Lambda 365+",
            wavelengths = new[] { new { id = waveId, wavelengthNm = 260.125m } } };
        using var foreign = await same.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "No mixing",
            configuration = program, scanningQuantDecimalText = Precision(speed), wavelengthDecimalText = programCompanion });
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
        Assert.Contains("InvalidScanningQuantDecimalText", await foreign.Content.ReadAsStringAsync());
        using var good = await same.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Only Program",
            configuration = program, wavelengthDecimalText = programCompanion });
        Assert.Equal(HttpStatusCode.Created, good.StatusCode);
        var savedProgram = (await good.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("260.125", savedProgram["wavelengthDecimalText"]![0]!["text"]!.GetValue<string>());
        Assert.Null(savedProgram["scanningQuantDecimalText"]);
    }

    [FolderDeleteAcceptanceFact]
    public async Task ScanningQuantOpticsCyclesAndPreviewRoundTrip()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var config = new JsonObject
        {
            ["methodType"] = "ScanningQuant", ["schemaVersion"] = 1, ["instrumentModel"] = "Lambda 365+",
            ["acquisition"] = new JsonObject { ["startWavelengthNm"] = 200, ["endWavelengthNm"] = 400, ["intervalNm"] = 1, ["speedNmPerMin"] = 480 },
            ["analyticalWavelengthNm"] = 260,
            ["optics"] = new JsonObject
            {
                ["measurementMode"] = "Absorbance", ["slitBandwidthNm"] = 2,
                ["uvLampEnabled"] = true, ["visibleLampEnabled"] = true, ["lampSwitchWavelengthNm"] = 319.2m,
            },
            ["cycles"] = new JsonObject { ["count"] = 3, ["mode"] = "Timed", ["interval"] = 40, ["unit"] = "s" },
            ["use100Baseline"] = true,
        };
        using var validate = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "SQ preview", configuration = config });
        Assert.Equal(HttpStatusCode.OK, validate.StatusCode);
        var report = (await validate.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(report["isValid"]!.GetValue<bool>());
        Assert.Equal(105, report["scanPreview"]!["totalSeconds"]!.GetValue<double>());
        Assert.Equal(319.2m, report["scanPreview"]!["lampSwitchWavelengthNm"]!.GetValue<decimal>());

        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "SQ optics", configuration = config });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var saved = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(saved["acquisitionType"]);
        Assert.Equal(3, saved["configuration"]!["cycles"]!["count"]!.GetValue<int>());
        Assert.Equal(319.2m, saved["effectiveLampSwitchWavelengthNm"]!.GetValue<decimal>());
    }
}
