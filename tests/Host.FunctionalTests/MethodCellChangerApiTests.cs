using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Tests.Support;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodCellChangerApiTests : MethodApiTestBase
{
    [PostgresRequiredFact]
    public async Task CellChangerValidatesActivePhysicalPositionsAndNeverPublishesAnUnverifiedAccessory()
    {
        var connection = PostgresTestEnvironment.RequireConnectionString();
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();

        var capabilities = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/lambda35-peak"))!;
        Assert.Equal(new[] { 8 }, capabilities["linearCellChangerSlotCounts"]!.Deserialize<int[]>()!);
        foreach (var (model, counts) in new (string, int[])[]
        {
            ("Lambda 365+", [5, 8]), ("Lambda 365", [5, 8]),
        })
        {
            var profile = (await client.GetFromJsonAsync<JsonObject>(MethodsUrl + "/capabilities/reference-scan?instrumentModel=" + Uri.EscapeDataString(model)))!;
            Assert.Equal(counts, profile["linearCellChangerSlotCounts"]!.Deserialize<int[]>()!);
        }

        const string name = "Linear cell changer roundtrip";
        var configuration = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name, configuration });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var method = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var url = MethodsUrl + "/" + method["methodId"]!.GetValue<Guid>();
        using var published = await client.PostAsJsonAsync(url + "/revisions", new { requestId = Guid.NewGuid(), expectedDraftVersion = 1 });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var revision = (await published.Content.ReadFromJsonAsync<JsonObject>())!;
        var revisionUrl = MethodsUrl + "/revisions/" + revision["revisionId"]!.GetValue<Guid>();
        var historic = (await client.GetFromJsonAsync<JsonObject>(revisionUrl))!;

        var changer = new JsonObject
        {
            ["enabled"] = true, ["slotCount"] = 8, ["enabledSlots"] = new JsonArray(3, 8),
            ["autozeroEveryCell"] = false, ["autozeroCell"] = 2, ["description"] = "Fixed reference slot",
        };
        var accessories = new JsonObject { ["linearCellChanger"] = changer };
        configuration["accessories"] = accessories;
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        configuration["sampleTemplate"] = JsonSerializer.SerializeToNode(new
        {
            rows = new[]
            {
                new { id = first, sampleId = "Sample_1", type = "Sample", cell = 8, values = new Dictionary<Guid, string?>() },
                new { id = second, sampleId = "Sample_2", type = "Sample", cell = 3, values = new Dictionary<Guid, string?>() },
            },
            columns = Array.Empty<object>(),
        });

        async Task<string[]> ValidateAsync()
        {
            using var result = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name, configuration });
            result.EnsureSuccessStatusCode();
            var check = (await result.Content.ReadFromJsonAsync<JsonObject>())!;
            return check["issues"]!.AsArray().Select(x => x!["field"]!.GetValue<string>()).ToArray();
        }

        Assert.Empty(await ValidateAsync()); // The fixed Autozero slot is deliberately not selected for samples.
        changer["slotCount"] = 5;
        changer["enabledSlots"] = new JsonArray(3, 3, 6);
        changer["autozeroCell"] = 6;
        accessories["legacyAutoSampler"] = new JsonObject { ["enabled"] = true };
        var invalid = await ValidateAsync();
        Assert.Contains("configuration.accessories.linearCellChanger.enabled", invalid);
        Assert.Contains("configuration.accessories.linearCellChanger.slotCount", invalid);
        Assert.Contains("configuration.accessories.linearCellChanger.enabledSlots", invalid);
        Assert.Contains("configuration.accessories.linearCellChanger.autozeroCell", invalid);

        changer["enabled"] = false;
        Assert.Equal(["configuration.accessories.legacyAutoSampler.enabled"], await ValidateAsync());
        accessories.Remove("legacyAutoSampler");
        Assert.Empty(await ValidateAsync()); // Dormant physical values do not prevent saving.
        changer["description"] = "cannot store a NUL\0";
        Assert.Equal(["configuration.accessories.linearCellChanger.description"], await ValidateAsync());
        using var invalidDormantText = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name, configuration });
        Assert.Equal(HttpStatusCode.BadRequest, invalidDormantText.StatusCode);
        Assert.Contains("InvalidAccessoryDescription", await invalidDormantText.Content.ReadAsStringAsync());
        changer["description"] = "Fixed reference slot";

        changer["enabled"] = true;
        changer["slotCount"] = 8;
        changer["enabledSlots"] = new JsonArray(3, 7);
        changer["autozeroCell"] = 9;
        changer["autozeroEveryCell"] = true;
        Assert.Equal(["configuration.sampleTemplate.rows[0].cell"], await ValidateAsync());
        using var rejected = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name, configuration });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(1, (await client.GetFromJsonAsync<JsonObject>(url))!["draftVersion"]!.GetValue<int>());

        changer["enabledSlots"] = new JsonArray(3, 8);
        Assert.Empty(await ValidateAsync()); // An inactive fixed Autozero slot does not raise a false issue.
        using var saved = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name, configuration });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Null((await saved.Content.ReadFromJsonAsync<JsonObject>())!["acquisitionType"]);
        using var denied = await client.PostAsJsonAsync(url + "/revisions", new { requestId = Guid.NewGuid(), expectedDraftVersion = 2 });
        Assert.Equal(HttpStatusCode.Created, denied.StatusCode);
        Assert.Null((await denied.Content.ReadFromJsonAsync<JsonObject>())!["parameters"]);

        await using var reopened = await fixture.ReopenAsync();
        using var fresh = reopened.CreateClient();
        var configurationAfter = (await fresh.GetFromJsonAsync<JsonObject>(url))!["configuration"]!;
        Assert.True(JsonNode.DeepEquals(accessories, configurationAfter["accessories"]));
        var rows = configurationAfter["sampleTemplate"]!["rows"]!.AsArray();
        Assert.Equal([first, second], rows.Select(x => x!["id"]!.GetValue<Guid>()));
        Assert.Equal([8, 3], rows.Select(x => x!["cell"]!.GetValue<int>()));
        Assert.True(JsonNode.DeepEquals(historic, await fresh.GetFromJsonAsync<JsonObject>(revisionUrl)));
    }
}
