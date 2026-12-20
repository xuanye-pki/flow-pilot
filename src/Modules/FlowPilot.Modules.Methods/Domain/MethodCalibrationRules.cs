using System.Globalization;
using System.Text.RegularExpressions;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static partial class MethodCalibrationRules
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    [GeneratedRegex(@"^[+-]?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex CompleteDecimal();

    // Preserve text, but use only finite, non-rounded decimal input in the fit basis. This
    // also rejects a value whose binary conversion would silently turn it into zero.
    internal static bool ReadDecimal(string? raw, out decimal value)
    {
        value = 0;
        if (raw is not { Length: > 0 and <= 64 } || !CompleteDecimal().IsMatch(raw) ||
            !decimal.TryParse(raw, NumberStyles.Float, Invariant, out value)) return false;
        var exponentAt = raw.IndexOfAny(['e', 'E']);
        var significand = exponentAt < 0 ? raw : raw[..exponentAt];
        var point = significand.IndexOf('.');
        var fraction = point < 0 ? 0 : significand.Length - point - 1;
        var digits = significand.TrimStart('+', '-').Replace(".", "").TrimStart('0');
        if (digits.Length == 0) return value == 0;
        if (value == 0) return false;
        var exponent = 0;
        if (exponentAt >= 0 && !int.TryParse(raw[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, Invariant, out exponent))
            return false;
        var significant = digits.TrimEnd('0');
        var scale = (long)fraction - exponent - (digits.Length - significant.Length);
        return scale <= 28 && significant.Length <= 29 &&
            (significant.Length < 29 || string.CompareOrdinal(significant, "79228162514264337593543950335") <= 0);
    }

    public static void Validate(MethodCalibrationSettings calibration, IReadOnlyList<MethodSampleTemplateRow> standards,
        List<MethodValidationIssue> issues)
    {
        void Check(bool valid, string field, string message)
        {
            if (!valid) issues.Add(new("configuration.calibration." + field, "InvalidMethodCalibration", message));
        }

        Check(calibration.Type is "MultiStandard" or "SingleStandard" or "Factor" or "SlopeIntercept", "type", "请选择校准类型。");
        Check(calibration.CurveType is "Linear" or "Quadratic" or "Cubic", "curveType", "请选择曲线拟合类型。");
        Check(ReadDecimal(calibration.Factor, out var factor) && (calibration.Type != "Factor" || factor != 0),
            "factor", "因子必须为有效数值，启用时不能为 0。");
        Check(ReadDecimal(calibration.Slope, out var slope) && (calibration.Type != "SlopeIntercept" || slope != 0),
            "slope", "斜率必须为有效数值，启用时不能为 0。");
        Check(ReadDecimal(calibration.Intercept, out _), "intercept", "请输入有效截距。");
        Check(calibration.RecalDays is >= 1 and <= 365, "recalDays", "重校准周期须为 1–365 天。");
        Check(ReadDecimal(calibration.R2Limit, out var r2) && r2 is > 0 and <= 1, "r2Limit", "R² 阈值必须大于 0 且不超过 1。");
        Check(ReadDecimal(calibration.StandardTolerance, out var std) && std > 0, "standardTolerance", "标准容差必须大于 0%。");
        Check(ReadDecimal(calibration.ControlTolerance, out var ctl) && ctl > 0, "controlTolerance", "质控容差必须大于 0%。");
        Check(calibration.StandardLevel is null || ReadDecimal(calibration.StandardLevel, out var level) && level > 0,
            "standardLevel", "请选择有效的正浓度标准水平。");
        if (calibration.Standards is null)
        {
            Check(false, "standards", "请提供标准响应列表。");
            return;
        }

        var standardIds = standards.Select(row => row.Id).ToHashSet();
        var seen = new HashSet<Guid>();
        foreach (var entry in calibration.Standards)
        {
            if (entry is null || !standardIds.Contains(entry.RowId) || !seen.Add(entry.RowId))
            {
                Check(false, "standards", "标准响应必须引用不同的现有标准样品行。");
                continue;
            }
            Check(entry.Response is null || ReadDecimal(entry.Response, out _), $"standards.{entry.RowId}.response", "请输入有效标准响应或留空。");
        }
    }

    public static MethodCalibrationPreview Preview(MethodCalibrationSettings calibration, IReadOnlyList<MethodSampleTemplateRow> rows,
        IReadOnlyDictionary<Guid, decimal>? preparedConcentrations)
    {
        var entries = calibration.Standards.ToDictionary(entry => entry.RowId);
        var standards = rows.Where(row => entries.GetValueOrDefault(row.Id)?.Excluded != true)
            .Select(row => (row.Id, X: preparedConcentrations is not null ? preparedConcentrations.TryGetValue(row.Id, out var effective) ? (decimal?)effective : null
                : ReadDecimal(row.Concentration?.Trim(), out var x) ? (decimal?)x : null,
                Y: ReadDecimal(entries.GetValueOrDefault(row.Id)?.Response, out var y) ? (double?)double.Parse(entries[row.Id].Response!, Invariant) : null))
            .ToArray();
        var single = calibration.Type == "SingleStandard";
        if (single)
        {
            var levels = standards.Where(row => row.X is > 0).Select(row => row.X!.Value).Distinct().ToArray();
            if (levels.Length == 0) return Empty("NoPositiveLevel", []);
            var level = ReadDecimal(calibration.StandardLevel, out var chosen) && levels.Contains(chosen) ? chosen : levels[0];
            standards = standards.Where(row => row.X == level).ToArray();
        }
        var points = standards.Where(row => row.X.HasValue && row.Y.HasValue)
            .Select(row => new MethodCalibrationPoint(row.Id, (double)row.X!.Value, row.Y!.Value, null)).ToArray();

        double[]? coefficients;
        if (calibration.Type == "Factor")
            coefficients = [0, 1 / double.Parse(calibration.Factor, Invariant)];
        else if (calibration.Type == "SlopeIntercept")
            coefficients = [double.Parse(calibration.Intercept, Invariant), double.Parse(calibration.Slope, Invariant)];
        else
        {
            if (points.Length != standards.Length) return Empty("IncompleteStandards", points);
            var degree = single ? 1 : calibration.CurveType switch { "Quadratic" => 2, "Cubic" => 3, _ => 1 };
            coefficients = FitPolynomial(points, degree, single || calibration.ForceZero);
        }
        if (coefficients is null) return Empty("InsufficientIndependentLevels", points);
        if (!coefficients.All(double.IsFinite)) return Empty("UnrepresentablePreview", points);

        double Predict(double x)
        {
            var y = 0d;
            for (var i = coefficients.Length - 1; i >= 0; i--) y = y * x + coefficients[i];
            return y;
        }
        var min = Math.Min(0, points.Length > 0 ? points.Min(point => point.Concentration) : 0);
        var max = Math.Max(0, points.Length > 0 ? points.Max(point => point.Concentration) : 0);
        if (max == 0) max = 1; // Reference offers a [0,1] viewport without measured points.
        var curve = Enumerable.Range(0, 101).Select(i =>
        {
            var x = min + (max - min) * i / 100;
            return new MethodCalibrationCoordinate(x, Predict(x));
        }).ToArray();
        var residuals = points.Select(point => point with { Residual = point.Response - Predict(point.Concentration) }).ToArray();
        if (curve.Any(point => !double.IsFinite(point.Response)) || residuals.Any(point => !double.IsFinite(point.Residual!.Value)))
            return Empty("UnrepresentablePreview", points);

        var mean = points.Length == 0 ? 0 : points.Average(point => point.Response);
        var total = points.Sum(point => Math.Pow(point.Response - mean, 2));
        var error = residuals.Sum(point => Math.Pow(point.Residual!.Value, 2));
        var rSquared = total > 0 ? 1 - error / total : double.NaN;
        double? r2 = double.IsFinite(rSquared) ? rSquared : null;
        bool? meetsLimit = null;
        if (calibration.CheckR2 && r2 is { } observed)
        {
            // The shortest round-trip spelling is the computed value's preview precision.
            // Do not first round the user's exact decimal threshold into the same double.
            ReadDecimal(calibration.R2Limit, out var threshold);
            meetsLimit = observed >= 0 && ReadDecimal(observed.ToString("R", Invariant), out var exactObserved)
                && exactObserved >= threshold;
        }
        return new("Ready", coefficients, r2, meetsLimit, residuals, curve);

        static MethodCalibrationPreview Empty(string status, MethodCalibrationPoint[] points) =>
            new(status, null, null, null, points, []);
    }

    // Scaled QR by modified Gram-Schmidt mirrors Spectrum UV, without normal equations.
    private static double[]? FitPolynomial(MethodCalibrationPoint[] points, int degree, bool forceZero)
    {
        var first = forceZero ? 1 : 0;
        var size = degree + 1 - first;
        if (points.Length < size) return null;
        var scale = points.Max(p => Math.Abs(p.Concentration));
        if (scale == 0) return null;
        var basis = new double[size][];
        var upper = new double[size, size];
        var rhs = new double[size];
        var responses = points.Select(p => p.Response).ToArray();

        for (var j = 0; j < size; j++)
        {
            var vector = points.Select(p => Math.Pow(p.Concentration / scale, first + j)).ToArray();
            for (var k = 0; k < j; k++)
            {
                var projection = upper[k, j] = Dot(vector, basis[k]);
                for (var i = 0; i < points.Length; i++) vector[i] -= projection * basis[k][i];
            }
            var norm = upper[j, j] = Math.Sqrt(Dot(vector, vector));
            if (norm < 1e-12) return null;
            for (var i = 0; i < points.Length; i++) vector[i] /= norm;
            basis[j] = vector;
            rhs[j] = Dot(vector, responses);
        }
        var coefficients = new double[degree + 1];
        for (var i = size - 1; i >= 0; i--)
        {
            for (var j = i + 1; j < size; j++) rhs[i] -= upper[i, j] * rhs[j];
            rhs[i] /= upper[i, i];
            coefficients[first + i] = rhs[i] / Math.Pow(scale, first + i);
        }
        return coefficients;

        static double Dot(double[] left, double[] right)
        {
            var sum = 0d;
            for (var i = 0; i < left.Length; i++) sum += left[i] * right[i];
            return sum;
        }
    }
}
