using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodPreparedSampleDisplayCopyApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceTheory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task PreparedSampleDisplayCopyKeepsDataAndOnlyTransfersValidatedPreferences(bool discrete, bool dormant)
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var config = DissolvedConfiguration(discrete, out _, out _);
        var seedRows = config["sampleTemplate"]!["rows"]!.AsArray();
        var row = seedRows[0]!.DeepClone();
        row["id"] = Guid.NewGuid();
        row["sampleId"] = "Existing ordinary sample";
        row["type"] = "Sample";
        row["dissolvedSolid"]!["weightMg"] = "0005.250000";
        seedRows.Add(row);
        using var seed = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Original display", configuration = config });
        Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
        var source = (await seed.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = (Guid)source["methodId"]!;
        if (dormant)
        {
            var manual = source["configuration"]!.DeepClone();
            manual["sampleTemplate"]!["preparationMode"] = "Concentration";
            using var switched = await client.PutAsJsonAsync(MethodsUrl + "/" + id + "/draft", new
            {
                name = "Original display",
                expectedDraftVersion = 1,
                configuration = manual,
                wavelengthDecimalText = source["wavelengthDecimalText"],
            });
            Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
            source = (await switched.Content.ReadFromJsonAsync<JsonObject>())!;
        }
        var history = await fixture.ReadDraftVersionsAsync(id);
        var original = source["configuration"]!;
        var edited = original.DeepClone();
        edited["sampleTemplate"]!["display"] = JsonNode.Parse("""
            {"columns":[{"columnId":"sampleId"},{"columnId":"type"},
                        {"columnId":"description","hidden":true},{"columnId":"concentration","precisionMode":"DecimalPlaces","digits":3}]}
            """);

        async Task<HttpResponseMessage> Copy(Guid requestId, JsonNode configuration, int? marker)
        {
            var body = JsonSerializer.SerializeToNode(new
            {
                requestId, name = "Copy with display only", configuration,
                scanningQuantDecimalText = source["scanningQuantDecimalText"],
                wavelengthDecimalText = source["wavelengthDecimalText"],
                origin = new { operation = "SaveAs", sourceMethodId = id, sourceDraftVersion = (int)source["draftVersion"]! },
                newFolder = new { name = "Confirmed display only" },
            })!.AsObject();
            if (marker.HasValue)
                body["preparedSampleDisplayEditsVersion"] = marker.Value;
            using var request = new HttpRequestMessage(HttpMethod.Post, MethodsUrl) { Content = JsonContent.Create(body) };
            request.Headers.Add(dormant ? ManualDormantCopyHeader : "X-FlowPilot-Prepared-Sample-Save-As", dormant ? "1" : "6");
            return await client.SendAsync(request);
        }
        using (var legacy = await Copy(Guid.NewGuid(), edited, null))
            Assert.Equal(HttpStatusCode.BadRequest, legacy.StatusCode);
        using (var unknown = await Copy(Guid.NewGuid(), edited, 2))
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using (var unchanged = await Copy(Guid.NewGuid(), original, 1))
            Assert.Equal(HttpStatusCode.BadRequest, unchanged.StatusCode);
        var invalid = edited.DeepClone();
        invalid["sampleTemplate"]!["display"]!["columns"]![0]!["hidden"] = true;
        using (var hiddenId = await Copy(Guid.NewGuid(), invalid, 1))
            Assert.Equal(HttpStatusCode.BadRequest, hiddenId.StatusCode);
        var changedData = edited.DeepClone();
        changedData["sampleTemplate"]!["rows"]![2]!["comments"] = "Not authorized by the display marker";
        using (var text = await Copy(Guid.NewGuid(), changedData, 1))
            Assert.Equal(HttpStatusCode.BadRequest, text.StatusCode);

        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
        var stableId = Guid.NewGuid();
        using var created = await Copy(stableId, edited, 1);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var copied = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(edited, copied["configuration"]));
        Assert.True(JsonNode.DeepEquals(source["scanningQuantDecimalText"], copied["scanningQuantDecimalText"]));
        Assert.True(JsonNode.DeepEquals(source["wavelengthDecimalText"], copied["wavelengthDecimalText"]));
        using (var replay = await Copy(stableId, edited, 1))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(copied, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        }
        using (var downgrade = await Copy(stableId, edited, null))
            Assert.Equal(HttpStatusCode.Conflict, downgrade.StatusCode);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);

        await fixture.StopAsync();
        await using var reopened = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(reopened, "tenant-a");
        EnableDilution(fresh);
        Assert.True(JsonNode.DeepEquals(copied, await fresh.GetFromJsonAsync<JsonObject>(MethodsUrl + "/" + (Guid)copied["methodId"]!)));
        Assert.True(JsonNode.DeepEquals(source, await fresh.GetFromJsonAsync<JsonObject>(MethodsUrl + "/" + id)));
        Assert.Equal(history, await reopened.ReadDraftVersionsAsync(id));
    }
}
