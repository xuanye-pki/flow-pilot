using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodPreparedWorkingCopySaveAsApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceFact]
    public async Task PreparedWorkingCopySaveAsCombinesOnlyExplicitActiveChangesAndPreservesReplay()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var capability = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(6, (int?)capability["quantPreparedWorkingCopySaveAsVersion"]);
        var persisted = new List<(Guid Id, JsonNode Exact, double[] Coefficients, Guid? Selected)>();
        foreach (var (discrete, diluted, type, coefficients) in new[]
        {
            (false, false, "MultiStandard", new[] { 0d, 0d, 1d }),
            (true, true, "SingleStandard", new[] { 0d, 3.2d }),
            (false, true, "Factor", new[] { 0d, 2.5d }),
            (true, false, "SlopeIntercept", new[] { -.125d, 1.75d }),
        })
        {
            Guid firstId, secondId;
            var config = diluted ? DilutedConfiguration(discrete, out firstId, out secondId) : DissolvedConfiguration(discrete, out firstId, out secondId);
            var rows = config["sampleTemplate"]!["rows"]!.AsArray();
            rows[0]!["dissolvedSolid"]!["weightMg"] = "0005.0000";
            rows[1]!["dissolvedSolid"]!["weightMg"] = "0010.0000";
            JsonNode Row(Guid id, string label, string kind, string weight)
            {
                var row = rows[0]!.DeepClone();
                row["id"] = id;
                row["sampleId"] = label;
                row["type"] = kind;
                row["dissolvedSolid"]!["weightMg"] = weight;
                rows.Add(row);
                return row;
            }
            var thirdId = Guid.NewGuid();
            var excludedId = Guid.NewGuid();
            Row(thirdId, "Third standard", "Standard", "15.0000");
            Row(excludedId, "Excluded unknown response", "Standard", "20.000");
            Row(Guid.NewGuid(), "Existing QC", "Control", "22.5000");
            Row(Guid.NewGuid(), "Ordinary sample", "Sample", "10.00000");
            var calibration = config["calibration"]!;
            calibration["type"] = type;
            calibration["curveType"] = "Linear";
            calibration["forceZero"] = false;
            calibration["factor"] = "050.0000";
            calibration["slope"] = "01.0000";
            calibration["intercept"] = "-0.00000";
            calibration["standardLevel"] = type == "SingleStandard" ? "00.50000" : "009.00000";
            calibration["standards"] = new JsonArray(
                new JsonObject { ["rowId"] = secondId, ["response"] = "4.00000", ["excluded"] = false },
                new JsonObject { ["rowId"] = excludedId, ["response"] = null, ["excluded"] = true },
                new JsonObject { ["rowId"] = firstId, ["response"] = "001.0000", ["excluded"] = false },
                new JsonObject { ["rowId"] = thirdId, ["response"] = "9.00000", ["excluded"] = false });
            var exact = discrete ? "562.000000000000000000007" : "400.000000000000000000001";
            if (discrete) config["wavelengths"]![0]!["wavelengthNm"] = JsonNode.Parse(exact);
            else
            {
                config["acquisition"]!["startWavelengthNm"] = JsonNode.Parse("200.000000000000000000007");
                config["acquisition"]!["endWavelengthNm"] = JsonNode.Parse(exact);
            }
            using var seeded = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "V6 source " + type, configuration = config });
            Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
            var source = (await seeded.Content.ReadFromJsonAsync<JsonObject>())!;
            var origin = new { operation = "SaveAs", sourceMethodId = (Guid)source["methodId"]!, sourceDraftVersion = 1 };
            var saved = source["configuration"]!;
            var edited = saved.DeepClone();
            var scan = source["scanningQuantDecimalText"]?.DeepClone();
            var wave = source["wavelengthDecimalText"]?.DeepClone();
            var selection = new { editCurveType = type == "MultiStandard", editForceZero = type == "MultiStandard",
                editStandardLevel = type == "SingleStandard", editFactor = type == "Factor",
                editSlope = type == "SlopeIntercept", editIntercept = type == "SlopeIntercept" };
            var optics = new { editComponentName = true, editScanStart = false, editScanEnd = true, wavelengthIds = Array.Empty<Guid>() };
            object? responseEdits = null;
            object? quantEdits = null;
            var controls = edited["calibration"]!;
            switch (type)
            {
                case "MultiStandard":
                    controls["curveType"] = "Quadratic";
                    controls["forceZero"] = true;
                    // Combined V1/V2/V3/V5 with the new model. x = 1.25 -> y = 1.5625;
                    // another ordinary and control preparation changes, not fit data.
                    edited["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!["weightMg"] = "06.250000";
                    edited["sampleTemplate"]!["rows"]![4]!["dissolvedSolid"]!["weightMg"] = "24.0000";
                    edited["sampleTemplate"]!["rows"]![5]!["dissolvedSolid"]!["preparationVolumeMl"] = "04.000";
                    controls["standards"]![2]!["response"] = "001.562500";
                    responseEdits = new[] { new { rowId = firstId, response = "001.562500", excluded = false } };
                    edited["quant"]!["componentName"] = "Updated V6 analyte";
                    exact = "400.000000000000000000002";
                    scan!["endWavelengthNm"] = exact;
                    edited["acquisition"]!["endWavelengthNm"] = JsonNode.Parse(exact);
                    quantEdits = optics;
                    break;
                case "SingleStandard":
                    // The actual selected level exists only after the V5 standard prep edit.
                    controls["standardLevel"] = "001.25000";
                    edited["sampleTemplate"]!["rows"]![1]!["dissolvedSolid"]!["weightMg"] = "012.50000";
                    controls["standards"]![2]!["excluded"] = true;
                    responseEdits = new[] { new { rowId = firstId, response = "001.0000", excluded = true } };
                    break;
                case "Factor":
                    controls["factor"] = "000.40000";
                    break;
                case "SlopeIntercept":
                    controls["slope"] = "+001.75000";
                    controls["intercept"] = "-000.12500";
                    break;
            }
            var preview = edited.DeepClone();
            if (discrete) preview["wavelengths"]![0]!["wavelengthNm"] = 562;
            else
            {
                preview["acquisition"]!["startWavelengthNm"] = 200;
                preview["acquisition"]!["endWavelengthNm"] = 400;
            }
            var selected = selection.editStandardLevel ? secondId : (Guid?)null;
            await CheckPreview(client, edited, coefficients, selected);
            async Task<(int Methods, int Folders)> Counts() => (
                (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count,
                (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            object Copy(Guid id, JsonNode body, object? model, object? responses, object? quant, bool withOptics = true) => new
            {
                requestId = id, name = "Independent V6 " + type, configuration = body, origin,
                newFolder = new { name = "V6 copies " + type },
                scanningQuantDecimalText = withOptics ? scan : null, wavelengthDecimalText = withOptics ? wave : null,
                preparedCalibrationModelEdits = model, preparedCalibrationEdits = responses, preparedQuantEdits = quant,
            };
            Task<HttpResponseMessage> Send(object body, string version)
            {
                var request = new HttpRequestMessage(HttpMethod.Post, MethodsUrl) { Content = JsonContent.Create(body) };
                request.Headers.Add(PreparedSampleSaveAsHeader, version);
                return client.SendAsync(request);
            }
            async Task Reject(JsonNode body, object? model, string code, string field, string version = "6", bool withOptics = true)
            {
                using var reply = await Send(Copy(Guid.NewGuid(), body, model, responseEdits, quantEdits, withOptics), version);
                Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
                AssertIssue((await reply.Content.ReadFromJsonAsync<JsonObject>())!, code, field);
            }
            var baseline = await Counts();
            await Reject(preview, selection, "MethodPreparedWorkingCopyUnavailable", "configuration", "5");
            await Reject(preview, selection, "MethodPreparedSaveAsPrecisionUnavailable", "configuration", withOptics: false);
            await Reject(preview, null, responseEdits is null && quantEdits is null ? "MethodPreparedWorkingCopyChangeRequired" :
                "MethodPreparedWorkingCopyMismatch", "configuration");
            using (var unknown = await Send(Copy(Guid.NewGuid(), preview, new { editCurveType = true, editForceZero = true,
                editStandardLevel = false, editFactor = false, editSlope = false, editIntercept = false, extra = true }, responseEdits, quantEdits), "6"))
                Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
            using (var missing = await Send(Copy(Guid.NewGuid(), preview, new { editCurveType = true }, responseEdits, quantEdits), "6"))
                Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            var unselected = preview.DeepClone();
            unselected["calibration"]!["allowExtrapolation"] = true;
            await Reject(unselected, selection, "MethodPreparedWorkingCopyMismatch", "configuration");
            var switched = preview.DeepClone();
            switched["calibration"]!["type"] = type == "Factor" ? "MultiStandard" : "Factor";
            await Reject(switched, selection, "MethodPreparedCalibrationModelEditsInvalid", "preparedCalibrationModelEdits");
            var noOp = preview.DeepClone();
            foreach (var key in new[] { "curveType", "forceZero", "standardLevel", "factor", "slope", "intercept" })
                noOp["calibration"]![key] = saved["calibration"]![key]?.DeepClone();
            await Reject(noOp, selection, "MethodPreparedCalibrationModelEditsInvalid", "preparedCalibrationModelEdits");
            // Mark an inactive field as selected even though it contains a valid raw decimal.
            var inactive = preview.DeepClone();
            inactive["calibration"]![type == "Factor" ? "intercept" : "factor"] = "2.1250";
            await Reject(inactive, selection with { editFactor = type != "Factor", editIntercept = type == "Factor" || selection.editIntercept },
                "MethodPreparedCalibrationModelEditsInvalid", "preparedCalibrationModelEdits");
            if (selected is not null)
            {
                var excludedOnly = preview.DeepClone();
                excludedOnly["calibration"]!["standardLevel"] = "2.000"; // Only a saved excluded row matches.
                await Reject(excludedOnly, selection, "MethodPreparedStandardLevelUnavailable", "configuration.calibration.standardLevel");
                excludedOnly["calibration"]!["standardLevel"] = "1.250000000000000000001"; // A binary64 alias is not equality.
                await Reject(excludedOnly, selection, "MethodPreparedStandardLevelUnavailable", "configuration.calibration.standardLevel");
                excludedOnly["calibration"]!["standardLevel"] = "0.500000"; // Different spelling, same numerical level.
                await Reject(excludedOnly, selection, "MethodPreparedCalibrationModelEditsInvalid", "preparedCalibrationModelEdits");
                var disallowed = preview.DeepClone();
                disallowed["calibration"]!["standards"]![0]!["excluded"] = true;
                using var result = await Send(Copy(Guid.NewGuid(), disallowed, selection, new[]
                {
                    new { rowId = firstId, response = "001.0000", excluded = true },
                    new { rowId = secondId, response = "4.00000", excluded = true },
                }, null), "6");
                Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
                AssertIssue((await result.Content.ReadFromJsonAsync<JsonObject>())!, "MethodPreparedStandardLevelUnavailable", "configuration.calibration.standardLevel");
            }
            Assert.Equal(baseline, await Counts());

            var id = Guid.NewGuid();
            var command = Copy(id, preview, selection, responseEdits, quantEdits);
            using var created = await Send(command, "6");
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var detail = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
            var copy = (Guid)detail["methodId"]!;
            Assert.True(JsonNode.DeepEquals(edited, detail["configuration"]));
            Assert.True(detail["configuration"]!["calibration"]!["standards"]![1]!.AsObject().ContainsKey("response"));
            Assert.Null(detail["configuration"]!["calibration"]!["standards"]![1]!["response"]);
            var raw = Assert.Single(await fixture.ReadDraftVersionsAsync(copy)).Configuration;
            Assert.Contains(exact, raw);
            Assert.Contains(discrete ? "562.000000000000000000007" : "200.000000000000000000007", raw);
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{origin.sourceMethodId}")));
            using var advance = await client.PutAsJsonAsync($"{MethodsUrl}/{origin.sourceMethodId}/draft",
                new { expectedDraftVersion = 1, name = "Advanced " + type, configuration = saved });
            Assert.Equal(HttpStatusCode.OK, advance.StatusCode);
            await AssertCode(HttpStatusCode.Conflict, "MethodPreparedSaveAsSourceChanged",
                Send(Copy(Guid.NewGuid(), preview, selection, responseEdits, quantEdits), "6"));
            await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict",
                Send(Copy(id, preview, selection with { editFactor = !selection.editFactor }, responseEdits, quantEdits), "6"));
            using var replay = await Send(command, "6");
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(detail, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            Assert.True(JsonNode.DeepEquals(detail, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{id}")));
            Assert.Equal((baseline.Methods + 1, baseline.Folders + 1), await Counts());
            persisted.Add((copy, edited, coefficients, selected));
        }
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a");
        EnableDilution(fresh);
        foreach (var item in persisted)
        {
            var exact = (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{item.Id}"))!["configuration"]!;
            Assert.True(JsonNode.DeepEquals(item.Exact, exact));
            await CheckPreview(fresh, exact, item.Coefficients, item.Selected);
        }

        static async Task CheckPreview(HttpClient api, JsonNode configuration, double[] coefficients, Guid? level)
        {
            using var response = await api.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Working-copy preview", configuration });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var validation = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True((bool)validation["isValid"]!);
            var preview = validation["calibrationPreview"]!;
            Assert.Equal("Ready", (string?)preview["status"]);
            var actual = preview["coefficients"]!.AsArray();
            Assert.Equal(coefficients.Length, actual.Count);
            for (var i = 0; i < actual.Count; i++) Assert.Equal(coefficients[i], (double)actual[i]!, 11);
            if (level is { } selected)
            {
                var point = Assert.Single(preview["points"]!.AsArray());
                Assert.Equal(selected, (Guid)point!["rowId"]!);
                Assert.Equal(1.25, (double)point["concentration"]!);
            }
        }
    }
}
