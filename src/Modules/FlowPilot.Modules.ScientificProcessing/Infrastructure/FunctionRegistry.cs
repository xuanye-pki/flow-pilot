using System.Collections.Frozen;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class FunctionRegistry(IEnumerable<TrustedFunction> functions)
{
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
