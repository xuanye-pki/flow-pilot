using System.Globalization;
using System.Text;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Modules.ScientificProcessing.Domain;

internal static class NumericMethodEquation
{
    private const double WavelengthWindowTolerance = 1e-6;

    // The reference scans its discrete table in insertion order; retain the first on a tie.
    private static double? ReadDiscreteOrdinate(IReadOnlyList<SpectralPreviewPoint> points, double wavelength)
    {
        double? ordinate = null;
        var distance = double.PositiveInfinity;
        foreach (var point in points)
        {
            var next = Math.Abs(point.X - wavelength);
            if (next > 0.5 || next >= distance) continue;
            distance = next;
            ordinate = point.Y;
            if (distance == 0) break;
        }
        return ordinate;
    }

    public static bool IsValidSyntax(string formula)
    {
        try
        {
            new Parser(formula, allowQuotedArguments: true, allowExtendedOperators: true).Read();
            return true;
        }
        catch (FormulaError)
        {
            return false;
        }
    }

    public static EquationPreviewResult Evaluate(string formula, IReadOnlyList<EquationPreviewInput> inputs) =>
        Evaluate(formula, tree => Calculate(tree, inputs.ToDictionary(input => input.Name, StringComparer.OrdinalIgnoreCase)));

    // Explicit spectrum only. The numeric API and its public catalogue cannot dispatch spectra.
    internal static EquationPreviewResult EvaluateGeometry(string formula, string operandName, string datasetName,
        SpectralPreviewReference input, bool preferDiscreteWavelengths = false) =>
        Evaluate(formula, tree => CalculateScratch(tree, operandName, datasetName, input, preferDiscreteWavelengths), geometry: true);

    private static Value CalculateScratch(Node tree, string operandName, string datasetName,
        SpectralPreviewReference input, bool preferDiscreteWavelengths)
    {
        // A composed preview has one explicit trace. Its geometry leaves return scalars, never sample rows.
        static bool Leaf(Call call) => call.Arguments is [Variable or QuotedText, ..] &&
            GeometryFunction(call) is not null;

        var hasTrace = false;
        bool Allowed(Node node) => node switch
        {
            Constant => true,
            Unary sign => Allowed(sign.Operand),
            Binary { Operator: "+" or "-" or "*" or "/" } binary => Allowed(binary.Left) && Allowed(binary.Right),
            Call call when Leaf(call) => hasTrace = true,
            Call { Arguments: [var inner] } call when GeometryFunction(call)?.Name is "Mean" or "SD" or "RMS" => Allowed(inner),
            _ => false,
        };

        if ((tree is Call direct && Leaf(direct)) || !Allowed(tree) || !hasTrace)
            return CalculateGeometry(tree, operandName, datasetName, input, preferDiscreteWavelengths);

        var trace = new Lazy<(SpectralTransformTrace? Output, SpectralPreviewIssue? Issue)>(() =>
            SpectralTransforms.ReadSpectrum(datasetName, input.XUnit, input.YUnit, input.Points));
        return Calculate(tree, new Dictionary<string, EquationPreviewInput>(), call => Leaf(call)
            ? CalculateGeometry(call, operandName, datasetName, input, preferDiscreteWavelengths, trace) : null);
    }

    private static EquationPreviewResult Evaluate(string formula, Func<Node, Value> calculate, bool geometry = false)
    {
        try
        {
            var value = calculate(new Parser(formula, allowQuotedArguments: geometry, allowExtendedOperators: !geometry).Read());
            var standard = value.Scope == "Standard";
            var target = value.Rows is null ? standard ? "StandardCustom" : "SampleCustom" :
                standard ? value.IsResult ? "StandardResult" : "Standard" : value.IsResult ? "SampleResult" : "Sample";
            if (value.Rows is null && value.Scalar.Issue is { } issue)
                return new("Invalid", target, "Scalar", value.Scope ?? "Sample", value.Unit, Diagnostic: issue);

            return new("Ready", target, value.Rows is null ? "Scalar" : "NumericSeries", value.Scope ?? "Sample",
                value.Unit, value.Scalar.Value, value.Rows?.Select(row =>
                    new EquationPreviewRow(row.Id, row.Number.Value, row.Number.Issue)).ToArray());
        }
        catch (FormulaError e)
        {
            return new(e.State, "Pending", Diagnostic: e.Diagnostic);
        }
    }

    private sealed record Value(string? Scope, string? Unit, bool IsResult, Number Scalar, Row[]? Rows = null);
    private readonly record struct Number(double? Value, EquationPreviewDiagnostic? Issue);
    private sealed record Row(string Id, Number Number);
    private readonly record struct Span(int Start, int Length)
    {
        public EquationPreviewDiagnostic Issue(string code, string message) => new(code, message, Start, Length);
    }

    private abstract record Node(Span Span);
    private sealed record Constant(double Value, Span At) : Node(At);
    private sealed record Variable(string Name, Span At) : Node(At);
    private sealed record QuotedText(string Text, Span At) : Node(At);
    private sealed record Unary(char Operator, Node Operand, Span At) : Node(At);
    private sealed record LogicalNot(Node Operand, Span At) : Node(At);
    private sealed record Binary(string Operator, Node Left, Node Right, Span At) : Node(At);
    private sealed record Call(string Name, Node[] Arguments, Span At) : Node(At);

    private sealed class FormulaError(string state, EquationPreviewDiagnostic diagnostic) : Exception(diagnostic.Message)
    {
        public string State { get; } = state;
        public EquationPreviewDiagnostic Diagnostic { get; } = diagnostic;
    }

    private static FormulaError Error(Span span, string code, string message, string state = "Invalid") =>
        new(state, span.Issue(code, message));

    private static Number Numeric(double? v, Span at) => v is null
        ? new(null, at.Issue("MissingNumericValue", "No value was supplied for this operand or sample."))
        : Finite(v.Value, at);

    private static Number Finite(double v, Span at) => double.IsFinite(v)
        ? new(v, null) : new(null, at.Issue("NonFiniteResult", "The calculation did not produce a finite number."));

    private static Number Flag(bool value) => new(value ? 1d : 0d, null);

    private static Number Power(double @base, double exponent, Span at)
    {
        var result = Math.Pow(@base, exponent);
        return (@base == 0 && exponent < 0) || double.IsNaN(result)
            ? new(null, at.Issue("InvalidNumericDomain", "Invalid exponentiation domain."))
            : Finite(result, at);
    }

    // The same allowed scalar calls are used alone and inside scratch arithmetic.
    private static EquationFunctionCapability? GeometryFunction(Call call) =>
        NumericEquationCatalog.ByName.TryGetValue(call.Name, out var function) &&
        function.Name is ("Npts" or "Start" or "End" or "Interval" or "Yval" or "Index" or "Ymax" or "Ymin" or "XYmax" or "XYmin" or
            "Area" or "Xval" or "Height" or "MaxHt" or "MetaD" or "Trend" or "RCoeff" or "YShift" or "Mean" or "SD" or "RMS" or "PeakX" or "Tcalc" or "Ri")
            ? function : null;

