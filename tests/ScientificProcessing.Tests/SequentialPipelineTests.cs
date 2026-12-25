using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Infrastructure;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class SequentialPipelineTests
{
    private static readonly ICalculationEvidenceVerifier EvidenceVerifier = new CalculationEvidenceVerifier();
    private readonly SequentialPipeline pipeline = new([new ExpressionProcessor(new FunctionRegistry([]))]);

    [Fact]
    public void WorkflowOnlyRegistersSelectedStepsAndKeepsIntermediateEvidence()
    {
        var formula = new SequentialPipeline([new ExpressionProcessor(FunctionRegistry.FormulaFunctions)]);
        var config = WorkflowConfig([
            WorkflowStep("A520", "YVal(520)", false, new FunctionVersion("YVal", 1, "1")),
            WorkflowStep("A620", "YVal([Spectrum], 620)", false, new FunctionVersion("YVal", 2, "1")),
            WorkflowStep("Diff", "[A520] - [A620]", true),
        ]);
        var result = formula.Prepare(Guid.NewGuid(), config)(Spectrum([520, 620], [0.75, 0.25], 0, "Abs"));

        Assert.Equal(new CalculationOutput(3, "Diff", null, 0.5), Assert.Single(result.Outputs!));
        Assert.Equal(0.75, result.ScalarValues["A520"]);
        Assert.Empty(result.Provenance!.Steps[2].Functions);
    }

    [Fact]
    public void WorkflowEvidenceRejectsSwappedFunctionsEvenWhenTheGlobalSetMatches()
    {
        FunctionVersion[] frozen = [new("YVal", 1, "1"), new("YVal", 2, "1")];
        var config = WorkflowConfig([
            WorkflowStep("First", "YVal(520)", false, frozen),
            WorkflowStep("Second", "YVal([Spectrum], 620)", true, frozen),
        ]);
        var spectrum = Spectrum([520, 620], [0.75, 0.25], 0, "Abs");
        var id = Guid.NewGuid();
        var execution = new CalculationExecution(id, null, null, spectrum.Input, config, "Completed");
        var evidence = SequentialPipeline.Current.Prepare(id, config)(spectrum).Provenance!;
        Assert.True(EvidenceVerifier.MatchesVersionBasis(execution, evidence));
        Assert.False(EvidenceVerifier.MatchesVersionBasis(execution,
            evidence with { Steps = [evidence.Steps[1], evidence.Steps[0]] }));
    }

    [Fact]
    public void WorkflowUsesExactPhoenixEncodingOnlyForANominalGridPoint()
    {
        const double raw = 420.1000061035156;
        const double ordinate = 0.734513453982;
        var spectrum = Spectrum([raw, (double)420.2f], [ordinate, 0.25], 0, "Abs") with
        {
            PhoenixSamplingGrid = new(420, 421, 0.1, "Abs"),
        };
        Assert.Equal(ordinate, Execute("YVal(420.1)", spectrum).Value);
        Assert.Equal(raw, spectrum.Wavelengths[0]);
        Assert.Throws<InvalidDataException>(() => Execute("YVal(420.100001)", spectrum));
        Assert.Throws<InvalidDataException>(() => Execute("YVal(420.1)", spectrum with { PhoenixSamplingGrid = null }));
        Assert.Contains("重复", Assert.Throws<InvalidDataException>(() =>
            Execute("YVal(420.1)", spectrum with { Wavelengths = [raw, raw] })).Message);

        static CalculationResult Execute(string expression, FrozenSpectrum input) =>
            SequentialPipeline.Current.Prepare(Guid.NewGuid(), WorkflowConfig([
                WorkflowStep("Point", expression, true, new FunctionVersion("YVal", 1, "1")),
            ]))(input);
    }

    [Theory]
    [InlineData("missing", "缺少")]
    [InlineData("duplicate", "重复")]
    [InlineData("nonfinite", "非有限")]
    [InlineData("unit", "不一致")]
    public void WorkflowRejectsNonAuthoritativeSpectrumValues(string problem, string diagnostic)
    {
        var config = WorkflowConfig([
            WorkflowStep("Point", "YVal(520)", true, new FunctionVersion("YVal", 1, "1")),
        ]);
        var wavelengths = problem switch
        {
            "duplicate" => new[] { 520d, 520d },
            "missing" => [520.25, 621],
            _ => [520, 620],
        };
        var signals = problem == "nonfinite" ? new[] { double.NaN, 0.1 } : [0.75, 0.25];
        var unit = problem == "unit" ? "%T" : "Abs";
        var execute = SequentialPipeline.Current.Prepare(Guid.NewGuid(), config);

        Assert.Contains(diagnostic, Assert.Throws<InvalidDataException>(() =>
            execute(Spectrum(wavelengths, signals, 0, unit))).Message);
    }

    [Theory]
    [InlineData("1 / [A520]", "Division by zero")]
    [InlineData("sqrt([A520] - 1)", "finite number")]
    public void WorkflowRejectsArithmeticFailuresInLaterSteps(string expression, string diagnostic)
    {
        FunctionVersion[] functions = expression.StartsWith("sqrt", StringComparison.Ordinal) ? [new("sqrt", 1, "1")] : [];
        var config = WorkflowConfig([
            WorkflowStep("A520", "YVal(520)", false, new FunctionVersion("YVal", 1, "1")),
            WorkflowStep("Result", expression, true, functions),
        ]);
        var execute = SequentialPipeline.Current.Prepare(Guid.NewGuid(), config);

        Assert.Contains(diagnostic, Assert.Throws<ExpressionEvaluationException>(() =>
            execute(Spectrum([520], [0], 0, "Abs"))).Message);
    }

    private static ProcessingConfigSnapshot WorkflowConfig(ExpressionStepSnapshot[] steps) =>
        new("workflow/draft/processing", "formula-revision", SequentialPipeline.NumericPolicy, null, steps,
            FormatVersion: 2, Spectrum: new("Spectrum", "spectrum", "Abs", "scan", "spectrum"), SampleFields: []);

    private static ExpressionStepSnapshot WorkflowStep(string name, string expression, bool register,
        params FunctionVersion[] functions) =>
        new(ExpressionProcessor.Id, ExpressionProcessor.Version, "formula-revision", expression,
            ExpressionEngine.ParserVersion, ExpressionEngine.SemanticsVersion, functions, [], name, null, register);

    [Theory]
    [InlineData("duplicate")]
    [InlineData("unit")]
    [InlineData("path")]
    [InlineData("overflow")]
    public void InvalidInputDoesNotProduceAResult(string problem)
    {
        var wavelengths = problem == "duplicate" ? new double[] { 420, 420, 620 } : [420, 520, 620];
        var signals = problem == "overflow" ? new[] { double.MaxValue, 1, 2 } : [0.1, 0.2, 0.3];
        var path = problem == "path" ? 0 : 2;
        var unit = problem == "unit" ? "%T" : "Abs";
        var execute = pipeline.Prepare(Guid.NewGuid(), PublishedProcessingConfigs.Find("wine-colour-intensity/v1")!);

        Assert.Throws<InvalidDataException>(() => execute(Spectrum(wavelengths, signals, path, unit)));
    }

    [Theory]
    [InlineData(0.42, 0.53, 0.17)]
    [InlineData(1e16, -1e16, 1)]
    [InlineData(-0.0, -0.0, -0.0)]
    public void ColourIntensityMatchesTheLegacySumBitForBit(double a420, double a520, double a620)
    {
        const double path = 25;
        double[] signals = [a420, a520, a620];
        var execute = pipeline.Prepare(Guid.NewGuid(), PublishedProcessingConfigs.Find("wine-colour-intensity/v1")!);
        var result = execute(Spectrum([420, 520, 620], signals, path, "Abs"));
        var expected = signals.Select(raw => raw * (10 / path)).Sum();

        Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(result.Value));
        Assert.Equal(signals.Select(raw => raw * (10 / path)), result.Readings.Select(reading => reading.NormalizedAbsorbance));
    }

    private static FrozenSpectrum Spectrum(double[] wavelengths, double[] signals, double path, string unit) =>
        new(new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "digest", wavelengths.Length, path), "nm", unit, wavelengths, signals);
}
