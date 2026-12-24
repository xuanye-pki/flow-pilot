using System.Text.Json;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class MethodDraftMetadataRulesTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static ScanMethodConfiguration ValidScan() =>
        new(1, "Lambda 35 Peak", Acquisition: MpWavelengthScanMethodRules.DefaultParameters);

    private static ScanMethodConfiguration ValidReferenceScan(string measurementMode = "Absorbance") =>
        new(1, "Lambda 365+", ReferenceAcquisition: ReferenceScanRules.GetProfile("Lambda 365+")!.Defaults with
        {
            MeasurementMode = measurementMode,
        });

    [Fact]
    public void AcceptsValidBaselineOutputAndSopMetadataAndPreservesExecutionEligibility()
    {
        var scan = ValidScan() with
        {
            BaselineCorrection = new("AlwaysTaskStart", NeverExpire: false, ExpireUnit: "hours", ExpireTime: 24),
            OutputOptions = new("Default QC", "WhenTaskCompleted", SaveToDb: true, "Decimal", DecimalPlaces: 3, SigFigs: 4, LinearInterpolation: false),
            Sop = new("SOP-UV-001", "Rinse cuvettes twice.\nMeasure blank before samples."),
        };

        var result = MethodConfigurationRules.Validate("Metadata scan", "desc", scan, draftOnly: true);
        Assert.True(result.IsValid);
        Assert.Empty(result.Issues);
        Assert.True(MethodConfigurationRules.IsExecutableScan(scan));

        var json = JsonSerializer.Serialize<MethodConfiguration>(scan, WebJson);
        Assert.Contains("\"baselineCorrection\"", json);
        Assert.Contains("\"outputOptions\"", json);
        Assert.Contains("\"sop\"", json);

        var roundTrip = Assert.IsType<ScanMethodConfiguration>(JsonSerializer.Deserialize<MethodConfiguration>(json, WebJson));
        Assert.Equal(scan.BaselineCorrection, roundTrip.BaselineCorrection);
        Assert.Equal(scan.OutputOptions, roundTrip.OutputOptions);
        Assert.Equal(scan.Sop, roundTrip.Sop);
    }

    [Fact]
    public void OmitsNullMetadataFromSerializedJsonAndAllowsLegacyPayloadDeserialization()
    {
        var scan = ValidScan();
        var json = JsonSerializer.Serialize<MethodConfiguration>(scan, WebJson);
        Assert.DoesNotContain("baselineCorrection", json);
        Assert.DoesNotContain("outputOptions", json);
        Assert.DoesNotContain("sop", json);

        var roundTrip = Assert.IsType<ScanMethodConfiguration>(JsonSerializer.Deserialize<MethodConfiguration>(json, WebJson));
        Assert.Null(roundTrip.BaselineCorrection);
        Assert.Null(roundTrip.OutputOptions);
        Assert.Null(roundTrip.Sop);
    }

    [Fact]
    public void DisallowsUnknownPropertiesOnDraftMetadataContracts()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodBaselineCorrectionSettings>(
            """{"collectionType":"Import","neverExpire":true,"expireUnit":"days","extra":1}""", WebJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodOutputOptionsSettings>(
            """{"reportTemplate":"T","printFreq":"OnDemand","saveToDb":true,"precisionMode":"Decimal","decimalPlaces":2,"sigFigs":3,"linearInterpolation":false,"extra":true}""", WebJson));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<MethodSopSettings>(
            """{"title":"SOP","extra":"nope"}""", WebJson));
    }

    [Theory]
    [InlineData("Invalid", true, "days", null, "InvalidBaselineCollectionType")]
    [InlineData("Import", true, "weeks", null, "InvalidBaselineExpireUnit")]
    [InlineData("AlwaysTaskStart", false, "hours", null, "MissingBaselineExpireTime")]
    [InlineData("AsRequiredTaskStart", false, "days", 0, "InvalidBaselineExpireTime")]
    [InlineData("Import", true, "hours", -1, "InvalidBaselineExpireTime")]
    public void RejectsInvalidBaselineCorrectionSettings(
        string collectionType, bool neverExpire, string expireUnit, int? expireTime, string expectedCode)
    {
        var scan = ValidScan() with
        {
            BaselineCorrection = new(collectionType, neverExpire, expireUnit, expireTime),
        };

        var result = MethodConfigurationRules.Validate("Scan", null, scan, draftOnly: true);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.Code == expectedCode);
    }

    [Fact]
    public void EnergyModeSkipsMissingBaselineExpireTimeButStillRejectsNonPositiveValue()
    {
        var missing = ValidReferenceScan("E1") with
        {
            BaselineCorrection = new("AlwaysTaskStart", NeverExpire: false, ExpireUnit: "hours", ExpireTime: null),
        };
        var ok = MethodConfigurationRules.Validate("Energy", null, missing, draftOnly: true);
        Assert.True(ok.IsValid);

        var nonPositive = missing with
        {
            BaselineCorrection = new("AlwaysTaskStart", NeverExpire: false, ExpireUnit: "hours", ExpireTime: 0),
        };
        var bad = MethodConfigurationRules.Validate("Energy", null, nonPositive, draftOnly: true);
        Assert.False(bad.IsValid);
        Assert.Contains(bad.Issues, i => i.Code == "InvalidBaselineExpireTime");
    }

    [Theory]
    [InlineData("T", "Hourly", "Decimal", 2, 3, "InvalidPrintFreq")]
    [InlineData("T", "OnDemand", "Scientific", 2, 3, "InvalidPrecisionMode")]
    [InlineData("T", "OnDemand", "Decimal", -1, 3, "InvalidDecimalPlaces")]
    [InlineData("T", "OnDemand", "Decimal", 10, 3, "InvalidDecimalPlaces")]
    [InlineData("T", "OnDemand", "SigFigs", 2, 0, "InvalidSigFigs")]
    [InlineData("T", "OnDemand", "SigFigs", 2, 10, "InvalidSigFigs")]
    [InlineData("Bad\nTemplate", "OnDemand", "Decimal", 2, 3, "InvalidReportTemplate")]
    public void RejectsInvalidOutputOptions(
        string template, string printFreq, string precisionMode, int decimalPlaces, int sigFigs, string expectedCode)
    {
        var scan = ValidScan() with
        {
            OutputOptions = new(template, printFreq, SaveToDb: true, precisionMode, decimalPlaces, sigFigs, LinearInterpolation: false),
        };

        var result = MethodConfigurationRules.Validate("Scan", null, scan, draftOnly: true);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.Code == expectedCode);
    }

    [Fact]
    public void RejectsOverlongOrControlCharacterOutputAndSopFields()
    {
        var scan = ValidScan() with
        {
            OutputOptions = new(new string('t', MethodDraftMetadataRules.MaxReportTemplateLength + 1), "OnDemand", true, "Decimal", 2, 3, false),
            Sop = new(new string('s', MethodDraftMetadataRules.MaxSopTitleLength + 1), "line1\0line2"),
        };

        var result = MethodConfigurationRules.Validate("Scan", null, scan, draftOnly: true);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.Code == "InvalidReportTemplate");
        Assert.Contains(result.Issues, i => i.Code == "InvalidSopTitle");
        Assert.Contains(result.Issues, i => i.Code == "InvalidSopContent");

        var contentTooLong = ValidScan() with
        {
            Sop = new("Valid title", new string('x', MethodDraftMetadataRules.MaxSopContentLength + 1)),
        };
        var longResult = MethodConfigurationRules.Validate("Scan", null, contentTooLong, draftOnly: true);
        Assert.False(longResult.IsValid);
        Assert.Contains(longResult.Issues, i => i.Code == "InvalidSopContent");
    }

    [Fact]
    public void ValidatesOutputOptionsAndSopOnNonScanMethods()
    {
        var timeDrive = new TimeDriveMethodConfiguration(1, "Lambda 35 Peak", 260m, 60m, 1m, 0.5m)
        {
            OutputOptions = new("T", "OnDemand", true, "SigFigs", 2, 0, false),
            Sop = new("Bad\tTitle", null),
        };

        var result = MethodConfigurationRules.Validate("TimeDrive", null, timeDrive, draftOnly: true);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.Code == "InvalidSigFigs");
        Assert.Contains(result.Issues, i => i.Code == "InvalidSopTitle");
    }

    [Theory]
    [InlineData("AlwaysTaskStart", "hours")]
    [InlineData("AsRequiredTaskStart", "days")]
    [InlineData("Import", "hours")]
    public void AcceptsBoundaryValuesForBaselineOutputAndSopMetadata(string collectionType, string expireUnit)
    {
        var scan = ValidScan() with
        {
            BaselineCorrection = new(collectionType, NeverExpire: true, ExpireUnit: expireUnit, ExpireTime: null),
            OutputOptions = new(
                new string('r', MethodDraftMetadataRules.MaxReportTemplateLength),
                "AfterEachSample",
                SaveToDb: false,
                "SigFigs",
                DecimalPlaces: 0,
                SigFigs: 1,
                LinearInterpolation: true),
            Sop = new(
                new string('t', MethodDraftMetadataRules.MaxSopTitleLength),
                new string('c', MethodDraftMetadataRules.MaxSopContentLength)),
        };

        var maxOk = MethodConfigurationRules.Validate("Boundary scan", null, scan, draftOnly: true);
        Assert.True(maxOk.IsValid);
        Assert.Empty(maxOk.Issues);

        var emptyAndUpper = ValidScan() with
        {
            BaselineCorrection = new("Import", NeverExpire: false, ExpireUnit: "days", ExpireTime: 1),
            OutputOptions = new("", "WhenTaskCompleted", SaveToDb: true, "Decimal", DecimalPlaces: 9, SigFigs: 9, LinearInterpolation: false),
            Sop = new("", ""),
        };

        var emptyOk = MethodConfigurationRules.Validate("Empty metadata", null, emptyAndUpper, draftOnly: true);
        Assert.True(emptyOk.IsValid);
        Assert.Empty(emptyOk.Issues);

        var json = JsonSerializer.Serialize<MethodConfiguration>(emptyAndUpper, WebJson);
        var roundTrip = Assert.IsType<ScanMethodConfiguration>(JsonSerializer.Deserialize<MethodConfiguration>(json, WebJson));
        Assert.Equal(emptyAndUpper.BaselineCorrection, roundTrip.BaselineCorrection);
        Assert.Equal(emptyAndUpper.OutputOptions, roundTrip.OutputOptions);
        Assert.Equal(emptyAndUpper.Sop, roundTrip.Sop);
    }
}