    private static Value CalculateGeometry(Node tree, string operandName, string datasetName, SpectralPreviewReference input,
        bool preferDiscreteWavelengths, Lazy<(SpectralTransformTrace? Output, SpectralPreviewIssue? Issue)>? sharedTrace = null)
    {
        if (tree is not Call call || GeometryFunction(call) is not { } function)
            throw Error(tree.Span, "SpectrumGeometrySignatureUnavailable",
                "Use supported scalar calls on the supplied spectrum. Combine with +, -, *, /, Mean, SD or RMS.", "Unsupported");
        var length = call.Arguments.Length;
        if (function.Name == "Xval" && length == 6)
            throw Error(call.Span, "SpectrumCrossingDirectionUnavailable",
                "The preview has no verified meaning for the sixth Xval argument.", "Unsupported");
        if (function.Name == "PeakX" && length is 6 or 7)
            throw Error(call.Span, "SpectrumPeakExtendedArgumentsUnavailable",
                "The preview has no verified meaning for the sixth and seventh PeakX arguments.", "Unsupported");
        if ((function.Name is "Tcalc" or "Ri") && length is 7 or 8)
            throw Error(call.Span, "SpectrumFringeExtendedArgumentsUnavailable",
                "The preview has no verified meaning for arguments after the angle.", "Unsupported");
        var (validArity, hint) = function.Name switch
        {
            "Ymax" or "Ymin" or "XYmax" or "XYmin" or "Trend" or "RCoeff" or "Mean" => (length is 1 or 3, "a spectrum and either both wavelength limits or neither"),
            "PeakX" => (length is 1 or 3 or 4 or 5, "a spectrum, optionally both wavelength limits, a threshold and a baseline flag"),
            "Yval" => (length == 2, "a spectrum and a wavelength in nm"),
            "Index" => (length == 2, "a spectrum and a unitless point position"),
            "YShift" => (length is 2 or 3, "a spectrum, a wavelength in nm and an optional window width in nm"),
            "MetaD" => (length == 2, "a spectrum and a quoted geometry key"),
            "Area" => (length is >= 3 and <= 5, "a spectrum, both wavelength limits and up to two baseline anchors"),
            "Xval" => (length is 2 or 4 or 5, "a spectrum and an ordinate, optionally both wavelength limits and a direction flag"),
            "Height" => (length is >= 2 and <= 4, "a spectrum, a wavelength and up to two baseline anchors"),
            "MaxHt" => (length is >= 3 and <= 5, "a spectrum, both wavelength limits and up to two baseline anchors"),
            "Tcalc" or "Ri" => (length is 5 or 6,
                "a spectrum, both wavelengths, a refractive index or film thickness, fringe count and an optional angle in degrees"),
            _ => (length == 1, "one spectrum operand"),
        };
        if (!validArity)
            throw Error(call.Span, "WrongArgumentCount", $"{function.Name} requires {hint}.");
        var operand = call.Arguments[0];
        var operandLabel = operand switch
        {
            Variable variable => variable.Name,
            QuotedText label => label.Text,
            _ => throw Error(operand.Span, "SpectrumGeometryOperandRequired",
                "Use the bracketed operand or the quoted label of the supplied spectrum."),
        };
        // A quoted label can match only this request's explicit trace; it cannot resolve stored spectra.
        if (!string.Equals(operandLabel, operandName, StringComparison.OrdinalIgnoreCase))
            throw operand is QuotedText
                ? Error(operand.Span, "UnboundSpectrumLabel", "The label does not match the supplied preview spectrum.", "Pending")
                : Error(operand.Span, "UnboundOperand", $"Supply a local preview spectrum for [{operandLabel}].", "Pending");

        var (spectrum, issue) = sharedTrace?.Value ??
            SpectralTransforms.ReadSpectrum(datasetName, input.XUnit, input.YUnit, input.Points);
        if (spectrum is null)
            throw issue?.Code switch
            {
                "PreviewUnsupportedTransformSource" => Error(operand.Span, "SpectrumGeometryUnsupportedSource",
                    "Geometry requires a named Spectrum dataset in nm and A or %T."),
                "PreviewInvalidTransformAxis" => Error(operand.Span, "SpectrumGeometryInvalidAxis",
                    "Spectrum coordinates must be strictly ascending or descending."),
                _ => Error(operand.Span, "SpectrumGeometryInvalidPoints",
                    "Geometry requires 1–20000 complete, finite points at positive coordinates."),
            };

        if (function.Name is "Tcalc" or "Ri")
            return ReadThinFilm(call, thickness: function.Name == "Tcalc");

        var points = spectrum.Points;
        if (function.Name == "Index")
        {
            var position = call.Arguments[1];
            var value = FiniteLiteral(position) ?? throw Error(position.Span, "SpectrumPositionLiteralRequired",
                "Enter a unitless numeric point position.");
            var index = RoundedPositionIndex(value, points.Count);
            return new(null, input.YUnit, false, index is int i ? Numeric(points[i].Y, position.Span) :
                new(null, position.Span.Issue("IndexOutOfRange", "The rounded position is outside the supplied spectrum.")));
        }
        if (function.Name is "Ymax" or "Ymin" or "XYmax" or "XYmin")
            return ReadExtremum(call, function.Name, input.XUnit, input.YUnit, points);
        if (function.Name == "PeakX")
            return ReadSpectrumPeakPosition(call, input.XUnit, points);
        if (function.Name is "Trend" or "RCoeff")
            return ReadSpectrumRegression(call, correlation: function.Name == "RCoeff", input.XUnit, input.YUnit, points);
        if (function.Name == "Mean")
        {
            var window = length == 3 ? ReadWindow(call.Arguments[1], call.Arguments[2], points) : ((double, double)?)null;
            return ReadStoredMean(points, window, input.YUnit, call.Span);
        }
        if (function.Name is "SD" or "RMS")
            return ReadSpectrumSpread(points, function.Name == "SD", input.YUnit, call.Span);
        if (function.Name == "Area")
            return ReadArea(call, input.XUnit, input.YUnit, points);
        if (function.Name == "Xval")
            return ReadCrossing(call, input.XUnit, points);
        if (function.Name is "Height" or "MaxHt")
            return ReadHeight(call, maximum: function.Name == "MaxHt", input.YUnit, points);
        if (function.Name is "Yval" or "YShift")
        {
            var coordinate = call.Arguments[1];
            var x = FiniteLiteral(coordinate) ??
                throw Error(coordinate.Span, "SpectrumWavelengthLiteralRequired", "Enter a numeric wavelength in nm.");
            if (function.Name == "YShift" && length == 3)
            {
                var widthArg = call.Arguments[2];
                var width = FiniteLiteral(widthArg) ??
                    throw Error(widthArg.Span, "SpectrumYShiftWidthLiteralRequired", "Enter a numeric window width in nm.");
                if (width != 0) return ReadLocalMean(x, Math.Abs(width), widthArg.Span, input.YUnit, points);
            }
            var y = (preferDiscreteWavelengths ? ReadDiscreteOrdinate(points, x) : null) ??
                SpectralFilters.ReadContinuousOrdinate(points, x, allowLegacyBoundaryInterpolation: false);
            return new(null, input.YUnit, false, y is { } sampled ? Finite(sampled, coordinate.Span) :
                new(null, coordinate.Span.Issue("SpectrumWavelengthOutsideRange", "The wavelength is outside the supplied spectrum.")));
        }

        var geometry = function.Name;
        var geometryTarget = operand.Span;
        if (geometry == "MetaD")
        {
            var key = call.Arguments[1];
            geometryTarget = key.Span;
            if (key is not QuotedText literal || string.IsNullOrWhiteSpace(literal.Text))
                throw Error(geometryTarget, "SpectrumGeometryMetadataLiteralRequired",
                    "Enter a quoted geometry key: npts, start, end or interval.");
            geometry = literal.Text.Trim().ToLowerInvariant() switch
            {
                "npts" => "Npts",
                "start" => "Start",
                "end" => "End",
                "interval" => "Interval",
                _ => throw Error(geometryTarget, "SpectrumGeometryMetadataUnavailable",
                    "Only npts, start, end and interval are available from the supplied spectrum points.", "Unsupported"),
            };
        }

        if (geometry == "Interval" && points.Count < 2)
            throw Error(geometryTarget, "SpectrumGeometryIntervalUnavailable", "Interval requires at least two spectrum points.");

        // Both forms use stored point order, not extrema or the configured scan interval.
        var result = geometry switch
        {
            "Npts" => points.Count,
            "Start" => points[0].X,
            "End" => points[^1].X,
            _ => Math.Abs(points[1].X - points[0].X),
        };
        return new(null, geometry == "Npts" ? null : input.XUnit, false, Finite(result, call.Span));
    }

