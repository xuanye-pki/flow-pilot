using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Tests.Support;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodSampleTemplateApiTests : MethodApiTestBase
{
    [PostgresRequiredFact]
    public async Task SampleTemplateKeepsStableRowsAndNullsWhenReopenedAndSavedInAnotherSession()
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var firstClient = fixture.CreateClient();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var thirdId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var tagId = Guid.NewGuid();
        var numberId = Guid.NewGuid();
        var configuration = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        var acquisition = configuration["acquisition"]!.DeepClone();
        var template = JsonSerializer.SerializeToNode(new
        {
            rows = new[]
            {
                new { id = secondId, groupId = (Guid?)groupId, sampleId = "Sample_1", type = "Sample", description = "", comments = (string?)null, concentration = (string?)null, factor = "1", values = new Dictionary<Guid, string?> { [tagId] = "QC", [numberId] = null } },
                new { id = thirdId, groupId = (Guid?)null, sampleId = "Blank_1", type = "Blank", description = "", comments = (string?)null, concentration = (string?)null, factor = "1", values = new Dictionary<Guid, string?>() },
                new { id = firstId, groupId = (Guid?)groupId, sampleId = "Sample_1", type = "Sample", description = "aliquot", comments = (string?)null, concentration = (string?)null, factor = "1", values = new Dictionary<Guid, string?> { [numberId] = "2.0500" } },
            },
            columns = new[]
            {
                new { id = tagId, name = "Batch", kind = "SampleTag", fieldType = "Enum", unit = (string?)null, required = false, choices = new[] { "QC", "Unknown" } },
                new { id = numberId, name = "Path length", kind = "DataEntry", fieldType = "Number", unit = (string?)"mm", required = false, choices = Array.Empty<string>() },
            },
        })!;
        configuration["sampleTemplate"] = template;
        var disabledSmoothing = ProcessingStep("Smooth", Guid.NewGuid());
        disabledSmoothing["enabled"] = false;
        WithProcessing(configuration, new JsonArray(disabledSmoothing));
        var processing = configuration["processing"]!.DeepClone();
        using var created = await firstClient.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Sample template", configuration });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var url = MethodsUrl + "/" + (await created.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        var newName = "Sample template (confirmed)";
        using var reopenedClient = fixture.CreateClient();
        var reopened = (await reopenedClient.GetFromJsonAsync<JsonObject>(url))!;
        var reopenedConfig = reopened["configuration"]!;
        Assert.True(JsonNode.DeepEquals(template, reopenedConfig["sampleTemplate"]));
        using var saved = await reopenedClient.PutAsJsonAsync(url + "/draft",
            new { expectedDraftVersion = 1, name = newName, configuration = reopenedConfig });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var after = (await firstClient.GetFromJsonAsync<JsonObject>(url))!;
        var readTemplate = after["configuration"]!["sampleTemplate"]!;
        var rows = readTemplate["rows"]!.AsArray();
        Assert.Equal(new[] { secondId, thirdId, firstId }, rows.Select(row => row!["id"]!.GetValue<Guid>()));
        Assert.True(rows[0]!["values"]!.AsObject().ContainsKey(numberId.ToString()));
        Assert.Null(rows[0]!["values"]![numberId.ToString()]);
        Assert.False(rows[1]!["values"]!.AsObject().ContainsKey(numberId.ToString()));
        Assert.Equal("2.0500", rows[2]!["values"]![numberId.ToString()]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(template, readTemplate));
        Assert.True(JsonNode.DeepEquals(acquisition, after["configuration"]!["acquisition"]));
        Assert.True(JsonNode.DeepEquals(processing, after["configuration"]!["processing"]));
        Assert.Equal(reopened["processingRevision"]!.GetValue<string>(), after["processingRevision"]!.GetValue<string>());
        Assert.Equal(newName, after["name"]!.GetValue<string>());

        using var published = await firstClient.PostAsJsonAsync(url + "/revisions", new { expectedDraftVersion = 2, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        var revision = (await published.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(template, revision["publication"]!["configuration"]!["sampleTemplate"]));
        Assert.True(JsonNode.DeepEquals(processing, revision["publication"]!["configuration"]!["processing"]));
    }

    [PostgresRequiredFact]
    public async Task InvalidSampleTypeGroupRequiredConcentrationAndTagReportExactFieldsWithoutWriting()
    {
        var connectionString = PostgresTestEnvironment.RequireConnectionString();
        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var wavelength = Guid.NewGuid();
        var group = Guid.NewGuid();
        var tag = Guid.NewGuid();
        var unknownColumn = Guid.NewGuid();
        var configuration = new
        {
            methodType = "WavelengthQuant",
            schemaVersion = 1,
            instrumentModel = "Lambda 365",
            wavelengths = new[] { new { id = wavelength, wavelengthNm = 270 } },
            analyticalWavelengthId = wavelength,
            sampleTemplate = new
            {
                columns = new[] { new { id = tag, name = "Batch", kind = "SampleTag", fieldType = "Enum", choices = new[] { "QC" } } },
                rows = new[]
                {
                    new { id = Guid.NewGuid(), groupId = group, sampleId = "Same group", type = "Standard", values = new Dictionary<Guid, string?> { [tag] = "not-an-option" } },
                    new { id = Guid.NewGuid(), groupId = group, sampleId = "Same group", type = "Control", values = new Dictionary<Guid, string?> { [unknownColumn] = "1" } },
                },
            },
        };
        using var rejected = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Invalid sample template", configuration });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var issues = (await rejected.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray();
        var fields = issues.Select(issue => issue!["field"]!.GetValue<string>()).ToArray();
        Assert.Contains("configuration.sampleTemplate.rows[0].concentration", fields);
        Assert.Contains($"configuration.sampleTemplate.rows[0].values.{tag}", fields);
        Assert.Contains("configuration.sampleTemplate.rows[1].type", fields);
        Assert.Contains("configuration.sampleTemplate.rows[1].concentration", fields);
        Assert.Contains($"configuration.sampleTemplate.rows[1].values.{unknownColumn}", fields);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }
}
