using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class MethodCopyRulesTests
{
    private static ScanningQuantMethodConfiguration BuildScanningQuant(
        string model = "Lambda 365+",
        string concentrationUnit = "mg/mL",
        string? preparationMode = "DissolvedSolid",
        MethodDissolvedSolidInputs? rowPreparation = null,
        MethodProcessingConfiguration? processing = null,
        MethodAccessories? accessories = null,
        int? rowCell = null)
    {
        var row = new MethodSampleTemplateRow(
            Id: Guid.NewGuid(),
            GroupId: null,
            SampleId: "S1",
            Type: "Sample",
            Description: null,
            Comments: null,
            Concentration: "1.0",
            Factor: null,
            Values: new Dictionary<Guid, string?>(),
            Cell: rowCell,
            DissolvedSolid: rowPreparation);

        return new ScanningQuantMethodConfiguration(
            SchemaVersion: 1,
            InstrumentModel: model,
            Acquisition: new ContinuousWavelengthSettings(200m, 400m, 1m, 480m),
            AnalyticalWavelengthNm: 254m,
            Quant: new ScanningQuantSettings(
                ComponentName: "Analyte",
                ConcentrationUnit: concentrationUnit,
                OrdinateMode: "Wavelength",
                SignalStartNm: "254",
                SignalEndNm: null,
                BaselineMode: "None",
                BasePoint1Nm: null,
                BasePoint2Nm: null),
            Calibration: new MethodCalibrationSettings(
                Type: "Factor",
                CurveType: "Linear",
                ForceZero: false,
                Factor: "1",
                Slope: "1",
                Intercept: "0",
                ForceRecalibration: false,
                RecalDays: 0,
                CheckR2: false,
                R2Limit: "0.99",
                CheckStandardTolerance: false,
                StandardTolerance: "5",
                CheckControlTolerance: false,
                ControlTolerance: "5",
                AllowExtrapolation: false,
                StandardLevel: null,
                Standards: []))
        {
            Optics = new MethodOpticsSettings("Absorbance", 1m, true, true, 340m),
            SampleTemplate = new MethodSampleTemplate([row], [], PreparationMode: preparationMode),
            Processing = processing,
            Accessories = accessories,
        };
    }

    [Fact]
    public void ClonePreparation_RequiresLambda365PlusMgMlWithoutAccessoriesOrProcessing()
    {
        var dissolved = BuildScanningQuant(
            preparationMode: "DissolvedSolid",
            rowPreparation: new("10", "50"));
        Assert.Equal(MethodPreparationSupport.DissolvedSolid, MethodCopyRules.ClonePreparation(dissolved));

        var diluted = BuildScanningQuant(
            preparationMode: "DissolvedAndDilution",
            rowPreparation: new("10", "50", new("5", "25")));
        Assert.Equal(MethodPreparationSupport.DissolvedAndDilution, MethodCopyRules.ClonePreparation(diluted));

        Assert.Equal(MethodPreparationSupport.None, MethodCopyRules.ClonePreparation(
            BuildScanningQuant(model: "Lambda 365", preparationMode: "DissolvedSolid", rowPreparation: new("10", "50"))));
        Assert.Equal(MethodPreparationSupport.None, MethodCopyRules.ClonePreparation(
            BuildScanningQuant(concentrationUnit: "ug/mL", preparationMode: "DissolvedSolid", rowPreparation: new("10", "50"))));
        Assert.Equal(MethodPreparationSupport.None, MethodCopyRules.ClonePreparation(
            BuildScanningQuant(preparationMode: "Concentration", rowPreparation: new("10", "50"))));
        Assert.Equal(MethodPreparationSupport.None, MethodCopyRules.ClonePreparation(
            BuildScanningQuant(preparationMode: "DissolvedSolid", rowPreparation: new("10", "50", new("5", "25")))));
        Assert.Equal(MethodPreparationSupport.None, MethodCopyRules.ClonePreparation(
            BuildScanningQuant(
                preparationMode: "DissolvedSolid",
                rowPreparation: new("10", "50"),
                accessories: new MethodAccessories(LinearCellChanger: new(true, 6, [1], false)))));
        Assert.Equal(MethodPreparationSupport.None, MethodCopyRules.ClonePreparation(
            BuildScanningQuant(
                preparationMode: "DissolvedSolid",
                rowPreparation: new("10", "50"),
                processing: new([new MethodProcessingStep(Guid.NewGuid(), "Smooth", true, [], new Dictionary<string, string>())], []))));
    }

    [Fact]
    public void ManualConcentrationCopyChecks_DistinguishCleanAndDormantDrafts()
    {
        var clean = BuildScanningQuant(preparationMode: "Concentration", rowPreparation: null);
        Assert.True(MethodCopyRules.IsManualConcentrationCopy(clean));
        Assert.True(MethodCopyRules.IsCleanManualConcentrationCopy(clean));
        Assert.False(MethodCopyRules.IsManualDormantCopy(clean));

        var dormant = BuildScanningQuant(preparationMode: "Concentration", rowPreparation: new("10", "50"));
        Assert.True(MethodCopyRules.IsManualConcentrationCopy(dormant));
        Assert.False(MethodCopyRules.IsCleanManualConcentrationCopy(dormant));
        Assert.True(MethodCopyRules.IsManualDormantCopy(dormant));

        var withRowAccessory = BuildScanningQuant(preparationMode: "Concentration", rowPreparation: null, rowCell: 2);
        Assert.False(MethodCopyRules.IsManualConcentrationCopy(withRowAccessory));
        Assert.True(MethodCopyRules.HasRowAccessories(withRowAccessory.SampleTemplate!));
    }

    [Fact]
    public void RebuildManualDormantCopy_AllowsOnlyOrdinarySampleConcentrationAndActiveFactorOnSaveAs()
    {
        var saved = BuildScanningQuant(preparationMode: "Concentration", rowPreparation: new("10", "50"));
        var savedRow = saved.SampleTemplate!.Rows[0];
        var allowed = saved with
        {
            Calibration = saved.Calibration! with { Factor = "2.5" },
            SampleTemplate = saved.SampleTemplate with
            {
                Rows = [savedRow with { Concentration = "3.0" }],
            },
        };

        var rebuilt = MethodCopyRules.RebuildManualDormantCopy(
            saved, allowed, saveAs: true,
            allowSampleTextEdits: false,
            allowSampleDisplayEdits: false,
            allowWaveDormantBaselineEdits: false,
            allowWaveDormantAnalyticalEdits: false);
        Assert.NotNull(rebuilt);
        Assert.Equal("2.5", ((ScanningQuantMethodConfiguration)rebuilt!).Calibration!.Factor);
        Assert.Equal("3.0", rebuilt.SampleTemplate!.Rows[0].Concentration);

        // Changing dormant preparation data is rejected.
        var tampered = allowed with
        {
            SampleTemplate = allowed.SampleTemplate with
            {
                Rows = [savedRow with { Concentration = "3.0", DissolvedSolid = new("99", "50") }],
            },
        };
        Assert.Null(MethodCopyRules.RebuildManualDormantCopy(
            saved, tampered, saveAs: true,
            allowSampleTextEdits: false,
            allowSampleDisplayEdits: false,
            allowWaveDormantBaselineEdits: false,
            allowWaveDormantAnalyticalEdits: false));
    }
}
