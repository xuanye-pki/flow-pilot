using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodPreparedCalibrationAppendApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceFact]
    public async Task PreparedFirstResponsesAppendOnlyExistingStandardsWithExactSavedPrefixAndReceipts()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var caps = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(1, (int?)caps["quantPreparedCalibrationAppendVersion"]);
        var copies = new List<(Guid CopyId, JsonNode Configuration, Guid Selected, double Level, bool Single)>();
        foreach (var discrete in new[] { false, true })
        {
            Guid first, second;
            var config = discrete ? DilutedConfiguration(true, out first, out second) : DissolvedConfiguration(false, out first, out second);
            var rows = config["sampleTemplate"]!["rows"]!.AsArray();
            Guid AddRow(string type, string label, string weight)
            {
                var row = rows[0]!.DeepClone();
                var id = Guid.NewGuid();
                row["id"] = id;
                row["type"] = type;
                row["sampleId"] = label;
                row["dissolvedSolid"]!["weightMg"] = weight;
                rows.Add(row);
                return id;
            }
            var entered = AddRow("Standard", "First measured response", "0030.0000");
            var excluded = AddRow("Standard", "Explicitly excluded without a response", "0040.0000");
            var control = AddRow("Control", "Existing control", "0050.0000");
            var sample = AddRow("Sample", "Ordinary samples", "0060.0000");
            static JsonObject Entry(Guid id, string? response, bool excluded) => new()
                { ["rowId"] = id, ["response"] = response, ["excluded"] = excluded };
            var calibration = config["calibration"]!;
            calibration["type"] = "MultiStandard";
            calibration["standardLevel"] = null;
            calibration["standards"] = new JsonArray(Entry(second, "004.00000", false), Entry(first, null, true));
            using var seeded = await client.PostAsJsonAsync(MethodsUrl,
                new { requestId = Guid.NewGuid(), name = $"Append source {discrete}", configuration = config });
            Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
            var source = (await seeded.Content.ReadFromJsonAsync<JsonObject>())!;
            var sourceId = (Guid)source["methodId"]!;
            var baseline = source["configuration"]!;
            var expected = baseline.DeepClone();
            // Deliberately reverse sample-table order. The copied array follows the intent order.
            var appends = new JsonArray(Entry(excluded, null, true), Entry(entered, "009.00000", false));
            var expectedEntries = expected["calibration"]!["standards"]!.AsArray();
            foreach (var entry in appends) expectedEntries.Add(entry!.DeepClone());
            JsonArray? updates = null;
            JsonObject? settingsSelector = null;
            JsonObject? modelSelector = null;
            if (discrete)
            {
                // Compose with already-supported changes, and select the newly measured row's effective level.
                expectedEntries[0]!["response"] = "004.25000";
                updates = new JsonArray(expectedEntries[0]!.DeepClone());
                expected["calibration"]!["type"] = "SingleStandard";
                expected["calibration"]!["standardLevel"] = "03.000";
                settingsSelector = new JsonObject { ["calibration"] = new JsonObject { ["editType"] = true,
                    ["editR2Limit"] = false, ["editStandardTolerance"] = false, ["editControlTolerance"] = false } };
                modelSelector = new JsonObject { ["editCurveType"] = false, ["editForceZero"] = false,
                    ["editStandardLevel"] = true, ["editFactor"] = false, ["editSlope"] = false, ["editIntercept"] = false };
                expected["sampleTemplate"]!["rows"]!.AsArray().Single(row => (Guid)row!["id"]! == sample)!
                    ["dissolvedSolid"]!["weightMg"] = "0061.0000";
            }
            await ReadPreparationAsync(client, expected);

            JsonObject Payload(Guid id, JsonNode working, JsonNode? append, long version = 1) => new()
            {
                ["requestId"] = id, ["name"] = $"First responses {discrete}", ["configuration"] = working.DeepClone(),
                ["origin"] = new JsonObject { ["operation"] = "SaveAs", ["sourceMethodId"] = sourceId, ["sourceDraftVersion"] = version },
                ["newFolder"] = new JsonObject { ["name"] = $"First responses folder {discrete}" },
                ["scanningQuantDecimalText"] = source["scanningQuantDecimalText"]?.DeepClone(),
                ["wavelengthDecimalText"] = source["wavelengthDecimalText"]?.DeepClone(),
                ["preparedCalibrationEdits"] = updates?.DeepClone(), ["preparedWorkingCopySettingsEdits"] = settingsSelector?.DeepClone(),
                ["preparedCalibrationModelEdits"] = modelSelector?.DeepClone(), ["preparedCalibrationAppends"] = append?.DeepClone(),
            };
            Task<HttpResponseMessage> Send(JsonObject payload, string version = "6")
            {
                var r = new HttpRequestMessage(HttpMethod.Post, MethodsUrl) { Content = JsonContent.Create(payload) };
                r.Headers.Add(PreparedSampleSaveAsHeader, version);
                return client.SendAsync(r);
            }
            async Task<(int Methods, int Folders)> Counts() => ((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count,
                (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            async Task Reject(JsonObject payload, string? code = null, string field = "preparedCalibrationAppends", string version = "6")
            {
                using var denied = await Send(payload, version);
                Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
                if (code is not null) AssertIssue((await denied.Content.ReadFromJsonAsync<JsonObject>())!, code, field);
            }

            var counts = await Counts();
            const string invalid = "MethodPreparedCalibrationAppendsInvalid";
            await Reject(Payload(Guid.NewGuid(), expected, appends), "MethodPreparedWorkingCopyUnavailable", "configuration", "5");
            var clone = Payload(Guid.NewGuid(), expected, appends);
            clone["origin"]!["operation"] = "Clone";
            await Reject(clone, "MethodPreparedWorkingCopyUnavailable", "configuration");
            await Reject(Payload(Guid.NewGuid(), expected, new JsonArray()), invalid);
            await Reject(Payload(Guid.NewGuid(), expected, new JsonArray(Entry(entered, "9", false), Entry(entered, "8", false))), invalid);
            foreach (var id in new[] { first, control, Guid.NewGuid() })
                await Reject(Payload(Guid.NewGuid(), expected, new JsonArray(Entry(id, "9", false))), invalid);
            await Reject(Payload(Guid.NewGuid(), expected, new JsonArray(Entry(entered, null, false))), invalid);
            await Reject(Payload(Guid.NewGuid(), expected, new JsonArray(new JsonObject { ["rowId"] = entered, ["excluded"] = true })));
            await Reject(Payload(Guid.NewGuid(), expected, new JsonArray(new JsonObject { ["rowId"] = entered, ["response"] = "9" })));
            var unknown = Entry(entered, "9", false);
            unknown["extra"] = true;
            await Reject(Payload(Guid.NewGuid(), expected, new JsonArray(unknown)));
            var overlap = Payload(Guid.NewGuid(), expected, appends);
            overlap["preparedCalibrationEdits"] = new JsonArray(Entry(entered, "009.00000", false));
            await Reject(overlap, "MethodPreparedCalibrationEditsInvalid", "preparedCalibrationEdits");
            var reordered = expected.DeepClone();
            var reorderedEntries = reordered["calibration"]!["standards"]!.AsArray();
            var displaced = reorderedEntries[0]!.DeepClone();
            reorderedEntries.RemoveAt(0);
            reorderedEntries.Insert(1, displaced);
            await Reject(Payload(Guid.NewGuid(), reordered, appends), "MethodPreparedWorkingCopyMismatch", "configuration");
            var dropped = expected.DeepClone();
            dropped["calibration"]!["standards"]!.AsArray().RemoveAt(1);
            await Reject(Payload(Guid.NewGuid(), dropped, appends), "MethodPreparedWorkingCopyMismatch", "configuration");
            if (discrete)
            {
                var excludedOnly = expected.DeepClone();
                excludedOnly["calibration"]!["standardLevel"] = "4.000";
                await Reject(Payload(Guid.NewGuid(), excludedOnly, appends), "MethodPreparedStandardLevelUnavailable",
                    "configuration.calibration.standardLevel");
            }
            Assert.Equal(counts, await Counts());
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));

            var requestId = Guid.NewGuid();
            var command = Payload(requestId, expected, appends);
            using var created = await Send(command);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var detail = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(JsonNode.DeepEquals(expected, detail["configuration"]));
            var savedResponses = detail["configuration"]!["calibration"]!["standards"]!.AsArray();
            Assert.Equal(new[] { second, first, excluded, entered }, savedResponses.Select(entry => (Guid)entry!["rowId"]!));
            Assert.All(new[] { 1, 2 }, index => { Assert.True(savedResponses[index]!.AsObject().ContainsKey("response")); Assert.Null(savedResponses[index]!["response"]); });
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
            using var advance = await client.PutAsJsonAsync($"{MethodsUrl}/{sourceId}/draft", new
            {
                expectedDraftVersion = 1, name = $"Append source advanced {discrete}", configuration = baseline,
            });
            Assert.Equal(HttpStatusCode.OK, advance.StatusCode);
            await AssertCode(HttpStatusCode.Conflict, "MethodPreparedSaveAsSourceChanged", Send(Payload(Guid.NewGuid(), expected, appends)));
            await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", Send(Payload(requestId, expected, null)));
            using var replay = await Send(command);
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(detail, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            Assert.True(JsonNode.DeepEquals(detail, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}")));
            Assert.Equal((counts.Methods + 1, counts.Folders + 1), await Counts());
            copies.Add(((Guid)detail["methodId"]!, expected, entered, discrete ? 3 : 6, discrete));
        }

        await using var reopened = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(reopened, "tenant-a");
        EnableDilution(fresh);
        foreach (var (id, expected, entered, level, single) in copies)
        {
            var detail = (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{id}"))!;
            Assert.True(JsonNode.DeepEquals(expected, detail["configuration"]));
            var preview = (await ReadPreparationAsync(fresh, detail["configuration"]!))["calibrationPreview"]!;
            var points = preview["points"]!.AsArray();
            if (single) Assert.Single(points);
            var measured = Assert.Single(points, point => (Guid)point!["rowId"]! == entered);
            Assert.Equal(level, (double)measured!["concentration"]!);
            Assert.Equal(9d, (double)measured["response"]!);
        }
    }
}
