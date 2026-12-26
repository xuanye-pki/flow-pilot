using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodPreparedSampleTextApiTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceTheory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task PreparedSampleTextCopyPreservesSourceRowsAndReceipt(bool discrete, bool dormant)
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        EnableDilution(client);
        var config = DissolvedConfiguration(discrete, out _, out _);
        var seedRows = config["sampleTemplate"]!["rows"]!.AsArray();
        var groupId = Guid.NewGuid();
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var row = seedRows[0]!.DeepClone();
            row["id"] = Guid.NewGuid();
            row["groupId"] = groupId;
            row["sampleId"] = "Existing sample group";
            row["type"] = "Sample";
            seedRows.Add(row);
        }
        using var seed = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Source", configuration = config });
        Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
        var source = (await seed.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = (Guid)source["methodId"]!;
        if (dormant)
        {
            var manual = source["configuration"]!.DeepClone();
            manual["sampleTemplate"]!["preparationMode"] = "Concentration";
            using var update = await client.PutAsJsonAsync(MethodsUrl + "/" + id + "/draft", new
            {
                name = "Source",
                expectedDraftVersion = 1,
                configuration = manual,
                wavelengthDecimalText = source["wavelengthDecimalText"],
            });
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            source = (await update.Content.ReadFromJsonAsync<JsonObject>())!;
        }
        var history = await fixture.ReadDraftVersionsAsync(id);
        var original = source["configuration"]!;
        var edited = original.DeepClone();
        var rows = edited["sampleTemplate"]!["rows"]!.AsArray();
        rows[2]!["sampleId"] = "Renamed sample group";
        rows[3]!["sampleId"] = "Renamed sample group";
        rows[2]!["description"] = "  Authored description  ";
        rows[2]!["comments"] = "  Authored comments  ";
        var stableId = Guid.NewGuid();

        async Task<HttpResponseMessage> Copy(Guid requestId, JsonNode configuration, int? marker, string operation = "SaveAs")
        {
            var body = JsonSerializer.SerializeToNode(new
            {
                requestId, name = "Independent text copy", configuration,
                scanningQuantDecimalText = source["scanningQuantDecimalText"],
                wavelengthDecimalText = source["wavelengthDecimalText"],
                origin = new { operation, sourceMethodId = id, sourceDraftVersion = (int)source["draftVersion"]! },
                newFolder = new { name = "Confirmed text copy only" },
            })!.AsObject();
            if (marker.HasValue)
                body["preparedSampleTextEditsVersion"] = marker.Value;
            using var request = new HttpRequestMessage(HttpMethod.Post, MethodsUrl) { Content = JsonContent.Create(body) };
            request.Headers.Add(dormant ? ManualDormantCopyHeader : "X-FlowPilot-Prepared-Sample-Save-As", dormant ? "1" : "6");
            return await client.SendAsync(request);
        }

        using (var legacy = await Copy(Guid.NewGuid(), edited, null))
            Assert.Equal(HttpStatusCode.BadRequest, legacy.StatusCode);
        using (var unknown = await Copy(Guid.NewGuid(), edited, 2))
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using (var badOperation = await Copy(Guid.NewGuid(), edited, 1, "Clone"))
            Assert.Equal(HttpStatusCode.BadRequest, badOperation.StatusCode);
        using (var same = await Copy(Guid.NewGuid(), original, 1))
            Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        var partial = edited.DeepClone();
        partial["sampleTemplate"]!["rows"]![3]!["sampleId"] = "Existing sample group";
        using (var inconsistent = await Copy(Guid.NewGuid(), partial, 1))
        {
            Assert.Equal(HttpStatusCode.BadRequest, inconsistent.StatusCode);
            Assert.Contains("InconsistentSampleGroupName", await inconsistent.Content.ReadAsStringAsync());
        }
        var wrong = edited.DeepClone();
        wrong["sampleTemplate"]!["rows"]![0]!["comments"] = "Not an ordinary sample";
        using (var wrongRole = await Copy(Guid.NewGuid(), wrong, 1))
            Assert.Equal(HttpStatusCode.BadRequest, wrongRole.StatusCode);

        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
        using var created = await Copy(stableId, edited, 1);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var copied = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(edited, copied["configuration"]));
        using (var replay = await Copy(stableId, edited, 1))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(JsonNode.DeepEquals(copied, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        }
        using (var unmarked = await Copy(stableId, edited, null))
            Assert.Equal(HttpStatusCode.Conflict, unmarked.StatusCode);
        Assert.Single((await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!);
        Assert.Equal(history, await fixture.ReadDraftVersionsAsync(id));

        await fixture.StopAsync();
        await using var reopened = await fixture.ReopenAsync();
        using var fresh = ReceiptClient(reopened, "tenant-a");
        EnableDilution(fresh);
        Assert.True(JsonNode.DeepEquals(copied, await fresh.GetFromJsonAsync<JsonObject>(MethodsUrl + "/" + (Guid)copied["methodId"]!)));
        Assert.True(JsonNode.DeepEquals(source, await fresh.GetFromJsonAsync<JsonObject>(MethodsUrl + "/" + id)));
    }
}
