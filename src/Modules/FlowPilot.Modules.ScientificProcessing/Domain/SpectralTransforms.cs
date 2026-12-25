using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Modules.ScientificProcessing.Domain;

/// <summary>Offline UV preview of a named, stored spectrum. Not a formal calculation or measurement.</summary>
internal static class SpectralTransforms
{
    private const double EndpointEpsilon = 1e-6;
    private const int MaxIntervals = 10_000;

    public static (SpectralTransformTrace? Output, SpectralPreviewIssue? Issue) ReadSpectrum(
        string? datasetName, string? xUnit, string? yUnit, IReadOnlyList<SpectralPreviewPoint> input)
    {
        if (datasetName != "Spectrum" || xUnit != "nm" || yUnit is not ("A" or "%T"))
            return Fail<SpectralTransformTrace>("PreviewUnsupportedTransformSource",
                "Transforms require a named, recorded Spectrum dataset in nm and A or %T.");

        var trace = new SpectralTransformTrace(input, SpectralTransformXUnit.Nm,
            yUnit == "A" ? SpectralTransformYUnit.Absorbance : SpectralTransformYUnit.PercentTransmittance);
        return Validate(trace, 1) is { } invalid ? (null, invalid) : (trace, null);
    }

    public static (SpectralTransformTrace? Output, SpectralPreviewIssue? Issue) ConvertX(
        SpectralTransformTrace input, SpectralTransformXUnit target, double delta)
    {
        if (Validate(input, 2) is { } invalid) return (null, invalid);
        if (!Enum.IsDefined(target) || !double.IsFinite(delta) || delta is < .0001 or > 10_000)
            return Fail<SpectralTransformTrace>("PreviewInvalidTransformParameter",
                "Choose a wavelength unit and an interval between 0.0001 and 10000.");
        if (input.XUnit == target) return (input, null);

        var converted = input.Points
            .Select(point => point with { X = FromNm(ToNm(point.X, input.XUnit), target) })
            .OrderBy(point => point.X).ToArray();
        var trace = input with { Points = converted, XUnit = target };
        if (Validate(trace, 2) is not null)
            return Fail<SpectralTransformTrace>("PreviewTransformCoordinateResolution",
                "The target unit cannot represent distinct, positive coordinates.");

        return Resample(trace, converted, converted[0].X, converted[^1].X, delta);
    }

