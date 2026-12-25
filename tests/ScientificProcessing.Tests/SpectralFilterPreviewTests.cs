using System.Text.Json;
using FlowPilot.Modules.ScientificProcessing.Application;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class SpectralFilterPreviewTests
{
    private static readonly ISpectralFilterPreview SpectralFilterPreview = new SpectralFilterPreviewService();
    private static readonly Fixture Cases = JsonSerializer.Deserialize<Fixture>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "spectral-filter-preview.json")),
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    [Fact]
    public void FrozenSpectrumUvVectorsMatchAndRetainSourceCoordinatesAndData()
    {
        foreach (var vector in Cases.Vectors)
        {
            var sourceBefore = vector.Input.ToArray();
            var result = SpectralFilterPreview.Calculate(vector.Input, vector.Steps);
            Assert.Null(result.Issue);
            Assert.Equal(vector.RawOverlayCompatible, result.RawOverlayCompatible);
            Assert.NotNull(result.Output);
            Assert.Equal(vector.Expected.Count, result.Output.Count);
            Assert.Equal(sourceBefore, vector.Input);
            var tolerance = vector.Steps.Last().Type == "Derivative" ? Cases.Tolerance.Derivative :
                vector.Steps.Last().Type == "Normalize" ? Cases.Tolerance.Normalize : Cases.Tolerance.Smooth;
            for (int i = 0; i < vector.Expected.Count; i++)
            {
                Assert.Equal(vector.Input[i].X, result.Output[i].X);
                Assert.True(Math.Abs((vector.Expected[i].Y!.Value - result.Output[i].Y!.Value)) <= tolerance + 1e-12, $"{vector.Name}: point {i}");
            }

            var recalculated = SpectralFilterPreview.Calculate(vector.Input, vector.Steps);
            Assert.Equal<SpectralPreviewPoint>(result.Output, recalculated.Output!);
        }
    }

    [Fact]
    public void MissingDataAndInvalidFilterBoundariesNeverProduceDerivedValues()
    {
        foreach (var rejection in Cases.Failures)
        {
            var result = SpectralFilterPreview.Calculate(rejection.Input, rejection.Steps);
            Assert.True(result.Issue?.Code == rejection.IssueCode, $"{rejection.Name}: {result.Issue?.Code}");
            Assert.Null(result.Output);
        }
    }

    [Fact]
    public void SelectedPrefixStopsBeforeAnUnsupportedStepButFinalNeverReturnsPartialAsFinal()
    {
        var vector = Cases.Vectors[0];
        var first = vector.Steps[0];
        var unsupported = first with { Id = Guid.NewGuid(), Type = "Equation", DependsOn = [first.Id] };
        var steps = new[] { first, unsupported };
        var prefix = SpectralFilterPreview.Calculate(vector.Input, steps, throughStepId: first.Id);
        Assert.NotNull(prefix.Output);
        Assert.Null(prefix.Issue);
        Assert.Null(SpectralFilterPreview.Calculate(vector.Input, steps).Output);
        Assert.Equal("PreviewUnsupportedOperator", SpectralFilterPreview.Calculate(vector.Input, steps).Issue!.Code);
        Assert.Equal("PreviewStepNotFound", SpectralFilterPreview.Calculate(vector.Input, steps, Guid.NewGuid()).Issue!.Code);
        Assert.Equal("PreviewInvalidDependency", SpectralFilterPreview.Calculate(vector.Input, [unsupported, first]).Issue!.Code);
        var unknownParameter = first with { Parameters = new Dictionary<string, string> { ["widths"] = "5" } };
        Assert.Equal("PreviewInvalidParameter", SpectralFilterPreview.Calculate(vector.Input, [unknownParameter]).Issue!.Code);
        var disabled = SpectralFilterPreview.Calculate(vector.Input, [first, unsupported with { Enabled = false }]);
        Assert.Equal<SpectralPreviewPoint>(prefix.Output, disabled.Output!);
    }

    private sealed record Fixture(IReadOnlyList<Vector> Vectors, IReadOnlyList<Failure> Failures, Limits Tolerance);
    private sealed record Limits(double Smooth, double Derivative, double Normalize);
    private sealed record Vector(string Name, IReadOnlyList<SpectralPreviewPoint> Input, IReadOnlyList<SpectralPreviewStep> Steps,
        IReadOnlyList<SpectralPreviewPoint> Expected, bool RawOverlayCompatible);
    private sealed record Failure(string Name, IReadOnlyList<SpectralPreviewPoint> Input, IReadOnlyList<SpectralPreviewStep> Steps, string IssueCode);
}