    private static Value ReadThinFilm(Call call, bool thickness)
    {
        var args = call.Arguments;
        double Read(int i) => FiniteLiteral(args[i]) is double value && double.IsFinite(value)
            ? value : throw Error(args[i].Span, "SpectrumFringeLiteralRequired", "Enter a finite numeric thin-film parameter.");
        var a = Read(1);
        var b = Read(2);
        var property = Read(3);
        var fringes = Read(4);
        var angle = args.Length == 6 ? Read(5) : 0;
        if (a == b)
            throw Error(args[2].Span, "SpectrumFringeWavelengthsEqual", "Enter two distinct wavelengths.");
        if (fringes <= 0)
            throw Error(args[4].Span, "SpectrumFringeCountInvalid", "Enter a positive fringe count.");

        var sin = Math.Abs(Math.Sin((angle % 360) * (Math.PI / 180)));
        var index = Math.Abs(property);
        if (thickness ? index <= sin : property <= 0)
            throw Error(args[3].Span, "SpectrumFringePropertyInvalid", thickness
                ? "The refractive index magnitude must exceed the absolute sine of the angle."
                : "Enter a positive film thickness.");
        // Factor n² - sin²(theta) without squaring a potentially large index.
        var divisor = thickness ? index * Math.Sqrt(((index - sin) / index) * (1 + sin / index)) : property;
        var lo = Math.Min(a, b);
        var hi = Math.Max(a, b);
        var delta = hi - lo;
        var deltaExponent = 0;
        if (double.IsPositiveInfinity(delta))
        {
            delta = hi / 2 - lo / 2;
            deltaExponent = 1;
        }
        var ratio = lo == 0 || hi == 0 ? 0 : ScaledFringeRatio(fringes, lo, hi, delta, divisor, deltaExponent);
        if (lo != 0 && hi != 0 && ratio == 0 && (thickness || sin == 0))
            throw Error(call.Span, "SpectrumFringeUnderflow", "The thin-film result is too small to represent.");
        return new(null, thickness ? "µm" : null, false, Finite(thickness ? ratio : double.Hypot(ratio, sin), call.Span));
    }

    private static double ScaledFringeRatio(double fringes, double lo, double hi, double delta, double divisor, int deltaExponent)
    {
        // Separate powers of two to avoid overflow before cancellation of the factors.
        static double Mantissa(double value, int exponent) => Math.ScaleB(value, -exponent);
        var f = Math.ILogB(fringes);
        var l = Math.ILogB(lo);
        var h = Math.ILogB(hi);
        var d = Math.ILogB(delta);
        var v = Math.ILogB(divisor);
        return Math.ScaleB(Mantissa(fringes, f) * Mantissa(lo, l) * Mantissa(hi, h) /
            (2000 * Mantissa(delta, d) * Mantissa(divisor, v)), f + l + h - d - v - deltaExponent);
    }

    private static double? FiniteLiteral(Node node) => node switch
    {
        Constant value => value.Value,
        Unary { Operand: Constant value, Operator: var sign } => sign == '-' ? -value.Value : value.Value,
        _ => null,
    };

    private static (double Lo, double Hi) ReadWindow(Node loArg, Node hiArg, IReadOnlyList<SpectralPreviewPoint> points)
    {
        var lo = Limit(loArg);
        var hi = Limit(hiArg);
        return lo > hi ? CheckWindow(hi, lo, hiArg.Span, loArg.Span, points)
            : CheckWindow(lo, hi, loArg.Span, hiArg.Span, points);

        static double Limit(Node arg) => FiniteLiteral(arg) ??
            throw Error(arg.Span, "SpectrumWindowLimitLiteralRequired", "Enter a numeric wavelength limit in nm.");
    }

    private static (double Lo, double Hi) CheckWindow(double lo, double hi, Span loAt, Span hiAt,
        IReadOnlyList<SpectralPreviewPoint> points)
    {
        var left = Math.Min(points[0].X, points[^1].X);
        var right = Math.Max(points[0].X, points[^1].X);
        // Use represented distance, not lo/hi +/- tolerance (which can round outward).
        if (left - lo > WavelengthWindowTolerance) throw Outside(loAt);
        if (hi - right > WavelengthWindowTolerance) throw Outside(hiAt);
        return (lo, hi);

        static FormulaError Outside(Span at) =>
            Error(at, "SpectrumWindowOutsideRange", "The wavelength window extends outside the supplied spectrum.");
    }

