using FlowPilot.Modules.ScientificProcessing.Application;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Tests.ScientificProcessing;

public sealed class PreviewRecordedSpectrumHandlerTests
{
    private static readonly PreviewRecordedSpectrumHandler Handler = new(new SpectralFilterPreviewService());

    [Fact]
    public async Task RejectsPeakThresholdPairWhenClientDoesNotOptIn()
    {
        var source = new FakePreviewSource();
        var request = new RecordedSpectrumPreviewRequest(
            Guid.NewGuid(),
            [
                new SpectralPreviewStep(
                    Guid.NewGuid(),
                    "PeakTable",
                    Enabled: true,
                    DependsOn: [],
                    new Dictionary<string, string> { ["thresholdA"] = "0.01" }),
            ],
            ThroughStepId: null,
            AcceptsPeakThresholdPair: false);

        var result = await Handler.PreviewAsync(request, source);

        Assert.Equal(RecordedSpectrumPreviewStatus.PeakThresholdPairUnsupported, result.Status);
        Assert.True(result.NoStore);
        Assert.Equal(0, source.GetAcquisitionCalls);
    }

    [Theory]
    [MemberData(nameof(InvalidChainRequests))]
    public async Task RejectsInvalidProcessingChainBeforeReadingAcquisition(RecordedSpectrumPreviewRequest request)
    {
        var source = new FakePreviewSource();

        var result = await Handler.PreviewAsync(request, source);

        Assert.Equal(RecordedSpectrumPreviewStatus.InvalidRequest, result.Status);
        Assert.Equal(0, source.GetAcquisitionCalls);
    }

    public static TheoryData<RecordedSpectrumPreviewRequest> InvalidChainRequests()
    {
        var id = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        var manySteps = Enumerable.Range(0, 65)
            .Select(_ => new SpectralPreviewStep(Guid.NewGuid(), "Smooth", true, [], new Dictionary<string, string>()))
            .ToArray();
        var tooManySmoothParams = Enumerable.Range(0, 9)
            .ToDictionary(i => $"p{i}", _ => "1");
        var tooManyPeakTableParamsWithoutPair = Enumerable.Range(0, 14)
            .ToDictionary(i => $"p{i}", _ => "1");
        var tooManyPeakTableParamsWithPair = Enumerable.Range(0, 15)
            .ToDictionary(i => $"p{i}", _ => "1");
        tooManyPeakTableParamsWithPair["thresholdA"] = "0.1";

        return new TheoryData<RecordedSpectrumPreviewRequest>
        {
            new(Guid.Empty, [new(stepId, "Smooth", true, [], new Dictionary<string, string>())], null, false),
            new(id, [], null, false),
            new(id, manySteps, null, false),
            new(id, [new(stepId, "", true, [], new Dictionary<string, string>())], null, false),
            new(id, [new(stepId, new string('A', 33), true, [], new Dictionary<string, string>())], null, false),
            new(id, [new(stepId, "Smooth", true, Enumerable.Range(0, 65).Select(_ => Guid.NewGuid()).ToArray(), new Dictionary<string, string>())], null, false),
            new(id, [new(stepId, "Smooth", true, [], tooManySmoothParams)], null, false),
            new(id, [new(stepId, "PeakTable", true, [], tooManyPeakTableParamsWithoutPair)], null, true),
            new(id, [new(stepId, "PeakTable", true, [], tooManyPeakTableParamsWithPair)], null, true),
            new(id, [new(stepId, "Smooth", true, [], new Dictionary<string, string> { [new string('k', 33)] = "1" })], null, false),
            new(id, [new(stepId, "Smooth", true, [], new Dictionary<string, string> { ["k"] = new string('v', 101) })], null, false),
        };
    }

    [Fact]
    public async Task ReturnsNotFoundWhenAcquisitionDoesNotExist()
    {
        var source = new FakePreviewSource();
        var request = new RecordedSpectrumPreviewRequest(
            Guid.NewGuid(),
            [new(Guid.NewGuid(), "Smooth", true, [], new Dictionary<string, string>())],
            null,
            false);

        var result = await Handler.PreviewAsync(request, source);

        Assert.Equal(RecordedSpectrumPreviewStatus.SpectrumNotFound, result.Status);
    }

