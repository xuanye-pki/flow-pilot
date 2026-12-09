using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.ScientificProcessing.Infrastructure;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class SequentialPipelineTests
{
    private readonly SequentialPipeline pipeline = new([new ExpressionProcessor(new FunctionRegistry([]))]);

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
