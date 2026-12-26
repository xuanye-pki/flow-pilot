using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodPreparedWaveAnalysisApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceFact]
    public async Task PreparedWaveAnalysisAcceptsOnlyDeclaredActiveOperandsAndRetainsExactSourceAndLegacyReceipt()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var capabilities = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/capabilities/lambda35-peak"))!;
        Assert.Equal(1, (int?)capabilities["quantPreparedWaveAnalysisVersion"]);
        Assert.Equal(1, (int?)capabilities["quantManualDormantAnalyteSaveAsVersion"]);
        var persisted = new List<(Guid Id, JsonObject Detail)>();
        foreach (var mode in new[] { "OnePoint", "TwoPoint", "PeakHeight" })
        {
            var config = DilutedConfiguration(true, out _, out _);
            var waves = config["wavelengths"]!.AsArray();
            var baseline1 = Guid.NewGuid();
            var high = Guid.NewGuid();
            var dormant = (Guid)waves[1]!["id"]!;
            waves.Add(new JsonObject { ["id"] = baseline1, ["wavelengthNm"] = JsonNode.Parse("600.000000000000000000001") });
            waves.Add(new JsonObject { ["id"] = high, ["wavelengthNm"] = JsonNode.Parse("680.000000000000000000001") });
            config["quant"]!["basePoint2WavelengthId"] = high;
            config["quant"]!["signalEndWavelengthId"] = dormant;
            var sample = config["sampleTemplate"]!["rows"]![0]!.DeepClone();
            sample["id"] = Guid.NewGuid();
            sample["type"] = "Sample";
            sample["sampleId"] = "Ordinary prepared sample";
            config["sampleTemplate"]!["rows"]!.AsArray().Add(sample);
            using var seeded = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Wave source " + mode, configuration = config });
            Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
            var source = (await seeded.Content.ReadFromJsonAsync<JsonObject>())!;
            var sourceId = (Guid)source["methodId"]!;
            var baseline = source["configuration"]!;
            var working = baseline.DeepClone();
            var peak = mode == "PeakHeight";
            if (peak)
            {
                working["quant"]!["ordinateMode"] = "PeakHeight";
                working["quant"]!["signalEndWavelengthId"] = high;
            }
            else
            {
                working["quant"]!["baselineMode"] = mode;
                working["quant"]!["basePoint1WavelengthId"] = baseline1;
                if (mode == "TwoPoint")
                {
                    working["quant"]!["basePoint2WavelengthId"] = dormant;
                    working["sampleTemplate"]!["rows"]![2]!["dissolvedSolid"]!["weightMg"] = "0013.0000";
                }
            }
            await ReadPreparationAsync(client, working);
            var analysis = new JsonObject { ["editBaselineMode"] = !peak, ["editBasePoint1"] = !peak,
                ["editBasePoint2"] = mode == "TwoPoint", ["editOrdinateMode"] = peak, ["editSignalEnd"] = peak };
            var optical = source["wavelengthDecimalText"]!;
            JsonObject Command(Guid id, JsonNode target, JsonObject? intent, bool primary = false) => new()
            {
                ["requestId"] = id, ["name"] = "Wave copy " + mode, ["configuration"] = target.DeepClone(),
                ["origin"] = new JsonObject { ["operation"] = "SaveAs", ["sourceMethodId"] = sourceId, ["sourceDraftVersion"] = 1 },
                ["wavelengthDecimalText"] = optical.DeepClone(), ["newFolder"] = new JsonObject { ["name"] = "Wave destination " + mode },
                ["preparedWorkingCopySettingsEdits"] = new JsonObject { ["wavelength"] = new JsonObject {
                    ["editAnalyticalWavelengthId"] = primary, ["analysis"] = intent?.DeepClone() } },
            };
            Task<HttpResponseMessage> Send(JsonObject given) => client.SendAsync(new HttpRequestMessage(HttpMethod.Post, MethodsUrl)
            { Content = JsonContent.Create(given), Headers = { { PreparedSampleSaveAsHeader, "6" } } });
            async Task<(int Methods, int Folders)> Counts() => ((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count,
                (await client.GetFromJsonAsync<JsonArray>($"{MethodsUrl}/folders"))!.Count);
            async Task Reject(JsonObject request, string? code = null, string field = "preparedWorkingCopySettingsEdits")
            {
                using var denied = await Send(request);
                Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
                if (code is not null) AssertIssue((await denied.Content.ReadFromJsonAsync<JsonObject>())!, code, field);
            }

            var before = await Counts();
            await Reject(Command(Guid.NewGuid(), working, analysis, primary: true), "MethodPreparedWorkingCopySettingsEditsInvalid");
            var foreign = working.DeepClone();
            foreign["quant"]![peak ? "signalEndWavelengthId" : "basePoint1WavelengthId"] = Guid.NewGuid();
            await Reject(Command(Guid.NewGuid(), foreign, analysis), "InvalidWavelengthQuantField",
                peak ? "configuration.quant.signalEndWavelengthId" : "configuration.quant.basePoint1WavelengthId");
            var duplicate = working.DeepClone();
            duplicate["wavelengths"]![2]!["id"] = duplicate["wavelengths"]![3]!["id"]!.DeepClone();
            var dupe = Command(Guid.NewGuid(), duplicate, analysis);
            dupe.Remove("wavelengthDecimalText");
            await Reject(dupe); // The ordinary configuration also rejects duplicate discrete UUIDs.
            var unknown = analysis.DeepClone().AsObject();
            unknown["editForeign"] = true;
            await Reject(Command(Guid.NewGuid(), working, unknown));
            var missing = analysis.DeepClone().AsObject();
            missing.Remove("editBasePoint1");
            await Reject(Command(Guid.NewGuid(), working, missing));
            var unselected = working.DeepClone();
            unselected["quant"]![peak ? "basePoint2WavelengthId" : "signalEndWavelengthId"] = baseline1;
            await Reject(Command(Guid.NewGuid(), unselected, analysis), "MethodPreparedWorkingCopyMismatch", "configuration");
            if (peak)
            {
                var otherPeak = working.DeepClone();
                otherPeak["quant"]!["ordinateMode"] = "Wavelength"; // The same command still selects an edit to the now inactive end.
                await Reject(Command(Guid.NewGuid(), otherPeak, analysis), "MethodPreparedWorkingCopySettingsEditsInvalid");
            }
            Assert.Equal(before, await Counts());
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));

            var requestId = Guid.NewGuid();
            var command = Command(requestId, working, analysis);
            using var created = await Send(command);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var detail = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(JsonNode.DeepEquals(working, detail["configuration"]));
            Assert.True(JsonNode.DeepEquals(optical, detail["wavelengthDecimalText"]));
            using var replay = await Send(command);
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(detail, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", Send(Command(requestId, working, null)));
            Assert.Equal((before.Methods + 1, before.Folders + 1), await Counts());
            persisted.Add(((Guid)detail["methodId"]!, detail));

            // The old nested shape omits Analysis. Null has the same receipt identity.
            var legacyConfig = baseline.DeepClone();
            legacyConfig["analyticalWavelengthId"] = baseline1;
            var legacy = Command(Guid.NewGuid(), legacyConfig, null, primary: true);
            legacy.Remove("newFolder");
            var wave = legacy["preparedWorkingCopySettingsEdits"]!["wavelength"]!.AsObject();
            wave.Remove("analysis");
            using var legacyCreated = await Send(legacy);
            Assert.Equal(HttpStatusCode.Created, legacyCreated.StatusCode);
            var legacyDetail = await legacyCreated.Content.ReadFromJsonAsync<JsonObject>();
            wave["analysis"] = null;
            using var legacyReplay = await Send(legacy);
            Assert.Equal(HttpStatusCode.Created, legacyReplay.StatusCode);
            Assert.True(JsonNode.DeepEquals(legacyDetail, await legacyReplay.Content.ReadFromJsonAsync<JsonObject>()));
        }
        await using var reopened = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(reopened, "tenant-a");
        EnableDilution(fresh);
        foreach (var (id, expected) in persisted)
            Assert.True(JsonNode.DeepEquals(expected, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{id}")));
    }

    [FolderDeleteAcceptanceFact]
    public async Task PreparedWaveTransitionsRetainInactiveReferencesAndRequireExistingActivePeakEnds()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var capabilities = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/capabilities/lambda35-peak"))!;
        Assert.Equal(1, (int?)capabilities["quantPreparedWaveAnalysisVersion"]);
        Assert.Equal(1, (int?)capabilities["quantPreparedWaveAnalysisTransitionsVersion"]);
        var persisted = new List<JsonObject>();
        foreach (var scenario in new[] { "OnePoint", "TwoPoint", "HeightToWavelength", "HeightToArea", "AreaEnd", "WaveToArea", "AreaToWavelength" })
        {
            var configuration = DilutedConfiguration(true, out _, out _);
            var waves = configuration["wavelengths"]!.AsArray();
            var first = (Guid)waves[0]!["id"]!;
            var end = (Guid)waves[1]!["id"]!;
            var neighbor = Guid.NewGuid();
            waves.Add(new JsonObject { ["id"] = neighbor, ["wavelengthNm"] = JsonNode.Parse("620.000000000000000000001") });
            var workingBaseline = scenario is "OnePoint" or "TwoPoint";
            var disablePeak = scenario is "HeightToWavelength" or "AreaToWavelength";
            var activatePeak = scenario == "WaveToArea";
            var q = configuration["quant"]!;
            q["baselineMode"] = workingBaseline ? scenario : "None";
            q["ordinateMode"] = workingBaseline || activatePeak ? "Wavelength" :
                scenario is "AreaEnd" or "AreaToWavelength" ? "PeakArea" : "PeakHeight";
            q["basePoint1WavelengthId"] = first;
            q["basePoint2WavelengthId"] = neighbor;
            q["signalEndWavelengthId"] = activatePeak ? null : JsonValue.Create(end);
            if (scenario == "HeightToArea")
            {
                var sample = configuration["sampleTemplate"]!["rows"]![0]!.DeepClone();
                sample["id"] = Guid.NewGuid();
                sample["sampleId"] = "Ordinary prepared sample";
                sample["type"] = "Sample";
                configuration["sampleTemplate"]!["rows"]!.AsArray().Add(sample);
            }
            using var seeded = await client.PostAsJsonAsync(MethodsUrl,
                new { requestId = Guid.NewGuid(), name = "Transitions source " + scenario, configuration });
            Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
            var source = (await seeded.Content.ReadFromJsonAsync<JsonObject>())!;
            var sourceId = (Guid)source["methodId"]!;
            var target = source["configuration"]!.DeepClone();
            if (workingBaseline) target["quant"]!["baselineMode"] = "None";
            else if (disablePeak) target["quant"]!["ordinateMode"] = "Wavelength";
            else if (scenario == "HeightToArea")
            {
                target["quant"]!["ordinateMode"] = "PeakArea";
                target["sampleTemplate"]!["rows"]![2]!["dissolvedSolid"]!["weightMg"] = "0017.2500";
            }
            else if (activatePeak)
            {
                target["quant"]!["ordinateMode"] = "PeakArea";
                target["quant"]!["signalEndWavelengthId"] = end;
            }
            else target["quant"]!["signalEndWavelengthId"] = neighbor;
            await ReadPreparationAsync(client, target);
            var intent = new JsonObject { ["editBaselineMode"] = workingBaseline, ["editBasePoint1"] = false,
                ["editBasePoint2"] = false, ["editOrdinateMode"] = !workingBaseline && scenario != "AreaEnd",
                ["editSignalEnd"] = scenario == "AreaEnd" || activatePeak };
            JsonObject Command(Guid requestId, JsonNode config, JsonObject selected) => new()
            {
                ["requestId"] = requestId, ["name"] = "Transitions copy " + scenario, ["configuration"] = config.DeepClone(),
                ["origin"] = new JsonObject { ["operation"] = "SaveAs", ["sourceMethodId"] = sourceId, ["sourceDraftVersion"] = 1 },
                ["wavelengthDecimalText"] = source["wavelengthDecimalText"]!.DeepClone(),
                ["newFolder"] = new JsonObject { ["name"] = "Transitions folder " + scenario },
                ["preparedWorkingCopySettingsEdits"] = new JsonObject { ["wavelength"] = new JsonObject
                    { ["editAnalyticalWavelengthId"] = false, ["analysis"] = selected.DeepClone() } },
            };
            Task<HttpResponseMessage> Send(JsonObject given) => client.SendAsync(new HttpRequestMessage(HttpMethod.Post, MethodsUrl)
                { Content = JsonContent.Create(given), Headers = { { PreparedSampleSaveAsHeader, "6" } } });
            async Task<(int Methods, int Folders)> Counts() => ((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count,
                (await client.GetFromJsonAsync<JsonArray>($"{MethodsUrl}/folders"))!.Count);
            var before = await Counts();
            var tampered = target.DeepClone();
            var tamperedIntent = intent.DeepClone().AsObject();
            var deniedField = workingBaseline ? "basePoint1WavelengthId" : disablePeak
                ? "signalEndWavelengthId" : "basePoint2WavelengthId";
            tampered["quant"]![deniedField] = null;
            if (workingBaseline) tamperedIntent["editBasePoint1"] = true;
            if (disablePeak) tamperedIntent["editSignalEnd"] = true;
            using var denied = await Send(Command(Guid.NewGuid(), tampered, tamperedIntent));
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            AssertIssue((await denied.Content.ReadFromJsonAsync<JsonObject>())!, workingBaseline || disablePeak
                ? "MethodPreparedWorkingCopySettingsEditsInvalid" : "MethodPreparedWorkingCopyMismatch",
                workingBaseline || disablePeak ? "preparedWorkingCopySettingsEdits" : "configuration");
            if (activatePeak || scenario == "AreaEnd")
            {
                var foreign = target.DeepClone();
                foreign["quant"]!["signalEndWavelengthId"] = Guid.NewGuid();
                using var badEnd = await Send(Command(Guid.NewGuid(), foreign, intent));
                Assert.Equal(HttpStatusCode.BadRequest, badEnd.StatusCode);
                AssertIssue((await badEnd.Content.ReadFromJsonAsync<JsonObject>())!, "InvalidWavelengthQuantField", "configuration.quant.signalEndWavelengthId");
            }
            Assert.Equal(before, await Counts());
            var valid = Command(Guid.NewGuid(), target, intent);
            using var created = await Send(valid);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var copy = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(JsonNode.DeepEquals(target, copy["configuration"]));
            Assert.True(JsonNode.DeepEquals(source["wavelengthDecimalText"], copy["wavelengthDecimalText"]));
            using var replay = await Send(valid);
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            Assert.Equal((before.Methods + 1, before.Folders + 1), await Counts());
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
            persisted.Add(source);
            persisted.Add(copy);
        }
        await using var reopened = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(reopened, "tenant-a");
        EnableDilution(fresh);
        foreach (var expected in persisted)
            Assert.True(JsonNode.DeepEquals(expected, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{(Guid)expected["methodId"]!}")));
    }
}
