using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodPreparedQuantFieldsSaveAsApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceFact]
    public async Task PreparedQuantFieldsSaveAsRequiresExplicitChangesAndPreservesExactWorkingCopy()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var capability = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(3, (int?)capability["quantPreparedQuantFieldsSaveAsVersion"]);
        var copies = new List<(Guid Id, JsonNode Expected)>();
        foreach (var (discrete, diluted) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            var sourceConfig = diluted ? DilutedConfiguration(discrete, out _, out _) : DissolvedConfiguration(discrete, out _, out _);
            var sourceRows = sourceConfig["sampleTemplate"]!["rows"]!.AsArray();
            var extra = sourceRows[0]!.DeepClone();
            var nullId = Guid.NewGuid();
            extra["id"] = nullId;
            extra["sampleId"] = "No response";
            var sample = sourceRows[0]!.DeepClone();
            sample["id"] = Guid.NewGuid();
            sample["sampleId"] = "Ordinary sample";
            sample["type"] = "Sample";
            sourceRows.Add(extra);
            sourceRows.Add(sample);
            var calibration = sourceConfig["calibration"]!;
            calibration["standardLevel"] = "9.0000";
            var entries = calibration["standards"]!.AsArray();
            calibration["standards"] = new JsonArray(entries[1]!.DeepClone(),
                new JsonObject { ["rowId"] = nullId, ["response"] = null, ["excluded"] = false }, entries[0]!.DeepClone());
            var major = discrete ? (diluted ? 562 : 650) : (diluted ? 200 : 400);
            var minor = discrete ? (diluted ? 650 : 562) : (diluted ? 400 : 200);
            var oldRaw = $"{major}.000000000000000000001";
            var editedRaw = $"{major}.000000000000000000002";
            var untouchedRaw = $"{minor}.000000000000000000007";
            var selectedIndex = diluted ? 0 : 1;
            var key = discrete ? "wavelengthNm" : diluted ? "startWavelengthNm" : "endWavelengthNm";
            var otherKey = discrete ? "wavelengthNm" : diluted ? "endWavelengthNm" : "startWavelengthNm";
            JsonNode Optical(JsonNode config, int index) => discrete ? config["wavelengths"]![index]! : config["acquisition"]!;
            Optical(sourceConfig, selectedIndex)[key] = JsonNode.Parse(oldRaw);
            Optical(sourceConfig, 1 - selectedIndex)[otherKey] = JsonNode.Parse(untouchedRaw);
            var suffix = $"{discrete}-{diluted}";
            using var seeded = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Quant " + suffix, configuration = sourceConfig });
            Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
            var source = (await seeded.Content.ReadFromJsonAsync<JsonObject>())!;
            var sourceId = source["methodId"]!.GetValue<Guid>();
            var saved = source["configuration"]!;
            var waveId = discrete ? saved["wavelengths"]![selectedIndex]!["id"]!.GetValue<Guid>() : Guid.Empty;
            var intent = new { editComponentName = true, editScanStart = !discrete && diluted, editScanEnd = !discrete && !diluted,
                wavelengthIds = discrete ? new[] { waveId } : Array.Empty<Guid>() };
            var expected = saved.DeepClone();
            expected["quant"]!["componentName"] = "Edited " + suffix;
            Optical(expected, selectedIndex)[key] = JsonNode.Parse(editedRaw);
            var projected = expected.DeepClone();
            Optical(projected, selectedIndex)[key] = major;
            Optical(projected, 1 - selectedIndex)[otherKey] = minor;
            var scanText = source["scanningQuantDecimalText"]?.DeepClone();
            var waveText = source["wavelengthDecimalText"]?.DeepClone();
            if (discrete) waveText![selectedIndex]!["text"] = editedRaw;
            else scanText![key] = editedRaw;
            var beforeFolders = (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count;
            var beforeMethods = (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count;

            object Copy(Guid requestId, JsonNode config, object? selection, JsonNode? scan, JsonNode? waves,
                object? responses = null) => new
            {
                requestId, name = "Independent optics " + suffix, configuration = config,
                origin = new { operation = "SaveAs", sourceMethodId = sourceId, sourceDraftVersion = 1 },
                newFolder = new { name = "Optical copies " + suffix },
                scanningQuantDecimalText = scan, wavelengthDecimalText = waves,
                preparedQuantEdits = selection, preparedCalibrationEdits = responses,
            };
            Task<HttpResponseMessage> Send(object body, string version)
            {
                var request = new HttpRequestMessage(HttpMethod.Post, MethodsUrl) { Content = JsonContent.Create(body) };
                request.Headers.Add(PreparedSampleSaveAsHeader, version);
                return client.SendAsync(request);
            }
            async Task Refuse(object body, string version, string code, string path)
            {
                using var response = await Send(body, version);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                AssertIssue((await response.Content.ReadFromJsonAsync<JsonObject>())!, code, path);
            }
            await Refuse(Copy(Guid.NewGuid(), projected, intent, scanText, waveText), "2", "MethodPreparedQuantCopyUnavailable", "preparedQuantEdits");
            await Refuse(Copy(Guid.NewGuid(), projected, null, scanText, waveText), "3", "MethodPreparedQuantCopyUnavailable", "preparedQuantEdits");
            await Refuse(Copy(Guid.NewGuid(), projected, new { editComponentName = true, editScanStart = false, editScanEnd = false,
                wavelengthIds = (Guid[]?)null }, scanText, waveText), "3", "MethodPreparedQuantEditsInvalid", "preparedQuantEdits");
            using (var incompleteIntent = await Send(Copy(Guid.NewGuid(), projected, new { editComponentName = true,
                editScanStart = false, wavelengthIds = Array.Empty<Guid>() }, scanText, waveText), "3"))
                Assert.Equal(HttpStatusCode.BadRequest, incompleteIntent.StatusCode);
            await Refuse(Copy(Guid.NewGuid(), projected, intent, null, null), "3", "MethodPreparedSaveAsPrecisionUnavailable", "configuration");
            await Refuse(Copy(Guid.NewGuid(), saved, intent, source["scanningQuantDecimalText"], source["wavelengthDecimalText"]),
                "3", "MethodPreparedQuantEditsInvalid", "preparedQuantEdits");
            await Refuse(Copy(Guid.NewGuid(), projected, intent with { editComponentName = false }, scanText, waveText),
                "3", "MethodPreparedQuantEditsMismatch", "configuration");
            await Refuse(Copy(Guid.NewGuid(), projected, intent with { wavelengthIds = new[] { Guid.NewGuid() } }, scanText, waveText),
                "3", "MethodPreparedQuantEditsInvalid", "preparedQuantEdits");
            if (discrete)
            {
                await Refuse(Copy(Guid.NewGuid(), projected, intent with { wavelengthIds = new[] { waveId, waveId } }, scanText, waveText),
                    "3", "MethodPreparedQuantEditsInvalid", "preparedQuantEdits");
                var partial = new JsonArray(waveText![selectedIndex]!.DeepClone());
                await Refuse(Copy(Guid.NewGuid(), projected, intent, scanText, partial), "3", "MethodPreparedSaveAsPrecisionUnavailable", "configuration");
                var reordered = projected.DeepClone();
                reordered["wavelengths"] = new JsonArray(projected["wavelengths"]![1]!.DeepClone(), projected["wavelengths"]![0]!.DeepClone());
                var reorderedText = new JsonArray(waveText![1]!.DeepClone(), waveText[0]!.DeepClone());
                await Refuse(Copy(Guid.NewGuid(), reordered, intent, scanText, reorderedText), "3", "MethodPreparedQuantEditsInvalid", "preparedQuantEdits");
            }
            await Refuse(Copy(Guid.NewGuid(), projected, intent, scanText, waveText, new[] { new { rowId = nullId, response = "8", excluded = false } }),
                "3", "MethodPreparedQuantEditsCombinationUnavailable", "preparedQuantEdits");
            var mixed = projected.DeepClone();
            mixed["sampleTemplate"]!["rows"]![sourceRows.Count - 1]!["dissolvedSolid"]!["weightMg"] = "12.000";
            await Refuse(Copy(Guid.NewGuid(), mixed, intent, scanText, waveText), "3",
                "MethodPreparedQuantEditsCombinationUnavailable", "preparedQuantEdits");
            Assert.Equal(beforeFolders, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            Assert.Equal(beforeMethods, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);

            var requestId = Guid.NewGuid();
            var command = Copy(requestId, projected, intent, scanText, waveText);
            using var written = await Send(command, "3");
            Assert.Equal(HttpStatusCode.Created, written.StatusCode);
            var copy = (await written.Content.ReadFromJsonAsync<JsonObject>())!;
            var copyId = copy["methodId"]!.GetValue<Guid>();
            Assert.True(JsonNode.DeepEquals(expected, copy["configuration"]));
            var stored = Assert.Single(await fixture.ReadDraftVersionsAsync(copyId)).Configuration;
            Assert.Contains(editedRaw, stored);
            Assert.Contains(untouchedRaw, stored);
            Assert.True(copy["configuration"]!["calibration"]!["standards"]![1]!.AsObject().ContainsKey("response"));
            Assert.Null(copy["configuration"]!["calibration"]!["standards"]![1]!["response"]);
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
            using var advanced = await client.PutAsJsonAsync($"{MethodsUrl}/{sourceId}/draft",
                new { expectedDraftVersion = 1, name = "Updated source " + suffix, configuration = saved });
            Assert.Equal(HttpStatusCode.OK, advanced.StatusCode);
            await AssertCode(HttpStatusCode.Conflict, "MethodPreparedSaveAsSourceChanged", Send(Copy(Guid.NewGuid(), projected, intent, scanText, waveText), "3"));
            await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict",
                Send(Copy(requestId, projected, intent with { editComponentName = false }, scanText, waveText), "3"));
            using var replay = await Send(command, "3");
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            Assert.True(JsonNode.DeepEquals(copy, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}")));
            Assert.Equal(beforeFolders + 1, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            Assert.Equal(beforeMethods + 1, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);
            copies.Add((copyId, expected));
        }
        await using var reopened = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(reopened, "tenant-a");
        EnableDilution(fresh);
        foreach (var (id, expected) in copies)
            Assert.True(JsonNode.DeepEquals(expected, (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{id}"))!["configuration"]));
    }
}
