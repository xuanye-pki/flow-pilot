using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class MethodProcessingRulesTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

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
    public void ProcessingRejectsInvalidDraftRulesWithExactCodeAndFieldPath(string scenario, string code, string path)
    {
        var smoothId = Guid.NewGuid();
        var equationId = Guid.NewGuid();
        var first = Step("Smooth", smoothId);
        var second = Step("Equation", equationId, smoothId);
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
                post.Add(Step("Equation", Guid.NewGuid()));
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

        var configJson = JsonNode.Parse(
            """
            {"methodType":"Scan","schemaVersion":1,"instrumentModel":"Lambda 35 Peak",
             "acquisition":{"startWavelengthNm":600,"endWavelengthNm":400,"intervalNm":1,"scanSpeedCode":7,
               "measurementMode":"Absorbance","slitBandwidthNm":2,"uvLampEnabled":true,"visibleLampEnabled":true,"lampSwitchWavelengthNm":340}}
            """)!.AsObject();
        configJson["processing"] = new JsonObject
        {
            ["preProcessChain"] = pre,
            ["postProcessChain"] = post,
        };
        var config = JsonSerializer.Deserialize<MethodConfiguration>(configJson.ToJsonString(), WebJson)!;

        var issues = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(config, issues);

        Assert.Contains(issues, issue => issue.Code == code && issue.Field == $"configuration.processing.{path}");
    }

    private static JsonObject Step(string type, Guid id, params Guid[] dependsOn)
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
}
