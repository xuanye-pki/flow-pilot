using System.Collections.Frozen;
using FlowPilot.Modules.ScientificProcessing.Contracts;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class FunctionRegistry(IEnumerable<TrustedFunction> functions)
{
    internal static readonly FrozenSet<string> PlannedFunctions = new[]
    {
        "Smooth", "Derivative", "YMax", "YMin", "XYMax", "XYMin", "Area", "Height",
        "PeakX", "XVal", "Npts", "Interval", "Start", "End", "If",
    }.ToFrozenSet(StringComparer.Ordinal);

    internal static readonly FunctionRegistry ScalarFunctions = new([
        new("abs", "1", 1, a => Math.Abs(a[0])),
        new("sqrt", "1", 1, a => Math.Sqrt(a[0])),
        new("ln", "1", 1, a => Math.Log(a[0])),
        new("log", "1", 1, a => Math.Log10(a[0])),
        new("exp", "1", 1, a => Math.Exp(a[0])),
        new("min", "1", 2, a => Math.Min(a[0], a[1])),
        new("max", "1", 2, a => Math.Max(a[0], a[1])),
    ]);

    internal static readonly FunctionRegistry FormulaFunctions = new([
        ..ScalarFunctions.bySignature.Values,
        new("YVal", "1", 1, null, (spectrum, x) => spectrum.Read(x)),
        new("YVal", "1", 2, null, (spectrum, x) => spectrum.Read(x)),
    ]);

    public bool Contains(string name) => bySignature.Keys.Any(key => key.Name == name);
    public TrustedFunction? Find(string name, int arity) => bySignature.GetValueOrDefault((name, arity));

    private readonly FrozenDictionary<(string Name, int Arity), TrustedFunction> bySignature =
        functions.ToFrozenDictionary(function => (function.Name, function.Arity));

    public TrustedFunction Resolve(string name, int arity)
    {
        return Find(name, arity) ??
            throw new ExpressionEvaluationException($"Function '{name}' with {arity} arguments is not registered.");
    }

    public TrustedFunction? ResolveVersion(string name, int arity, string version) =>
        Find(name, arity) is { } function && function.Version == version ? function : null;
}

internal sealed record TrustedFunction(
    string Name,
    string Version,
    int Arity,
    Func<ReadOnlySpan<double>, double>? Evaluate,
    Func<ExactSpectrum, double, double>? EvaluateSpectrum = null);

internal sealed class ExactSpectrum(IReadOnlyList<double> coordinates, IReadOnlyList<double> values, FormulaSpectrum? phoenixGrid = null)
{
    public double Read(double x)
    {
        // Encode only an exact nominal grid point, never a nearby coordinate or a recorded value.
        var coordinate = phoenixGrid?.ContainsSample(x) == true ? (double)(float)x : x;
        var found = -1;
        for (var index = 0; index < coordinates.Count; index++)
        {
            if (coordinates[index] != coordinate) continue;
            if (found >= 0)
                throw new InvalidDataException($"正式原谱在 {x} nm 处存在重复采样点。");
            found = index;
        }
        if (found < 0)
            throw new InvalidDataException($"正式原谱缺少 {x} nm 处的采样点。");
        var value = values[found];
        return double.IsFinite(value) ? value : throw new InvalidDataException($"正式原谱在 {x} nm 处的读数非有限。");
    }
}
