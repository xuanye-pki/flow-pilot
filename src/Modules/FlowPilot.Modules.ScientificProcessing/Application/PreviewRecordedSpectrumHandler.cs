using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Modules.ScientificProcessing.Application;

internal sealed class PreviewRecordedSpectrumHandler(ISpectralFilterPreview spectralFilterPreview)
    : IRecordedSpectrumPreview
{
    private const int MaxSteps = 64;
    private const int MaxStepTypeLength = 32;
    private const int MaxDependsOn = 64;
    private const int MaxParameterKeyLength = 32;
    private const int MaxParameterValueLength = 100;
    private const int MaxPeakTableParametersWithPair = 15;
    private const int MaxDistinctReferences = 8;
    private const string PeakThresholdAbsorbanceKey = "thresholdA";
    private const string PeakThresholdTransmittanceKey = "thresholdT";

    public async Task<RecordedSpectrumPreviewResult> PreviewAsync(
        RecordedSpectrumPreviewRequest request,
        IRecordedSpectrumPreviewSource source,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(source);

        var hasPeakThresholdPair = HasPeakThresholdPair(request.Steps);
        if (hasPeakThresholdPair && !request.AcceptsPeakThresholdPair)
        {
            return new(RecordedSpectrumPreviewStatus.PeakThresholdPairUnsupported, NoStore: true);
        }

        if (!IsValidRequest(request, hasPeakThresholdPair))
        {
            return new(RecordedSpectrumPreviewStatus.InvalidRequest);
        }

        var recorded = await source.GetAcquisitionAsync(request.AcquisitionId, ct).ConfigureAwait(false);
        if (recorded is null)
        {
            return new(RecordedSpectrumPreviewStatus.SpectrumNotFound);
        }

        if (!IsEligiblePrimaryAcquisition(recorded, out var artifactId))
        {
            return new(RecordedSpectrumPreviewStatus.SpectrumIncomplete);
        }

        var steps = request.Steps;
        var usesTransforms = UsesTransforms(steps, request.ThroughStepId);

        IReadOnlyList<SpectralPreviewPoint> raw;
        string xUnit;
        string yUnit;
        if (usesTransforms)
        {
            var pin = await source.FindPrimaryPinAsync(request.AcquisitionId, artifactId, ct).ConfigureAwait(false);
            if (pin is null)
            {
                return new(RecordedSpectrumPreviewStatus.TransformSourceUnavailable);
            }

            var verified = await source.ReadVerifiedArtifactAsync(pin, recorded, requireOwnedPrimary: true, ct)
                .ConfigureAwait(false);
            if (verified.Spectrum is not { } strict)
            {
                return new(RecordedSpectrumPreviewStatus.TransformSourceUnavailable);
            }

            // Never hand non-finite values from verified binary artifacts to JSON, even on a refused transform.
            if (strict.Points.Any(point => !double.IsFinite(point.X) ||
                point.Y is not { } value || !double.IsFinite(value)))
            {
                return new(RecordedSpectrumPreviewStatus.SpectrumIncomplete);
            }

            (raw, xUnit, yUnit) = (strict.Points, strict.XUnit, strict.YUnit);
        }
        else
        {
            var spectrum = await source.ReadLegacySpectrumAsync(request.AcquisitionId, ct).ConfigureAwait(false);
            if (spectrum is null || spectrum.IsPartial || spectrum.ArtifactId != artifactId ||
                spectrum.PointCount != recorded.ReceivedPointCount || spectrum.PointCount != spectrum.Points.Count ||
                spectrum.Points.Any(point => !double.IsFinite(point.X)))
            {
                return new(RecordedSpectrumPreviewStatus.SpectrumIncomplete);
            }

            raw = spectrum.Points.Select(point => new SpectralPreviewPoint(
                point.X,
                point.Y is { } value && double.IsFinite(value) ? value : null)).ToArray();
            (xUnit, yUnit) = (spectrum.XUnit, spectrum.YUnit);
        }

        var (references, pins) = await LoadReferencesAsync(steps, request.ThroughStepId, source, ct).ConfigureAwait(false);
        var verifiedDatasetName = usesTransforms ? source.PrimaryDatasetName : null;
        var result = hasPeakThresholdPair
            ? spectralFilterPreview.CalculateWithPeakThresholdPair(
                raw, steps, request.ThroughStepId, ct, xUnit, yUnit, references, verifiedDatasetName)
            : spectralFilterPreview.Calculate(
                raw, steps, request.ThroughStepId, ct, xUnit, yUnit, references, verifiedDatasetName);

        var used = result.ReferenceUses?.Select(use =>
        {
            var pin = pins[use.StepId];
            return new RecordedSpectrumReferenceEvidence(
                use.StepId, pin.AcquisitionId, pin.ArtifactId, pin.FormatId, pin.ContentSha256, use.DifferenceFactor);
        }).ToArray();

        return new(
            RecordedSpectrumPreviewStatus.Ok,
            new RecordedSpectrumPreviewPayload(
                request.AcquisitionId,
                artifactId,
                xUnit,
                yUnit,
                raw,
                result.Output,
                result.RawOverlayCompatible,
                result.Issue,
                used,
                result.TransformOutput,
                result.PeakTable),
            UsedPeakThresholdPair: hasPeakThresholdPair,
            NoStore: hasPeakThresholdPair);
    }

    private static bool HasPeakThresholdPair(IReadOnlyList<SpectralPreviewStep>? steps) =>
        steps?.Any(step => step?.Parameters is { } parameters &&
            (parameters.ContainsKey(PeakThresholdAbsorbanceKey) ||
             parameters.ContainsKey(PeakThresholdTransmittanceKey))) == true;

    private static bool IsValidRequest(RecordedSpectrumPreviewRequest request, bool hasPeakThresholdPair) =>
        request.AcquisitionId != Guid.Empty &&
        request.Steps is { Count: > 0 and <= MaxSteps } &&
        request.Steps.All(step =>
            step?.Type is { Length: > 0 and <= MaxStepTypeLength } &&
            step.DependsOn is { Count: <= MaxDependsOn } &&
            step.Parameters is not null &&
            step.Parameters.Count <= (hasPeakThresholdPair && step.Type == "PeakTable"
                ? MaxPeakTableParametersWithPair
                : ISpectralFilterPreview.MaxParameters(step.Type)) &&
            step.Parameters.All(pair =>
                pair.Key.Length <= MaxParameterKeyLength &&
                pair.Value is { Length: <= MaxParameterValueLength }));

    private static bool IsEligiblePrimaryAcquisition(RecordedSpectrumAcquisition recorded, out Guid artifactId)
    {
        if (recorded.IsCompleted &&
            recorded.IsFullCoverage &&
            recorded.ArtifactId is { } artifact &&
            recorded.ReceivedPointCount is > 0 and <= ISpectralFilterPreview.MaxInputPoints)
        {
            artifactId = artifact;
            return true;
        }

        artifactId = Guid.Empty;
        return false;
    }

    private static bool UsesTransforms(IReadOnlyList<SpectralPreviewStep> steps, Guid? throughStepId)
    {
        if (throughStepId is not null && steps.All(step => step.Id != throughStepId))
        {
            return false;
        }

        foreach (var step in steps)
        {
            if (step.Enabled && ISpectralFilterPreview.IsTransformStep(step.Type))
            {
                return true;
            }

            if (step.Id == throughStepId)
            {
                break;
            }
        }

        return false;
    }

    private static async Task<(
        Dictionary<Guid, SpectralPreviewReferenceInput> References,
        Dictionary<Guid, RecordedSpectrumPin> Pins)> LoadReferencesAsync(
        IReadOnlyList<SpectralPreviewStep> steps,
        Guid? throughStepId,
        IRecordedSpectrumPreviewSource source,
        CancellationToken ct)
    {
        var references = new Dictionary<Guid, SpectralPreviewReferenceInput>();
        var pins = new Dictionary<Guid, RecordedSpectrumPin>();
        var cache = new Dictionary<RecordedSpectrumPin, SpectralPreviewReferenceInput>();

        if (throughStepId is not null && steps.All(step => step.Id != throughStepId))
        {
            return (references, pins);
        }

        foreach (var step in steps)
        {
            if (step.Enabled && RequiresReference(step.Type, step.Parameters))
            {
                var pin = ReadReferencePin(step.Parameters);
                if (pin is null)
                {
                    references[step.Id] = step.Parameters.Keys.Any(IsReferencePinField)
                        ? ReferenceIssue("PreviewReferencePinInvalid", "The reference pin is incomplete or invalid. Select it again.")
                        : ReferenceIssue("PreviewReferenceRequired", "Choose a sealed reference spectrum for this step.");
                }
                else
                {
                    pins[step.Id] = pin;
                    if (!cache.TryGetValue(pin, out var input))
                    {
                        input = cache.Count < MaxDistinctReferences
                            ? await ReadReferenceAsync(pin, source, ct).ConfigureAwait(false)
                            : ReferenceIssue("PreviewReferenceLimit", "A preview can use up to eight distinct reference artifacts.");
                        if (cache.Count < MaxDistinctReferences)
                        {
                            cache.Add(pin, input);
                        }
                    }

                    references[step.Id] = input;
                }
            }

            if (step.Id == throughStepId)
            {
                break;
            }
        }

        return (references, pins);
    }

    private static async Task<SpectralPreviewReferenceInput> ReadReferenceAsync(
        RecordedSpectrumPin pin,
        IRecordedSpectrumPreviewSource source,
        CancellationToken ct)
    {
        var recorded = await source.GetAcquisitionAsync(pin.AcquisitionId, ct).ConfigureAwait(false);
        if (recorded is null)
        {
            return ReferenceIssue("PreviewReferenceUnavailable", "The pinned reference acquisition is unavailable.");
        }

        if (recorded.ArtifactId != pin.ArtifactId)
        {
            return ReferenceIssue("PreviewReferenceChanged", "The pinned acquisition no longer identifies this artifact.");
        }

        if (!recorded.IsCompleted || !recorded.IsFullCoverage ||
            recorded.OperationId is null || recorded.ReceivedPointCount is < 2 or > ISpectralFilterPreview.MaxInputPoints)
        {
            return ReferenceIssue("PreviewReferenceIncomplete", "The reference must be a complete saved spectrum of 2–20,000 points.");
        }

        return await source.ReadVerifiedArtifactAsync(pin, recorded, requireOwnedPrimary: false, ct)
            .ConfigureAwait(false);
    }

    private static bool IsReferencePinField(string key) =>
        key is "referenceAcquisitionId" or "referenceArtifactId" or "referenceFormatId" or "referenceSha256";

    private static bool RequiresReference(string type, IReadOnlyDictionary<string, string> parameters) =>
        type == "Difference" ||
        type == "Arithmetic" &&
        parameters.GetValueOrDefault("operand") == "Reference" &&
        parameters.GetValueOrDefault("operator") is not ("log" or "ln" or "sqr" or "sqrt");

    private static RecordedSpectrumPin? ReadReferencePin(IReadOnlyDictionary<string, string> parameters)
    {
        var format = parameters.GetValueOrDefault("referenceFormatId");
        var hash = parameters.GetValueOrDefault("referenceSha256");
        return Guid.TryParseExact(parameters.GetValueOrDefault("referenceAcquisitionId"), "D", out var acquisition) &&
               acquisition != Guid.Empty &&
               Guid.TryParseExact(parameters.GetValueOrDefault("referenceArtifactId"), "D", out var artifact) &&
               artifact != Guid.Empty &&
               format is { Length: > 0 and <= 80 } &&
               format.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') &&
               hash is { Length: 64 } &&
               hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
            ? new(acquisition, artifact, format, hash)
            : null;
    }

    private static SpectralPreviewReferenceInput ReferenceIssue(string code, string message) =>
        new(null, new(code, message));
}
