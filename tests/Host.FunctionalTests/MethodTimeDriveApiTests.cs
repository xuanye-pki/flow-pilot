using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Dapper;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    [Theory]
    [InlineData("Lambda 365+", "363", "10", 37)]
    [InlineData("Lambda 35 Peak", "60", "0.05", 1201)]
    [InlineData("Lambda 35 Peak", "2999.49", "0.05", 59990)]
    [InlineData("Lambda 35 Peak", "2999.5", "0.05", null)]
    [InlineData("Lambda 35 Peak", "118.24691357802469135780246912", "59.123456789012345678901234561", null)]
    [InlineData("Lambda 35 Peak", "119979.99999999999999999999999", "1.9999999999999999999999999999", 59990)]
    public async Task TimeDriveReconstructionChecksExactTimingVectors(string model, string duration, string interval, int? count)
    {
        var postgres = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(postgres)) return;
        await using var fixture = await MethodApiFixture.StartAsync(postgres);
        using var client = fixture.CreateClient();
        var config = TimeDriveConfig(model, duration, interval);
        using var response = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Timing vector", configuration = config });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(count is not null, report["isValid"]!.GetValue<bool>());
        Assert.Equal(count, report["expectedPointCount"]?.GetValue<int>());
        Assert.Null(report["scanPreview"]);
        if (count is null) Assert.Equal("configuration.durationSeconds", Assert.Single(report["issues"]!.AsArray())!["field"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"mode":"Slope","startSeconds":59.123456789012345678901234561,"endSeconds":118.24691357802469135780246912}""", "configuration.rate.endSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":59.123456789012345678901234561,"endSeconds":118.24691357802469135780246913}""", null)]
    [InlineData("""{"mode":"Slope","startSeconds":40.00000000000000000001,"endSeconds":20}""", "configuration.rate.startSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":200,"endSeconds":0}""", "configuration.rate.startSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":40,"endSeconds":-1}""", "configuration.rate.endSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":40,"endSeconds":200.00000000000000000001}""", "configuration.rate.endSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":0,"endSeconds":60,"useBaseline":true,"baselineStartSeconds":118.24691357802469135780246911,"baselineEndSeconds":118.24691357802469135780246912}""", "configuration.rate.baselineEndSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":0,"endSeconds":60,"useBaseline":true,"baselineStartSeconds":118.24691357802469135780246912,"baselineEndSeconds":118.24691357802469135780246913}""", null)]
    [InlineData("""{"mode":"Endpoint","endpointMode":"BaselineCorrected","baselineStartSeconds":40.01230000000000000001,"baselineEndSeconds":40.01230000000000000001}""", "configuration.rate.baselineStartSeconds")]
    [InlineData("""{"mode":"Endpoint","endpointMode":"BaselineCorrected","baselineStartSeconds":40,"baselineEndSeconds":20}""", "configuration.rate.baselineStartSeconds")]
    [InlineData("""{"mode":"Endpoint","endpointMode":"Manual","endpointSeconds":200}""", null)]
    [InlineData("""{"mode":"Endpoint","endpointMode":"Manual","endpointSeconds":200.001}""", "configuration.rate.endpointSeconds")]
    [InlineData("""{"mode":"None","startSeconds":20,"endSeconds":-5,"endpointMode":"Automatic","calculateEnzyme":true,"calculateSubstrate":true}""", null)]
    [InlineData("""{"mode":"None","endpointMode":"Unknown"}""", "configuration.rate.endpointMode")]
    [InlineData("""{"mode":"Slope","startSeconds":0,"endSeconds":60,"calculateEnzyme":true,"enzymeFactor":1,"enzymeName":"abc\u0000xyz","enzymeUnit":"U/L"}""", "configuration.rate.enzymeName")]
    [InlineData("""{"mode":"None","substrateName":"abc\u0000xyz"}""", "configuration.rate.substrateName")]
    public async Task TimeDriveReconstructionChecksRateModesAndBoundaries(string rate, string? expected)
    {
        var postgres = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(postgres)) return;
        await using var fixture = await MethodApiFixture.StartAsync(postgres);
        using var client = fixture.CreateClient();
        var configuration = TimeDriveConfig("Lambda 35 Peak", "200", "59.123456789012345678901234561");
        configuration["rate"] = JsonNode.Parse(rate);
        configuration["durationDisplayUnit"] = "min";
        using var validation = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Rate lossless", configuration });
        var result = (await validation.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(expected is null, result["isValid"]!.GetValue<bool>());
        Assert.Equal(4, result["expectedPointCount"]!.GetValue<int>());
        using var save = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Rate lossless", configuration });
        var response = (await save.Content.ReadFromJsonAsync<JsonObject>())!;
        if (expected is not null)
        {
            Assert.Equal(HttpStatusCode.BadRequest, save.StatusCode);
            Assert.Equal(expected, Assert.Single(result["issues"]!.AsArray())!["field"]!.GetValue<string>());
            Assert.Equal(expected, Assert.Single(response["issues"]!.AsArray())!["field"]!.GetValue<string>());
            Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
            return;
        }
        Assert.Equal(HttpStatusCode.Created, save.StatusCode);
        Assert.Null(response["acquisitionType"]);
        var url = $"{MethodsUrl}/{response["methodId"]!.GetValue<Guid>()}";
        Assert.True(JsonNode.DeepEquals(response, await client.GetFromJsonAsync<JsonObject>(url)));
        using var publish = await client.PostAsJsonAsync(url + "/revisions", new { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        Assert.Null((await publish.Content.ReadFromJsonAsync<JsonObject>())!["parameters"]);
    }

    [Theory]
    [InlineData("enzymeName",120)]
    [InlineData("enzymeUnit",40)]
    [InlineData("substrateName",120)]
    [InlineData("substrateUnit",40)]
    public async Task TimeDriveReconstructionRejectsDormantOversizedText(string field, int maximum)
    {
        var postgres = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(postgres)) return;
        await using var fixture = await MethodApiFixture.StartAsync(postgres);
        using var client = fixture.CreateClient();
        var configuration = TimeDriveConfig("Lambda 365+", "120", "10");
        configuration["rate"] = new JsonObject { ["mode"] = "None", [field] = new string('a', maximum + 1) };
        using var rejected = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Invalid dormant label", configuration });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var body = (await rejected.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("configuration.rate." + field, Assert.Single(body["issues"]!.AsArray())!["field"]!.GetValue<string>());
    }

    [Fact]
    public async Task TimeDriveReconstructionUsesExactWireAndKeepsNumericOnlyReceipt()
    {
        var postgres = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(postgres)) return;
        await using var fixture = await MethodApiFixture.StartAsync(postgres);
        using var client = fixture.CreateClient();
        const string exact = "600.1234567890123456789";
        var initial = new { requestId = Guid.NewGuid(), name = "Old duration", configuration = TimeDriveConfig("Lambda 365+", exact, "10.25") };
        using var create = await client.PostAsJsonAsync(MethodsUrl, initial);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var before = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        var id = before["methodId"]!.GetValue<Guid>();
        var url = $"{MethodsUrl}/{id}";
        var receipt = await fixture.ReadCreateReceiptAsync(id);
        Assert.DoesNotContain("timeDriveDecimalText", receipt);
        Assert.Contains(exact, before["timeDriveDecimalText"]!.ToJsonString());
        var approximation = TimeDriveConfig("Lambda 365+", "600.1234567890124", "10.25");
        using var bad = await client.PutAsJsonAsync(url + "/draft", new
        {
            expectedDraftVersion = 1, name = "Invalid", configuration = approximation,
            timeDriveDecimalText = new[] { new { field = "durationSeconds", text = "610" } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.True(JsonNode.DeepEquals(before, await client.GetFromJsonAsync<JsonObject>(url)));
        using var saved = await client.PutAsJsonAsync(url + "/draft", new
        {
            expectedDraftVersion = 1, name = "Renamed", configuration = approximation,
            timeDriveDecimalText = new[] { new { field = "durationSeconds", text = exact } },
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var versions = await fixture.ReadDraftVersionsAsync(id);
        Assert.Equal(2, Assert.Single(versions).Version);
        Assert.All(versions, row =>
        {
            var config = JsonNode.Parse(row.Configuration)!;
            Assert.Equal(exact, config["durationSeconds"]!.ToJsonString());
            Assert.Null(config["rate"]);
            Assert.Null(config["durationDisplayUnit"]);
        });
        using var retried = await client.PostAsJsonAsync(MethodsUrl, initial);
        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
        Assert.True(JsonNode.DeepEquals(before, await retried.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Equal(receipt, await fixture.ReadCreateReceiptAsync(id));
    }

    [FolderDeleteAcceptanceFact]
    public async Task VerifiedTimeDriveReceiptReplaysTheExactDraftAfterRestart()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var originalActor = ReceiptClient(fixture, "tenant-a");
        var requestId = Guid.NewGuid();
        const string exact = "600.1234567890123456789";
        var configuration = TimeDriveConfig("Lambda 365+", "600.1234567890124", "10.25");
        object Request(string raw) => new
        {
            requestId, name = "Verified Time Drive", configuration,
            timeDriveDecimalText = new[] { new { field = "durationSeconds", text = raw } },
        };
        using var created = await originalActor.PostAsJsonAsync(MethodsUrl, Request(exact));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var before = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Contains(exact, before["timeDriveDecimalText"]!.ToJsonString());
        var id = before["methodId"]!.GetValue<Guid>();

        await using var restarted = await fixture.ReopenAsync();
        using var actor = ReceiptClient(restarted, "tenant-a-renamed");
        var receipt = await actor.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}");
        Assert.True(JsonNode.DeepEquals(before, receipt));
        using var replayed = await actor.PostAsJsonAsync(MethodsUrl, Request(exact));
        Assert.Equal(HttpStatusCode.Created, replayed.StatusCode);
        Assert.True(JsonNode.DeepEquals(receipt, await replayed.Content.ReadFromJsonAsync<JsonObject>()));
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict",
            actor.PostAsJsonAsync(MethodsUrl, Request("600.1234567890123456788")));
        Assert.Single(await fixture.ReadDraftVersionsAsync(id));
    }

    [Fact]
    public async Task TimeDriveReconstructionOpensLegacyTwoPointsAndRequiresAnExplicitCorrection()
    {
        var postgres = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(postgres)) return;
        var id = Guid.NewGuid();
        var config = TimeDriveConfig("Lambda 365+", "10", "10");
        await using var fixture = await MethodApiFixture.StartAsync(postgres,
            seedCurrentDraft: connection => connection.ExecuteAsync("""
                INSERT INTO methods (method_id, instrument_model, method_type, name)
                VALUES (@Id, 'Lambda 365+', 'TimeDrive', 'Old schedule');
                INSERT INTO method_drafts (method_id, draft_version, configuration)
                VALUES (@Id, 1, (CAST(@Configuration AS jsonb) - 'instrumentModel') ||
                    '{"processing":{"preProcessChain":[],"postProcessChain":[]}}'::jsonb);
                """, new { Id = id, RequestId = Guid.NewGuid(), Configuration = config.ToJsonString() }));
        using var client = fixture.CreateClient();
        var url = $"{MethodsUrl}/{id}";
        var original = (await client.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal("10", original["configuration"]!["durationSeconds"]!.ToJsonString());
        Assert.Contains("durationSeconds", original["timeDriveDecimalText"]!.ToJsonString());
        using var metadata = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = "Rename", configuration = config });
        Assert.Equal(HttpStatusCode.BadRequest, metadata.StatusCode);
        Assert.True(JsonNode.DeepEquals(original, await client.GetFromJsonAsync<JsonObject>(url)));
        config["durationSeconds"] = 20;
        using var corrected = await client.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 1, name = "Old schedule", configuration = config });
        Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
        var versions = await fixture.ReadDraftVersionsAsync(id);
        Assert.Equal(new[] { "20" }, versions.Select(row => JsonNode.Parse(row.Configuration)!["durationSeconds"]!.ToJsonString()));
    }

    private static JsonObject TimeDriveConfig(string model, string duration, string interval) => JsonNode.Parse(
        $$"""{"methodType":"TimeDrive","schemaVersion":1,"instrumentModel":"{{model}}","wavelengthNm":340,"durationSeconds":{{duration}},"intervalSeconds":{{interval}},"responseSeconds":0.05}""")!.AsObject();

    [FolderDeleteAcceptanceFact]
    public async Task TimeDriveOpticsAndBaselineRoundTripAndRejectCycles()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var config = TimeDriveConfig("Lambda 365+", "120", "10");
        config["durationDisplayUnit"] = "min";
        config["optics"] = new JsonObject
        {
            ["measurementMode"] = "Absorbance", ["slitBandwidthNm"] = 1,
            ["uvLampEnabled"] = true, ["visibleLampEnabled"] = true, ["lampSwitchWavelengthNm"] = 319.2m,
        };
        config["use100Baseline"] = true;
        config["baselineCorrection"] = new JsonObject
        {
            ["collectionType"] = "AsRequiredTaskStart", ["neverExpire"] = false, ["expireUnit"] = "days", ["expireTime"] = 7,
        };
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "TD optics", configuration = config });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var saved = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("min", saved["configuration"]!["durationDisplayUnit"]!.GetValue<string>());
        Assert.Equal(319.2m, saved["effectiveLampSwitchWavelengthNm"]!.GetValue<decimal>());
        Assert.True(saved["configuration"]!["use100Baseline"]!.GetValue<bool>());

        var withCycles = config.DeepClone().AsObject();
        withCycles["cycles"] = new JsonObject { ["count"] = 2, ["mode"] = "Immediate" };
        using var rejected = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "TD cycles", configuration = withCycles });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }
}
