using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Modules.ScientificProcessing.Domain;

internal static partial class SpectralFilters
{
    // Frozen reference: Spectrum UV 95cca4f, spectrumEngine.ts (+/- and scaled difference)
    // and equationEngine.ts (reference interpolation). These are preview rules only.
    private const double ReferenceEndpointEpsilon = 0.000001;

    private static bool IsUnaryArithmeticOperator(IReadOnlyDictionary<string, string> parameters) =>
        parameters.GetValueOrDefault("operator") is "log" or "ln" or "sqr" or "sqrt";

    private static double[] ArithmeticUnary(double[] values, IReadOnlyDictionary<string, string> parameters)
    {
        var op = parameters.GetValueOrDefault("operator");
        return values.Select(y =>
        {
            var result = op switch
            {
                "log" when y > 0 => Math.Log10(y),
                "log" => throw new PreviewParameterException("PreviewInvalidArithmeticDomain",
                    "log requires strictly positive input values; values are not clipped."),
                "ln" when y > 0 => Math.Log(y),
                "ln" => throw new PreviewParameterException("PreviewInvalidArithmeticDomain",
                    "ln requires strictly positive input values; values are not clipped."),
                "sqr" => y * y,
                "sqrt" when y >= 0 => Math.Sqrt(y),
                "sqrt" => throw new PreviewParameterException("PreviewInvalidArithmeticDomain",
                    "sqrt requires non-negative input values; values are not clipped."),
                _ => throw new PreviewParameterException("PreviewUnsupportedOperator",
                    "This operation has no verified preview output units."),
            };
            return PreviewRound(result, 5);
        }).ToArray();
    }

    private static double[] ArithmeticConstant(double[] values, IReadOnlyDictionary<string, string> parameters)
    {
        var op = ArithmeticOperator(parameters, reference: false);
        var constant = Number(parameters, "value", 0.1);
        if (op == "/" && constant == 0)
            throw new PreviewParameterException("PreviewDivideByZero", "The scalar divisor cannot be zero.");
        if (Math.Abs(constant) is < 0.000001 or > 10_000)
            throw Invalid("The scalar magnitude must be 0.000001–10,000.");
        return values.Select(y => PreviewRound(op switch
        {
            "+" => y + constant,
            "-" => y - constant,
            "*" => y * constant,
            _ => y / constant,
        }, 5)).ToArray();
    }

    private static (double[] Output, double? Factor) ArithmeticReference(IReadOnlyList<SpectralPreviewPoint> input,
        double[] values, SpectralPreviewReference reference, string? xUnit, string? yUnit, SpectralPreviewStep step)
    {
        var op = step.Type == "Arithmetic" ? ArithmeticOperator(step.Parameters, reference: true) : "-";
        var signalUnit = PreviewSignalUnit(yUnit);
        if (xUnit != "nm" || reference.XUnit != xUnit || signalUnit is null || PreviewSignalUnit(reference.YUnit) != signalUnit)
            throw new PreviewParameterException("PreviewReferenceUnitMismatch", "The reference must have the same wavelength and signal units as the current spectrum.");
        if (input.Count < 2 || reference.Points.Count is < 2 or > ISpectralFilterPreview.MaxInputPoints ||
            reference.Points.Any(p => !double.IsFinite(p.X) || p.Y is not { } y || !double.IsFinite(y)) ||
            !Monotonic(input) || !Monotonic(reference.Points))
            throw new PreviewParameterException("PreviewReferenceCoordinates", "Both spectra require at least two finite, unique, ordered coordinates.");

        var aligned = Align(input, reference.Points);
        if (step.Type == "Arithmetic")
            return (values.Select((value, i) => PreviewRound(op == "+" ? value + aligned[i] : value - aligned[i], 5)).ToArray(), null);

        var automatic = Choice(step.Parameters, "autoFactor", "false", "true") == "true";
        double factor;
        if (automatic)
        {
            double numerator = 0, denominator = 0;
            for (var i = 0; i < aligned.Length; i++)
            {
                numerator += values[i] * aligned[i];
                denominator += aligned[i] * aligned[i];
            }
            if (!double.IsFinite(numerator) || !double.IsFinite(denominator))
                throw new PreviewParameterException("PreviewNonFiniteOutput", "The automatic factor is not finite.");
            factor = denominator > 1e-9 ? Math.Clamp(numerator / denominator, 0.1, 5) : 1;
        }
        else
        {
            factor = Number(step.Parameters, "factor", 1);
            if (factor is < 0.0001 or > 10_000)
                throw Invalid("The manual difference factor must be 0.0001–10,000.");
        }
        return (values.Select((value, i) => PreviewRound(value - factor * aligned[i], 5)).ToArray(), factor);
    }

