using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Tests.Support;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodScanCycleApiTests : MethodApiTestBase
{
    [PostgresRequiredFact]
    public async Task ScanCyclesRoundTripWithoutRewritingTheFrozenSingleScanOrPublishingTheMultiCycleDraft()
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var parameters = ValidParameters();
        using var created = await client.PostAsJsonAsync(MethodsUrl,
            new { requestId = Guid.NewGuid(), name = "UV cycle compatibility", configuration = MethodTestBody.Scan(parameters) });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var draft = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = draft["methodId"]!.GetValue<Guid>();
        var draftPath = $"{MethodsUrl}/{methodId}";
        var publicationRequest = new { expectedDraftVersion = 1, requestId = Guid.NewGuid() };
        using var published = await client.PostAsJsonAsync(draftPath + "/revisions", publicationRequest);
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var original = (await published.Content.ReadFromJsonAsync<JsonObject>())!;
        var revisionId = original["revisionId"]!.GetValue<Guid>();
        Assert.Null(original["publication"]?["configuration"]?["cycles"]);

        var cycles = new JsonObject { ["count"] = 3, ["mode"] = "Timed", ["interval"] = 10, ["unit"] = "s" };
        var updated = JsonSerializer.SerializeToNode(MethodTestBody.Scan(parameters))!.AsObject();
        updated["cycles"] = cycles.DeepClone();
        updated["acquisition"]!["slitBandwidthNm"] = 1;
        updated["sampleTemplate"] = JsonSerializer.SerializeToNode(new
        {
            rows = new[] { new { id = Guid.NewGuid(), groupId = (Guid?)null, sampleId = "Sample_1", type = "Sample",
                description = "D2 round trip", comments = (string?)null, concentration = (string?)null, factor = "1",
                values = new JsonObject() } },
            columns = new JsonArray(),
        });
        var smooth = ProcessingStep("Smooth", Guid.NewGuid());
        smooth["parameters"]!["width"] = "9";
        WithProcessing(updated, new JsonArray(smooth));
        using var estimate = await client.PostAsJsonAsync($"{MethodsUrl}/validate", new { name = "UV cycle compatibility", configuration = updated });
        Assert.Equal(HttpStatusCode.OK, estimate.StatusCode);
        var preview = (await estimate.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(preview["isValid"]!.GetValue<bool>());
        Assert.True(preview["scanPreview"]!["totalIsLowerBound"]!.GetValue<bool>());
        Assert.Equal(75, preview["scanPreview"]!["totalSeconds"]!.GetValue<double>());
        Assert.Empty(await fixture.ReadDraftVersionsAsync(methodId));

        using var saved = await client.PutAsJsonAsync(draftPath + "/draft",
            new { expectedDraftVersion = 1, name = "UV cycle compatibility", configuration = updated });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var changed = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2, changed["draftVersion"]!.GetValue<long>());
        Assert.Null(changed["acquisitionType"]);

        await using var reopened = await fixture.ReopenAsync();
        using var freshClient = reopened.CreateClient();
        var readBack = (await freshClient.GetFromJsonAsync<JsonObject>(draftPath))!;
        foreach (var key in new[] { "acquisition", "sampleTemplate", "processing", "cycles" })
            Assert.True(JsonNode.DeepEquals(updated[key], readBack["configuration"]![key]), $"Reopened {key} differs.");
        Assert.Null(readBack["scanPreview"]); // No derived timing is persisted.
        using var recomputed = await freshClient.PostAsync(draftPath + "/validate", null);
        var loadedPreview = (await recomputed.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(preview["scanPreview"], loadedPreview["scanPreview"]));

        using var denied = await freshClient.PostAsJsonAsync(draftPath + "/revisions", new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, denied.StatusCode);
        Assert.Null((await denied.Content.ReadFromJsonAsync<JsonObject>())!["parameters"]);
        Assert.Equal((2, 2), await fixture.CountPublicationRowsAsync(methodId));
        var frozen = await freshClient.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{revisionId}");
        Assert.True(JsonNode.DeepEquals(original, frozen));

        updated["cycles"]!["count"] = 1000;
        using var refused = await freshClient.PutAsJsonAsync(draftPath + "/draft",
            new { expectedDraftVersion = 2, name = "UV cycle compatibility", configuration = updated });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("InvalidCycleCount", await refused.Content.ReadAsStringAsync());
        Assert.Empty(await fixture.ReadDraftVersionsAsync(methodId));
    }
}
