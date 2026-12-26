using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodPreparedCompositionSaveAsApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceFact]
    public async Task PreparedCompositionSaveAsUsesOnlyVerifiedEditsAndFreezesItsReceiptVersion()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var capability = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(4, (int?)capability["quantPreparedCompositionSaveAsVersion"]);
        var reopenedCopies = new List<(Guid Id, JsonNode Exact)>();
        foreach (var (discrete, diluted, sampleEdit, calibrationEdit) in new[]
        {
            (false, false, true, true), (true, true, true, true),
            (false, true, true, false), (true, false, false, true),
        })
        {
            var config = diluted ? DilutedConfiguration(discrete, out _, out _) : DissolvedConfiguration(discrete, out _, out _);
            var sourceRows = config["sampleTemplate"]!["rows"]!.AsArray();
            var nullId = Guid.NewGuid();
            JsonNode AddRow(Guid id, string name, string type, string weight)
            {
                var row = sourceRows[0]!.DeepClone();
                row["id"] = id;
                row["sampleId"] = name;
                row["type"] = type;
                row["dissolvedSolid"]!["weightMg"] = weight;
                sourceRows.Add(row);
                return row;
            }
            var excludedId = Guid.NewGuid();
            AddRow(nullId, "Explicit-null standard", "Standard", "30.00");
            AddRow(excludedId, "Excluded standard", "Standard", "40.00");
            AddRow(Guid.NewGuid(), "Ordinary sample", "Sample", "10.00000");
            var settings = config["calibration"]!;
            settings["type"] = "MultiStandard";
            var first = settings["standards"]![0]!.DeepClone();
            var second = settings["standards"]![1]!.DeepClone();
            settings["standards"] = new JsonArray(second, new JsonObject { ["rowId"] = nullId, ["response"] = null, ["excluded"] = false },
                first, new JsonObject { ["rowId"] = excludedId, ["response"] = "2.00", ["excluded"] = false });
            var responseId = (Guid)second["rowId"]!;
            var selected = discrete ? 1 : 0;
            var key = discrete ? "wavelengthNm" : "endWavelengthNm";
            var neighborKey = discrete ? "wavelengthNm" : "startWavelengthNm";
            var oldText = discrete ? "650.000000000000000000001" : "400.000000000000000000001";
            var newText = discrete ? "650.000000000000000000002" : "400.000000000000000000002";
            var neighborText = discrete ? "562.000000000000000000007" : "200.000000000000000000007";
            JsonNode Optical(JsonNode c, int i) => discrete ? c["wavelengths"]![i]! : c["acquisition"]!;
            Optical(config, selected)[key] = JsonNode.Parse(oldText);
            Optical(config, discrete ? 0 : 1)[neighborKey] = JsonNode.Parse(neighborText);
            var label = $"{discrete}-{diluted}";
            using var seed = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "V4 source " + label, configuration = config });
            Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
            var source = (await seed.Content.ReadFromJsonAsync<JsonObject>())!;
            var sourceId = (Guid)source["methodId"]!;
            var saved = source["configuration"]!;
            var savedStandards = saved["calibration"]!["standards"]!.AsArray();
            var waveId = discrete ? (Guid)saved["wavelengths"]![1]!["id"]! : Guid.Empty;
            var selection = new { editComponentName = true, editScanStart = false, editScanEnd = !discrete,
                wavelengthIds = discrete ? new[] { waveId } : Array.Empty<Guid>() };
            var expected = saved.DeepClone();
            expected["quant"]!["componentName"] = "Updated analyte";
            Optical(expected, selected)[key] = JsonNode.Parse(newText);
            if (sampleEdit)
            {
                var prep = expected["sampleTemplate"]!["rows"]![4]!["dissolvedSolid"]!;
                prep["weightMg"] = "0013.25000";
                if (diluted) prep["dilution"]!["aliquotVolumeMl"] = "001.25000";
            }
            var edits = calibrationEdit ? new[] { new { rowId = responseId, response = (string?)null, excluded = true },
                new { rowId = excludedId, response = (string?)"2.12500", excluded = false } } : null;
            if (calibrationEdit)
            {
                var standards = expected["calibration"]!["standards"]!;
                standards[0]!["response"] = null;
                standards[0]!["excluded"] = true;
                standards[3]!["response"] = "2.12500";
            }
            var projected = expected.DeepClone();
            Optical(projected, selected)[key] = discrete ? JsonValue.Create(650) : JsonValue.Create(400);
            Optical(projected, discrete ? 0 : 1)[neighborKey] = discrete ? JsonValue.Create(562) : JsonValue.Create(200);
            var scanText = source["scanningQuantDecimalText"]?.DeepClone();
            var waves = source["wavelengthDecimalText"]?.DeepClone();
            if (discrete) waves![1]!["text"] = newText; else scanText![key] = newText;

            async Task<(int Methods, int Folders)> Counts() => (
                (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count,
                (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            object Copy(Guid id, JsonNode cfg, object? quant, object? responses, bool includeExact = true) => new
            {
                requestId = id, name = "V4 independent " + label, configuration = cfg,
                origin = new { operation = "SaveAs", sourceMethodId = sourceId, sourceDraftVersion = 1 },
                newFolder = new { name = "V4 copies " + label },
                scanningQuantDecimalText = includeExact ? scanText : null, wavelengthDecimalText = includeExact ? waves : null,
                preparedQuantEdits = quant, preparedCalibrationEdits = responses,
            };
            Task<HttpResponseMessage> Send(object body, string version)
            {
                var request = new HttpRequestMessage(HttpMethod.Post, MethodsUrl) { Content = JsonContent.Create(body) };
                request.Headers.Add(PreparedSampleSaveAsHeader, version);
                return client.SendAsync(request);
            }
            async Task Refuse(JsonNode cfg, object? quant, object? responses, string version, string code, string path, bool precision = true)
            {
                using var result = await Send(Copy(Guid.NewGuid(), cfg, quant, responses, precision), version);
                Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
                AssertIssue((await result.Content.ReadFromJsonAsync<JsonObject>())!, code, path);
            }

            var counts = await Counts();
            using (var validity = await client.PostAsJsonAsync(MethodsUrl + "/validate", new
            {
                name = "Combined working copy", configuration = projected, scanningQuantDecimalText = scanText, wavelengthDecimalText = waves,
            }))
                Assert.True((bool)(await validity.Content.ReadFromJsonAsync<JsonObject>())!["isValid"]!);
            await Refuse(projected, selection, edits, "3", "MethodPreparedQuantEditsCombinationUnavailable", "preparedQuantEdits");
            await Refuse(projected, selection, edits, "2", "MethodPreparedQuantCopyUnavailable", "preparedQuantEdits");
            await Refuse(projected, null, edits, "4", "MethodPreparedQuantCopyUnavailable", "preparedQuantEdits");
            await Refuse(projected, selection, edits, "4", "MethodPreparedSaveAsPrecisionUnavailable", "configuration", false);
            await Refuse(projected, new { editComponentName = false, editScanStart = false, editScanEnd = false, wavelengthIds = Array.Empty<Guid>() },
                edits, "4", "MethodPreparedQuantEditsInvalid", "preparedQuantEdits");
            var onlyOptics = projected.DeepClone();
            onlyOptics["sampleTemplate"] = saved["sampleTemplate"]!.DeepClone();
            onlyOptics["calibration"] = saved["calibration"]!.DeepClone();
            await Refuse(onlyOptics, selection, null, "4", "MethodPreparedCompositionRequired", "configuration");
            await Refuse(onlyOptics, selection, new[] { new { rowId = responseId, response = (string?)second["response"], excluded = false } },
                "4", "MethodPreparedCalibrationEditsInvalid", "preparedCalibrationEdits");
            var forged = projected.DeepClone();
            forged["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!["weightMg"] = "11.00";
            await Refuse(forged, selection, edits, "4", "MethodPreparedCompositionMismatch", "configuration");
            var reordered = projected.DeepClone();
            var submittedEntries = reordered["calibration"]!["standards"]!.AsArray();
            reordered["calibration"]!["standards"] = new JsonArray(submittedEntries[1]!.DeepClone(), submittedEntries[0]!.DeepClone(),
                submittedEntries[2]!.DeepClone(), submittedEntries[3]!.DeepClone());
            await Refuse(reordered, selection, edits, "4", "MethodPreparedCompositionMismatch", "configuration");
            Assert.Equal(counts, await Counts());

            var id = Guid.NewGuid();
            var command = Copy(id, projected, selection, edits);
            using var created = await Send(command, "4");
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var copy = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
            var idCopy = (Guid)copy["methodId"]!;
            Assert.True(JsonNode.DeepEquals(expected, copy["configuration"]));
            var exactStandards = copy["configuration"]!["calibration"]!["standards"]!.AsArray();
            Assert.Equal(savedStandards.Select(row => (Guid)row!["rowId"]!), exactStandards.Select(row => (Guid)row!["rowId"]!));
            Assert.True(exactStandards[1]!.AsObject().ContainsKey("response"));
            Assert.Null(exactStandards[1]!["response"]);
            var persisted = Assert.Single(await fixture.ReadDraftVersionsAsync(idCopy)).Configuration;
            Assert.Contains(newText, persisted);
            Assert.Contains(neighborText, persisted);
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/" + sourceId)));

            using var advance = await client.PutAsJsonAsync($"{MethodsUrl}/{sourceId}/draft",
                new { expectedDraftVersion = 1, name = "Advanced " + label, configuration = saved });
            Assert.Equal(HttpStatusCode.OK, advance.StatusCode);
            await AssertCode(HttpStatusCode.Conflict, "MethodPreparedSaveAsSourceChanged",
                Send(Copy(Guid.NewGuid(), projected, selection, edits), "4"));
            await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict",
                Send(Copy(id, projected, selection with { editComponentName = false }, edits), "4"));
            if (!calibrationEdit)
                await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", Send(command, "3"));
            using var replay = await Send(command, "4");
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            Assert.True(JsonNode.DeepEquals(copy, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{id}")));
            Assert.Equal((counts.Methods + 1, counts.Folders + 1), await Counts());
            reopenedCopies.Add((idCopy, expected));
        }

        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a");
        EnableDilution(fresh);
        foreach (var (id, exact) in reopenedCopies)
            Assert.True(JsonNode.DeepEquals(exact, (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{id}"))!["configuration"]));
    }
}
