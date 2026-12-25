using System.Text.Json;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Tests.Methods;

public sealed class MethodProcessingEquationContractTests
{
    private static readonly Guid EquationStepId = Guid.Parse("697780b6-b581-477a-b1f5-74bebd843258");

    private static ScanMethodConfiguration ScanWithEquation(
        MethodEquationDefinition? equation,
        bool enabled = true) => new(
        SchemaVersion: 1,
        InstrumentModel: "Lambda 35 Peak",
        Acquisition: new MpWavelengthScanParameters(
            StartWavelengthNm: 600,
            EndWavelengthNm: 400,
            IntervalNm: 1.0,
            ScanSpeedCode: 7,
            MeasurementMode: "Absorbance",
            SlitBandwidthNm: 2.0,
            UvLampEnabled: true,
            VisibleLampEnabled: true,
            LampSwitchWavelengthNm: 340))
    {
        Processing = new MethodProcessingConfiguration(
            PreProcessChain:
            [
                new MethodProcessingStep(
                    Id: EquationStepId,
                    Type: "Equation",
                    Enabled: enabled,
                    DependsOn: [],
                    Parameters: new Dictionary<string, string> { ["variableName"] = "Estimate" },
                    Equation: equation,
                    Name: "Equation"),
            ],
            PostProcessChain: []),
    };

    private static MethodEquationConditionAction NoneAction() => new("None", null, false, "");

