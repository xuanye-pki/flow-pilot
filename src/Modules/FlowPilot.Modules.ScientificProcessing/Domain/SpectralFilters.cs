using System.Globalization;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Modules.ScientificProcessing.Domain;

// Preview behavior sourced from Spectrum UV 95cca4f, utils/spectrumEngine.ts and processingChain.ts.
// A preview preserves the raw data and never fills missing input with synthesized measurements.
internal static partial class SpectralFilters
{
    private static readonly int[] FilterWidths = [5, 9, 13, 19, 25, 37, 49];
    private const int MaxSteps = 64;

    public static SpectralPreviewResult Preview(IReadOnlyList<SpectralPreviewPoint> input,
        IReadOnlyList<SpectralPreviewStep> steps, Guid? through, CancellationToken ct,
        string? xUnit, string? yUnit, IReadOnlyDictionary<Guid, SpectralPreviewReferenceInput>? references, string? verifiedDatasetName,
        bool allowPeakThresholdPair = false)
    {
        if (input.Count is 0 or > ISpectralFilterPreview.MaxInputPoints ||
            input.Any(point => point.Y is not { } y || !double.IsFinite(y) || !double.IsFinite(point.X)))
            return Failure("PreviewSpectrumInputInvalid", "Preview requires 1–20,000 complete, finite spectrum points.");
        if (steps.Count > MaxSteps)
            return Failure("PreviewStepLimit", $"Preview accepts at most {MaxSteps} steps.");
        if (through is not null && !steps.Any(step => step.Id == through))
            return Failure("PreviewStepNotFound", "The selected step is not in this processing chain.", through);

        // Do not expose the opt-in through the existing unversioned preview, including skipped steps.
        if (!allowPeakThresholdPair && steps.FirstOrDefault(HasPeakThresholdPair) is { } gatedStep)
            return Failure("PreviewInvalidParameter", "Separate peak thresholds are not available in this preview.", gatedStep.Id);

        IReadOnlyList<SpectralPreviewPoint> current = input;
        SpectralTransformTrace? trace = null;
        SpectralPreviewPeakTable? peak = null;
        var priorUntypedOperation = false;
        var derivedSignal = false;
        var yValues = input.Select(point => point.Y!.Value).ToArray();
        var xMin = input.Min(point => point.X);
        var xMax = input.Max(point => point.X);
        var canOverlay = true;
        var referenceUses = new List<SpectralPreviewReferenceUse>();
        var previous = new Dictionary<Guid, bool>();
        foreach (var step in steps)
        {
            ct.ThrowIfCancellationRequested();
            if (step.Id == Guid.Empty || previous.ContainsKey(step.Id) || step.DependsOn.Count > MaxSteps ||
                step.DependsOn.Distinct().Count() != step.DependsOn.Count ||
                step.DependsOn.Any(id => !previous.TryGetValue(id, out var enabled) || step.Enabled && !enabled))
                return Failure("PreviewInvalidDependency", "A dependency must point to an earlier available step.", step.Id);

            previous.Add(step.Id, step.Enabled);
            (double A, double PercentT)? peakThresholds = null;
            if (HasPeakThresholdPair(step))
            {
                if (step.Type != "PeakTable")
                    return Failure("PreviewInvalidParameter", "Separate peak thresholds belong to a peak table.", step.Id);
                if (step.Parameters.TryGetValue("threshold", out var dormant) &&
                    (dormant is null || dormant.Length > 100 || dormant.Any(char.IsControl)))
                    return Failure("PreviewInvalidPeakTableParameter", "The dormant legacy threshold contains unsupported text.", step.Id);
                if (!TryReadExactPeakThreshold(step.Parameters.GetValueOrDefault("thresholdA"), 10, out var a))
                    return Failure("PreviewInvalidPeakTableParameter", "thresholdA must be from 0.00001 to 10 A.", step.Id);
                if (!TryReadExactPeakThreshold(step.Parameters.GetValueOrDefault("thresholdT"), 100, out var percentT))
                    return Failure("PreviewInvalidPeakTableParameter", "thresholdT must be from 0.00001 to 100 %T.", step.Id);
                peakThresholds = (a, percentT);
            }
            if (step.Enabled)
            {
                var parameters = step.Parameters;
                var maxParameters = peakThresholds is not null ? 15 : ISpectralFilterPreview.MaxParameters(step.Type);
                if (parameters.Count > maxParameters)
                    return Failure("PreviewInvalidParameter", "Too many spectral filter parameters.", step.Id);
                try
                {
                    if (peak is not null && step.Type != "PeakTable") peak = peak with { CanHighlight = false };
                    if (ISpectralFilterPreview.IsTransformStep(step.Type))
                    {
                        if (priorUntypedOperation)
                            return Failure("PreviewTransformOrderUnsupported",
                                "Coordinate or peak preview cannot follow derivative, normalize, or arithmetic/reference steps without an agreed output quantity.", step.Id);
                        var points = current.Select((point, i) => new SpectralPreviewPoint(point.X, yValues[i])).ToArray();
                        if (trace is null)
                        {
                            var admitted = SpectralTransforms.ReadSpectrum(verifiedDatasetName, xUnit, yUnit, points);
                            if (admitted.Issue is { } inputIssue) return Failure(inputIssue.Code, inputIssue.Message, step.Id);
                            trace = admitted.Output!;
                        }
                        trace = trace with { Points = points, DerivedSignal = derivedSignal || trace.DerivedSignal };
                        if (step.Type == "PeakTable")
                        {
                            if (peak is not null) return Failure("PreviewDuplicatePeakTable", "Only one peak table is allowed.", step.Id);
                            var result = PreviewPeakTable(trace, step, peakThresholds);
                            if (result.Issue is { } peakIssue) return Failure(peakIssue.Code, peakIssue.Message, step.Id);
                            peak = result.Output;
                        }
                        else
                        {
                            var result = Transform(trace, step);
                            if (result.Issue is { } transformIssue) return Failure(transformIssue.Code, transformIssue.Message, step.Id);
                            trace = result.Output!;
                            current = trace.Points;
                            yValues = current.Select(point => point.Y!.Value).ToArray();
                            xMin = current.Min(point => point.X);
                            xMax = current.Max(point => point.X);
                            var info = TransformInfo(trace);
                            canOverlay = info.XUnit == xUnit && info.YUnit == yUnit;
                        }
                        if (step.Id == through) break;
                        continue;
                    }
                    if (step.Type is "Derivative" or "Normalize" or "Arithmetic" or "Difference")
                    {
                        if (trace is not null)
                            return Failure("PreviewTransformOrderUnsupported",
                                "Derivative, normalize, or arithmetic/reference after a coordinate or peak preview is not supported.", step.Id);
                        priorUntypedOperation = true;
                    }
                    switch (step.Type)
                    {
                        case "Smooth":
                            CheckKeys(parameters, "smoothType", "width", "overRange", "start", "end");
                            yValues = Smooth(current, yValues, parameters, xMin, xMax);
                            derivedSignal = true;
                            break;
                        case "Derivative":
                            CheckKeys(parameters, "width", "order");
                            yValues = Derivative(input, yValues, parameters);
                            canOverlay = false;
                            break;
                        case "Normalize":
                            CheckKeys(parameters, "value", "flag", "start", "end", "abscissaPoint", "zeroPoint", "manualVal");
                            yValues = Normalize(input, yValues, parameters, xMin, xMax);
                            break;
                        case "Arithmetic" or "Difference":
                            if (step.Type == "Arithmetic" && IsUnaryArithmeticOperator(parameters))
                            {
                                CheckKeys(parameters, "operator", "operand", "value", "referenceAcquisitionId", "referenceArtifactId",
                                    "referenceFormatId", "referenceSha256");
                                yValues = ArithmeticUnary(yValues, parameters);
                                canOverlay = false;
                                break;
                            }
                            if (step.Type == "Arithmetic" && Choice(parameters, "operand", "Constant", "Reference") == "Constant")
                            {
                                CheckKeys(parameters, "operator", "operand", "value", "referenceAcquisitionId", "referenceArtifactId",
                                    "referenceFormatId", "referenceSha256");
                                yValues = ArithmeticConstant(yValues, parameters);
                                break;
                            }
                            CheckKeys(parameters, step.Type == "Arithmetic"
                                ? ["operator", "operand", "value", "referenceAcquisitionId", "referenceArtifactId", "referenceFormatId", "referenceSha256"]
                                : ["autoFactor", "factor", "referenceAcquisitionId", "referenceArtifactId", "referenceFormatId", "referenceSha256"]);
                            if (!canOverlay)
                                return Failure("PreviewReferenceUnitMismatch", "A reference cannot be combined with a derived ordinate.", step.Id);
                            var reference = references?.GetValueOrDefault(step.Id);
                            if (reference?.Issue is { } issue)
                                return Failure(issue.Code, issue.Message, step.Id);
                            if (reference?.Spectrum is not { } operand)
                                return Failure("PreviewReferenceRequired", "Choose a sealed reference spectrum for this step.", step.Id);
                            var (transformed, factor) = ArithmeticReference(input, yValues, operand, xUnit, yUnit, step);
                            yValues = transformed;
                            referenceUses.Add(new(step.Id, factor));
                            break;
                        default:
                            return Failure("PreviewUnsupportedOperator", $"{step.Type} is not supported in this preview.", step.Id);
                    }
                }
                catch (PreviewParameterException error)
                {
                    return Failure(error.Code, error.Message, step.Id);
                }
                if (yValues.Any(value => !double.IsFinite(value)))
                    return Failure("PreviewNonFiniteOutput", "The operator produced a nonfinite value from the input.", step.Id);
            }
            if (step.Id == through) break;
        }
        return new(current.Select((point, index) => new SpectralPreviewPoint(point.X, yValues[index])).ToArray(), canOverlay,
            ReferenceUses: referenceUses.Count == 0 ? null : referenceUses,
            TransformOutput: trace is null ? null : TransformInfo(trace with { DerivedSignal = derivedSignal || trace.DerivedSignal }),
            PeakTable: peak);
    }