    public static (SpectralTransformTrace? Output, SpectralPreviewIssue? Issue) ConvertY(
        SpectralTransformTrace input, SpectralTransformYUnit target)
    {
        if (Validate(input, 1) is { } invalid) return (null, invalid);
        if (!Enum.IsDefined(target))
            return Fail<SpectralTransformTrace>("PreviewInvalidTransformParameter", "Choose A, %T, %R, K-M or log(1/R).");
        if (input.YUnit == target) return (input, null);

        var absorbanceFamily = input.YUnit is SpectralTransformYUnit.Absorbance or SpectralTransformYUnit.PercentTransmittance;
        var targetAbsorbanceFamily = target is SpectralTransformYUnit.Absorbance or SpectralTransformYUnit.PercentTransmittance;
        if (absorbanceFamily != targetAbsorbanceFamily ||
            (input.YUnit, target) is (SpectralTransformYUnit.KubelkaMunk, SpectralTransformYUnit.LogInverseReflectance)
                or (SpectralTransformYUnit.LogInverseReflectance, SpectralTransformYUnit.KubelkaMunk))
            return Fail<SpectralTransformTrace>("PreviewTransformIncompatibleOrdinate",
                "Convert Y cannot convert across incompatible ordinate families (A/%T vs %R/K-M/log(1/R)).");

        // No clipping or inferred quantity. These are the intervals where the fixed source
        // applies its physical formula directly, before using its preview-only clamps.
        var output = new SpectralPreviewPoint[input.Points.Count];
        if (absorbanceFamily)
        {
            for (var i = 0; i < output.Length; i++)
            {
                var p = input.Points[i];
                var y = p.Y!.Value;
                var fromAbs = input.YUnit == SpectralTransformYUnit.Absorbance;
                if (fromAbs ? y is < -2 or > 5 : y is < .01 or > 10_000)
                    return Fail<SpectralTransformTrace>("PreviewTransformOrdinateDomain", fromAbs
                        ? "Absorbance-to-transmittance preview requires A from -2 to 5; values are not clipped."
                        : "Transmittance-to-absorbance preview requires %T from 0.01 to 10000; values are not clipped.");
                output[i] = p with { Y = fromAbs ? 100 * Math.Pow(10, -y) : -Math.Log10(y / 100) };
            }
            return (input with { Points = output, YUnit = target, DerivedSignal = true }, null);
        }

        for (var i = 0; i < output.Length; i++)
        {
            var p = input.Points[i];
            var y = p.Y!.Value;
            double r;
            switch (input.YUnit)
            {
                case SpectralTransformYUnit.PercentReflectance:
                    if (y is < 0.01 or > 100)
                        return Fail<SpectralTransformTrace>("PreviewTransformOrdinateDomain",
                            "Reflectance conversion requires %R from 0.01 to 100; values are not clipped.");
                    r = y / 100d;
                    break;
                case SpectralTransformYUnit.LogInverseReflectance:
                    if (y is < 0 or > 4)
                        return Fail<SpectralTransformTrace>("PreviewTransformOrdinateDomain",
                            "log(1/R) conversion requires values from 0 to 4; values are not clipped.");
                    r = Math.Pow(10, -y);
                    break;
                default: // KubelkaMunk
                    if (y < 0)
                        return Fail<SpectralTransformTrace>("PreviewTransformOrdinateDomain",
                            "Kubelka-Munk conversion requires K-M >= 0; values are not clipped.");
                    r = 1d / (1d + y + Math.Sqrt(y * y + 2d * y));
                    if (!double.IsFinite(r) || r < 1e-4)
                        return Fail<SpectralTransformTrace>("PreviewTransformOrdinateDomain",
                            "Kubelka-Munk conversion requires reflectance R >= 0.0001; values are not clipped.");
                    break;
            }
            var converted = target switch
            {
                SpectralTransformYUnit.PercentReflectance => 100d * r,
                SpectralTransformYUnit.LogInverseReflectance => -Math.Log10(r),
                _ => ((1d - r) * (1d - r)) / (2d * r),
            };
            if (!double.IsFinite(converted))
                return Fail<SpectralTransformTrace>("PreviewNonFiniteOutput", "Ordinate conversion produced a nonfinite value.");
            output[i] = p with { Y = converted };
        }
        return (input with { Points = output, YUnit = target, DerivedSignal = true }, null);
    }

    public static (SpectralTransformTrace? Output, SpectralPreviewIssue? Issue) Interpolate(
        SpectralTransformTrace input, double start, double end, double delta)
    {
        if (Validate(input, 2) is { } invalid) return (null, invalid);
        var source = Ascending(input.Points);
        if (!TryRange(source, start, end, out var lo, out var hi))
            return Fail<SpectralTransformTrace>("PreviewTransformExtrapolation",
                "Interpolation must stay within the current spectrum; no extrapolation is allowed.");
        if (!double.IsFinite(delta) || hi <= lo || delta is < .01 or > 1_000 || delta > hi - lo + 1e-9)
            return Fail<SpectralTransformTrace>("PreviewInvalidTransformParameter",
                "Use two distinct endpoints and an interval from 0.01 to 1000 no larger than the selected range.");
        return Resample(input, source, lo, hi, delta);
    }

