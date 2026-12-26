using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodPreparedWorkingCopySettingsApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceFact]
    public async Task PreparedWorkingCopySettingsAreExactActiveAndDoNotChangeBareV6Receipts()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var caps = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(6, (int?)caps["quantPreparedWorkingCopySaveAsVersion"]);
        Assert.Equal(1, (int?)caps["quantPreparedWorkingCopySettingsVersion"]);
        var copies = new List<(Guid Id, JsonNode Config, Guid? Selected)>();
        foreach (var (discrete, diluted, oldType, newType) in new[]
        {
            (false, true, "MultiStandard", "Factor"), (true, true, "MultiStandard", "SingleStandard"),
            (true, false, "Factor", "MultiStandard"), (false, false, "MultiStandard", "MultiStandard"),
        })
        {
            Guid firstId, secondId;
            var config = diluted ? DilutedConfiguration(discrete, out firstId, out secondId) : DissolvedConfiguration(discrete, out firstId, out secondId);
            var rows = config["sampleTemplate"]!["rows"]!.AsArray();
            var sample = rows[0]!.DeepClone();
            sample["id"] = Guid.NewGuid();
            sample["type"] = "Sample";
            sample["sampleId"] = "Ordinary sample";
            rows.Add(sample);
            var settings = config["calibration"]!;
            settings["type"] = oldType;
            settings["standardLevel"] = null;
            settings["checkR2"] = true;
            settings["checkStandardTolerance"] = true;
            settings["checkControlTolerance"] = false;
            settings["factor"] = "000.40000";
            settings["standards"] = new JsonArray(
                new JsonObject { ["rowId"] = firstId, ["response"] = null, ["excluded"] = true },
                new JsonObject { ["rowId"] = secondId, ["response"] = "004.00000", ["excluded"] = false });
            if (discrete)
                config["wavelengths"]![1]!["wavelengthNm"] = JsonNode.Parse("650.000000000000000000007");
            else
            {
                config["acquisition"]!["endWavelengthNm"] = JsonNode.Parse("400.000000000000000000007");
                config["analyticalWavelengthNm"] = JsonNode.Parse("260.000000000000000000001");
                config["quant"]!["signalStartNm"] = "260.000000000000000000001";
            }
            var label = $"{discrete}-{diluted}-{newType}";
            using var seeded = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Settings source " + label, configuration = config });
            Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
            var source = (await seeded.Content.ReadFromJsonAsync<JsonObject>())!;
            var origin = new { operation = "SaveAs", sourceMethodId = (Guid)source["methodId"]!, sourceDraftVersion = 1 };
            var baseline = source["configuration"]!;
            var desired = baseline.DeepClone();
            var scan = source["scanningQuantDecimalText"]?.DeepClone();
            var wave = source["wavelengthDecimalText"]?.DeepClone();
            var legacyScan = scan?.DeepClone();
            var calibration = newType != oldType;
            var addedModel = new { editCurveType = newType == "MultiStandard" && calibration, editForceZero = newType == "MultiStandard" && calibration,
                editStandardLevel = newType == "SingleStandard", editFactor = false, editSlope = false, editIntercept = false };
            var baselineModelChanges = newType == "SingleStandard" || newType == "MultiStandard" && calibration;
            var calSelector = new { editType = calibration, editR2Limit = true, editStandardTolerance = true, editControlTolerance = false };
            var scanSelector = new { editInterval = true, editSpeed = true, editOrdinateMode = diluted,
                editSignalStart = diluted, editSignalEnd = diluted, editBaselineMode = diluted, editBasePoint1 = diluted, editBasePoint2 = diluted };
            const string preciseStart = "260.000000000000000000002";
            desired["calibration"]!["type"] = newType;
            desired["calibration"]!["r2Limit"] = "0.925000";
            desired["calibration"]!["standardTolerance"] = "4.50000";
            if (newType == "SingleStandard") desired["calibration"]!["standardLevel"] = "02.00000";
            if (calibration && newType == "MultiStandard")
            {
                desired["calibration"]!["curveType"] = "Quadratic";
                desired["calibration"]!["forceZero"] = true;
            }
            if (discrete)
                desired["analyticalWavelengthId"] = desired["wavelengths"]![1]!["id"]!.DeepClone();
            else
            {
                scan!["intervalNm"] = "0.500000000000000000001";
                scan["speedNmPerMin"] = "720.000000000000000000001";
                desired["acquisition"]!["intervalNm"] = JsonNode.Parse((string)scan["intervalNm"]!);
                desired["acquisition"]!["speedNmPerMin"] = JsonNode.Parse((string)scan["speedNmPerMin"]!);
                if (diluted)
                {
                    scan["analyticalWavelengthNm"] = preciseStart;
                    desired["analyticalWavelengthNm"] = JsonNode.Parse(preciseStart);
                    desired["quant"]!["signalStartNm"] = preciseStart;
                    desired["quant"]!["ordinateMode"] = "PeakHeight";
                    desired["quant"]!["signalEndNm"] = "315.123400";
                    desired["quant"]!["baselineMode"] = "TwoPoint";
                    desired["quant"]!["basePoint1Nm"] = "250.10000";
                    desired["quant"]!["basePoint2Nm"] = "340.20000";
                }
            }
            // An extension composes with an already-supported V6 Sample change.
            desired["sampleTemplate"]!["rows"]![2]!["dissolvedSolid"]!["weightMg"] = "0018.0000";
            var scope = new { calibration = calSelector, scan = discrete ? null : scanSelector,
                wavelength = discrete ? new { editAnalyticalWavelengthId = true } : null };
            async Task<(int Methods, int Folders)> Counts() => (
                (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count,
                (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            object Payload(Guid id, JsonNode settings, object? extra, object? model, JsonNode? precision) => new
            {
                requestId = id, name = "Settings copy " + label, configuration = settings, origin,
                newFolder = new { name = "Settings " + label },
                scanningQuantDecimalText = precision, wavelengthDecimalText = wave,
                preparedCalibrationModelEdits = model, preparedWorkingCopySettingsEdits = extra,
            };
            Task<HttpResponseMessage> Send(object body, string version = "6")
            {
                var request = new HttpRequestMessage(HttpMethod.Post, MethodsUrl) { Content = JsonContent.Create(body) };
                request.Headers.Add(PreparedSampleSaveAsHeader, version);
                return client.SendAsync(request);
            }
            async Task Reject(JsonNode cfg, object? extra, object? model, string code, string field, JsonNode? precision = null, string version = "6")
            {
                using var denied = await Send(Payload(Guid.NewGuid(), cfg, extra, model, precision ?? scan), version);
                Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
                AssertIssue((await denied.Content.ReadFromJsonAsync<JsonObject>())!, code, field);
            }

            var baselineCounts = await Counts();
            await Reject(desired, scope, baselineModelChanges ? addedModel : null, "MethodPreparedWorkingCopyUnavailable", "configuration", version: "5");
            await Reject(desired, new { }, null, "MethodPreparedWorkingCopySettingsEditsInvalid", "preparedWorkingCopySettingsEdits");
            await Reject(desired, new { calibration = calSelector with { editControlTolerance = true } },
                baselineModelChanges ? addedModel : null, "MethodPreparedWorkingCopySettingsEditsInvalid", "preparedWorkingCopySettingsEdits");
            await Reject(desired, discrete ? new { scan = scanSelector } : (object)new { wavelength = new { editAnalyticalWavelengthId = true } },
                null, "MethodPreparedWorkingCopySettingsEditsInvalid", "preparedWorkingCopySettingsEdits");
            using (var unknown = await Send(Payload(Guid.NewGuid(), desired, new { calibration = calSelector, foreign = true }, null, scan)))
                Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
            using (var incomplete = await Send(Payload(Guid.NewGuid(), desired, new { calibration = new { editType = true } }, null, scan)))
                Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
            if (!discrete && diluted)
            {
                var forged = scan!.DeepClone();
                forged["analyticalWavelengthNm"] = "260.000000000000000000003"; // Same JSON Number, different exact CLR Decimal.
                var aliased = desired.DeepClone();
                aliased["analyticalWavelengthNm"] = 260;
                using var ordinary = await client.PostAsJsonAsync(MethodsUrl + "/validate", new
                {
                    name = "Legacy aliases accepted", configuration = aliased, scanningQuantDecimalText = forged,
                });
                Assert.True((bool)(await ordinary.Content.ReadFromJsonAsync<JsonObject>())!["isValid"]!);
                await Reject(aliased, scope, null, "MethodPreparedWorkingCopySettingsEditsInvalid", "preparedWorkingCopySettingsEdits", forged);

                var dormant = desired.DeepClone();
                dormant["quant"]!["ordinateMode"] = "Wavelength";
                await Reject(dormant, new { calibration = calSelector, scan = scanSelector with { editOrdinateMode = false } },
                    null, "MethodPreparedWorkingCopySettingsEditsInvalid", "preparedWorkingCopySettingsEdits");
                var noOp = desired.DeepClone();
                noOp["quant"]!["signalStartNm"] = baseline["quant"]!["signalStartNm"]!.DeepClone();
                noOp["analyticalWavelengthNm"] = baseline["analyticalWavelengthNm"]!.DeepClone();
                var unchangedStart = scan.DeepClone();
                unchangedStart["analyticalWavelengthNm"] = legacyScan!["analyticalWavelengthNm"]!.DeepClone();
                await Reject(noOp, scope, null, "MethodPreparedWorkingCopySettingsEditsInvalid", "preparedWorkingCopySettingsEdits", unchangedStart);
            }
            if (newType == "SingleStandard")
            {
                var implicitOnly = desired.DeepClone();
                implicitOnly["calibration"]!["standardLevel"] = null;
                await Reject(implicitOnly, scope, null, "MethodPreparedStandardLevelUnavailable", "configuration.calibration.standardLevel");
                var excludedOnly = desired.DeepClone();
                excludedOnly["calibration"]!["standardLevel"] = "1.000";
                await Reject(excludedOnly, scope, addedModel, "MethodPreparedStandardLevelUnavailable", "configuration.calibration.standardLevel");
            }
            Assert.Equal(baselineCounts, await Counts());

            var id = Guid.NewGuid();
            var command = Payload(id, desired, scope, baselineModelChanges ? addedModel : null, scan);
            using var created = await Send(command);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var detail = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(JsonNode.DeepEquals(desired, detail["configuration"]));
            Assert.True(detail["configuration"]!["calibration"]!["standards"]![0]!.AsObject().ContainsKey("response"));
            Assert.Null(detail["configuration"]!["calibration"]!["standards"]![0]!["response"]);
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/" + origin.sourceMethodId)));
            using var advance = await client.PutAsJsonAsync($"{MethodsUrl}/{origin.sourceMethodId}/draft", new
            {
                name = "Advanced " + label, expectedDraftVersion = 1, configuration = baseline,
            });
            Assert.Equal(HttpStatusCode.OK, advance.StatusCode);
            await AssertCode(HttpStatusCode.Conflict, "MethodPreparedSaveAsSourceChanged",
                Send(Payload(Guid.NewGuid(), desired, scope, baselineModelChanges ? addedModel : null, scan)));
            await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict",
                Send(Payload(id, desired, null, baselineModelChanges ? addedModel : null, scan)));
            using var replay = await Send(command);
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(detail, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            Assert.True(JsonNode.DeepEquals(detail, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{id}")));
            Assert.Equal((baselineCounts.Methods + 1, baselineCounts.Folders + 1), await Counts());
            copies.Add(((Guid)detail["methodId"]!, desired, newType == "SingleStandard" ? secondId : null));

            // An old V6 payload with an omitted block has the same receipt identity as explicit null.
            var idBare = Guid.NewGuid();
            var ordinaryOnly = baseline.DeepClone();
            ordinaryOnly["sampleTemplate"]!["rows"]![2]!["dissolvedSolid"]!["weightMg"] = "0012.000";
            var bare = new JsonObject
            {
                ["requestId"] = idBare, ["name"] = "Bare V6 " + label, ["configuration"] = ordinaryOnly,
                ["origin"] = new JsonObject { ["operation"] = "SaveAs", ["sourceMethodId"] = origin.sourceMethodId, ["sourceDraftVersion"] = 2 },
                ["scanningQuantDecimalText"] = legacyScan?.DeepClone(), ["wavelengthDecimalText"] = wave?.DeepClone(),
            };
            using var without = await Send(bare);
            Assert.Equal(HttpStatusCode.Created, without.StatusCode);
            var bareDetail = await without.Content.ReadFromJsonAsync<JsonObject>();
            bare["preparedWorkingCopySettingsEdits"] = null;
            using var asNull = await Send(bare);
            Assert.Equal(HttpStatusCode.Created, asNull.StatusCode);
            Assert.True(JsonNode.DeepEquals(bareDetail, await asNull.Content.ReadFromJsonAsync<JsonObject>()));
        }
        await using var reopened = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(reopened, "tenant-a");
        EnableDilution(fresh);
        foreach (var (id, expected, selected) in copies)
        {
            var reopenedDetails = (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{id}"))!;
            Assert.True(JsonNode.DeepEquals(expected, reopenedDetails["configuration"]));
            if (selected is not { } chosen) continue;
            using var ready = await fresh.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Select actual level", configuration = expected });
            var plotted = (await ready.Content.ReadFromJsonAsync<JsonObject>())!["calibrationPreview"]!;
            var point = Assert.Single(plotted["points"]!.AsArray());
            Assert.Equal(chosen, (Guid)point!["rowId"]!);
            Assert.Equal(2d, (double)point["concentration"]!);
        }
    }
}