    private static double[] Smooth(IReadOnlyList<SpectralPreviewPoint> input, double[] yValues,
        IReadOnlyDictionary<string, string> parameters, double xMin, double xMax)
    {
        var width = Width(parameters);
        var algorithm = Choice(parameters, "smoothType", "SavitzkyGolay", "Triangular", "BlockAverage");
        var ranged = Choice(parameters, "overRange", "false", "true") == "true";
        var from = ranged ? Position(parameters, "start", xMin, xMin, xMax) : xMin;
        var to = ranged ? Position(parameters, "end", xMax, xMin, xMax) : xMax;
        if (ranged && from == to) throw Invalid("Smooth start and end cannot be equal.");
        var half = width / 2;
        var weights = algorithm == "SavitzkyGolay" ? SavitzkyGolay(width, 2, 0) :
            Enumerable.Range(0, width).Select(i => algorithm == "Triangular" ? (double)(half + 1 - Math.Abs(i - half)) : 1).ToArray();
        if (algorithm != "SavitzkyGolay")
        {
            var total = weights.Sum();
            for (var i = 0; i < weights.Length; i++) weights[i] /= total;
        }
        var lo = Math.Min(from, to);
        var hi = Math.Max(from, to);
        return yValues.Select((value, i) => ranged && (input[i].X < lo || input[i].X > hi) ? value :
            PreviewRound(Weighted(yValues, weights, i), 5)).ToArray();
    }

