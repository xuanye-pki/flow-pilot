using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodManualConcentrationCopyApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceFact]
    public async Task ExplicitManualConcentrationCopiesBothQuantTypesWithoutDroppingTheMarkerOrDormantInputs()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var aware = ReceiptClient(fixture, "tenant-a");
        aware.DefaultRequestHeaders.Add(PreparationHeader, "1");
        using var old = ReceiptClient(fixture, "tenant-a");
        var capabilities = (await aware.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(1, (int?)capabilities["quantManualConcentrationCopyVersion"]);
        var copies = new List<(Guid Id, JsonNode Configuration)>();
        foreach (var discrete in new[] { false, true })
        {
            var configuration = DissolvedConfiguration(discrete, out var first, out var second);
            configuration["quant"]!["concentrationUnit"] = "ppm";
            configuration["sampleTemplate"]!["preparationMode"] = "Concentration";
            foreach (var row in configuration["sampleTemplate"]!["rows"]!.AsArray())
                row!.AsObject().Remove("dissolvedSolid");
            var calibration = configuration["calibration"]!;
            calibration["type"] = "SingleStandard";
            calibration["standardLevel"] = "3.0000";
            calibration["standards"] = new JsonArray(
                new JsonObject { ["rowId"] = second, ["response"] = null, ["excluded"] = false },
                new JsonObject { ["rowId"] = first, ["response"] = "4.0000", ["excluded"] = false });
            var wavelengthKey = discrete ? "wavelengthNm" : "endWavelengthNm";
            var raw = discrete ? "562.000000000000000000001" : "400.000000000000000000001";
            JsonNode Optics(JsonNode config) => discrete ? config["wavelengths"]![0]! : config["acquisition"]!;
            Optics(configuration)[wavelengthKey] = JsonNode.Parse(raw);
            var kind = discrete ? "discrete" : "scanning";
            using var seeded = await aware.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Manual " + kind, configuration });
            Assert.Equal(HttpStatusCode.Created, seeded.StatusCode);
            var source = (await seeded.Content.ReadFromJsonAsync<JsonObject>())!;
            var sourceId = source["methodId"]!.GetValue<Guid>();
            var sourceConfiguration = source["configuration"]!;

            // A dormant object is still data, even if every leaf is empty; it must not be stripped in a copy.
            var dormant = sourceConfiguration.DeepClone();
            dormant["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"] = DissolvedInput(null, null);
            using var dormantSeed = await aware.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Dormant " + kind, configuration = dormant });
            Assert.Equal(HttpStatusCode.Created, dormantSeed.StatusCode);
            var dormantId = (await dormantSeed.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();

            foreach (var operation in new[] { "Clone", "SaveAs" })
            {
                var expected = sourceConfiguration.DeepClone();
                if (operation == "SaveAs") expected["quant"]!["componentName"] = "Intentional ordinary edit";
                var projected = expected.DeepClone();
                Optics(projected)[wavelengthKey] = discrete ? 562 : 400; // Browser numeric alias.
                object Copy(Guid requestId, JsonNode body, string folder, bool precision = true, Guid? from = null) => new
                {
                    requestId, name = $"{kind} {operation} copy", configuration = body,
                    newFolder = new { name = folder },
                    origin = new { operation, sourceMethodId = from ?? sourceId, sourceDraftVersion = 1 },
                    scanningQuantDecimalText = precision ? source["scanningQuantDecimalText"] : null,
                    wavelengthDecimalText = precision ? source["wavelengthDecimalText"] : null,
                };
                async Task Reject(HttpClient client, object body, string code, string field)
                {
                    using var response = await client.PostAsJsonAsync(MethodsUrl, body);
                    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                    AssertIssue((await response.Content.ReadFromJsonAsync<JsonObject>())!, code, field);
                }
                var folders = (await aware.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count;
                var methods = (await aware.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count;
                await Reject(old, Copy(Guid.NewGuid(), projected, "No legacy"), PreparationUnsupported, PreparationModePath);
                await Reject(aware, Copy(Guid.NewGuid(), projected, "No precision", precision: false),
                    "MethodManualConcentrationCopyPrecisionUnavailable", "configuration");
                await Reject(aware, Copy(Guid.NewGuid(), dormant, "No dormant input"), "MethodPreparedCopyUnavailable", "origin");
                await Reject(aware, Copy(Guid.NewGuid(), projected, "No dormant source", from: dormantId), "MethodPreparedCopyUnavailable", "origin");
                var stripped = projected.DeepClone();
                stripped["sampleTemplate"]!.AsObject().Remove("preparationMode");
                await Reject(aware, Copy(Guid.NewGuid(), stripped, "No stripped marker"), "MethodPreparedCopyUnavailable", "origin");
                Assert.Equal(folders, (await aware.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
                Assert.Equal(methods, (await aware.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);

                var requestId = Guid.NewGuid();
                var command = Copy(requestId, projected, $"{kind} {operation}");
                using var created = await aware.PostAsJsonAsync(MethodsUrl, command);
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                var copy = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
                var copyId = copy["methodId"]!.GetValue<Guid>();
                Assert.NotEqual(sourceId, copyId);
                Assert.Equal(operation, (string?)copy["origin"]!["operation"]);
                Assert.Equal(sourceId, (Guid?)copy["origin"]!["sourceMethodId"]);
                Assert.Equal(1, (long?)copy["origin"]!["sourceDraftVersion"]);
                Assert.True(JsonNode.DeepEquals(expected, copy["configuration"]));
                Assert.True(copy["configuration"]!["calibration"]!["standards"]![0]!.AsObject().ContainsKey("response"));
                Assert.Null(copy["configuration"]!["calibration"]!["standards"]![0]!["response"]);
                Assert.Contains(raw, Assert.Single(await fixture.ReadDraftVersionsAsync(copyId)).Configuration);
                Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(copyId));
                Assert.True(JsonNode.DeepEquals(source, await aware.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
                await Reject(old, command, PreparationUnsupported, PreparationModePath);
                using var replay = await aware.PostAsJsonAsync(MethodsUrl, command);
                Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
                Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
                Assert.True(JsonNode.DeepEquals(copy, await aware.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}")));
                Assert.Equal(folders + 1, (await aware.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
                Assert.Equal(methods + 1, (await aware.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);
                copies.Add((copyId, expected));
            }
            Assert.Single(await fixture.ReadDraftVersionsAsync(sourceId));
            Assert.Single(await fixture.ReadDraftVersionsAsync(dormantId));
            using var advanced = await aware.PutAsJsonAsync($"{MethodsUrl}/{sourceId}/draft",
                new { expectedDraftVersion = 1, name = "Updated manual " + kind, configuration = sourceConfiguration });
            Assert.Equal(HttpStatusCode.OK, advanced.StatusCode);
            var afterAdvanceFolders = (await aware.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count;
            foreach (var operation in new[] { "Clone", "SaveAs" })
            {
                await AssertCode(HttpStatusCode.Conflict,
                    operation == "Clone" ? "MethodCloneSourceChanged" : "MethodManualConcentrationCopySourceChanged",
                    aware.PostAsJsonAsync(MethodsUrl, new
                    {
                        requestId = Guid.NewGuid(), name = "Stale creation", configuration = sourceConfiguration,
                        newFolder = new { name = "No stale creation" }, origin = new { operation, sourceMethodId = sourceId, sourceDraftVersion = 1 },
                        scanningQuantDecimalText = source["scanningQuantDecimalText"], wavelengthDecimalText = source["wavelengthDecimalText"],
                    }));
            }
            Assert.Equal(afterAdvanceFolders, (await aware.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
        }
        await using var restarted = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(restarted, "tenant-a");
        fresh.DefaultRequestHeaders.Add(PreparationHeader, "1");
        foreach (var (id, expected) in copies)
            Assert.True(JsonNode.DeepEquals(expected, (await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{id}"))!["configuration"]));
    }
}
