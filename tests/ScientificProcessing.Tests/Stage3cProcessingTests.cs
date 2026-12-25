using FlowPilot.Modules.ScientificProcessing.Application;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Domain;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class Stage3cProcessingTests
{
    private static readonly IMethodEquationPreview MethodEquationPreview = new MethodEquationPreviewService();
    private static readonly ISpectralFilterPreview SpectralFilterPreview = new SpectralFilterPreviewService();
    [Theory]
    [InlineData("log", 10.0, 1.0)]
    [InlineData("ln", 1.0, 0.0)]
    [InlineData("sqr", -3.0, 9.0)]
    [InlineData("sqrt", 9.0, 3.0)]
    [InlineData("sqrt", 0.0, 0.0)]
    public void UnaryArithmeticComputesExpectedValuesAndMarksOverlayIncompatible(string op, double x, double expected)
    {
        var step = new SpectralPreviewStep(
            Guid.NewGuid(),
            "Arithmetic",
            true,
            [],
            new Dictionary<string, string> { ["operator"] = op });

        var result = SpectralFilterPreview.Calculate([new SpectralPreviewPoint(200, x)], [step]);
        Assert.Null(result.Issue);
        Assert.False(result.RawOverlayCompatible);
        Assert.Equal(expected, result.Output![0].Y!.Value, precision: 5);
    }

    [Theory]
    [InlineData("log", 0.0)]
    [InlineData("log", -1.0)]
    [InlineData("ln", 0.0)]
    [InlineData("ln", -0.5)]
    [InlineData("sqrt", -0.1)]
    public void UnaryArithmeticRefusesOutOfDomainInputsWithoutClipping(string op, double inputY)
    {
        var step = new SpectralPreviewStep(
            Guid.NewGuid(),
            "Arithmetic",
            true,
            [],
            new Dictionary<string, string> { ["operator"] = op });

        var result = SpectralFilterPreview.Calculate([new SpectralPreviewPoint(200, inputY)], [step]);
        Assert.Null(result.Output);
        Assert.Equal("PreviewInvalidArithmeticDomain", result.Issue?.Code);
    }

    [Fact]
    public void UnaryArithmeticSquareRefusesOverflowAsNonFinite()
    {
        var step = new SpectralPreviewStep(
            Guid.NewGuid(),
            "Arithmetic",
            true,
            [],
            new Dictionary<string, string> { ["operator"] = "sqr" });

        var result = SpectralFilterPreview.Calculate([new SpectralPreviewPoint(200, 1e200)], [step]);
        Assert.Null(result.Output);
        Assert.Equal("PreviewNonFiniteOutput", result.Issue?.Code);
    }

    [Fact]
    public void ConvertYReflectanceFamilyRoundTripsKubelkaMunkAndLogInverseReflectance()
    {
        var source = new SpectralTransformTrace(
            [new SpectralPreviewPoint(200, 25.0), new SpectralPreviewPoint(250, 100.0)],
            SpectralTransformXUnit.Nm,
            SpectralTransformYUnit.PercentReflectance);

        var km = SpectralTransforms.ConvertY(source, SpectralTransformYUnit.KubelkaMunk);
        Assert.Null(km.Issue);
        Assert.Equal(SpectralTransformYUnit.KubelkaMunk, km.Output!.YUnit);
        Assert.Equal(1.125, km.Output.Points[0].Y!.Value, precision: 10);
        Assert.Equal(0.0, km.Output.Points[1].Y!.Value, precision: 10);

        var backFromKm = SpectralTransforms.ConvertY(km.Output, SpectralTransformYUnit.PercentReflectance);
        Assert.Null(backFromKm.Issue);
        Assert.Equal(25.0, backFromKm.Output!.Points[0].Y!.Value, precision: 10);
        Assert.Equal(100.0, backFromKm.Output.Points[1].Y!.Value, precision: 10);

        var logInv = SpectralTransforms.ConvertY(source, SpectralTransformYUnit.LogInverseReflectance);
        Assert.Null(logInv.Issue);
        Assert.Equal(Math.Log10(4.0), logInv.Output!.Points[0].Y!.Value, precision: 10);
        Assert.Equal(0.0, logInv.Output.Points[1].Y!.Value, precision: 10);

        var backFromLog = SpectralTransforms.ConvertY(logInv.Output, SpectralTransformYUnit.PercentReflectance);
        Assert.Null(backFromLog.Issue);
        Assert.Equal(25.0, backFromLog.Output!.Points[0].Y!.Value, precision: 10);
        Assert.Equal(100.0, backFromLog.Output.Points[1].Y!.Value, precision: 10);
    }

    [Fact]
    public void ConvertYRefusesOutOfDomainReflectanceAndCrossFamilyConversions()
    {
        var abs = new SpectralTransformTrace(
            [new SpectralPreviewPoint(200, 0.5)],
            SpectralTransformXUnit.Nm,
            SpectralTransformYUnit.Absorbance);
        var pctT = abs with { YUnit = SpectralTransformYUnit.PercentTransmittance };
        var km = abs with { YUnit = SpectralTransformYUnit.KubelkaMunk };
        var logInv = abs with { YUnit = SpectralTransformYUnit.LogInverseReflectance };
        var badPctR = new SpectralTransformTrace(
            [new SpectralPreviewPoint(200, 0.0)],
            SpectralTransformXUnit.Nm,
            SpectralTransformYUnit.PercentReflectance);
        var highPctR = badPctR with { Points = [new SpectralPreviewPoint(200, 100.1)] };
        var negKm = km with { Points = [new SpectralPreviewPoint(200, -0.01)] };
        var badLog = logInv with { Points = [new SpectralPreviewPoint(200, 4.1)] };

        Assert.Equal("PreviewTransformIncompatibleOrdinate",
            SpectralTransforms.ConvertY(abs, SpectralTransformYUnit.KubelkaMunk).Issue?.Code);
        Assert.Equal("PreviewTransformIncompatibleOrdinate",
            SpectralTransforms.ConvertY(pctT, SpectralTransformYUnit.PercentReflectance).Issue?.Code);
        Assert.Equal("PreviewTransformIncompatibleOrdinate",
            SpectralTransforms.ConvertY(km, SpectralTransformYUnit.LogInverseReflectance).Issue?.Code);

        Assert.Equal("PreviewTransformOrdinateDomain",
            SpectralTransforms.ConvertY(badPctR, SpectralTransformYUnit.KubelkaMunk).Issue?.Code);
        Assert.Equal("PreviewTransformOrdinateDomain",
            SpectralTransforms.ConvertY(highPctR, SpectralTransformYUnit.KubelkaMunk).Issue?.Code);
        Assert.Equal("PreviewTransformOrdinateDomain",
            SpectralTransforms.ConvertY(negKm, SpectralTransformYUnit.PercentReflectance).Issue?.Code);
        Assert.Equal("PreviewTransformOrdinateDomain",
            SpectralTransforms.ConvertY(badLog, SpectralTransformYUnit.PercentReflectance).Issue?.Code);

        var step = new SpectralPreviewStep(
            Guid.NewGuid(), "ConvertY", true, [], new Dictionary<string, string> { ["unit"] = "K-M" });
        var preview = SpectralFilterPreview.Calculate(
            [new SpectralPreviewPoint(200, 0.5), new SpectralPreviewPoint(210, 0.8)],
            [step], xUnit: "nm", yUnit: "A", verifiedDatasetName: "Spectrum");
        Assert.Null(preview.Output);
        Assert.Equal("PreviewTransformIncompatibleOrdinate", preview.Issue?.Code);
    }

    [Theory]
    [InlineData("[A] ^ 2")]
    [InlineData("[A] <> [B]")]
    [InlineData("[A] <= [B]")]
    [InlineData("[A] >= [B]")]
    [InlineData("[A] < [B]")]
    [InlineData("[A] > [B]")]
    [InlineData("[A] = [B]")]
    [InlineData("([A]^2 >= 1) And Not ([B] <> 0)")]
    [InlineData("([A] < 1) Or ([B] > 2)")]
    [InlineData("MetaD([Spectrum], 'start') + 1 >= 200")]
    public void IsValidSyntaxAcceptsAllExtendedOperatorsAndQuotedArguments(string formula)
    {
        Assert.True(MethodEquationPreview.IsValidSyntax(formula), formula);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[A] +")]
    [InlineData("([A] + 1")]
    [InlineData("[A] ! [B]")]
    public void IsValidSyntaxRejectsMalformedFormulas(string formula)
    {
        Assert.False(MethodEquationPreview.IsValidSyntax(formula), formula);
    }

    [Fact]
    public void IsValidSyntaxRejectsOverlongFormulas()
    {
        var tooLong = string.Join("+", Enumerable.Repeat("1", 300));
        Assert.False(MethodEquationPreview.IsValidSyntax(tooLong));
    }
}