    private static double[] Derivative(IReadOnlyList<SpectralPreviewPoint> input, double[] yValues,
        IReadOnlyDictionary<string, string> parameters)
    {
        if (input.Count < 2)
            throw new PreviewParameterException("PreviewDerivativeInputTooShort", "Derivative requires at least two spectrum points.");
        var width = Width(parameters);
        var requestedOrder = Number(parameters, "order", 1);
        if (requestedOrder is < 1 or > 4 || requestedOrder != Math.Truncate(requestedOrder))
            throw Invalid("Derivative order must be 1, 2, 3 or 4.");
        var order = (int)requestedOrder;
        var signedDx = input[1].X - input[0].X;
        if (signedDx == 0 || !double.IsFinite(signedDx))
            throw new PreviewParameterException("PreviewDerivativeAxis", "Derivative requires a strictly ascending or descending input axis.");
        for (var i = 2; i < input.Count; i++)
        {
            var delta = input[i].X - input[i - 1].X;
            if (!double.IsFinite(delta) || delta == 0 || Math.Sign(delta) != Math.Sign(signedDx))
                throw new PreviewParameterException("PreviewDerivativeAxis", "Derivative requires a strictly ascending or descending input axis.");
        }
        var weights = SavitzkyGolay(width, Math.Max(order + 1, 3), order);
        // The pinned non-formal derivative uses the first |dx|, including on uneven measured grids.
        var scale = Math.Pow(Math.Max(1e-4, Math.Abs(signedDx)), order);
        return yValues.Select((_, i) => PreviewRound(Weighted(yValues, weights, i) / scale, 6)).ToArray();
    }

    private static double[] Normalize(IReadOnlyList<SpectralPreviewPoint> input, double[] yValues,
        IReadOnlyDictionary<string, string> parameters, double xMin, double xMax)
    {
        var target = Number(parameters, "value", 1);
        if (target is < 0.001 or > 100) throw Invalid("Normalize target must be 0.001–100.");
        var basis = Choice(parameters, "flag", "MaximumOrdinate", "AbscissaPoint");
        var zero = Choice(parameters, "zeroPoint", "Off", "Autozero", "Manualzero");
        var offset = zero switch
        {
            "Autozero" => yValues.Min(),
            "Manualzero" => yValues[Nearest(input, Position(parameters, "manualVal", xMin, xMin, xMax))],
            _ => 0,
        };
        var shifted = yValues.Select(y => y - offset).ToArray();
        double reference;
        if (basis == "AbscissaPoint")
        {
            reference = shifted[Nearest(input, Position(parameters, "abscissaPoint", xMin / 2 + xMax / 2, xMin, xMax))];
        }
        else
        {
            var a = Position(parameters, "start", xMin, xMin, xMax);
            var b = Position(parameters, "end", xMax, xMin, xMax);
            var lo = Math.Min(a, b);
            var hi = Math.Max(a, b);
            reference = shifted.Where((_, i) => input[i].X >= lo && input[i].X <= hi).DefaultIfEmpty(shifted.Max()).Max();
        }
        var factor = Math.Abs(reference) > 1e-9 ? target / reference : 1;
        return shifted.Select(y => PreviewRound(y * factor, 5)).ToArray();
    }