    public static (SpectralPeakTable? Output, SpectralPreviewIssue? Issue) PeakTable(
        SpectralTransformTrace input, Guid stepId, SpectralPeakOptions options)
    {
        if (Validate(input, 5) is { } invalid) return (null, invalid with { StepId = stepId });
        if (input.YUnit is not (SpectralTransformYUnit.Absorbance or SpectralTransformYUnit.PercentTransmittance))
            return Fail<SpectralPeakTable>("PreviewInvalidPeakTableParameter",
                "Peak table preview requires A or %T ordinate.", stepId);
        var limits = input.YUnit == SpectralTransformYUnit.Absorbance ? 10 : 100;
        if (stepId == Guid.Empty || !options.Peaks && !options.Bases || options.TopCount is < 1 or > 199 ||
            !double.IsFinite(options.Threshold) || options.Threshold < .00001 || options.Threshold > limits ||
            !TryRange(input.Points, options.Start, options.End, out var lo, out var hi))
            return Fail<SpectralPeakTable>("PreviewInvalidPeakTableParameter",
                "Choose a valid in-range window, a threshold, at least one feature kind and, when set, a count from 1 to 199.", stepId);

        var points = input.Points;
        var found = new List<SpectralPeakRow>();
        for (var i = 2; i < points.Count - 2; i++)
        {
            var centre = points[i];
            var x = centre.X;
            if (x < lo || x > hi) continue;
            var y = centre.Y!.Value;
            var left = points[i - 1].Y!.Value;
            var right = points[i + 1].Y!.Value;
            var peak = options.Peaks && y >= options.Threshold && y >= left && y >= right &&
                       y > points[i - 2].Y && y > points[i + 2].Y;
            var valley = options.Bases && y <= left && y <= right &&
                         y < points[i - 2].Y && y < points[i + 2].Y;
            if (!peak && !valley) continue;

            var position = SpectralPeakPosition.CurrentGridPoint;
            var denominator = left - 2 * y + right;
            if (options.RefinePosition && !double.IsFinite(denominator))
                return Fail<SpectralPeakTable>("PreviewNonFiniteOutput", "Peak fitting produced a nonfinite value.", stepId);
            if (options.RefinePosition && Math.Abs(denominator) > 1e-9)
            {
                var dxLeft = x - points[i - 1].X;
                var dxRight = points[i + 1].X - x;
                if (Math.Abs(dxLeft - dxRight) > Math.Max(Math.Abs(dxLeft), Math.Abs(dxRight)) * 1e-8)
                    return Fail<SpectralPeakTable>("PreviewPeakRefinementGrid",
                        "Peak position estimation requires evenly spaced neighboring points; choose current grid points instead.", stepId);
                var shift = .5 * (left - right) / denominator;
                var newX = x + Math.Clamp(shift, -.5, .5) * ((dxLeft + dxRight) / 2);
                var newY = y - .25 * (left - right) * shift;
                if (!double.IsFinite(newX) || !double.IsFinite(newY))
                    return Fail<SpectralPeakTable>("PreviewNonFiniteOutput", "Peak fitting produced a nonfinite value.", stepId);
                // The detection window applies to reported positions as well as candidate grid points.
                if (newX >= lo && newX <= hi)
                    (x, y, position) = (newX, newY, SpectralPeakPosition.QuadraticEstimate);
            }
            found.Add(new(x, y, peak ? SpectralPeakKind.Peak : SpectralPeakKind.Base, position));
        }
        var rows = found.OrderBy(row => row.Kind).ThenByDescending(row => row.Y).Take(options.TopCount ?? found.Count).ToArray();
        return (new(stepId, input.XUnit, input.YUnit, input.DerivedGrid, input.DerivedSignal, rows), null);
    }