    private static IEnumerable<SpectralPreviewPoint> StoredPoints(
        IReadOnlyList<SpectralPreviewPoint> points, (double Lo, double Hi)? window)
    {
        // The pin preserves stored order when unbounded; a window is visited in increasing X.
        var reverse = window.HasValue && points[0].X > points[^1].X;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[reverse ? points.Count - i - 1 : i];
            if (window is { } bounds && (bounds.Lo - point.X > WavelengthWindowTolerance ||
                point.X - bounds.Hi > WavelengthWindowTolerance)) continue;
            yield return point;
        }
    }

    private static Value ReadLocalMean(double center, double width, Span at, string unit, IReadOnlyList<SpectralPreviewPoint> points)
    {
        var lo = center - width / 2;
        var hi = center + width / 2;
        if (!double.IsFinite(lo) || !double.IsFinite(hi))
            throw Error(at, "SpectrumYShiftWindowNonFinite", "The wavelength window does not have finite bounds.");
        return ReadStoredMean(points, CheckWindow(lo, hi, at, at, points), unit, at);
    }

    private static Value ReadStoredMean(IReadOnlyList<SpectralPreviewPoint> points, (double Lo, double Hi)? window, string unit, Span at)
    {
        double sum = 0;
        var count = 0;
        foreach (var point in StoredPoints(points, window))
        {
            sum += point.Y!.Value;
            count++;
        }
        if (count == 0)
            throw Error(at, "SpectrumWindowHasNoPoints", "The wavelength window contains no stored spectrum points.");
        return new(null, unit, false, Finite(sum / count, at));
    }

    private static Value ReadSpectrumSpread(IReadOnlyList<SpectralPreviewPoint> points, bool sampleDeviation, string unit, Span at)
    {
        if (sampleDeviation && points.Count < 2)
            throw Error(at, "InsufficientSpectrumStatisticPoints", "SD requires at least two stored spectrum points.");

        // Translate first for SD, preserving the actual differences of nearly equal ordinates.
        // Normalize before squaring so tiny but representable results do not become zero.
        var origin = sampleDeviation ? points[0].Y!.Value : 0;
        var scale = points.Max(point => Math.Abs(point.Y!.Value - origin));
        if (!double.IsFinite(scale)) return new(null, unit, false, Finite(scale, at));
        if (scale == 0) return new(null, unit, false, Finite(0, at));

        double Normalized(SpectralPreviewPoint point) => (point.Y!.Value - origin) / scale;
        var mean = sampleDeviation ? points.Average(Normalized) : 0;
        var squared = points.Sum(point =>
        {
            var centered = Normalized(point) - mean;
            return centered * centered;
        });
        var count = sampleDeviation ? points.Count - 1 : points.Count;
        var result = scale * Math.Sqrt(squared / count);
        return new(null, unit, false, result == 0
            ? new(null, at.Issue("SpectrumStatisticUnderflow", "The nonzero spectrum statistic is smaller than the representable range."))
            : Finite(result, at));
    }

    private static Value ReadExtremum(Call call, string function, string xUnit, string yUnit,
        IReadOnlyList<SpectralPreviewPoint> points)
    {
        var window = call.Arguments.Length == 3 ? ReadWindow(call.Arguments[1], call.Arguments[2], points) : ((double, double)?)null;
        var best = SelectStoredExtremum(call.Span, StoredPoints(points, window), maximum: function is "Ymax" or "XYmax");
        var returnX = function is "XYmax" or "XYmin";
        return new(null, returnX ? xUnit : yUnit, false, Finite(returnX ? best.X : best.Y!.Value, call.Span));
    }

    private static Value ReadSpectrumPeakPosition(Call call, string xUnit, IReadOnlyList<SpectralPreviewPoint> points)
    {
        var args = call.Arguments;
        var window = args.Length >= 3 ? ReadWindow(args[1], args[2], points) : ((double, double)?)null;
        // The pin filters y >= threshold and falls back to the original pool if empty.
        // Both cases pick the same maximum; baseline mode instead picks the minimum.
        if (args.Length >= 4) _ = ReadParameter(args[3]);
        var minimum = args.Length == 5 && ReadParameter(args[4]) == 1;
        var best = SelectStoredExtremum(call.Span, StoredPoints(points, window), maximum: !minimum);
        return new(null, xUnit, false, Finite(best.X, call.Span));

        static double ReadParameter(Node arg) => FiniteLiteral(arg) ??
            throw Error(arg.Span, "SpectrumPeakParameterLiteralRequired", "Enter a numeric PeakX threshold or baseline flag.");
    }

    private static Value ReadSpectrumRegression(Call call, bool correlation, string xUnit, string yUnit,
        IReadOnlyList<SpectralPreviewPoint> points)
    {
        var window = call.Arguments.Length == 3 ? ReadWindow(call.Arguments[1], call.Arguments[2], points) : ((double, double)?)null;
        var pairs = StoredPoints(points, window).Select(point => (point.X, point.Y!.Value)).ToArray();
        var unit = correlation ? null : $"{yUnit}/{xUnit}";
        return new(null, unit, false, pairs.Length < 2
            ? new(null, call.Span.Issue("InsufficientSpectrumRegressionPoints", "At least two stored spectrum points are required."))
            : LinearRegression(pairs, correlation, call.Span));
    }

    private static SpectralPreviewPoint SelectStoredExtremum(Span at, IEnumerable<SpectralPreviewPoint> points, bool maximum)
    {
        SpectralPreviewPoint? best = null;
        foreach (var point in points)
            if (best is null || (maximum ? point.Y!.Value > best.Y!.Value : point.Y!.Value < best.Y!.Value))
                best = point;
        return best ?? throw Error(at, "SpectrumWindowHasNoPoints", "The wavelength window contains no stored spectrum points.");
    }

    private static Value ReadHeight(Call call, bool maximum, string yUnit, IReadOnlyList<SpectralPreviewPoint> points)
    {
        double x, y;
        var firstAnchor = maximum ? 3 : 2;
        if (maximum)
        {
            var window = ReadWindow(call.Arguments[1], call.Arguments[2], points);
            // Fixed reference selects the raw maximum first, not the maximum of corrected heights.
            var point = SelectStoredExtremum(call.Span, StoredPoints(points, window), maximum: true);
            (x, y) = (point.X, point.Y!.Value);
        }
        else
        {
            var query = call.Arguments[1];
            x = FiniteLiteral(query) ??
                throw Error(query.Span, "SpectrumWavelengthLiteralRequired", "Enter a numeric wavelength in nm.");
            y = ReadWaveform(points, x, query.Span, anchor: false);
        }

        var baseline = ReadBaseline(call, firstAnchor, points);
        return new(null, yUnit, false, Finite(baseline is null ? y : y - baseline(x), call.Span));
    }

    private static Func<double, double>? ReadBaseline(Call call, int firstAnchor, IReadOnlyList<SpectralPreviewPoint> points)
    {
        if (call.Arguments.Length == firstAnchor) return null;
        var a = call.Arguments[firstAnchor];
        var ax = AnchorWavelength(a);
        if (call.Arguments.Length == firstAnchor + 1)
        {
            var ordinate = ReadWaveform(points, ax, a.Span, anchor: true);
            return _ => ordinate;
        }

        var b = call.Arguments[firstAnchor + 1];
        var bx = AnchorWavelength(b);
        if (Math.Abs(bx - ax) <= 1e-9)
            throw Error(b.Span, "SpectrumBaselineAnchorsMustDiffer", "Baseline anchors must be more than 10⁻⁹ nm apart.");

        var ay = ReadWaveform(points, ax, a.Span, anchor: true);
        var by = ReadWaveform(points, bx, b.Span, anchor: true);
        // Only the mathematical line may extend past the anchors; measured waveform lookups stay bounded.
        return x => ay + (x - ax) / (bx - ax) * (by - ay);

        static double AnchorWavelength(Node arg) => FiniteLiteral(arg) ??
            throw Error(arg.Span, "SpectrumBaselineAnchorLiteralRequired", "Enter a numeric baseline wavelength in nm.");
    }

    private static double ReadWaveform(IReadOnlyList<SpectralPreviewPoint> points, double x, Span at, bool anchor)
    {
        var value = SpectralFilters.ReadContinuousOrdinate(points, x, allowLegacyBoundaryInterpolation: false);
        if (value is not { } ordinate)
            throw anchor
                ? Error(at, "SpectrumBaselineAnchorOutsideRange", "The baseline anchor is outside the supplied spectrum.")
                : Error(at, "SpectrumWavelengthOutsideRange", "The wavelength is outside the supplied spectrum.");
        if (!double.IsFinite(ordinate))
            throw Error(at, "NonFiniteResult", "The waveform lookup did not produce a finite ordinate.");
        return ordinate;
    }

    private static Value ReadArea(Call call, string xUnit, string yUnit, IReadOnlyList<SpectralPreviewPoint> points)
    {
        var (lo, hi) = ReadWindow(call.Arguments[1], call.Arguments[2], points);
        var reverse = points[0].X > points[^1].X;
        SpectralPreviewPoint At(int index) => points[reverse ? points.Count - index - 1 : index];
        // An endpoint admitted by tolerance can snap to the true support, never extend it.
        lo = Math.Max(lo, At(0).X);
        hi = Math.Min(hi, At(points.Count - 1).X);
        if (hi <= lo)
            throw Error(call.Span, "SpectrumAreaRequiresWidth", "Area requires a positive-width window within the spectrum.");

        var baseline = ReadBaseline(call, 3, points);
        double area = 0;
        for (var i = 1; i < points.Count; i++)
        {
            var a = At(i - 1);
            var b = At(i);
            if (a.X >= hi) break;
            var left = Math.Max(lo, a.X);
            var right = Math.Min(hi, b.X);
            if (left >= right) continue;
            // Only clipped bounds inside a real segment need interpolation; keep exact stored endpoint values.
            var ya = left == a.X ? a.Y!.Value : SpectralFilters.LinearOrdinate(a, b, left);
            var yb = right == b.X ? b.Y!.Value : SpectralFilters.LinearOrdinate(a, b, right);
            if (baseline is not null)
            {
                ya -= baseline(left);
                yb -= baseline(right);
            }
            area += (right - left) * .5 * (ya + yb);
        }
        return new(null, $"{yUnit}·{xUnit}", false, Finite(area, call.Span));
    }

    private static Value ReadCrossing(Call call, string xUnit, IReadOnlyList<SpectralPreviewPoint> points)
    {
        var ordinate = call.Arguments[1];
        var level = FiniteLiteral(ordinate) ??
            throw Error(ordinate.Span, "SpectrumCrossingOrdinateLiteralRequired", "Enter a numeric ordinate in the spectrum's native unit.");
        var reverse = false;
        if (call.Arguments.Length == 5)
        {
            var direction = call.Arguments[4];
            var flag = FiniteLiteral(direction) ??
                throw Error(direction.Span, "SpectrumCrossingDirectionLiteralRequired", "Enter a numeric direction flag; 1 scans in reverse.");
            reverse = flag == 1;
        }
        var window = call.Arguments.Length >= 4 ? ReadWindow(call.Arguments[2], call.Arguments[3], points) : ((double, double)?)null;
        var available = StoredPoints(points, window);

        SpectralPreviewPoint? previous = null;
        foreach (var point in reverse ? available.Reverse() : available)
        {
            if (previous is { } a)
            {
                var previousY = a.Y!.Value;
                var y = point.Y!.Value;
                if ((previousY <= level && level <= y) || (y <= level && level <= previousY))
                {
                    var delta = y - previousY;
                    var x = Math.Abs(delta) < 1e-12 || previousY == level ? a.X :
                        y == level ? point.X :
                        double.IsFinite(delta) ? a.X + (level - previousY) / delta * (point.X - a.X) : double.NaN;
                    return new(null, xUnit, false, Finite(x, ordinate.Span));
                }
            }
            previous = point;
        }
        return new(null, xUnit, false, new(null, ordinate.Span.Issue("SpectrumCrossingNotFound",
            "No adjacent stored points cross the requested ordinate.")));
    }

    private static Value Calculate(Node node, IReadOnlyDictionary<string, EquationPreviewInput> inputs,
        Func<Call, Value?>? spectralLeaf = null)
    {
        Value Read(Node child) => Calculate(child, inputs, spectralLeaf);
        var at = node.Span;
        switch (node)
        {
            case Constant c: return new(null, null, false, Numeric(c.Value, at));
            case Variable v:
                if (!inputs.TryGetValue(v.Name, out var input) || !input.HasValues)
                    throw Error(at, "UnboundOperand", $"Supply a local preview input for [{v.Name}].", "Pending");

                return new(input.Scope, input.Unit, input.IsResult,
                    input.Rows is null ? Numeric(input.Scalar, at) : default,
                    input.Rows?.Select(row => new Row(row.SampleId, Numeric(row.Value, at))).ToArray());
            case Unary unary:
                return Map(Read(unary.Operand), (n) =>
                    n.Value is double value ? Finite(unary.Operator == '-' ? -value : value, at) : n);
            case LogicalNot logicalNot:
                var operand = Read(logicalNot.Operand);
                if (operand.Unit is not null)
                    throw Error(at, "DimensionlessInputRequired", "Logical operations need dimensionless operands in this preview.");
                return Map(operand, number => number.Value is double value ? Flag(value == 0d) : number);
            case Binary binary:
                // A failed scratch scalar has no composed unit. Keep its own diagnostic before type checking.
                var left = Read(binary.Left);
                if (spectralLeaf is not null && left.Scalar.Issue is not null)
                    return left with { Unit = null };
                var right = Read(binary.Right);
                if (spectralLeaf is not null && right.Scalar.Issue is not null)
                    return right with { Unit = null };
                // Numeric preview still evaluates both operands; missing values must never become flags.
                var unit = binary.Operator switch
                {
                    "+" or "-" when left.Unit == right.Unit => left.Unit,
                    "*" when left.Unit is null => right.Unit,
                    "*" or "/" when right.Unit is null => left.Unit,
                    "/" when left.Unit == right.Unit => null,
                    "^" when left.Unit is null && right.Unit is null => null,
                    "^" => throw Error(at, "DimensionlessInputRequired", "Exponentiation needs dimensionless operands in this preview."),
                    "<" or "<=" or ">" or ">=" or "=" or "<>" when left.Unit == right.Unit => null,
                    "And" or "Or" when left.Unit is null && right.Unit is null => null,
                    "And" or "Or" => throw Error(at, "DimensionlessInputRequired", "Logical operations need dimensionless operands in this preview."),
                    _ => throw Error(at, "UnitMismatch", "These units cannot be combined without a defined conversion."),
                };
                return Lift(left, right, unit, at, (a, b) => binary.Operator switch
                {
                    "+" => Finite(a + b, at),
                    "-" => Finite(a - b, at),
                    "*" => Finite(a * b, at),
                    "/" when b == 0 => new(null, at.Issue("DivisionByZero", "Cannot divide by zero.")),
                    "/" => Finite(a / b, at),
                    "^" => Power(a, b, at),
                    "<" => Flag(a < b),
                    "<=" => Flag(a <= b),
                    ">" => Flag(a > b),
                    ">=" => Flag(a >= b),
                    // Only equality uses the absolute tolerance from the frozen reference.
                    "=" => Flag(Math.Abs(a - b) < 1e-9),
                    "<>" => Flag(Math.Abs(a - b) >= 1e-9),
                    "And" => Flag(a != 0d && b != 0d),
                    "Or" => Flag(a != 0d || b != 0d),
                    _ => throw new InvalidOperationException("The parser admitted an unrecognized operator."),
                });
            case Call call:
                return spectralLeaf?.Invoke(call) ?? EvaluateCall(call, Read, keepInvalidScalar: spectralLeaf is not null);
            default:
                throw new InvalidOperationException("The parser produced an unrecognized syntax node.");
        }
    }

    private static Value EvaluateCall(Call call, Func<Node, Value> read, bool keepInvalidScalar)
    {
        var at = call.Span;
        if (!NumericEquationCatalog.ByName.TryGetValue(call.Name, out var function))
            throw Error(at, "UnknownFunction", $"Unknown Equation function '{call.Name}'.");
        if (function.PreviewMaxArguments is not { } max)
            throw Error(at, "FunctionUnavailable", $"{function.Name} is not available in the offline numeric preview.", "Unsupported");
        if (call.Arguments.Length < function.SpectrumUvMinArguments || call.Arguments.Length > function.SpectrumUvMaxArguments)
            throw Error(at, "WrongArgumentCount", $"{function.Name} requires {function.SpectrumUvMinArguments}–{function.SpectrumUvMaxArguments} arguments.");
        if (call.Arguments.Length > max)
            throw Error(at, "SignatureUnavailable", $"This {function.Name} signature needs spectrum inputs.", "Unsupported");

        var args = call.Arguments.Select(read).ToArray();
        if (function.Name == "Pi") return new(null, null, false, Numeric(Math.PI, at));
        var first = args[0];
        if (function.Name is "Index" or "Yval") return SelectPosition(call, function.Name, first, args[1]);
        if (function.Name is "Correl" or "Gradient") return ReducePairs(call, first, args[1], function.Name == "Correl");
        if (function.Name is "Mean" or "SD" or "RMS")
        {
            if (keepInvalidScalar && first.Rows is null && first.Scalar.Issue is not null)
                return first;
            var numbers = (first.Rows?.Select(row => row.Number) ?? [first.Scalar])
                .Where(number => number.Value.HasValue).Select(number => number.Value!.Value).ToArray();
            if (numbers.Length < (function.Name == "SD" ? 2 : 1))
                return new(first.Scope, first.Unit, true, new(null, at.Issue("InsufficientNumericValues",
                    $"{function.Name} has too few finite input values.")));
            var output = function.Name switch
            {
                "Mean" => numbers.Average(),
                "SD" => NumericSampleDeviation(numbers),
                _ => NumericRms(numbers),
            };
            return new(first.Scope, first.Unit, true, Finite(output, at));
        }
        if (function.Name is "Min" or "Max")
            return args.Skip(1).Aggregate(first, (a, b) =>
            {
                if (a.Unit != b.Unit) throw Error(at, "UnitMismatch", $"{function.Name} inputs must have the same unit.");
                return Lift(a, b, a.Unit, at, (x, y) => Finite(function.Name == "Min" ? Math.Min(x, y) : Math.Max(x, y), at));
            });

        if (args.Any(arg => arg.Unit is not null))
            throw Error(at, "DimensionlessInputRequired", $"{function.Name} needs dimensionless input in this preview.");
        Number DomainFailure(string message) => new(null, at.Issue("InvalidNumericDomain", message));
        if (function.Name == "Log" && args.Length == 2)
            return Lift(first, args[1], null, at, (x, b) => x > 0 && b > 0 && b != 1
                ? Finite(Math.Log(x) / Math.Log(b), at) : DomainFailure("Log needs positive values and a base other than 1."));

        // Spectrum UV passes y before x; the existing numeric lift preserves sample identity and missing operands.
        if (function.Name == "Atan2")
            return Lift(first, args[1], null, at, (y, x) => Finite(Math.Atan2(y, x), at));

        return Map(first, number => number.Value is not double x ? number : function.Name switch
        {
            "Exp" => Finite(Math.Exp(x), at),
            "Log" when x > 0 => Finite(Math.Log10(x), at),
            "Ln" when x > 0 => Finite(Math.Log(x), at),
            "Sqr" => Finite(x * x, at),
            "Sqrt" when x >= 0 => Finite(Math.Sqrt(x), at),
            "Sin" => Finite(Math.Sin(x), at),
            "Sinh" => Finite(Math.Sinh(x), at),
            "Asin" => x is >= -1 and <= 1 ? Finite(Math.Asin(x), at) : DomainFailure("Asin requires a value from -1 to 1."),
            "Asinh" => Finite(Math.Asinh(x), at),
            "Cos" => Finite(Math.Cos(x), at),
            "Cosh" => Finite(Math.Cosh(x), at),
            "Acos" => x is >= -1 and <= 1 ? Finite(Math.Acos(x), at) : DomainFailure("Acos requires a value from -1 to 1."),
            "Acosh" => x >= 1 ? Finite(Math.Acosh(x), at) : DomainFailure("Acosh requires a value greater than or equal to 1."),
            "Tan" => Finite(Math.Tan(x), at),
            "Tanh" => Finite(Math.Tanh(x), at),
            "Atan" => Finite(Math.Atan(x), at),
            "Atanh" => x is > -1 and < 1 ? Finite(Math.Atanh(x), at) : DomainFailure("Atanh requires a value strictly between -1 and 1."),
            _ => DomainFailure($"{function.Name} is undefined for this input."),
        });
    }

    private static double NumericSampleDeviation(double[] numbers)
    {
        // Center first to preserve small differences between large neighboring values.
        var origin = numbers[0];
        var offsets = Array.ConvertAll(numbers, value => value - origin);
        var scale = offsets.Max(value => Math.Abs(value));
        if (scale == 0) return 0;

        if (double.IsInfinity(scale))
        {
            // Subtracting opposite near-limit values can overflow even when SD is representable.
            scale = numbers.Max(value => Math.Abs(value));
            for (var i = 0; i < offsets.Length; i++)
                offsets[i] = numbers[i] / scale;
        }
        else
        {
            for (var i = 0; i < offsets.Length; i++)
                offsets[i] /= scale;
        }

        var mean = offsets.Average();
        return scale * Math.Sqrt(offsets.Sum(value => (value - mean) * (value - mean)) / (offsets.Length - 1));
    }

    private static double NumericRms(double[] numbers)
    {
        // Scale before squaring to keep representable tiny and large results finite.
        var scale = numbers.Max(number => Math.Abs(number));
        if (scale == 0) return 0;

        return scale * Math.Sqrt(numbers.Average(number =>
        {
            var normalized = number / scale;
            return normalized * normalized;
        }));
    }

    private static Value SelectPosition(Call call, string function, Value series, Value position)
    {
        if (series.Rows is not { } rows) throw SeriesRequired(call, 0);
        var positionAt = call.Arguments[1].Span;
        if (position.Rows is not null)
            throw Error(positionAt, "ScalarPositionRequired", $"{function} requires one scalar position.", "Unsupported");
        if (position.Unit is not null)
            throw Error(positionAt, "DimensionlessInputRequired", $"{function} position must be unitless.");

        Value Result(Number number) => new(series.Scope, series.Unit, true, number);
        if (position.Scalar.Value is not double value) return Result(position.Scalar);
        var index = RoundedPositionIndex(value, rows.Length);
        return Result(index is int i ? rows[i].Number :
            new(null, positionAt.Issue("IndexOutOfRange", "The rounded position is outside the supplied series.")));
    }

    private static int? RoundedPositionIndex(double value, int count)
    {
        if (value < 0.5 || value >= count + 0.5) return null;

        // Match Math.round's ties toward +infinity without rounding x + .5 in binary64.
        var floor = Math.Floor(value);
        return (int)floor + (value - floor >= .5 ? 1 : 0) - 1;
    }

    private static Value ReducePairs(Call call, Value left, Value right, bool correlation)
    {
        if (left.Rows is not { } leftRows) throw SeriesRequired(call, 0);
        if (right.Rows is not { } rightRows) throw SeriesRequired(call, 1);
        if (left.Unit is not null || right.Unit is not null)
            throw Error(call.Arguments[left.Unit is not null ? 0 : 1].Span, "DimensionlessInputRequired",
                "Paired numeric preview inputs must be unitless.");

        var at = call.Span;
        if (left.Scope != right.Scope && (left.Scope, right.Scope) is not (("All", "Sample") or ("Sample", "All")))
            throw Error(at, "IncompatibleScopes", "Paired series require the same scope, or All and Sample.", "Pending");

        var useRightOrder = left.Scope == "All" && right.Scope == "Sample";
        var byId = (useRightOrder ? leftRows : rightRows).ToDictionary(row => row.Id, row => row.Number, StringComparer.Ordinal);
        var pairs = new List<(double X, double Y)>();
        // Regression does not perform arithmetic broadcast. A pair exists only when both original members are finite.
        foreach (var row in useRightOrder ? rightRows : leftRows)
            if (row.Number.Value is double value && byId.TryGetValue(row.Id, out var other) && other.Value is double paired)
                pairs.Add(useRightOrder ? (paired, value) : (value, paired));

        Value Result(Number number) => new(MergeScope(left.Scope, right.Scope), null, true, number);
        if (pairs.Count < 2)
            return Result(new(null, at.Issue("InsufficientNumericPairs", "At least two finite pairs with the same sample IDs are required.")));
        return Result(LinearRegression(pairs, correlation, at));
    }

    private static Number LinearRegression(IReadOnlyList<(double X, double Y)> pairs, bool correlation, Span at)
    {
        var origin = pairs[0];
        // A rounded mean of repeated large values can fabricate variance. Check raw constants and
        // center finite offsets instead of summing large absolute coordinates.
        if (pairs.All(pair => pair.X == origin.X) || correlation && pairs.All(pair => pair.Y == origin.Y))
            return Undefined();
        var meanX = pairs.Average(pair => pair.X - origin.X);
        var meanY = pairs.Average(pair => pair.Y - origin.Y);
        if (!double.IsFinite(meanX) || !double.IsFinite(meanY)) return Finite(double.NaN, at);
        double xx = 0, yy = 0, xy = 0;
        foreach (var (x, y) in pairs)
        {
            var dx = (x - origin.X) - meanX;
            var dy = (y - origin.Y) - meanY;
            xx += dx * dx;
            xy += dx * dy;
            if (correlation) yy += dy * dy;
        }
        if (!double.IsFinite(xx) || !double.IsFinite(xy)) return Finite(double.NaN, at);

        // The pin uses zero at its 1e-12 fallback threshold. Refuse these undefined/near-degenerate cases
        // rather than present a plausible zero; a constant response still gives a valid zero slope.
        const double degenerationThreshold = 1e-12;
        var denominator = xx;
        if (correlation)
        {
            var varianceProduct = xx * yy;
            // Keep the pinned order for ordinary values; root each factor only to avoid product overflow.
            denominator = double.IsFinite(varianceProduct) ? Math.Sqrt(varianceProduct) : Math.Sqrt(xx) * Math.Sqrt(yy);
        }
        if (!double.IsFinite(denominator)) return Finite(double.NaN, at);
        if (denominator <= degenerationThreshold) return Undefined();
        var result = xy / denominator;
        // Finite floating-point roundoff must not produce a correlation outside its mathematical bounds.
        return Finite(correlation && double.IsFinite(result) ? Math.Clamp(result, -1d, 1d) : result, at);

        Number Undefined() => correlation
            ? new(null, at.Issue("UndefinedCorrelation", "Correlation requires both inputs to have sufficient variation."))
            : new(null, at.Issue("UndefinedGradient", "Gradient requires the x input to have sufficient variation."));
    }

    private static FormulaError SeriesRequired(Call call, int index) =>
        Error(call.Arguments[index].Span, "NumericSeriesRequired",
            "This offline signature requires an explicitly supplied numeric series.", "Unsupported");

    private static Value Map(Value input, Func<Number, Number> function) => input.Rows is null
        ? input with { Scalar = function(input.Scalar) }
        : input with { Rows = input.Rows.Select(row => new Row(row.Id, function(row.Number))).ToArray() };

    private static Value Lift(Value left, Value right, string? unit, Span at, Func<double, double, Number> function)
    {
        var isResult = left.IsResult || right.IsResult;
        Number Apply(Number a, Number b) => a.Value is not double av ? a : b.Value is not double bv ? b : function(av, bv);
        if (left.Rows is not { } aRows)
            return right.Rows is { } rs
                ? new(right.Scope, unit, isResult, default, rs.Select(row => new Row(row.Id, Apply(left.Scalar, row.Number))).ToArray())
                : new(MergeScalarScope(left.Scope, right.Scope, at), unit, isResult, Apply(left.Scalar, right.Scalar));
        if (right.Rows is not { } bRows)
            return new(left.Scope, unit, isResult, default, aRows.Select(row => new Row(row.Id, Apply(row.Number, right.Scalar))).ToArray());

        var aScope = left.Scope!;
        var bScope = right.Scope!;
        if (aScope != bScope && (aScope, bScope) is not (("All", "Sample") or ("Sample", "All")))
        {
            if (IsReference(bScope) && aScope is "Sample" or "Standard")
            {
                var reference = ReferenceMean(bRows);
                return new(aScope, unit, isResult, default, aRows.Select(row =>
                    new Row(row.Id, Apply(row.Number, reference))).ToArray());
            }
            if (IsReference(aScope) && bScope is "Sample" or "Standard")
            {
                var reference = ReferenceMean(aRows);
                return new(bScope, unit, isResult, default, bRows.Select(row =>
                    new Row(row.Id, Apply(reference, row.Number))).ToArray());
            }
            // Outside the evidenced domain combinations, never pick a scope on the caller's behalf.
            throw Error(at, "IncompatibleScopes", $"Cannot combine {aScope} and {bScope} series.", "Pending");
        }

        var a = aRows.ToDictionary(row => row.Id, row => row.Number, StringComparer.Ordinal);
        var b = bRows.ToDictionary(row => row.Id, row => row.Number, StringComparer.Ordinal);
        var keys = aScope == "All" && bScope != "All" ? bRows.Select(row => row.Id) :
            bScope == "All" && aScope != "All" ? aRows.Select(row => row.Id) :
            aRows.Select(row => row.Id).Where(b.ContainsKey);
        var missing = new Number(null, at.Issue("MissingSampleValue", "This sample ID has no value on the other side."));
        var rows = keys.Select(id => new Row(id, Apply(a.GetValueOrDefault(id, missing), b.GetValueOrDefault(id, missing)))).ToArray();
        if (rows.Length == 0) throw Error(at, "NoMatchingSamples", "There are no matching samples to align.");
        return new(MergeScope(aScope, bScope), unit, isResult, default, rows);

        static bool IsReference(string scope) => scope is "Blank" or "Control";
        Number ReferenceMean(Row[] references)
        {
            var usable = references.Where(row => row.Number.Value.HasValue).Select(row => row.Number.Value!.Value).ToArray();
            return usable.Length == 0 ? new(null, at.Issue("MissingReferenceValue", "The reference group has no finite value."))
                : Finite(usable.Average(), at);
        }
    }

    private static string? MergeScope(string? left, string? right) =>
        left is null or "All" ? right ?? left : left;

    private static string? MergeScalarScope(string? left, string? right, Span at)
    {
        if (left is "Blank" or "Control") return right ?? left;
        if (right is "Blank" or "Control") return left ?? right;
        if ((left, right) is ("Sample", "Standard") or ("Standard", "Sample") or ("All", "Standard") or ("Standard", "All"))
            throw Error(at, "IncompatibleScopes", $"Cannot infer a target for {left} and {right} summaries.", "Pending");
        return MergeScope(left, right);
    }

    private sealed class Parser(string source, bool allowQuotedArguments, bool allowExtendedOperators)
    {
        private const int OrPrecedence = 0;
        private const int AndPrecedence = 1;
        private const int ComparisonPrecedence = 2;
        private const int PowerPrecedence = 5;
        private int position;
        private int nodes;
        private char Current => position < source.Length ? source[position] : '\0';
        private Span Here => new(position, position < source.Length ? 1 : 0);

        public Node Read()
        {
            if (source.Length > 512) throw Error(new(512, source.Length - 512), "FormulaTooLong", "Use at most 512 characters.");
            White();
            if (position == source.Length) throw Error(Here, "EmptyFormula", "Enter an Equation formula.", "Pending");
            var result = Expression(0, 0);
            if (position != source.Length) throw Unexpected();
            return result;
        }

        private Node Expression(int min, int depth)
        {
            if (depth > 32) throw Error(Here, "FormulaTooDeep", "Use at most 32 levels of nesting.");
            White();
            var left = Atom(depth);
            White();
            while (PeekOperator() is var op && op.Precedence >= min)
            {
                var at = new Span(position, op.Text.Length);
                position += op.Text.Length;
                var right = Expression(op.Text == "^" ? op.Precedence : op.Precedence + 1, depth + 1);
                left = Make(new Binary(op.Text, left, right, at));
                White();
            }
            return left;
        }

        private (string Text, int Precedence) PeekOperator()
        {
            var next = position + 1 < source.Length ? source[position + 1] : '\0';
            return Current switch
            {
                '+' => ("+", 3),
                '-' => ("-", 3),
                '*' => ("*", 4),
                '/' => ("/", 4),
                '^' when allowExtendedOperators => ("^", PowerPrecedence),
                '<' when allowExtendedOperators && next == '=' => ("<=", ComparisonPrecedence),
                '<' when allowExtendedOperators && next == '>' => ("<>", ComparisonPrecedence),
                '>' when allowExtendedOperators && next == '=' => (">=", ComparisonPrecedence),
                '<' when allowExtendedOperators => ("<", ComparisonPrecedence),
                '>' when allowExtendedOperators => (">", ComparisonPrecedence),
                '=' when allowExtendedOperators => ("=", ComparisonPrecedence),
                'A' or 'a' when allowExtendedOperators && AtKeyword("And") => ("And", AndPrecedence),
                'O' or 'o' when allowExtendedOperators && AtKeyword("Or") => ("Or", OrPrecedence),
                _ => ("", -1),
            };
        }

        private bool AtKeyword(string keyword)
        {
            if (!source.AsSpan(position).StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) return false;
            var end = position + keyword.Length;
            // As in the pinned lexer, a keyword cannot be an identifier prefix.
            return end == source.Length || !(char.IsAsciiLetterOrDigit(source[end]) || source[end] is '_' or '.');
        }

        private Node Atom(int depth)
        {
            var at = Here;
            const string notKeyword = "Not";
            if (allowExtendedOperators && (Current is 'N' or 'n') && AtKeyword(notKeyword))
            {
                var keywordSpan = new Span(position, notKeyword.Length);
                position += notKeyword.Length;
                return Make(new LogicalNot(Expression(PowerPrecedence + 1, depth + 1), keywordSpan));
            }
            switch (Current)
            {
                case '+' or '-':
                    var op = source[position++];
                    // The pinned numeric grammar binds unary signs more tightly than right-associated power.
                    return Make(new Unary(op, Expression(PowerPrecedence + 1, depth + 1), at));
                case '(':
                    position++;
                    var group = Expression(0, depth + 1);
                    Expect(')');
                    return group;
                case '[':
                    var start = ++position;
                    while (position < source.Length && Current != ']')
                    {
                        if (Current == '[' || char.IsControl(Current)) throw Unexpected();
                        position++;
                    }
                    var name = source[start..position].Trim();
                    Expect(']');
                    var span = new Span(at.Start, position - at.Start);
                    if (name.Length == 0) throw Error(span, "MissingOperandName", "Enter an operand name inside brackets.");
                    return Make(new Variable(name, span));
            }
            if (char.IsAsciiDigit(Current) || Current == '.') return Literal();
            if (char.IsAsciiLetter(Current))
            {
                position++;
                while (char.IsAsciiLetterOrDigit(Current) || Current == '_') position++;
                var name = source[at.Start..position];
                var span = new Span(at.Start, name.Length);
                White();
                if (Current != '(')
                    throw Error(span, "ExpectedFunctionCall", "Call a function with parentheses or put an operand name in brackets.");
                position++;
                White();
                var args = new List<Node>();
                if (Current != ')')
                    do
                    {
                        if (args.Count == 16)
                            throw Error(Here, "TooManyFunctionArguments", "Use up to 16 function arguments.");
                        White();
                        // Quoted text is limited to a scratch spectrum label or MetaD's field; numeric formulas stay unchanged.
                        var metadataKey = args.Count == 1 && string.Equals(name, "MetaD", StringComparison.OrdinalIgnoreCase);
                        args.Add(allowQuotedArguments && (args.Count == 0 || metadataKey) && Current is '\'' or '"'
                            ? ReadQuotedText(metadataKey)
                            : Expression(0, depth + 1));
                        White();
                        if (Current != ',') break;
                        position++;
                    } while (true);
                Expect(')');
                return Make(new Call(name, args.ToArray(), span));
            }
            throw Unexpected();
        }

        private Node ReadQuotedText(bool metadataKey)
        {
            var start = position;
            var quote = source[position++];
            var key = new StringBuilder();
            while (position < source.Length)
            {
                var ch = source[position++];
                if (ch == quote) return Make(new QuotedText(key.ToString(), new(start, position - start)));
                // The pinned tokenizer decodes a backslash followed by any single character.
                key.Append(ch == '\\' && position < source.Length ? source[position++] : ch);
            }
            throw metadataKey
                ? Error(new(start, position - start), "UnterminatedMetadataKey", "Close the quoted geometry key.")
                : Error(new(start, position - start), "UnterminatedSpectrumLabel", "Close the quoted spectrum label.");
        }

        private Node Literal()
        {
            var start = position;
            while (char.IsAsciiDigit(Current)) position++;
            if (Current == '.')
            {
                position++;
                while (char.IsAsciiDigit(Current)) position++;
            }
            if (Current is 'e' or 'E')
            {
                position++;
                if (Current is '+' or '-') position++;
                while (char.IsAsciiDigit(Current)) position++;
            }
            var span = new Span(start, position - start);
            if (!double.TryParse(source.AsSpan(start, span.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
                !double.IsFinite(number))
                throw Error(span, "InvalidNumber", "Use a finite number with a decimal point.");
            return Make(new Constant(number, span));
        }

        private void White() { while (position < source.Length && char.IsWhiteSpace(Current)) position++; }

        private void Expect(char token)
        {
            White();
            if (Current != token) throw Unexpected($"Expected '{token}'.");
            position++;
        }

        private Node Make(Node node) => ++nodes <= 160 ? node :
            throw Error(node.Span, "FormulaTooComplex", "Use at most 160 formula terms.");

        private FormulaError Unexpected(string message = "Unexpected formula character.") =>
            (!allowExtendedOperators && (Current is '^' or '<' or '>' or '=')) || Current is '\'' or '"'
                ? Error(Here, "SyntaxUnavailable", "This syntax is not available in the offline numeric preview.", "Unsupported")
                : Error(Here, "UnexpectedToken", message);
    }
}
