using System.Text.Json;
using FlowPilot.Modules.ScientificProcessing.Application;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class SpectralReferencePreviewTests
{
    private static readonly ISpectralFilterPreview SpectralFilterPreview = new SpectralFilterPreviewService();
    private static readonly Fixture Cases = JsonSerializer.Deserialize<Fixture>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "spectral-reference-preview.json")),
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    [Fact]
    public void FrozenReferenceVectorsPreserveSampleAndReferenceArrays()
    {
        var originalSample = Cases.Sample.ToArray();
        var originalReference = Cases.Reference.ToArray();
        foreach (var vector in Cases.Vectors)
        {
            var step = Step(vector.Type, vector.Parameters);
            var result = Calculate(step, reference: new("nm", "Abs", Cases.Reference));
            Assert.Null(result.Issue);
            Assert.Equal(vector.Expected, result.Output!.Select(point => point.Y!.Value));
            Assert.Equal(Cases.Sample.Select(p => p.X), result.Output!.Select(p => p.X));
            Assert.Equal(vector.Factor, result.ReferenceUses?.Single().DifferenceFactor);
            Assert.Equal(originalSample, Cases.Sample);
            Assert.Equal(originalReference, Cases.Reference);
        }
    }

    [Fact]
    public void AReferenceIsResampledIndependentlyOnEachSampleGridInItsOriginalOrder()
    {
        var step = Step("Difference", new() { ["autoFactor"] = "true" });
        var reverseReference = Cases.Reference.Reverse().ToArray();
        var reference = new SpectralPreviewReference("nm", "A", reverseReference);
        var one = Calculate(step, reference: reference);
        var samples = new Dictionary<string, IReadOnlyList<SpectralPreviewPoint>>
        {
            ["sample-b"] = [new(200, 1), new(220, 3)], ["sample-a"] = Cases.Sample,
        };
        var byId = samples.ToDictionary(pair => pair.Key, pair => Calculate(step, pair.Value, reference));
        Assert.Equal(new[] { 0d, 0d }, byId["sample-b"].Output!.Select(p => p.Y!.Value));
        Assert.Equal(2d, byId["sample-b"].ReferenceUses!.Single().DifferenceFactor);
        Assert.Equal(one.Output, byId["sample-a"].Output);
        Assert.Equal(one.ReferenceUses, byId["sample-a"].ReferenceUses);
    }

    public static TheoryData<string> SharedRefusalNames => new(Cases.NegativeVectors.Select(vector => vector.Name));

    [Theory]
    [MemberData(nameof(SharedRefusalNames))]
    public void SharedReferenceRefusalsDoNotProduceOutputOrEvidence(string name)
    {
        var vector = Cases.NegativeVectors.Single(candidate => candidate.Name == name);
        var originalSample = Cases.Sample.ToArray();
        var originalReference = vector.Reference?.Points.ToArray();
        var step = new SpectralPreviewStep(vector.StepId, vector.Type, true, [], vector.Parameters);
        var reference = vector.Reference is { } source ? new SpectralPreviewReference(source.XUnit, source.YUnit ?? "A", source.Points) : null;

        AssertFailure(Calculate(step, reference: reference), vector.Code, step);
        Assert.Equal(originalSample, Cases.Sample);
        if (reference is not null) Assert.Equal(originalReference, reference.Points);
    }

    [Fact]
    public void NoDerivedResultForMissingSignalUnitsInvalidCoordinatesOrChangedSignalBasis()
    {
        var step = Step("Arithmetic", new() { ["operand"] = "Reference", ["operator"] = "-" });
        AssertFailure(Calculate(step, reference: new("nm", "A", [new(200, 1), new(220, 2), new(220, 3)])), "PreviewReferenceCoordinates", step);
        AssertFailure(Calculate(step, reference: new("nm", "A", [new(200, 1), new(220, null)])), "PreviewReferenceCoordinates", step);
        var derivative = Step("Derivative", new() { ["order"] = "1", ["width"] = "5" });
        AssertFailure(SpectralFilterPreview.Calculate(Cases.Sample, [derivative, step], xUnit: "nm", yUnit: "A",
            references: new Dictionary<Guid, SpectralPreviewReferenceInput> { [step.Id] = new(new("nm", "A", Cases.Reference)) }),
            "PreviewReferenceUnitMismatch", step);
    }

    [Fact]
    public void AutoFactorClampsAndReferenceEndpointsDoNotExtrapolate()
    {
        var step = Step("Difference", new() { ["autoFactor"] = "true" });
        var constant = new SpectralPreviewReference("nm", "A", [new(200, 0.5), new(220, 0.5)]);
        var near = Calculate(step, [new(199.9999995, 4), new(220.0000005, 4)], constant);
        Assert.Equal(5d, near.ReferenceUses!.Single().DifferenceFactor);
        Assert.Equal(new[] { 1.5, 1.5 }, near.Output!.Select(p => p.Y!.Value));
        AssertFailure(Calculate(step, [new(199.999998, 4), new(220, 4)], constant), "PreviewReferenceRange", step);
        var negative = Calculate(step, [new(200, -4), new(220, -4)], constant);
        Assert.Equal(0.1d, negative.ReferenceUses!.Single().DifferenceFactor);
        var zero = Calculate(step, reference: new("nm", "A", [new(200, 0), new(220, 0)]));
        Assert.Equal(1d, zero.ReferenceUses!.Single().DifferenceFactor);
        Assert.Equal(Cases.Sample, zero.Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReferenceArithmeticRetainsFiveDigitRoundingAndRangeDiagnosticsInBothDirections(bool reverse)
    {
        var step = Step("Arithmetic", new() { ["operand"] = "Reference", ["operator"] = "+" });
        SpectralPreviewPoint[] points = [new(250, .123456789), new(270, .987654321)];
        if (reverse) Array.Reverse(points);
        var reference = new SpectralPreviewReference("nm", "A", points);
        var near = Calculate(step, [new(249.9999995, 0), new(260, 0), new(270.0000005, 0)], reference);
        Assert.Null(near.Issue);
        Assert.Equal(new[] { .12346, .55556, .98765 }, near.Output!.Select(point => point.Y!.Value));
        AssertFailure(Calculate(step, [new(249.999998, 0), new(270, 0)], reference), "PreviewReferenceRange", step);
        AssertFailure(Calculate(step, [new(250, 0), new(270.000002, 0)], reference), "PreviewReferenceRange", step);

        // Frozen #40 arithmetic admitted the represented +/- tolerance bounds; do not change it with Yval.
        points = [new(1100, 0), new(1200, 10000)];
        if (reverse) Array.Reverse(points);
        var roundedBoundary = Calculate(step, [new(1099.999999, 0), new(1200.000001, 0)], reference with { Points = points });
        Assert.Null(roundedBoundary.Issue);
        Assert.Equal(new[] { -.0001, 10000.0001 }, roundedBoundary.Output!.Select(point => point.Y!.Value));
    }

    [Fact]
    public void ReferenceChainUsesTheRunningSignalAndDiscardsEvidenceOnFailure()
    {
        var chain = Cases.OrderedChain;
        var first = chain.Steps[0];
        var scale = chain.Steps[1];
        var last = chain.Steps[2];
        var references = new Dictionary<Guid, SpectralPreviewReferenceInput>
        {
            [first.Id] = new(new("nm", "A", Cases.Reference)),
            [last.Id] = new(new("nm", "A", chain.SecondReference)),
        };
        SpectralPreviewResult Preview(IReadOnlyList<SpectralPreviewStep> sequence, Guid? through = null) =>
            SpectralFilterPreview.Calculate(Cases.Sample, sequence, through, xUnit: "nm", yUnit: "A", references: references);

        var prefix = Preview(chain.Steps, scale.Id);
        AssertOutput(prefix, chain.PrefixExpected);
        Assert.Equal(new SpectralPreviewReferenceUse(first.Id, 2), Assert.Single(prefix.ReferenceUses!));

        var final = Preview(chain.Steps);
        AssertOutput(final, chain.FinalExpected);
        Assert.Equal(new SpectralPreviewReferenceUse[] { new(first.Id, 2), new(last.Id, null) }, final.ReferenceUses);

        var reordered = Preview([last, scale, first]);
        AssertOutput(reordered, chain.ReorderedExpected);
        Assert.Equal(new SpectralPreviewReferenceUse[] { new(last.Id, null), new(first.Id, 2) }, reordered.ReferenceUses);

        references[last.Id] = new(new("nm", "%T", chain.SecondReference));
        AssertOutput(Preview(chain.Steps, scale.Id), chain.PrefixExpected);
        AssertFailure(Preview(chain.Steps), "PreviewReferenceUnitMismatch", last);

        static void AssertOutput(SpectralPreviewResult result, IReadOnlyList<double> expected)
        {
            Assert.Null(result.Issue);
            Assert.True(result.RawOverlayCompatible);
            Assert.Equal(expected, result.Output!.Select(point => point.Y!.Value));
            Assert.Equal(Cases.Sample.Select(point => point.X), result.Output!.Select(point => point.X));
        }
    }

    private static SpectralPreviewStep Step(string type, Dictionary<string, string> parameters) =>
        new(Guid.NewGuid(), type, true, [], parameters);

    private static SpectralPreviewResult Calculate(SpectralPreviewStep step,
        IReadOnlyList<SpectralPreviewPoint>? sample = null, SpectralPreviewReference? reference = null) =>
        SpectralFilterPreview.Calculate(sample ?? Cases.Sample, [step], xUnit: "nm", yUnit: "A", references: reference is null
            ? null : new Dictionary<Guid, SpectralPreviewReferenceInput> { [step.Id] = new(reference) });

    private static void AssertFailure(SpectralPreviewResult result, string code, SpectralPreviewStep step)
    {
        Assert.Equal(code, result.Issue?.Code);
        Assert.Equal(step.Id, result.Issue?.StepId);
        Assert.Null(result.Output);
        Assert.Null(result.ReferenceUses);
    }

    private sealed record Fixture(IReadOnlyList<SpectralPreviewPoint> Sample, IReadOnlyList<SpectralPreviewPoint> Reference,
        IReadOnlyList<Vector> Vectors, IReadOnlyList<NegativeVector> NegativeVectors, OrderedChain OrderedChain);
    private sealed record OrderedChain(IReadOnlyList<SpectralPreviewPoint> SecondReference,
        IReadOnlyList<SpectralPreviewStep> Steps, IReadOnlyList<double> PrefixExpected, IReadOnlyList<double> FinalExpected,
        IReadOnlyList<double> ReorderedExpected);
    private sealed record NegativeVector(string Name, Guid StepId, string Type, Dictionary<string, string> Parameters,
        ReferenceInput? Reference, string Code);
    private sealed record ReferenceInput(string XUnit, IReadOnlyList<SpectralPreviewPoint> Points, string? YUnit = null);
    private sealed record Vector(string Type, Dictionary<string, string> Parameters, double? Factor, IReadOnlyList<double> Expected);
}
