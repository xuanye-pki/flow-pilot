using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    private static JsonObject ProcessingStep(string type, Guid id, params Guid[] dependsOn)
    {
        var step = new JsonObject
        {
            ["id"] = id,
            ["type"] = type,
            ["enabled"] = true,
            ["dependsOn"] = JsonSerializer.SerializeToNode(dependsOn),
            ["parameters"] = new JsonObject(),
        };
        if (type == "Equation") step["name"] = type;
        return step;
    }

    private static JsonObject WithProcessing(JsonObject configuration, JsonArray pre, JsonArray? post = null)
    {
        configuration["processing"] = new JsonObject
        {
            ["preProcessChain"] = pre,
            ["postProcessChain"] = post ?? new JsonArray(),
        };
        return configuration;
    }

    private static JsonObject ProcessingScan() =>
        JsonSerializer.SerializeToNode(MethodTestBody.Scan(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();

    [Fact]
    public async Task ProcessingReopensWithStableIdsAndARevisionIndependentOfAcquisition()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var smoothId = Guid.NewGuid();
        var derivativeId = Guid.NewGuid();
        var smooth = ProcessingStep("Smooth", smoothId);
        smooth["parameters"]!["width"] = "9";
        var derivative = ProcessingStep("Derivative", derivativeId, smoothId);
        derivative["parameters"]!["order"] = "1";
        derivative["parameters"]!["width"] = "9";
        var configuration = WithProcessing(ProcessingScan(), new(smooth, derivative));
        const string name = "Processing revision test";

        using var create = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name, configuration });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var saved = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        var draftUrl = $"{MethodsUrl}/{saved["methodId"]!.GetValue<Guid>()}";
        var revision = saved["processingRevision"]!.GetValue<string>();
        Assert.StartsWith("p1-", revision);
        using var reopener = fixture.CreateClient();
        var reopened = (await reopener.GetFromJsonAsync<JsonObject>(draftUrl))!;
        Assert.Equal(revision, reopened["processingRevision"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(configuration["processing"], reopened["configuration"]!["processing"]));

        configuration["acquisition"]!["startWavelengthNm"] = 700;
        // Property order here differs from PostgreSQL JSONB's canonicalization.
        derivative["parameters"] = new JsonObject { ["width"] = "9", ["order"] = "1" };
        using var updateAcquisition = await client.PutAsJsonAsync($"{draftUrl}/draft", new { expectedDraftVersion = 1, name, configuration });
        Assert.Equal(HttpStatusCode.OK, updateAcquisition.StatusCode);
        var acquisitionOnly = (await updateAcquisition.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(revision, acquisitionOnly["processingRevision"]!.GetValue<string>());
        Assert.Equal(2, acquisitionOnly["draftVersion"]!.GetValue<int>());

        // The pre-F4 editable odd width must still round-trip without conversion.
        smooth["parameters"]!["width"] = "11";
        using var updateProcessing = await client.PutAsJsonAsync($"{draftUrl}/draft", new { expectedDraftVersion = 2, name, configuration });
        Assert.Equal(HttpStatusCode.OK, updateProcessing.StatusCode);
        var processingOnly = (await updateProcessing.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.NotEqual(revision, processingOnly["processingRevision"]!.GetValue<string>());
        Assert.Equal(700, processingOnly["configuration"]!["acquisition"]!["startWavelengthNm"]!.GetValue<int>());

        var historyUrl = $"{draftUrl}/processing-revisions";
        var newRevision = processingOnly["processingRevision"]!.GetValue<string>();
        var historical = (await reopener.GetFromJsonAsync<JsonObject>($"{historyUrl}/{revision}"))!;
        var historicalSteps = historical["configuration"]!["preProcessChain"]!.AsArray();
        Assert.Equal(revision, historical["revision"]!.GetValue<string>());
        Assert.Equal(1, historical["firstSavedDraftVersion"]!.GetValue<int>());
        Assert.Equal(new[] { smoothId, derivativeId }, historicalSteps.Select(step => step!["id"]!.GetValue<Guid>()));
        Assert.Equal(smoothId, historicalSteps[1]!["dependsOn"]![0]!.GetValue<Guid>());
        Assert.Equal("9", historicalSteps[0]!["parameters"]!["width"]!.GetValue<string>());
        var newer = (await reopener.GetFromJsonAsync<JsonObject>($"{historyUrl}/{newRevision}"))!;
        Assert.Equal(3, newer["firstSavedDraftVersion"]!.GetValue<int>());
        Assert.Equal("11", newer["configuration"]!["preProcessChain"]![0]!["parameters"]!["width"]!.GetValue<string>());
        using var wrongMethod = await client.GetAsync($"{MethodsUrl}/{Guid.NewGuid()}/processing-revisions/{revision}");
        using var wrongRevision = await client.GetAsync($"{historyUrl}/p1-{new string('0', 64)}");
        Assert.Equal(HttpStatusCode.NotFound, wrongMethod.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongRevision.StatusCode);

        smooth["parameters"]!["width"] = "9";
        using var revert = await client.PutAsJsonAsync($"{draftUrl}/draft", new { expectedDraftVersion = 3, name, configuration });
        Assert.Equal(HttpStatusCode.OK, revert.StatusCode);
        Assert.Equal(revision, (await revert.Content.ReadFromJsonAsync<JsonObject>())!["processingRevision"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(historical, await reopener.GetFromJsonAsync<JsonObject>($"{historyUrl}/{revision}")));
        Assert.True(JsonNode.DeepEquals(newer, await reopener.GetFromJsonAsync<JsonObject>($"{historyUrl}/{newRevision}")));

        using var publish = await client.PostAsJsonAsync($"{draftUrl}/revisions", new { expectedDraftVersion = 4, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, publish.StatusCode);
        Assert.Equal("MethodProcessingExecutionUnavailable", (await publish.Content.ReadFromJsonAsync<JsonObject>())!["issues"]![0]!["code"]!.GetValue<string>());
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);

        smooth["enabled"] = false;
        derivative["enabled"] = false;
        using var deactivate = await client.PutAsJsonAsync($"{draftUrl}/draft", new { expectedDraftVersion = 4, name, configuration });
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        var inactiveRevision = (await deactivate.Content.ReadFromJsonAsync<JsonObject>())!["processingRevision"]!.GetValue<string>();
        using var publishInactive = await client.PostAsJsonAsync($"{draftUrl}/revisions", new { expectedDraftVersion = 5, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publishInactive.StatusCode);
        var inactivePublication = (await publishInactive.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(inactiveRevision, inactivePublication["publication"]!["processingRevision"]!.GetValue<string>());
        Assert.Null(inactivePublication["publication"]!["processingAlgorithmVersion"]);
        Assert.True(JsonNode.DeepEquals(configuration["processing"], inactivePublication["publication"]!["configuration"]!["processing"]));

        configuration["processing"]!["preProcessChain"] = new JsonArray();
        using var clear = await client.PutAsJsonAsync($"{draftUrl}/draft", new { expectedDraftVersion = 5, name, configuration });
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        var cleared = (await clear.Content.ReadFromJsonAsync<JsonObject>())!["processingRevision"]!.GetValue<string>();
        Assert.NotEqual(inactiveRevision, cleared);
        var clearedHistory = (await reopener.GetFromJsonAsync<JsonObject>($"{historyUrl}/{cleared}"))!;
        Assert.Empty(clearedHistory["configuration"]!["preProcessChain"]!.AsArray());
        var oldPublished = (await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{inactivePublication["revisionId"]!.GetValue<Guid>()}"))!;
        Assert.Equal(inactiveRevision, oldPublished["publication"]!["processingRevision"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("forward", "InvalidProcessingDependency", "preProcessChain[0].dependsOn")]
    [InlineData("dangling", "InvalidProcessingDependency", "preProcessChain[1].dependsOn")]
    [InlineData("disabled", "InvalidProcessingDependency", "preProcessChain[1].dependsOn")]
    [InlineData("duplicate-id", "InvalidProcessingStepId", "preProcessChain[1].id")]
    [InlineData("duplicate-peak", "DuplicatePeakTable", "preProcessChain[1].type")]
    [InlineData("wrong-chain", "UnsupportedProcessingStep", "postProcessChain[0].type")]
    [InlineData("bad-parameter", "InvalidProcessingParameters", "preProcessChain[0].parameters")]
    [InlineData("smooth-outside", "InvalidProcessingRange", "preProcessChain[0].parameters.start")]
    [InlineData("normalize-outside", "InvalidProcessingRange", "preProcessChain[0].parameters.manualVal")]
    public async Task ProcessingRejectsInvalidDraftWithoutAdvancingVersion(string scenario, string code, string path)
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var smoothId = Guid.NewGuid();
        var equationId = Guid.NewGuid();
        var first = ProcessingStep("Smooth", smoothId);
        var second = ProcessingStep("Equation", equationId, smoothId);
        var pre = new JsonArray(first, second);
        var post = new JsonArray();
        switch (scenario)
        {
            case "forward":
                pre = new JsonArray(second.DeepClone(), first.DeepClone());
                break;
            case "dangling":
                second["dependsOn"]![0] = Guid.NewGuid();
                break;
            case "disabled":
                first["enabled"] = false;
                break;
            case "duplicate-id":
                second["id"] = smoothId;
                break;
            case "duplicate-peak":
                first["type"] = "PeakTable";
                second["type"] = "PeakTable";
                break;
            case "wrong-chain":
                post.Add(ProcessingStep("Equation", Guid.NewGuid()));
                break;
            case "bad-parameter":
                first["parameters"]!["width"] = "2";
                break;
            case "smooth-outside":
                first["parameters"] = new JsonObject { ["overRange"] = "true", ["start"] = "399", ["end"] = "600" };
                break;
            case "normalize-outside":
                first["type"] = "Normalize";
                first["parameters"] = new JsonObject { ["zeroPoint"] = "Manualzero", ["manualVal"] = "601" };
                break;
        }
        const string name = "Invalid chain test";
        using var create = await client.PostAsJsonAsync(MethodsUrl,
            new { name, requestId = Guid.NewGuid(), configuration = ProcessingScan() });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var id = (await create.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{id}";
        using var save = await client.PutAsJsonAsync($"{url}/draft",
            new { expectedDraftVersion = 1, name, configuration = WithProcessing(ProcessingScan(), pre, post) });
        Assert.Equal(HttpStatusCode.BadRequest, save.StatusCode);
        var issues = (await save.Content.ReadFromJsonAsync<JsonObject>())!["issues"]!.AsArray();
        Assert.Contains(issues, issue => issue!["code"]!.GetValue<string>() == code &&
            issue["field"]!.GetValue<string>() == $"configuration.processing.{path}");
        var reloaded = (await client.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal(1, reloaded["draftVersion"]!.GetValue<int>());
        Assert.Null(reloaded["configuration"]!["processing"]);
    }

    [Fact]
    public async Task ProcessingSupportsDistinctPreAndPostChainsAndCrossChainReferencesInExecutionOrder()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString)) return;

        await using var fixture = await MethodApiFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();
        var preId = Guid.NewGuid();
        var postId = Guid.NewGuid();
        var configuration = WithProcessing(JsonNode.Parse("""
            {"methodType":"ScanningQuant","schemaVersion":1,"instrumentModel":"Lambda 365",
             "acquisition":{"startWavelengthNm":220,"endWavelengthNm":600,"intervalNm":1,"speedNmPerMin":300},"analyticalWavelengthNm":280}
            """)!.AsObject(), new(ProcessingStep("Smooth", preId)), new(ProcessingStep("Equation", postId, preId)));
        using var create = await client.PostAsJsonAsync(MethodsUrl, new
        {
            name = "Quant pre/post", requestId = Guid.NewGuid(), configuration,
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var saved = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        var url = $"{MethodsUrl}/{saved["methodId"]!.GetValue<Guid>()}";
        var reopened = (await client.GetFromJsonAsync<JsonObject>(url))!;
        Assert.True(JsonNode.DeepEquals(configuration, reopened["configuration"]));
        Assert.Equal(saved["processingRevision"]!.GetValue<string>(), reopened["processingRevision"]!.GetValue<string>());
    }
}

public sealed class MethodProcessingContractTests
{
    [Theory]
    [InlineData("Smooth", null)]
    [InlineData("Equation", "Custom")]
    public void OnlyEquationsKeepProcessingNames(string type, string? expected)
    {
        var payload = JsonSerializer.SerializeToNode(new
        {
            id = Guid.NewGuid(), type, name = "Custom", enabled = true, dependsOn = Array.Empty<Guid>(), parameters = new { },
        });
        var step = payload.Deserialize<MethodProcessingStep>(JsonSerializerOptions.Web)!;
        var saved = JsonSerializer.SerializeToNode(step, JsonSerializerOptions.Web)!.AsObject();
        Assert.Equal(expected, step.Name);
        Assert.Equal(expected is not null, saved.ContainsKey("name"));
        Assert.Equal(expected, saved["name"]?.GetValue<string>());
        if (expected is null)
            Assert.Null(saved.Deserialize<MethodProcessingStep>(JsonSerializerOptions.Web)!.Name);
    }
}