    [Fact]
    public void OmittedEquationResultAndConditionPreserveLegacyDigestAndWireJson()
    {
        var config = ScanWithEquation(equation: null);
        Assert.Equal(
            "p1-3dbc67c1b57c2eb108e950a576e0ea92bc536276d66b6a65db890665b3705fab",
            MethodProcessingRules.Revision(config.Processing));

        var bareEquation = new MethodEquationDefinition("Formula", "1 + 2", []);
        var json = JsonSerializer.Serialize(bareEquation);
        Assert.DoesNotContain("EquationResult", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Condition", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("default", 1, 0)]
    [InlineData("teal", 4, 4)]
    [InlineData("blue", 15, 15)]
    [InlineData("amber", 6, 2)]
    [InlineData("rose", 8, 3)]
    [InlineData("violet", 12, 5)]
    public void ValidEquationResultAndConditionPassValidationAndUpdateRevision(
        string color, int significantFigure, int decimalPlace)
    {
        var baseline = MethodProcessingRules.Revision(
            ScanWithEquation(new MethodEquationDefinition("Formula", "1 + 2", [])).Processing);

        var equation = new MethodEquationDefinition(
            Kind: "Formula",
            Text: "1 + 2",
            Operands: [],
            EquationResult: new MethodEquationResultColumn(
                ColumnName: "Purity",
                Unit: "ratio",
                Color: color,
                DecimalSetting: new MethodEquationDecimalSetting("DecimalPlace", significantFigure, decimalPlace)),
            Condition: new MethodEquationCondition(
                TargetVariable: "Estimate",
                Operator: "Between",
                Value1: "1.80",
                Value2: "2.00",
                TrueAction: new MethodEquationConditionAction("AddText", "(Pass)", true, "positive"),
                FalseAction: new MethodEquationConditionAction("ReplaceWithText", "Fail", false, "negative")));

        var issues = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithEquation(equation), issues);
        Assert.Empty(issues);
        Assert.NotEqual(baseline, MethodProcessingRules.Revision(ScanWithEquation(equation).Processing));
    }

    [Theory]
    [InlineData("<>")]
    [InlineData("<=")]
    [InlineData(">=")]
    [InlineData("<")]
    [InlineData(">")]
    [InlineData("=")]
    [InlineData("Between")]
    [InlineData("NotBetween")]
    public void AllEightConditionOperatorsAreAccepted(string op)
    {
        var cond = new MethodEquationCondition("Estimate", op, "1", op is "Between" or "NotBetween" ? "2" : null, NoneAction(), NoneAction());
        var issues = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithEquation(new("Formula", "1", [], Condition: cond)), issues);
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData("")]
    [InlineData("positive")]
    [InlineData("information")]
    [InlineData("caution")]
    [InlineData("negative")]
    [InlineData("neutral")]
    public void AllSixFillTonesAreAccepted(string fillTone)
    {
        var action = new MethodEquationConditionAction("StyleChangeOnly", null, false, fillTone);
        var cond = new MethodEquationCondition("Estimate", ">", "1", null, action, NoneAction());
        var issues = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithEquation(new("Formula", "1", [], Condition: cond)), issues);
        Assert.Empty(issues);
    }

    [Fact]
    public void RejectsInvalidEquationResultColorsAndPrecisionBounds()
    {
        var badColor = new MethodEquationDefinition("Formula", "1", [],
            EquationResult: new("Col", "A", "#20242D", new("DecimalPlace", 4, 2)));
        Assert.False(badColor.IsWellFormed());

        var badSigLow = new MethodEquationDefinition("Formula", "1", [],
            EquationResult: new("Col", "A", "default", new("SignificantFigure", 0, 2)));
        Assert.False(badSigLow.IsWellFormed());

        var badSigHigh = new MethodEquationDefinition("Formula", "1", [],
            EquationResult: new("Col", "A", "default", new("SignificantFigure", 16, 2)));
        Assert.False(badSigHigh.IsWellFormed());

        var badDecLow = new MethodEquationDefinition("Formula", "1", [],
            EquationResult: new("Col", "A", "default", new("DecimalPlace", 4, -1)));
        Assert.False(badDecLow.IsWellFormed());

        var badDecHigh = new MethodEquationDefinition("Formula", "1", [],
            EquationResult: new("Col", "A", "default", new("DecimalPlace", 4, 16)));
        Assert.False(badDecHigh.IsWellFormed());
    }

    [Fact]
    public void RejectsInvalidConditionActionsOperatorsAndFillTones()
    {
        var badOp = new MethodEquationCondition("Estimate", "!=", "1", null, NoneAction(), NoneAction());
        Assert.False(badOp.IsWellFormed());

        var extraOnNone = new MethodEquationCondition("Estimate", "=", "1", null,
            new("None", "text", false, ""), NoneAction());
        Assert.False(extraOnNone.IsWellFormed());

        var extraOnStyle = new MethodEquationCondition("Estimate", "=", "1", null,
            new("StyleChangeOnly", "text", false, "positive"), NoneAction());
        Assert.False(extraOnStyle.IsWellFormed());

        var badTone = new MethodEquationCondition("Estimate", "=", "1", null,
            new("StyleChangeOnly", null, false, "#00FF00"), NoneAction());
        Assert.False(badTone.IsWellFormed());
    }

    [Fact]
    public void ActiveEnabledConditionRequiresValue1AndValue2ForRangeOperators()
    {
        var missingValue1 = new MethodEquationCondition("Estimate", ">=", "", null, NoneAction(), NoneAction());
        var issues1 = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithEquation(new("Formula", "1", [], Condition: missingValue1)), issues1);
        Assert.Contains(issues1, i => i.Code == "InvalidEquationCondition" && i.Field.EndsWith("equation.condition.value1"));

        var missingValue2 = new MethodEquationCondition("Estimate", "Between", "1.8", "  ", NoneAction(), NoneAction());
        var issues2 = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithEquation(new("Formula", "1", [], Condition: missingValue2)), issues2);
        Assert.Contains(issues2, i => i.Code == "InvalidEquationCondition" && i.Field.EndsWith("equation.condition.value2"));

        var notBetweenMissing = new MethodEquationCondition("Estimate", "NotBetween", "1.8", null, NoneAction(), NoneAction());
        var issues3 = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithEquation(new("Formula", "1", [], Condition: notBetweenMissing)), issues3);
        Assert.Contains(issues3, i => i.Code == "InvalidEquationCondition" && i.Field.EndsWith("equation.condition.value2"));

        var disabledIssues = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithEquation(new("Formula", "1", [], Condition: missingValue2), enabled: false), disabledIssues);
        Assert.Empty(disabledIssues);
    }

    [Fact]
    public void RejectsUnmappedJsonMembersOnNewContracts()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodEquationResultColumn>(
            """{"ColumnName":"Col","Unexpected":1}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodEquationDecimalSetting>(
            """{"Mode":"DecimalPlace","SignificantFigure":4,"DecimalPlace":2,"Unexpected":true}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodEquationConditionAction>(
            """{"ActionType":"None","Extra":null,"Unexpected":"x"}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodEquationCondition>(
            """{"TargetVariable":"X","Operator":"=","Value1":"1","Value2":null,"TrueAction":{"ActionType":"None"},"FalseAction":{"ActionType":"None"},"Unexpected":1}"""));
    }

    private static ScanMethodConfiguration ScanWithStep(MethodProcessingStep step) => new(
        SchemaVersion: 1,
        InstrumentModel: "Lambda 35 Peak",
        Acquisition: new MpWavelengthScanParameters(
            StartWavelengthNm: 600,
            EndWavelengthNm: 400,
            IntervalNm: 1.0,
            ScanSpeedCode: 7,
            MeasurementMode: "Absorbance",
            SlitBandwidthNm: 2.0,
            UvLampEnabled: true,
            VisibleLampEnabled: true,
            LampSwitchWavelengthNm: 340))
    {
        Processing = new MethodProcessingConfiguration(PreProcessChain: [step], PostProcessChain: []),
    };

    [Theory]
    [InlineData("log")]
    [InlineData("ln")]
    [InlineData("sqr")]
    [InlineData("sqrt")]
    public void AcceptsUnaryArithmeticOperatorsWithoutRequiringReference(string op)
    {
        var step = new MethodProcessingStep(
            Id: Guid.NewGuid(),
            Type: "Arithmetic",
            Enabled: true,
            DependsOn: [],
            Parameters: new Dictionary<string, string> { ["operator"] = op });

        var issues = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithStep(step), issues);
        Assert.Empty(issues);
        Assert.False(MethodSpectrumReference.RequiresReference("Arithmetic",
            new Dictionary<string, string> { ["operator"] = op, ["operand"] = "Reference" }));
    }

    [Fact]
    public void RejectsUnknownArithmeticOperatorAndKeepsBinaryReferenceRequirement()
    {
        var step = new MethodProcessingStep(
            Id: Guid.NewGuid(),
            Type: "Arithmetic",
            Enabled: true,
            DependsOn: [],
            Parameters: new Dictionary<string, string> { ["operator"] = "pow" });

        var issues = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithStep(step), issues);
        Assert.Contains(issues, i => i.Code == "InvalidProcessingParameters");

        Assert.True(MethodSpectrumReference.RequiresReference("Arithmetic",
            new Dictionary<string, string> { ["operator"] = "+", ["operand"] = "Reference" }));
        Assert.True(MethodSpectrumReference.RequiresReference("Difference",
            new Dictionary<string, string> { ["autoFactor"] = "true" }));
    }

    [Fact]
    public void AcceptsKubelkaMunkConvertYAndRejectsUnknownUnit()
    {
        var kmStep = new MethodProcessingStep(
            Id: Guid.NewGuid(),
            Type: "ConvertY",
            Enabled: true,
            DependsOn: [],
            Parameters: new Dictionary<string, string> { ["unit"] = "K-M" });
        var kmIssues = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithStep(kmStep), kmIssues);
        Assert.Empty(kmIssues);

        var badStep = kmStep with { Parameters = new Dictionary<string, string> { ["unit"] = "Energy" } };
        var badIssues = new List<MethodValidationIssue>();
        MethodProcessingRules.Validate(ScanWithStep(badStep), badIssues);
        Assert.Contains(badIssues, i => i.Code == "InvalidProcessingParameters");
    }
}
