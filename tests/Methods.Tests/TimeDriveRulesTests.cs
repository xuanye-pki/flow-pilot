using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class TimeDriveRulesTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("""{"mode":"Slope","startSeconds":59.123456789012345678901234561,"endSeconds":118.24691357802469135780246912}""", "configuration.rate.endSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":40.00000000000000000001,"endSeconds":20}""", "configuration.rate.startSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":200,"endSeconds":0}""", "configuration.rate.startSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":40,"endSeconds":-1}""", "configuration.rate.endSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":40,"endSeconds":200.00000000000000000001}""", "configuration.rate.endSeconds")]
    [InlineData("""{"mode":"Slope","startSeconds":0,"endSeconds":60,"useBaseline":true,"baselineStartSeconds":118.24691357802469135780246911,"baselineEndSeconds":118.24691357802469135780246912}""", "configuration.rate.baselineEndSeconds")]
    [InlineData("""{"mode":"Endpoint","endpointMode":"BaselineCorrected","baselineStartSeconds":40.01230000000000000001,"baselineEndSeconds":40.01230000000000000001}""", "configuration.rate.baselineStartSeconds")]
    [InlineData("""{"mode":"Endpoint","endpointMode":"BaselineCorrected","baselineStartSeconds":40,"baselineEndSeconds":20}""", "configuration.rate.baselineStartSeconds")]
    [InlineData("""{"mode":"Endpoint","endpointMode":"Manual","endpointSeconds":200.001}""", "configuration.rate.endpointSeconds")]
    [InlineData("""{"mode":"None","endpointMode":"Unknown"}""", "configuration.rate.endpointMode")]
    [InlineData("""{"mode":"Slope","startSeconds":0,"endSeconds":60,"calculateEnzyme":true,"enzymeFactor":1,"enzymeName":"abc\u0000xyz","enzymeUnit":"U/L"}""", "configuration.rate.enzymeName")]
    [InlineData("""{"mode":"None","substrateName":"abc\u0000xyz"}""", "configuration.rate.substrateName")]
    public void RejectsInvalidRateModesAndBoundariesWithExactFieldPath(string rateJson, string expectedField)
    {
        var configJson = JsonNode.Parse(
            """{"methodType":"TimeDrive","schemaVersion":1,"instrumentModel":"Lambda 35 Peak","wavelengthNm":340,"durationSeconds":200,"intervalSeconds":59.123456789012345678901234561,"responseSeconds":0.05,"durationDisplayUnit":"min"}""")!.AsObject();
        configJson["rate"] = JsonNode.Parse(rateJson);
        var config = (TimeDriveMethodConfiguration)JsonSerializer.Deserialize<MethodConfiguration>(configJson.ToJsonString(), WebJson)!;

        var issues = new List<MethodValidationIssue>();
        var count = TimeDriveRules.Validate(config, issues);

        Assert.Equal(4, count);
        Assert.Equal(expectedField, Assert.Single(issues).Field);
    }

    [Theory]
    [InlineData("enzymeName", 120)]
    [InlineData("enzymeUnit", 40)]
    [InlineData("substrateName", 120)]
    [InlineData("substrateUnit", 40)]
    public void RejectsDormantOversizedRateText(string field, int maximum)
    {
        var configJson = JsonNode.Parse(
            """{"methodType":"TimeDrive","schemaVersion":1,"instrumentModel":"Lambda 365+","wavelengthNm":340,"durationSeconds":120,"intervalSeconds":10,"responseSeconds":0.05}""")!.AsObject();
        configJson["rate"] = new JsonObject { ["mode"] = "None", [field] = new string('a', maximum + 1) };
        var config = (TimeDriveMethodConfiguration)JsonSerializer.Deserialize<MethodConfiguration>(configJson.ToJsonString(), WebJson)!;

        var issues = new List<MethodValidationIssue>();
        TimeDriveRules.Validate(config, issues);

        Assert.Equal($"configuration.rate.{field}", Assert.Single(issues).Field);
    }
}