    [Theory]
    [InlineData(false, true, true, 100)]
    [InlineData(true, false, true, 100)]
    [InlineData(true, true, false, 100)]
    [InlineData(true, true, true, 0)]
    [InlineData(true, true, true, ISpectralFilterPreview.MaxInputPoints + 1)]
    public async Task ReturnsIncompleteWhenAcquisitionIsNotEligible(
        bool isCompleted,
        bool isFullCoverage,
        bool hasArtifact,
        int pointCount)
    {
        var acquisitionId = Guid.NewGuid();
        var source = new FakePreviewSource
        {
            Acquisitions =
            {
                [acquisitionId] = new RecordedSpectrumAcquisition(
                    acquisitionId,
                    hasArtifact ? Guid.NewGuid() : null,
                    Guid.NewGuid(),
                    "inst-1",
                    "PassiveScan",
                    "A",
                    isCompleted,
                    isFullCoverage,
                    pointCount),
            },
        };

        var result = await Handler.PreviewAsync(
            new(acquisitionId, [new(Guid.NewGuid(), "Smooth", true, [], new Dictionary<string, string>())], null, false),
            source);

        Assert.Equal(RecordedSpectrumPreviewStatus.SpectrumIncomplete, result.Status);
    }

    [Fact]
    public async Task ReturnsTransformSourceUnavailableWhenOwnedPrimaryArtifactIsMissing()
    {
        var acquisitionId = Guid.NewGuid();
        var artifactId = Guid.NewGuid();
        var source = new FakePreviewSource
        {
            Acquisitions =
            {
                [acquisitionId] = new RecordedSpectrumAcquisition(
                    acquisitionId, artifactId, Guid.NewGuid(), "inst-1", "PassiveScan", "A", true, true, 3),
            },
        };

        var result = await Handler.PreviewAsync(
            new(acquisitionId, [new(Guid.NewGuid(), "ConvertY", true, [], new Dictionary<string, string> { ["targetUnit"] = "%T" })], null, false),
            source);

        Assert.Equal(RecordedSpectrumPreviewStatus.TransformSourceUnavailable, result.Status);
    }

    [Fact]
    public async Task ReturnsIncompleteWhenVerifiedTransformPrimaryContainsNonFinitePoint()
    {
        var acquisitionId = Guid.NewGuid();
        var artifactId = Guid.NewGuid();
        var acquisition = new RecordedSpectrumAcquisition(
            acquisitionId, artifactId, Guid.NewGuid(), "inst-1", "PassiveScan", "A", true, true, 2);
        var pin = new RecordedSpectrumPin(acquisitionId, artifactId, "sp.v1", new string('a', 64));
        var source = new FakePreviewSource
        {
            Acquisitions = { [acquisitionId] = acquisition },
            PrimaryPins = { [(acquisitionId, artifactId)] = pin },
            VerifiedArtifacts =
            {
                [(pin, true)] = new(new("nm", "A", [new(400, 0.2), new(401, double.NaN)])),
            },
        };

        var result = await Handler.PreviewAsync(
            new(acquisitionId, [new(Guid.NewGuid(), "ConvertY", true, [], new Dictionary<string, string> { ["targetUnit"] = "%T" })], null, false),
            source);

        Assert.Equal(RecordedSpectrumPreviewStatus.SpectrumIncomplete, result.Status);
    }

    [Fact]
    public async Task ReportsReferenceEligibilityAndLimitErrorsWithoutTouchingStorage()
    {
        var acquisitionId = Guid.NewGuid();
        var artifactId = Guid.NewGuid();
        var primary = new RecordedSpectrumAcquisition(
            acquisitionId, artifactId, Guid.NewGuid(), "inst-1", "PassiveScan", "A", true, true, 2);
        var refAcqId = Guid.NewGuid();
        var refArtifactId = Guid.NewGuid();
        var incompleteRef = new RecordedSpectrumAcquisition(
            refAcqId, refArtifactId, Guid.NewGuid(), "inst-1", "PassiveScan", "A", true, false, 2);
        var stepId = Guid.NewGuid();
        var source = new FakePreviewSource
        {
            Acquisitions =
            {
                [acquisitionId] = primary,
                [refAcqId] = incompleteRef,
            },
            LegacySpectra =
            {
                [acquisitionId] = new(artifactId, false, 2, "nm", "A", [new(400, 0.5), new(401, 0.6)]),
            },
        };

        var result = await Handler.PreviewAsync(
            new(
                acquisitionId,
                [
                    new(stepId, "Difference", true, [], new Dictionary<string, string>
                    {
                        ["referenceAcquisitionId"] = refAcqId.ToString("D"),
                        ["referenceArtifactId"] = refArtifactId.ToString("D"),
                        ["referenceFormatId"] = "sp.v1",
                        ["referenceSha256"] = new string('b', 64),
                    }),
                ],
                null,
                false),
            source);

        Assert.Equal(RecordedSpectrumPreviewStatus.Ok, result.Status);
        Assert.NotNull(result.Payload?.Issue);
        Assert.Equal("PreviewReferenceIncomplete", result.Payload!.Issue!.Code);
        Assert.Equal(stepId, result.Payload.Issue.StepId);
        Assert.Equal(0, source.ReadVerifiedCalls);
    }