    private static string ArithmeticOperator(IReadOnlyDictionary<string, string> parameters, bool reference)
    {
        var operation = parameters.GetValueOrDefault("operator", "+");
        if (operation == "/" && reference)
            throw new PreviewParameterException("PreviewReferenceDivisionUnsupported",
                "Spectrum division is not supported in this preview. No point was divided, including zero reference points.");
        if (operation is not ("+" or "-" or "*" or "/") || reference && operation == "*")
            throw new PreviewParameterException("PreviewUnsupportedOperator", "This operation has no verified preview output units.");
        return operation;
    }

    private static string? PreviewSignalUnit(string? unit) => unit switch
    {
        "A" or "Abs" => "A",
        "%T" => "%T",
        _ => null,
    };

    private static bool Monotonic(IReadOnlyList<SpectralPreviewPoint> points)
    {
        var increasing = points[1].X > points[0].X;
        for (var i = 1; i < points.Count; i++)
            if (increasing ? points[i].X <= points[i - 1].X : points[i].X >= points[i - 1].X)
                return false;
        return true;
    }

    private static double[] Align(IReadOnlyList<SpectralPreviewPoint> input, IReadOnlyList<SpectralPreviewPoint> reference)
    {
        var values = new double[input.Count];
        for (var index = 0; index < input.Count; index++)
        {
            if (ReadContinuousOrdinate(reference, input[index].X, allowLegacyBoundaryInterpolation: true) is not { } y)
                throw new PreviewParameterException("PreviewReferenceRange", "The reference does not cover the current sample axis.");
            if (!double.IsFinite(y))
                throw new PreviewParameterException("PreviewNonFiniteOutput", "The interpolated reference signal is not finite.");
            values[index] = PreviewRound(y, 5);
        }
        return values;
    }

    // Spectrum UV 95cca4f equationEngine.ts:1428–1462. Callers supply a validated native trace.
    // Null is outside support; an unrepresentable result is left to the caller's numeric diagnostic.
    internal static double? ReadContinuousOrdinate(IReadOnlyList<SpectralPreviewPoint> points, double x,
        bool allowLegacyBoundaryInterpolation)
    {
        if (!double.IsFinite(x) || points.Count == 0) return null;
        var reverse = points[0].X > points[^1].X;
        SpectralPreviewPoint At(int i) => points[reverse ? points.Count - 1 - i : i];
        var first = At(0);
        if (points.Count == 1)
            return Math.Abs(x - first.X) <= ReferenceEndpointEpsilon ? first.Y : null;

        var last = At(points.Count - 1);
        if (x < first.X - ReferenceEndpointEpsilon || x > last.X + ReferenceEndpointEpsilon) return null;
        if (Math.Abs(x - first.X) <= ReferenceEndpointEpsilon) return first.Y;
        if (Math.Abs(x - last.X) <= ReferenceEndpointEpsilon) return last.Y;
        // first-epsilon/last+epsilon can round outward by an ULP. Equation never
        // interpolates beyond the actual endpoints; retain the #40 result only for its caller.
        if (!allowLegacyBoundaryInterpolation && (x < first.X || x > last.X)) return null;

        var lo = 0;
        var hi = points.Count - 1;
        while (hi - lo > 1)
        {
            var mid = lo + (hi - lo) / 2;
            if (At(mid).X <= x) lo = mid;
            else hi = mid;
        }
        return LinearOrdinate(At(lo), At(hi), x);
    }

    internal static double LinearOrdinate(SpectralPreviewPoint a, SpectralPreviewPoint b, double x) =>
        a.Y!.Value + (b.Y!.Value - a.Y.Value) * (x - a.X) / (b.X - a.X);
}
