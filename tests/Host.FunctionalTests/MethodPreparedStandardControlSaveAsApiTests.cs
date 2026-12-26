using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodPreparedStandardControlSaveAsApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceFact]
    public async Task PreparedStandardControlSaveAsKeepsStableRawRowsAndUsesEstablishedCalibration()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var capability = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(5, (int?)capability["quantPreparedStandardControlSaveAsVersion"]);
        var copied = new List<(Guid Id, JsonNode Configuration, Guid Standard, Guid Control, decimal StandardX, decimal ControlX)>();
        foreach (var (discrete, diluted, editStandard, editControl, editSample) in new[]
        {
            (false, false, true, true, true), (true, true, true, true, true),
            (false, true, true, false, false), (true, false, false, true, false),
        })
        {
            Guid standardId;
            var config = diluted ? DilutedConfiguration(discrete, out standardId, out _) : DissolvedConfiguration(discrete, out standardId, out _);
            var rows = config["sampleTemplate"]!["rows"]!.AsArray();
            JsonNode AddRow(Guid id, string name, string type, string weight)
            {
                var row = rows[0]!.DeepClone();
                row["id"] = id;
                row["sampleId"] = name;
                row["type"] = type;
                row["dissolvedSolid"]!["weightMg"] = weight;
                rows.Add(row);
                return row;
            }
            var emptyId = Guid.NewGuid();
            var control = Guid.NewGuid();
            AddRow(emptyId, "Unset standard", "Standard", "30.0000");
            AddRow(control, "Existing QC", "Control", "0015.0000");
            AddRow(Guid.NewGuid(), "Ordinary sample", "Sample", "08.000");
            AddRow(Guid.NewGuid(), "Blank", "Blank", "01.0").AsObject().Remove("dissolvedSolid");
            var calibration = config["calibration"]!;
            calibration["type"] = "MultiStandard";
            calibration["standardLevel"] = "02.0000";
            var oldEntries = calibration["standards"]!;
            calibration["standards"] = new JsonArray(oldEntries[1]!.DeepClone(),
                new JsonObject { ["rowId"] = emptyId, ["response"] = null, ["excluded"] = false }, oldEntries[0]!.DeepClone());
            var exact = discrete ? "562.000000000000000000007" : "400.000000000000000000007";
            if (discrete) config["wavelengths"]![0]!["wavelengthNm"] = JsonNode.Parse(exact);
            else config["acquisition"]!["endWavelengthNm"] = JsonNode.Parse(exact);
            var label = $"{discrete}-{diluted}";
            using var seeded = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "V5 source " + label, configuration = config });
            Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
            var source = (await seeded.Content.ReadFromJsonAsync<JsonObject>())!;
            var origin = new { operation = "SaveAs", sourceMethodId = (Guid)source["methodId"]!, sourceDraftVersion = 1 };
            var saved = source["configuration"]!;
            var replacement = saved.DeepClone();
            JsonNode Prep(JsonNode cfg, int index) => cfg["sampleTemplate"]!["rows"]![index]!["dissolvedSolid"]!;
            void EditPrep(int index, string weight, string volume)
            {
                var prep = Prep(replacement, index);
                prep["weightMg"] = weight;
                prep["preparationVolumeMl"] = volume;
                if (diluted)
                {
                    prep["dilution"]!["aliquotVolumeMl"] = index == 0 ? "02.00000" : "03.00000";
                    prep["dilution"]!["finalVolumeMl"] = "08.0000";
                }
            }
            if (editStandard) EditPrep(0, "0012.00000", "04.0000");
            if (editControl) EditPrep(3, "0024.00000", "06.0000");
            if (editSample) EditPrep(4, "0018.0000", "05.0000");
            var scan = source["scanningQuantDecimalText"]?.DeepClone();
            var wave = source["wavelengthDecimalText"]?.DeepClone();
            var expectedStd = editStandard ? diluted ? 0.75m : 3m : 2m;
            var expectedControl = editControl ? diluted ? 1.5m : 4m : 1.5m;
            await CheckEffective(client, replacement, standardId, control, expectedStd, expectedControl);

            object Copy(Guid requestId, JsonNode cfg, object? calibrationEdits = null, object? quant = null,
                bool includeExact = true, bool asClone = false) => new
            {
                requestId, name = "Independent V5 " + label, configuration = cfg,
                origin = asClone ? origin with { operation = "Clone" } : origin,
                newFolder = new { name = "Role prep copies " + label },
                scanningQuantDecimalText = includeExact ? scan : null, wavelengthDecimalText = includeExact ? wave : null,
                preparedCalibrationEdits = calibrationEdits, preparedQuantEdits = quant,
            };
            Task<HttpResponseMessage> Send(object body, string version)
            {
                var request = new HttpRequestMessage(HttpMethod.Post, MethodsUrl) { Content = JsonContent.Create(body) };
                request.Headers.Add(PreparedSampleSaveAsHeader, version);
                return client.SendAsync(request);
            }
            async Task Reject(object body, string version, string code, string path)
            {
                using var reply = await Send(body, version);
                Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
                AssertIssue((await reply.Content.ReadFromJsonAsync<JsonObject>())!, code, path);
            }
            async Task<(int Methods, int Folders)> Counts() => (
                (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count,
                (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            var before = await Counts();
            await Reject(Copy(Guid.NewGuid(), replacement), "1", "MethodPreparedSaveAsSampleInputsOnly", "configuration");
            await Reject(Copy(Guid.NewGuid(), replacement, asClone: true), "5", "MethodPreparedStandardControlCopyUnavailable", "configuration");
            await Reject(Copy(Guid.NewGuid(), replacement, includeExact: false), "5", "MethodPreparedSaveAsPrecisionUnavailable", "configuration");
            var ordinaryOnly = saved.DeepClone();
            Prep(ordinaryOnly, 4)["weightMg"] = "21.0";
            await Reject(Copy(Guid.NewGuid(), ordinaryOnly), "5", "MethodPreparedStandardControlChangeRequired", "configuration.sampleTemplate");
            await Reject(Copy(Guid.NewGuid(), saved), "5", "MethodPreparedStandardControlChangeRequired", "configuration.sampleTemplate");

            var indexEdited = editStandard ? 0 : 3;
            var nonpositive = replacement.DeepClone();
            Prep(nonpositive, indexEdited)["weightMg"] = "-0.000";
            await Reject(Copy(Guid.NewGuid(), nonpositive), "5", "InvalidSamplePreparationInput",
                $"configuration.sampleTemplate.rows[{indexEdited}].dissolvedSolid.weightMg");
            var incomplete = replacement.DeepClone();
            Prep(incomplete, indexEdited)["preparationVolumeMl"] = " ";
            await Reject(Copy(Guid.NewGuid(), incomplete), "5", "MissingSamplePreparationInput",
                $"configuration.sampleTemplate.rows[{indexEdited}].dissolvedSolid.preparationVolumeMl");
            var blank = replacement.DeepClone();
            blank["sampleTemplate"]!["rows"]![5]!["dissolvedSolid"] = Prep(replacement, indexEdited).DeepClone();
            await Reject(Copy(Guid.NewGuid(), blank), "5", "MethodPreparedStandardControlMismatch", "configuration");
            var hidden = replacement.DeepClone();
            hidden["sampleTemplate"]!["rows"]![0]!["comments"] = "Changed outside preparation";
            await Reject(Copy(Guid.NewGuid(), hidden), "5", "MethodPreparedStandardControlMismatch", "configuration");
            var swapped = replacement.DeepClone();
            var oldOrder = swapped["sampleTemplate"]!["rows"]!.AsArray();
            swapped["sampleTemplate"]!["rows"] = new JsonArray(oldOrder[1]!.DeepClone(), oldOrder[0]!.DeepClone(),
                oldOrder[2]!.DeepClone(), oldOrder[3]!.DeepClone(), oldOrder[4]!.DeepClone(), oldOrder[5]!.DeepClone());
            await Reject(Copy(Guid.NewGuid(), swapped), "5", editControl ? "MethodPreparedStandardControlMismatch" :
                "MethodPreparedStandardControlChangeRequired", editControl ? "configuration" : "configuration.sampleTemplate");
            var fit = replacement.DeepClone();
            fit["calibration"]!["standardLevel"] = "9.0";
            await Reject(Copy(Guid.NewGuid(), fit), "5", "MethodPreparedStandardControlMismatch", "configuration");
            await Reject(Copy(Guid.NewGuid(), replacement, new[] { new { rowId = standardId, response = "1.000", excluded = false } }),
                "5", "MethodPreparedStandardControlCopyUnavailable", "configuration");
            await Reject(Copy(Guid.NewGuid(), replacement, quant: new { editComponentName = true, editScanStart = false, editScanEnd = false, wavelengthIds = Array.Empty<Guid>() }),
                "5", "MethodPreparedStandardControlCopyUnavailable", "configuration");
            if (!diluted)
            {
                var dormant = replacement.DeepClone();
                Prep(dormant, indexEdited)["dilution"] = new JsonObject { ["aliquotVolumeMl"] = "2.00", ["finalVolumeMl"] = "4.00" };
                await Reject(Copy(Guid.NewGuid(), dormant), "5", "MethodPreparedStandardControlCopyUnavailable", "configuration");
            }
            Assert.Equal(before, await Counts());

            var requestId = Guid.NewGuid();
            var command = Copy(requestId, replacement);
            using var reply = await Send(command, "5");
            Assert.Equal(HttpStatusCode.Created, reply.StatusCode);
            var detail = (await reply.Content.ReadFromJsonAsync<JsonObject>())!;
            var created = (Guid)detail["methodId"]!;
            var stored = detail["configuration"]!;
            Assert.True(JsonNode.DeepEquals(replacement, stored));
            var responses = stored["calibration"]!["standards"]!;
            Assert.True(responses[1]!.AsObject().ContainsKey("response"));
            Assert.Null(responses[1]!["response"]);
            Assert.Contains(exact, Assert.Single(await fixture.ReadDraftVersionsAsync(created)).Configuration);
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{origin.sourceMethodId}")));
            using var advance = await client.PutAsJsonAsync($"{MethodsUrl}/{origin.sourceMethodId}/draft",
                new { expectedDraftVersion = 1, name = "Advance " + label, configuration = saved });
            Assert.Equal(HttpStatusCode.OK, advance.StatusCode);
            await AssertCode(HttpStatusCode.Conflict, "MethodPreparedSaveAsSourceChanged",
                Send(Copy(Guid.NewGuid(), replacement), "5"));
            await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", Send(command, "1"));
            using var replay = await Send(command, "5");
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(detail, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            Assert.True(JsonNode.DeepEquals(detail, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}")));
            Assert.Equal((before.Methods + 1, before.Folders + 1), await Counts());
            copied.Add((created, replacement, standardId, control, expectedStd, expectedControl));
        }
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a");
        EnableDilution(fresh);
        foreach (var item in copied)
        {
            var stored = (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{item.Id}"))!["configuration"]!;
            Assert.True(JsonNode.DeepEquals(item.Configuration, stored));
            await CheckEffective(fresh, stored, item.Standard, item.Control, item.StandardX, item.ControlX);
        }

        static async Task CheckEffective(HttpClient api, JsonNode cfg, Guid standard, Guid control, decimal standardX, decimal controlX)
        {
            using var response = await api.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Calculate current inputs", configuration = cfg });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var value = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True((bool)value["isValid"]!);
            var effective = value["effectiveSampleConcentrations"]!;
            Assert.Equal(standardX, decimal.Parse((string)effective[standard.ToString()]!, CultureInfo.InvariantCulture));
            Assert.Equal(controlX, decimal.Parse((string)effective[control.ToString()]!, CultureInfo.InvariantCulture));
            var points = value["calibrationPreview"]!["points"]!.AsArray();
            Assert.DoesNotContain(points, point => (Guid)point!["rowId"]! == control);
            Assert.Equal((double)standardX, (double)Assert.Single(points, point => (Guid)point!["rowId"]! == standard)!["concentration"]!);
        }
    }
}