    [Fact]
    public async Task CalculatesLegacyPreviewAndMasksNonFiniteOrdinate()
    {
        var acquisitionId = Guid.NewGuid();
        var artifactId = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        var source = new FakePreviewSource
        {
            Acquisitions =
            {
                [acquisitionId] = new RecordedSpectrumAcquisition(
                    acquisitionId, artifactId, Guid.NewGuid(), "inst-1", "PassiveScan", "A", true, true, 3),
            },
            LegacySpectra =
            {
                [acquisitionId] = new(
                    artifactId, false, 3, "nm", "A",
                    [new(400, 0.2), new(401, double.NaN), new(402, 0.4)]),
            },
        };

        var result = await Handler.PreviewAsync(
            new(acquisitionId, [new(stepId, "Smooth", false, [], new Dictionary<string, string>())], null, false),
            source);

        Assert.Equal(RecordedSpectrumPreviewStatus.Ok, result.Status);
        Assert.NotNull(result.Payload);
        Assert.Equal(artifactId, result.Payload!.ArtifactId);
        Assert.Equal("nm", result.Payload.XUnit);
        Assert.Equal("A", result.Payload.YUnit);
        Assert.Null(result.Payload.Raw[1].Y);
        Assert.False(result.NoStore);
        Assert.False(result.UsedPeakThresholdPair);
    }

    private sealed class FakePreviewSource : IRecordedSpectrumPreviewSource
    {
        public string PrimaryDatasetName => "Spectrum";
        public int GetAcquisitionCalls { get; private set; }
        public int ReadVerifiedCalls { get; private set; }
        public Dictionary<Guid, RecordedSpectrumAcquisition> Acquisitions { get; } = [];
        public Dictionary<(Guid, Guid), RecordedSpectrumPin> PrimaryPins { get; } = [];
        public Dictionary<Guid, RecordedLegacySpectrum> LegacySpectra { get; } = [];
        public Dictionary<(RecordedSpectrumPin, bool), SpectralPreviewReferenceInput> VerifiedArtifacts { get; } = [];

        public Task<RecordedSpectrumAcquisition?> GetAcquisitionAsync(Guid acquisitionId, CancellationToken ct)
        {
            GetAcquisitionCalls++;
            return Task.FromResult(Acquisitions.GetValueOrDefault(acquisitionId));
        }

        public Task<RecordedSpectrumPin?> FindPrimaryPinAsync(Guid acquisitionId, Guid artifactId, CancellationToken ct) =>
            Task.FromResult(PrimaryPins.GetValueOrDefault((acquisitionId, artifactId)));

        public Task<RecordedLegacySpectrum?> ReadLegacySpectrumAsync(Guid acquisitionId, CancellationToken ct) =>
            Task.FromResult(LegacySpectra.GetValueOrDefault(acquisitionId));

        public Task<SpectralPreviewReferenceInput> ReadVerifiedArtifactAsync(
            RecordedSpectrumPin pin,
            RecordedSpectrumAcquisition acquisition,
            bool requireOwnedPrimary,
            CancellationToken ct)
        {
            ReadVerifiedCalls++;
            return Task.FromResult(VerifiedArtifacts.TryGetValue((pin, requireOwnedPrimary), out var input)
                ? input
                : new SpectralPreviewReferenceInput(null, new("PreviewReferenceUnavailable", "Missing fake artifact.")));
        }
    }
}
