using System.Text.Json;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class MethodSampleTemplateRulesTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static ScanMethodConfiguration ValidScan(MethodSampleTemplate template) =>
        new(1, "Lambda 35 Peak", Acquisition: MpWavelengthScanMethodRules.DefaultParameters)
        {
            SampleTemplate = template,
        };

    private static MethodSampleTemplateRow SampleRow(
        string sampleId = "Sample_1",
        string type = "Sample",
        string? factor = "1",
        string? concentration = null,
        IReadOnlyDictionary<Guid, string?>? values = null,
        MethodDissolvedSolidInputs? dissolvedSolid = null) =>
        new(
            Id: Guid.NewGuid(),
            GroupId: null,
            SampleId: sampleId,
            Type: type,
            Description: null,
            Comments: null,
            Concentration: concentration,
            Factor: factor,
            Values: values ?? new Dictionary<Guid, string?>(),
            DissolvedSolid: dissolvedSolid);

    [Fact]
    public void RoundTripsFormatSettingsAndColumnDataProtectionWhileOmittingDefaultsAndRejectingUnknownFields()
    {
        var colId = Guid.NewGuid();
        var template = new MethodSampleTemplate(
            Rows: [SampleRow(values: new Dictionary<Guid, string?> { [colId] = "001.20" })],
            Columns:
            [
                new(colId, "Path length", "DataEntry", "Number", "mm", false, [], DataProtection: true),
            ],
            Display: new([new(colId.ToString("D"), Hidden: false, PrecisionMode: "DecimalPlaces", Digits: 2)]),
            PreparationMode: "Dilution",
            ReplicatesPerSample: 2,
            FormatSettings: new(
                AutoId: true,
                SampleIdPrefix: "UV_",
                DesignMode: "Measurements",
                SequenceOrder: "ByReplicate",
                ControlAtStart: true,
                ControlEveryRows: 5,
                ControlAtEnd: true,
                DefaultVolumes: new(
                    PreparationVolumeMl: 100m,
                    AliquotVolumeMl: 2.5m,
                    FinalVolumeMl: 25m,
                    StartingVolumeMl: 10m,
                    AddedVolumeMl: 1.25m),
                RequireComplete: true));

        var scan = ValidScan(template);
        var validation = MethodConfigurationRules.Validate("Format scan", null, scan, draftOnly: true);
        Assert.True(validation.IsValid);
        Assert.Equal(MethodPreparationSupport.None, template.RequiredPreparationSupport);
        Assert.False(template.RequiresPreparationClient);

        var json = JsonSerializer.Serialize<MethodConfiguration>(scan, WebJson);
        Assert.Contains("\"formatSettings\"", json);
        Assert.Contains("\"dataProtection\":true", json);
        Assert.DoesNotContain("favorite", json, StringComparison.OrdinalIgnoreCase);

        var roundTrip = Assert.IsType<ScanMethodConfiguration>(JsonSerializer.Deserialize<MethodConfiguration>(json, WebJson));
        Assert.Equal(template.FormatSettings, roundTrip.SampleTemplate!.FormatSettings);
        Assert.True(roundTrip.SampleTemplate.Columns[0].DataProtection);
        Assert.Equal("001.20", roundTrip.SampleTemplate.Rows[0].Values[colId]);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodSampleTableFormatSettings>(
            """{"autoId":true,"sampleIdPrefix":"S_","unknown":1}""", WebJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodSampleDefaultVolumes>(
            """{"preparationVolumeMl":10,"extra":2}""", WebJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodSampleTemplateColumn>(
            $$"""{"id":"{{colId:D}}","name":"X","kind":"DataEntry","fieldType":"Text","required":false,"choices":[],"isFavorite":true}""", WebJson));
    }

    [Fact]
    public void LegacySampleTemplateWithoutFormatSettingsOrDataProtectionDeserializesAndOmitsNewFields()
    {
        var rowId = Guid.NewGuid();
        var colId = Guid.NewGuid();
        var legacyJson = $$"""
            {
              "methodType": "Scan",
              "schemaVersion": 1,
              "instrumentModel": "Lambda 35 Peak",
              "acquisition": {{JsonSerializer.Serialize(MpWavelengthScanMethodRules.DefaultParameters, WebJson)}},
              "sampleTemplate": {
                "rows": [
                  {
                    "id": "{{rowId:D}}",
                    "groupId": null,
                    "sampleId": "Legacy_1",
                    "type": "Sample",
                    "description": null,
                    "comments": null,
                    "concentration": null,
                    "factor": "1",
                    "values": { "{{colId:D}}": "abc" }
                  }
                ],
                "columns": [
                  {
                    "id": "{{colId:D}}",
                    "name": "Note",
                    "kind": "DataEntry",
                    "fieldType": "Text",
                    "unit": null,
                    "required": false,
                    "choices": []
                  }
                ]
              }
            }
            """;

        var deserialized = Assert.IsType<ScanMethodConfiguration>(JsonSerializer.Deserialize<MethodConfiguration>(legacyJson, WebJson));
        Assert.Null(deserialized.SampleTemplate!.FormatSettings);
        Assert.False(deserialized.SampleTemplate.Columns[0].DataProtection);

        var reserialized = JsonSerializer.Serialize<MethodConfiguration>(deserialized, WebJson);
        Assert.DoesNotContain("formatSettings", reserialized);
        Assert.DoesNotContain("dataProtection", reserialized);

        var validation = MethodConfigurationRules.Validate("Legacy", null, deserialized, draftOnly: true);
        Assert.True(validation.IsValid);
    }

    [Theory]
    [InlineData("None", MethodPreparationSupport.None)]
    [InlineData("Factor", MethodPreparationSupport.None)]
    [InlineData("Dilution", MethodPreparationSupport.None)]
    [InlineData("DissolvedSolid", MethodPreparationSupport.DissolvedSolid)]
    [InlineData("DissolvedAndDilution", MethodPreparationSupport.DissolvedAndDilution)]
    public void ScanAcceptsSupportedPreparationModesWithExpectedClientSupport(string mode, MethodPreparationSupport expectedSupport)
    {
        var template = new MethodSampleTemplate([SampleRow()], [], PreparationMode: mode);
        var result = MethodConfigurationRules.Validate("Scan prep", null, ValidScan(template), draftOnly: true);
        Assert.True(result.IsValid);
        Assert.Equal(expectedSupport, template.RequiredPreparationSupport);
    }

    [Theory]
    [InlineData("Concentration")]
    [InlineData("SubstrateConcentration")]
    [InlineData("Unknown")]
    public void ScanRejectsUnsupportedPreparationModes(string mode)
    {
        var template = new MethodSampleTemplate([SampleRow()], [], PreparationMode: mode);
        var result = MethodConfigurationRules.Validate("Scan prep", null, ValidScan(template), draftOnly: true);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.Code == "InvalidSamplePreparationMode");
    }

    [Theory]
    [InlineData("None", true)]
    [InlineData("Dilution", true)]
    [InlineData("SubstrateConcentration", true)]
    [InlineData("Factor", false)]
    [InlineData("DissolvedSolid", false)]
    public void TimeDriveEnforcesItsOwnPreparationModeSet(string mode, bool expectedValid)
    {
        var td = new TimeDriveMethodConfiguration(1, "Lambda 35 Peak", 260m, 60m, 1m, 0.5m)
        {
            SampleTemplate = new([SampleRow()], [], PreparationMode: mode),
        };
        var result = MethodConfigurationRules.Validate("TD", null, td, draftOnly: true);
        Assert.Equal(expectedValid, result.IsValid);
        if (!expectedValid)
            Assert.Contains(result.Issues, i => i.Code == "InvalidSamplePreparationMode");
    }

    [Theory]
    [InlineData("Dilution")]
    [InlineData("Factor")]
    [InlineData("None")]
    public void QuantContinuesRejectingNonQuantPreparationModes(string mode)
    {
        var wlId = Guid.NewGuid();
        var quant = new WavelengthQuantMethodConfiguration(
            1, "Lambda 365", [new(wlId, 270m)], wlId)
        {
            SampleTemplate = new([SampleRow()], [], PreparationMode: mode),
        };
        var result = MethodConfigurationRules.Validate("Quant", null, quant, draftOnly: true);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.Code == "InvalidSamplePreparationMode");
    }

    [Fact]
    public void RejectsInvalidFormatSettingsEnumsRangesAndCrossFieldConstraints()
    {
        var template = new MethodSampleTemplate(
            Rows: [SampleRow()],
            Columns: [],
            ReplicatesPerSample: 10,
            FormatSettings: new(
                AutoId: true,
                SampleIdPrefix: "   ",
                DesignMode: "BadMode",
                SequenceOrder: "Random",
                ControlEveryRows: 1000,
                DefaultVolumes: new(
                    PreparationVolumeMl: 0m,
                    AliquotVolumeMl: -1m,
                    FinalVolumeMl: 1_000_000m,
                    StartingVolumeMl: 0m,
                    AddedVolumeMl: 999_999.991m)));

        var result = MethodConfigurationRules.Validate("Invalid format", null, ValidScan(template), draftOnly: true);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.Code == "InvalidSampleReplicateCount");
        Assert.Contains(result.Issues, i => i.Code == "InvalidSampleIdPrefix");
        Assert.Contains(result.Issues, i => i.Code == "InvalidSampleDesignMode");
        Assert.Contains(result.Issues, i => i.Code == "InvalidSampleSequenceOrder");
        Assert.Contains(result.Issues, i => i.Code == "InvalidControlInterval");
        Assert.Equal(5, result.Issues.Count(i => i.Code == "InvalidSampleDefaultVolume"));

        var zeroInterval = ValidScan(new([SampleRow()], [], FormatSettings: new(ControlEveryRows: 0)));
        Assert.Contains(MethodConfigurationRules.Validate("Zero", null, zeroInterval, draftOnly: true).Issues,
            i => i.Code == "InvalidControlInterval");

        var boundaryOk = ValidScan(new([SampleRow()], [], ReplicatesPerSample: 9, FormatSettings: new(
            AutoId: false,
            SampleIdPrefix: "",
            DesignMode: "Replicates",
            SequenceOrder: "BySample",
            ControlEveryRows: 999,
            DefaultVolumes: new(PreparationVolumeMl: 0.01m, FinalVolumeMl: 999_999.99m))));
        Assert.True(MethodConfigurationRules.Validate("Boundary", null, boundaryOk, draftOnly: true).IsValid);
    }

    [Fact]
    public void RejectsTrimmedDuplicateChoicesDuplicateSampleTagsAndInvalidDisplayPrecision()
    {
        var tag1 = Guid.NewGuid();
        var tag2 = Guid.NewGuid();
        var sel = Guid.NewGuid();
        var template = new MethodSampleTemplate(
            Rows: [],
            Columns:
            [
                new(tag1, "Tag A", "SampleTag", "Enum", null, false, ["QC"]),
                new(tag2, "Tag B", "SampleTag", "Enum", null, false, ["QC"]),
                new(sel, "Matrix", "TextSelection", "Enum", null, false, ["Water", " Water "]),
            ]);

        var result = MethodConfigurationRules.Validate("Cols", null, ValidScan(template), draftOnly: true);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.Code == "DuplicateSampleTag");
        Assert.Contains(result.Issues, i => i.Code == "InvalidSampleChoices");
    }

    [Fact]
    public void AllowsConcentrationDisplayColumnOnScanWithDissolvedSolidPreparationMode()
    {
        var template = new MethodSampleTemplate(
            Rows: [SampleRow()],
            Columns: [],
            Display: new([new("concentration", Hidden: false, PrecisionMode: "DecimalPlaces", Digits: 3)]),
            PreparationMode: "DissolvedSolid");

        var ok = MethodConfigurationRules.Validate("Scan display", null, ValidScan(template), draftOnly: true);
        Assert.True(ok.IsValid);

        var badWithoutPrep = ValidScan(template with { PreparationMode = null });
        Assert.Contains(MethodConfigurationRules.Validate("No prep", null, badWithoutPrep, draftOnly: true).Issues,
            i => i.Code == "UnknownDisplayColumn");
    }

    [Fact]
    public void ScanUsesRowOverridesAndDefaultsWithoutLosingPrecision()
    {
        var row = SampleRow() with { PreparationOverrides = new(WeightMg: "2.50", AliquotVolumeMl: "3.400") };
        var template = new MethodSampleTemplate([row], [], PreparationMode: "DissolvedAndDilution",
            FormatSettings: new(DefaultVolumes: new(10, 2, 50), RequireComplete: true));
        var saved = JsonSerializer.Deserialize<MethodSampleTemplate>(JsonSerializer.Serialize(template, WebJson), WebJson)!;
        Assert.Equal(row.PreparationOverrides, saved.Rows[0].PreparationOverrides);
        Assert.Equal(2m, saved.FormatSettings!.DefaultVolumes!.AliquotVolumeMl);
        Assert.True(MethodConfigurationRules.Validate("Scan", null, ValidScan(saved), draftOnly: false).IsValid);
        var invalid = template with { Rows = [row with { PreparationOverrides = new(FinalVolumeMl: "0") }] };
        var result = MethodConfigurationRules.Validate("Scan", null, ValidScan(invalid), draftOnly: false);
        Assert.Contains(result.Issues, i => i.Code == "InvalidSamplePreparationInput");
        Assert.Contains(result.Issues, i => i.Code == "IncompleteSampleTable");
    }

    [Fact]
    public void EnforcesRequireCompleteOnlyOutsideDraftModeWithoutFillingMissingValues()
    {
        var emptyTemplate = new MethodSampleTemplate(
            Rows: [],
            Columns: [],
            FormatSettings: new(RequireComplete: true));

        Assert.True(MethodConfigurationRules.Validate("Draft empty", null, ValidScan(emptyTemplate), draftOnly: true).IsValid);
        var publishEmpty = MethodConfigurationRules.Validate("Publish empty", null, ValidScan(emptyTemplate), draftOnly: false);
        Assert.False(publishEmpty.IsValid);
        Assert.Contains(publishEmpty.Issues, i => i.Code == "IncompleteSampleTable");

        var missingFactor = new MethodSampleTemplate(
            Rows: [SampleRow("S1", "Sample", factor: null), SampleRow("B1", "Blank", factor: null)],
            Columns: [],
            PreparationMode: "Factor",
            FormatSettings: new(RequireComplete: true));

        Assert.True(MethodConfigurationRules.Validate("Draft factor", null, ValidScan(missingFactor), draftOnly: true).IsValid);
        var publishFactor = MethodConfigurationRules.Validate("Publish factor", null, ValidScan(missingFactor), draftOnly: false);
        Assert.False(publishFactor.IsValid);
        var incomplete = Assert.Single(publishFactor.Issues, i => i.Code == "IncompleteSampleTable");
        Assert.Equal("configuration.sampleTemplate.rows[0].factor", incomplete.Field);
        Assert.Null(missingFactor.Rows[0].Factor);
    }
}
