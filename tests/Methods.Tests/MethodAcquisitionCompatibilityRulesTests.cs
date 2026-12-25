using FlowPilot.Modules.Methods.Application;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Tests;

public sealed class MethodAcquisitionCompatibilityRulesTests
{
    private static readonly MpWavelengthScanParameters DefaultParams = new(
        StartWavelengthNm: 600.0,
        EndWavelengthNm: 400.0,
        IntervalNm: 1.0,
        ScanSpeedCode: 7,
        MeasurementMode: WavelengthScanMethodConstants.AbsorbanceMode,
        SlitBandwidthNm: 2.0,
        UvLampEnabled: true,
        VisibleLampEnabled: true,
        LampSwitchWavelengthNm: null);

    private static MethodSampleTemplateRow Row(string sampleId, string type = "Sample") =>
        new(Guid.NewGuid(), null, sampleId, type, null, null, null, "1", new Dictionary<Guid, string?>());

    private static Lambda35PeakCapabilities BuildCapabilities() => new(
        TargetModel: "Lambda 35 Peak",
        AcquisitionType: WavelengthScanMethodConstants.MpAcquisitionType,
        MinWavelengthNm: 190,
        MaxWavelengthNm: 1100,
        WavelengthMaxDecimals: 2,
        MinIntervalNm: 0.1,
        MaxIntervalNm: 10,
        IntervalMaxDecimals: 2,
        MaxExpectedPointCount: 10000,
        MinLampSwitchWavelengthNm: 290,
        MaxLampSwitchWavelengthNm: 370,
        DefaultLampSwitchWavelengthNm: 340,
        Speeds: [],
        Slits: [],
        MeasurementModes: []);

    [Fact]
    public void EvaluateSampleTemplateCompatibility_AllowsNullEmptyAndSingleNonControlRow()
    {
        var issues = new List<MethodCompatibilityIssue>();
        MethodAcquisitionCompatibilityRules.EvaluateSampleTemplateCompatibility(null, issues);
        MethodAcquisitionCompatibilityRules.EvaluateSampleTemplateCompatibility(new([], []), issues);
        MethodAcquisitionCompatibilityRules.EvaluateSampleTemplateCompatibility(
            new([Row("Single_1", "Sample")], [], ReplicatesPerSample: 1,
                FormatSettings: new(ControlAtStart: false, ControlEveryRows: null, ControlAtEnd: false)),
            issues);
        MethodAcquisitionCompatibilityRules.EvaluateSampleTemplateCompatibility(
            new([Row("Blank_1", "Blank")], []),
            issues);

        Assert.Empty(issues);
    }

    [Theory]
    [MemberData(nameof(UnsupportedTemplates))]
    public void EvaluateSampleTemplateCompatibility_RejectsMultiSampleOrControlTemplates(
        string caseName,
        MethodSampleTemplate template,
        string expectedField)
    {
        var issues = new List<MethodCompatibilityIssue>();
        MethodAcquisitionCompatibilityRules.EvaluateSampleTemplateCompatibility(template, issues);

        Assert.Contains(issues, issue =>
            issue.Code == MethodAcquisitionCompatibilityConstants.MultiSampleAcquisitionNotSupportedCode &&
            issue.Field == expectedField);
        Assert.NotEmpty(caseName);
    }

    public static TheoryData<string, MethodSampleTemplate, string> UnsupportedTemplates => new()
    {
        { "multiple-rows", new([Row("A"), Row("B")], []), "configuration.sampleTemplate.rows" },
        { "replicates-gt-1", new([Row("A")], [], ReplicatesPerSample: 2), "configuration.sampleTemplate.replicatesPerSample" },
        { "control-at-start", new([Row("A")], [], FormatSettings: new(ControlAtStart: true)), "configuration.sampleTemplate.formatSettings" },
        { "control-every-rows", new([Row("A")], [], FormatSettings: new(ControlEveryRows: 5)), "configuration.sampleTemplate.formatSettings" },
        { "control-at-end", new([Row("A")], [], FormatSettings: new(ControlAtEnd: true)), "configuration.sampleTemplate.formatSettings" },
        { "control-row", new([Row("Ctl_1", "Control")], []), "configuration.sampleTemplate.rows" },
    };

    [Fact]
    public void EvaluateConfigurationCompatibility_RejectsDisabledOrIncompatibleFrozenConfiguration()
    {
        var config = new ScanMethodConfiguration(2, "Lambda 365", Acquisition: DefaultParams)
        {
            Use100Baseline = true,
            Use0Baseline = true,
        };
        var revision = new WavelengthScanMethodRevision(
            RevisionId: Guid.NewGuid(),
            MethodId: Guid.NewGuid(),
            MethodCode: "M-1",
            MethodName: "Incompatible",
            MethodDescription: null,
            AcquisitionType: WavelengthScanMethodConstants.MpAcquisitionType,
            RevisionNumber: 1,
            DraftVersion: 1,
            Parameters: DefaultParams,
            EffectiveLampSwitchWavelengthNm: 340,
            ExpectedPointCount: 201,
            ScanSpeedNmPerMin: 240,
            ResultUnit: "A",
            SemanticDigest: "digest",
            PublishedAtUtc: DateTimeOffset.UtcNow,
            Publication: new ScanRevisionPublication(config, 240, "A", "1", "1", null, [], null));

        var issues = MethodAcquisitionCompatibilityRules.EvaluateConfigurationCompatibility(
            revision, BuildCapabilities(), new MethodValidationService());

        Assert.Contains(issues, i => i.Code == "UnsupportedSchemaVersion");
        Assert.Contains(issues, i => i.Code == "InstrumentModelIncompatible");
        Assert.Contains(issues, i => i.Field == "configuration.use100Baseline");
        Assert.Contains(issues, i => i.Field == "configuration.use0Baseline");
    }
}