    private static (SpectralTransformTrace? Output, SpectralPreviewIssue? Issue) Resample(
        SpectralTransformTrace input, IReadOnlyList<SpectralPreviewPoint> source, double lo, double hi, double delta)
    {
        var output = new List<SpectralPreviewPoint>();
        int upper = 1;
        for (var i = 0; ; i++)
        {
            var x = lo + delta * i;
            // Keep both actual endpoints even when they are closer than a displayed precision digit.
            var last = i != 0 && (x >= hi || hi - x <= 1e-9);
            if (i == MaxIntervals && !last)
                return Fail<SpectralTransformTrace>("PreviewTransformGridLimit",
                    "The requested spacing exceeds the preview point limit. Increase the interval explicitly.");

            if (last) x = hi;
            while (upper < source.Count - 1 && source[upper].X < x) upper++;
            var a = source[upper - 1];
            var b = source[upper];
            var y = x == a.X ? a.Y!.Value : x == b.X ? b.Y!.Value :
                    a.Y!.Value + (b.Y!.Value - a.Y.Value) * ((x - a.X) / (b.X - a.X));

            if (output.Count > 0 && x <= output[^1].X)
                return Fail<SpectralTransformTrace>("PreviewTransformCoordinateResolution",
                    "The requested interval cannot produce distinct, positive preview coordinates.");
            if (!double.IsFinite(y))
                return Fail<SpectralTransformTrace>("PreviewNonFiniteOutput", "Interpolation produced a nonfinite value.");
            output.Add(new(x, y));
            if (last) return (input with { Points = output.ToArray(), DerivedGrid = true, DerivedSignal = true }, null);
        }
    }

    private static IReadOnlyList<SpectralPreviewPoint> Ascending(IReadOnlyList<SpectralPreviewPoint> points) =>
        points[0].X < points[^1].X ? points : points.Reverse().ToArray();

    private static bool TryRange(IReadOnlyList<SpectralPreviewPoint> points, double start, double end, out double lo, out double hi)
    {
        var min = Math.Min(points[0].X, points[^1].X);
        var max = Math.Max(points[0].X, points[^1].X);
        lo = Math.Clamp(Math.Min(start, end), min, max);
        hi = Math.Clamp(Math.Max(start, end), min, max);
        return double.IsFinite(start) && double.IsFinite(end) &&
               Math.Min(start, end) >= min - EndpointEpsilon && Math.Max(start, end) <= max + EndpointEpsilon;
    }

    private static SpectralPreviewIssue? Validate(SpectralTransformTrace input, int minPoints)
    {
        if (!Enum.IsDefined(input.XUnit) || !Enum.IsDefined(input.YUnit))
            return new("PreviewUnsupportedTransformUnit", "Preview requires supported wavelength and ordinate units.");
        if (input.Points.Count < minPoints || input.Points.Count > ISpectralFilterPreview.MaxInputPoints ||
            input.Points.Any(p => !double.IsFinite(p.X) || p.X <= 0 || p.Y is not { } y || !double.IsFinite(y)))
            return new("PreviewInvalidTransformInput", $"Preview requires {minPoints}–20000 complete, finite points at positive coordinates.");
        var ascending = input.Points[0].X < input.Points[^1].X;
        for (var i = 1; i < input.Points.Count; i++)
            if (ascending ? input.Points[i].X <= input.Points[i - 1].X : input.Points[i].X >= input.Points[i - 1].X)
                return new("PreviewInvalidTransformAxis", "Input coordinates must be strictly ascending or descending.");
        return null;
    }

    private static double ToNm(double value, SpectralTransformXUnit from) => from switch
    {
        SpectralTransformXUnit.Wavenumber => 1e7 / value,
        SpectralTransformXUnit.Micrometre => value * 1000,
        SpectralTransformXUnit.Angstrom => value * .1,
        _ => value,
    };

    private static double FromNm(double value, SpectralTransformXUnit to) => to switch
    {
        SpectralTransformXUnit.Wavenumber => 1e7 / value,
        SpectralTransformXUnit.Micrometre => value / 1000,
        SpectralTransformXUnit.Angstrom => value * 10,
        _ => value,
    };

    private static (T? Output, SpectralPreviewIssue? Issue) Fail<T>(string code, string message, Guid? stepId = null)
        where T : class => (null, new(code, message, stepId));
}
