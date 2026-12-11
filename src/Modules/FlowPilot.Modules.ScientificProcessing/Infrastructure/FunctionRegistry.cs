using System.Collections.Frozen;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class FunctionRegistry(IEnumerable<TrustedFunction> functions)
{
    internal const string YValVersion = "1";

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

    public TrustedFunction? Find(string name) => byName.GetValueOrDefault(name);

    private readonly FrozenDictionary<string, TrustedFunction> byName =
        functions.ToFrozenDictionary(function => function.Name, StringComparer.Ordinal);

    public TrustedFunction Resolve(string name, int arity)
    {
        if (!byName.TryGetValue(name, out var function))
        {
            throw new ExpressionEvaluationException($"Function '{name}' is not registered.");
        }

        if (function.Arity != arity)
        {
            throw new ExpressionEvaluationException($"Function '{name}' requires {function.Arity} arguments.");
        }

        return function;
    }

    public TrustedFunction? ResolveVersion(string name, int arity, string version) =>
        byName.TryGetValue(name, out var function) && function.Arity == arity && function.Version == version ? function : null;
}

internal sealed record TrustedFunction(
    string Name,
    string Version,
    int Arity,
    Func<ReadOnlySpan<double>, double> Evaluate);