    private static int Nearest(IReadOnlyList<SpectralPreviewPoint> input, double position)
    {
        var best = 0;
        for (var i = 1; i < input.Count; i++)
            if (Math.Abs(input[i].X - position) < Math.Abs(input[best].X - position))
                best = i;
        return best;
    }

    private static int Width(IReadOnlyDictionary<string, string> parameters)
    {
        var n = Number(parameters, "width", 9);
        if (!FilterWidths.Any(width => width == n)) throw Invalid("Filter width must be 5, 9, 13, 19, 25, 37 or 49 points.");
        return (int)n;
    }

    private static void CheckKeys(IReadOnlyDictionary<string, string> parameters, params string[] supported)
    {
        if (parameters.Keys.Any(key => !supported.Contains(key)))
            throw Invalid("A parameter is not supported by this spectral filter.");
    }

    private static string Choice(IReadOnlyDictionary<string, string> parameters, string key, params string[] values)
    {
        if (!parameters.TryGetValue(key, out var value)) return values[0];
        if (!values.Contains(value)) throw Invalid($"Invalid {key} setting.");
        return value;
    }

    private static double Position(IReadOnlyDictionary<string, string> parameters, string key, double fallback, double lo, double hi)
    {
        var position = Number(parameters, key, fallback);
        if (position < lo - 1e-6 || position > hi + 1e-6)
            throw Invalid($"{key} must stay within the input axis range.");
        return position;
    }

    private static double Number(IReadOnlyDictionary<string, string> parameters, string key, double fallback)
    {
        if (!parameters.TryGetValue(key, out var value)) return fallback;
        if (!double.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n)) throw Invalid($"{key} must be finite.");
        return n;
    }

    private static double Weighted(double[] y, double[] weights, int i)
    {
        var half = weights.Length / 2;
        var sum = 0d;
        for (var j = 0; j < weights.Length; j++)
            sum += y[Math.Clamp(i + j - half, 0, y.Length - 1)] * weights[j];
        return sum;
    }

    private static double[] SavitzkyGolay(int width, int polynomialOrder, int derivativeOrder)
    {
        int size = Math.Min(width - 1, polynomialOrder) + 1;
        var ata = new double[size, size];
        var inverse = new double[size, size];
        var half = width / 2;
        for (var k = -half; k <= half; k++)
        for (var r = 0; r < size; r++)
        for (var c = 0; c < size; c++)
            ata[r, c] += Math.Pow(k, r + c);
        for (var c = 0; c < size; c++) inverse[c, c] = 1;
        // Small square normal matrix (at most 6 × 6), with partial pivoting as in the reference.
        for (var c = 0; c < size; c++)
        {
            var pivot = c;
            for (var r = c + 1; r < size; r++)
                if (Math.Abs(ata[r, c]) > Math.Abs(ata[pivot, c])) pivot = r;
            for (var j = 0; j < size; j++)
            {
                (ata[c, j], ata[pivot, j]) = (ata[pivot, j], ata[c, j]);
                (inverse[c, j], inverse[pivot, j]) = (inverse[pivot, j], inverse[c, j]);
            }
            var diagonal = ata[c, c];
            for (var j = 0; j < size; j++)
            {
                ata[c, j] /= diagonal;
                inverse[c, j] /= diagonal;
            }
            for (var r = 0; r < size; r++)
            {
                if (r == c) continue;
                var factor = ata[r, c];
                for (var j = 0; j < size; j++)
                {
                    ata[r, j] -= factor * ata[c, j];
                    inverse[r, j] -= factor * inverse[c, j];
                }
            }
        }
        var factorial = 1;
        for (var f = 2; f <= derivativeOrder; f++) factorial *= f;
        var weights = new double[width];
        for (var k = -half; k <= half; k++)
        {
            var sum = 0d;
            for (var j = 0; j < size; j++) sum += inverse[derivativeOrder, j] * Math.Pow(k, j);
            weights[k + half] = sum * factorial;
        }
        return weights;
    }

    private static double PreviewRound(double value, int digits) => Math.Round(value, digits, MidpointRounding.AwayFromZero);

    private static SpectralPreviewResult Failure(string code, string message, Guid? id = null) =>
        new(null, false, new(code, message, id));

    private static PreviewParameterException Invalid(string message) => new("PreviewInvalidParameter", message);

    private sealed class PreviewParameterException(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }
}
