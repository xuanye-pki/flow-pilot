using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodPreparedSampleSaveAsApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceFact]
    public async Task PreparedSampleSaveAsCopiesOnlyCompleteOrdinarySampleEditsWithExactProvenance()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var compatible = ReceiptClient(fixture, "tenant-a");
        EnableDilution(compatible);
        compatible.DefaultRequestHeaders.Add(PreparedSampleSaveAsHeader, "1");
        using var preparationOnly = ReceiptClient(fixture, "tenant-a");
        preparationOnly.DefaultRequestHeaders.Add(PreparationHeader, "1");
        preparationOnly.DefaultRequestHeaders.Add(PreparedSampleSaveAsHeader, "1");
        var capabilities = (await compatible.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(1, (int?)capabilities["quantPreparedSampleSaveAsVersion"]);

        var copied = new List<(Guid Source, Guid Copy, JsonNode Original, JsonNode Expected)>();
        foreach (var (discrete, diluted) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            var client = diluted ? compatible : preparationOnly;
            var suffix = $"{discrete}-{diluted}";
            var configuration = diluted ? DilutedConfiguration(discrete, out _, out _) : DissolvedConfiguration(discrete, out _, out _);
            var opticalKey = discrete ? "wavelengthNm" : "endWavelengthNm";
            var originalOpticalText = discrete ? "562.0000000000000000000010" : "400.0000000000000000000010";
            Optical(configuration)[opticalKey] = JsonNode.Parse(originalOpticalText);

            var sampleId = Guid.NewGuid();
            var sampleInput = DissolvedInput("0015.0000", "5.00");
            if (diluted) sampleInput["dilution"] = DilutionInput("2.50", "5.000");
            var standard = configuration["sampleTemplate"]!["rows"]![0]!.DeepClone();
            var nullStandard = Guid.NewGuid();
            standard["id"] = nullStandard;
            standard["sampleId"] = "Calibration standard without response";
            var rows = configuration["sampleTemplate"]!["rows"]!.AsArray();
            rows.Add(standard);
            rows.Add(new JsonObject { ["id"] = sampleId, ["sampleId"] = "Unknown sample", ["type"] = "Sample",
                ["values"] = new JsonObject(), ["concentration"] = "231.000", ["dissolvedSolid"] = sampleInput });
            var calibration = configuration["calibration"]!;
            calibration["type"] = "SingleStandard";
            calibration["standardLevel"] = "9.0000";
            var standards = calibration["standards"]!.AsArray();
            calibration["standards"] = new JsonArray(standards[1]!.DeepClone(),
                new JsonObject { ["rowId"] = nullStandard, ["response"] = null, ["excluded"] = false }, standards[0]!.DeepClone());

            using var first = await client.PostAsJsonAsync(MethodsUrl,
                new { requestId = Guid.NewGuid(), name = "Prepared source " + suffix, configuration });
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            var source = (await first.Content.ReadFromJsonAsync<JsonObject>())!;
            var sourceId = source["methodId"]!.GetValue<Guid>();
            var original = source["configuration"]!;
            var authored = original.DeepClone();
            var working = authored["sampleTemplate"]!["rows"]![3]!["dissolvedSolid"]!;
            working["weightMg"] = "0015.0010";
            if (diluted) working["dilution"]!["aliquotVolumeMl"] = "2.60000";
            var projected = authored.DeepClone();
            // Match a real browser numeric alias; the companion must recover the exact decimal.
            Optical(projected)[opticalKey] = discrete ? 562 : 400;

            object Copy(JsonNode config, Guid requestId, bool exact = true, long originVersion = 1, bool partial = false) => new
            {
                requestId, name = "Independent sample preparation " + suffix, description = "Authored copy", configuration = config,
                origin = new { operation = "SaveAs", sourceMethodId = sourceId, sourceDraftVersion = originVersion },
                newFolder = new { name = "Atomic destination " + suffix },
                scanningQuantDecimalText = exact ? source["scanningQuantDecimalText"] : null,
                wavelengthDecimalText = exact && partial ? new JsonArray(source["wavelengthDecimalText"]![0]!.DeepClone())
                    : exact ? source["wavelengthDecimalText"] : null,
            };

            var folderCount = (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count;
            var methodCount = (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count;
            await Reject(Copy(projected, Guid.NewGuid(), exact: false), "MethodPreparedSaveAsPrecisionUnavailable", "configuration");
            if (discrete)
                await Reject(Copy(projected, Guid.NewGuid(), partial: true), "MethodPreparedSaveAsPrecisionUnavailable", "configuration");
            if (diluted)
            {
                using var old = await preparationOnly.PostAsJsonAsync(MethodsUrl, Copy(projected, Guid.NewGuid()));
                Assert.Equal(HttpStatusCode.BadRequest, old.StatusCode);
                AssertIssue((await old.Content.ReadFromJsonAsync<JsonObject>())!, PreparationUnsupported, PreparationModePath);
            }

            var incomplete = projected.DeepClone();
            incomplete["sampleTemplate"]!["rows"]![3]!["dissolvedSolid"]!["preparationVolumeMl"] = null;
            await Reject(Copy(incomplete, Guid.NewGuid()), "MethodPreparedSaveAsIncompleteSample", "configuration.sampleTemplate.rows[3].dissolvedSolid");
            var standardEdit = projected.DeepClone();
            standardEdit["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!["weightMg"] = "10.50000";
            await Reject(Copy(standardEdit, Guid.NewGuid()), "MethodPreparedSaveAsSampleInputsOnly", "configuration");
            var calibrationEdit = projected.DeepClone();
            calibrationEdit["calibration"]!["standards"]!.AsArray().RemoveAt(1);
            await Reject(Copy(calibrationEdit, Guid.NewGuid()), "MethodPreparedSaveAsSampleInputsOnly", "configuration");
            var reordered = projected.DeepClone();
            var reorderedRows = reordered["sampleTemplate"]!["rows"]!.AsArray();
            var head = reorderedRows[0]!.DeepClone();
            reorderedRows.RemoveAt(0);
            reorderedRows.Add(head);
            await Reject(Copy(reordered, Guid.NewGuid()), "MethodPreparedSaveAsSampleInputsOnly", "configuration");
            var accessory = projected.DeepClone();
            accessory["sampleTemplate"]!["rows"]![3]!["cell"] = 1;
            await Reject(Copy(accessory, Guid.NewGuid()), "MethodPreparedCopyUnavailable", "origin");
            var dormant = projected.DeepClone();
            dormant["sampleTemplate"]!["preparationMode"] = "Concentration";
            await Reject(Copy(dormant, Guid.NewGuid()), "MethodPreparedCopyUnavailable", "origin");
            var stripped = projected.DeepClone();
            stripped["sampleTemplate"]!.AsObject().Remove("preparationMode");
            foreach (var row in stripped["sampleTemplate"]!["rows"]!.AsArray()) row!.AsObject().Remove("dissolvedSolid");
            await Reject(Copy(stripped, Guid.NewGuid()), "MethodPreparedCopyUnavailable", "origin");
            Assert.Equal(folderCount, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            Assert.Equal(methodCount, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);
            Assert.Single(await fixture.ReadDraftVersionsAsync(sourceId));

            var id = Guid.NewGuid();
            var request = Copy(projected, id);
            using var success = await client.PostAsJsonAsync(MethodsUrl, request);
            Assert.Equal(HttpStatusCode.Created, success.StatusCode);
            var copy = (await success.Content.ReadFromJsonAsync<JsonObject>())!;
            var copyId = copy["methodId"]!.GetValue<Guid>();
            Assert.NotEqual(sourceId, copyId);
            Assert.NotEqual((string?)source["methodCode"], (string?)copy["methodCode"]);
            Assert.Equal("SaveAs", (string?)copy["origin"]!["operation"]);
            Assert.Equal(sourceId, (Guid?)copy["origin"]!["sourceMethodId"]);
            Assert.Equal(1, (long?)copy["origin"]!["sourceDraftVersion"]);
            Assert.True(JsonNode.DeepEquals(authored, copy["configuration"]));
            Assert.Null(copy["configuration"]!["effectiveSampleConcentrations"]);
            Assert.Null(copy["configuration"]!["calibrationPreview"]);
            Assert.Contains(originalOpticalText, Assert.Single(await fixture.ReadDraftVersionsAsync(copyId)).Configuration);
            Assert.Equal(folderCount + 1, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            Assert.Equal(methodCount + 1, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
            Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(copyId));
            Assert.Single(await fixture.ReadDraftVersionsAsync(sourceId));
            copied.Add((sourceId, copyId, original, authored));

            // Advancing the source invalidates fresh requests, not an existing canonical receipt.
            using var advance = await client.PutAsJsonAsync($"{MethodsUrl}/{sourceId}/draft",
                new { expectedDraftVersion = 1L, name = "Source advanced " + suffix, configuration = original });
            Assert.Equal(HttpStatusCode.OK, advance.StatusCode);
            await AssertCode(HttpStatusCode.Conflict, "MethodPreparedSaveAsSourceChanged",
                client.PostAsJsonAsync(MethodsUrl, Copy(projected, Guid.NewGuid())));
            using var replay = await client.PostAsJsonAsync(MethodsUrl, request);
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            Assert.True(JsonNode.DeepEquals(copy,
                await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{id}")));
            var editedRetry = projected.DeepClone();
            editedRetry["sampleTemplate"]!["rows"]![3]!["dissolvedSolid"]!["weightMg"] = "0015.001";
            await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict",
                client.PostAsJsonAsync(MethodsUrl, Copy(editedRetry, id)));
            Assert.Equal(folderCount + 1, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            Assert.Single(await fixture.ReadDraftVersionsAsync(copyId));
            Assert.Equal(new long[] { 2 }, (await fixture.ReadDraftVersionsAsync(sourceId)).Select(version => version.Version));

            JsonNode Optical(JsonNode config) => discrete ? config["wavelengths"]![0]! : config["acquisition"]!;
            async Task Reject(object body, string code, string path)
            {
                using var rejected = await client.PostAsJsonAsync(MethodsUrl, body);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                AssertIssue((await rejected.Content.ReadFromJsonAsync<JsonObject>())!, code, path);
            }
        }

        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a");
        EnableDilution(fresh);
        foreach (var (source, copy, original, expected) in copied)
        {
            Assert.True(JsonNode.DeepEquals(original,
                (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{source}"))!["configuration"]));
            Assert.True(JsonNode.DeepEquals(expected,
                (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{copy}"))!["configuration"]));
        }
    }

    [FolderDeleteAcceptanceFact]
    public async Task PreparedCalibrationSaveAsRequiresExplicitResponsesAndKeepsTheOriginalEntryOrder()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var capabilities = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(1, (int?)capabilities["quantPreparedSampleSaveAsVersion"]);
        Assert.Equal(2, (int?)capabilities["quantPreparedCalibrationSaveAsVersion"]);
        var copies = new List<(Guid Id, JsonNode Expected)>();

        foreach (var (discrete, diluted) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            var configuration = diluted ? DilutedConfiguration(discrete, out _, out _) : DissolvedConfiguration(discrete, out _, out _);
            var rows = configuration["sampleTemplate"]!["rows"]!.AsArray();
            var untouchedId = Guid.NewGuid();
            var additional = rows[0]!.DeepClone();
            additional["id"] = untouchedId;
            additional["sampleId"] = "Untouched standard";
            rows.Add(additional);
            var savedStandards = configuration["calibration"]!["standards"]!.AsArray();
            var clearId = (Guid)savedStandards[1]!["rowId"]!;
            configuration["calibration"]!["standards"] = new JsonArray(
                savedStandards[1]!.DeepClone(),
                new JsonObject { ["rowId"] = untouchedId, ["response"] = null, ["excluded"] = false },
                savedStandards[0]!.DeepClone());

            using var saved = await client.PostAsJsonAsync(MethodsUrl, new
            {
                requestId = Guid.NewGuid(), name = $"Prepared calibration source {discrete}-{diluted}", configuration,
            });
            Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
            var source = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
            var sourceId = (Guid)source["methodId"]!;
            var original = source["configuration"]!;
            var expected = original.DeepClone();
            expected["calibration"]!["standards"]![0]!["response"] = null;
            expected["calibration"]!["standards"]![0]!["excluded"] = true;
            var explicitEdits = new JsonArray(new JsonObject { ["rowId"] = clearId, ["response"] = null, ["excluded"] = true });

            async Task<HttpResponseMessage> PostCopy(Guid requestId, JsonNode submitted, JsonArray? edits, string version = "2")
            {
                var body = new JsonObject
                {
                    ["requestId"] = requestId,
                    ["name"] = $"Prepared calibration copy {discrete}-{diluted}",
                    ["configuration"] = submitted.DeepClone(),
                    ["origin"] = new JsonObject { ["operation"] = "SaveAs", ["sourceMethodId"] = sourceId, ["sourceDraftVersion"] = 1 },
                    ["newFolder"] = new JsonObject { ["name"] = $"Calibration destination {discrete}-{diluted}" },
                    ["scanningQuantDecimalText"] = source["scanningQuantDecimalText"]?.DeepClone(),
                    ["wavelengthDecimalText"] = source["wavelengthDecimalText"]?.DeepClone(),
                };
                if (edits is not null) body["preparedCalibrationEdits"] = edits.DeepClone();
                using var command = new HttpRequestMessage(HttpMethod.Post, MethodsUrl) { Content = JsonContent.Create(body) };
                command.Headers.Add(PreparedSampleSaveAsHeader, version);
                return await client.SendAsync(command);
            }

            async Task Reject(JsonNode submitted, JsonArray? edits, string? code = null, string? path = null, string version = "2")
            {
                using var rejected = await PostCopy(Guid.NewGuid(), submitted, edits, version);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                if (code is not null)
                    AssertIssue((await rejected.Content.ReadFromJsonAsync<JsonObject>())!, code, path!);
            }

            var folderCount = (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count;
            var methodCount = (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count;
            foreach (var mandatory in new[] { "response", "excluded" })
            {
                var missing = explicitEdits.DeepClone().AsArray();
                Assert.True(missing[0]!.AsObject().Remove(mandatory));
                await Reject(expected, missing);
            }
            await Reject(expected, explicitEdits, "MethodPreparedCalibrationCopyUnavailable", "preparedCalibrationEdits", version: "1");
            await Reject(expected, null, "MethodPreparedSaveAsSampleInputsOnly", "configuration");
            var reordered = expected.DeepClone();
            var entries = reordered["calibration"]!["standards"]!.AsArray();
            reordered["calibration"]!["standards"] = new JsonArray(entries[1]!.DeepClone(), entries[0]!.DeepClone(), entries[2]!.DeepClone());
            await Reject(reordered, explicitEdits, "MethodPreparedCalibrationEditsMismatch", "configuration");
            var dropped = expected.DeepClone();
            dropped["calibration"]!["standards"]!.AsArray().RemoveAt(1);
            await Reject(dropped, explicitEdits, "MethodPreparedCalibrationEditsMismatch", "configuration");
            var duplicate = new JsonArray(explicitEdits[0]!.DeepClone(), explicitEdits[0]!.DeepClone());
            await Reject(expected, duplicate, "MethodPreparedCalibrationEditsInvalid", "preparedCalibrationEdits");
            Assert.Equal(folderCount, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            Assert.Equal(methodCount, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);

            var requestId = Guid.NewGuid();
            using var created = await PostCopy(requestId, expected, explicitEdits);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var copy = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
            var copyId = (Guid)copy["methodId"]!;
            Assert.NotEqual(sourceId, copyId);
            Assert.True(JsonNode.DeepEquals(expected, copy["configuration"]));
            Assert.True(copy["configuration"]!["calibration"]!["standards"]![1]!.AsObject().ContainsKey("response"));
            Assert.Null(copy["configuration"]!["calibration"]!["standards"]![1]!["response"]);
            Assert.True(JsonNode.DeepEquals(source, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
            Assert.Single(await fixture.ReadDraftVersionsAsync(sourceId));
            Assert.Single(await fixture.ReadDraftVersionsAsync(copyId));
            using var replay = await PostCopy(requestId, expected, explicitEdits);
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
            Assert.True(JsonNode.DeepEquals(copy, await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}")));
            await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", PostCopy(requestId, expected, null));
            Assert.Equal(folderCount + 1, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
            Assert.Equal(methodCount + 1, (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);
            copies.Add((copyId, expected));
        }

        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a");
        EnableDilution(fresh);
        foreach (var (copy, expected) in copies)
            Assert.True(JsonNode.DeepEquals(expected, (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{copy}"))!["configuration"]));
    }
}
