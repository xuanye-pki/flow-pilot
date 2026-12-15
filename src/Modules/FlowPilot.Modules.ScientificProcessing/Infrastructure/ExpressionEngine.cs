using System.Globalization;
using System.Reflection;
using NCalc;
using NCalc.Exceptions;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class ExpressionEngine(FunctionRegistry functions)
{
    internal const int MaxFormulaLength = 512;
    internal const int MaxNodeDepth = 32;

    public static string ParserVersion { get; } = typeof(LogicalExpressionParser).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new InvalidOperationException("The expression parser assembly has no version metadata.");

    public const string SemanticsVersion = "1";

    public double Evaluate(string formula, IReadOnlyDictionary<string, double> variables,
        string? spectrumName = null, ExactSpectrum? spectrum = null) =>
        Evaluate(Parse(formula), variables, spectrumName, spectrum);

    internal double Evaluate(LogicalExpression expression, IReadOnlyDictionary<string, double> variables,
        string? spectrumName, ExactSpectrum? spectrum)
    {
        var bindings = new Dictionary<string, double>(variables.Count, StringComparer.Ordinal);
        foreach (var (name, value) in variables)
        {
            bindings.Add(name, RequireFinite(value, $"Variable '{name}'"));
        }

        return EvaluateNode(expression, new(bindings, spectrumName, spectrum), 1);
    }

    internal static LogicalExpression Parse(string formula)
    {
        if (string.IsNullOrWhiteSpace(formula) || formula.Length > MaxFormulaLength)
        {
            throw new ExpressionEvaluationException($"Formula must be between 1 and {MaxFormulaLength} characters.");
        }

        try
        {
            return LogicalExpressionParser.Parse(formula, culture: CultureInfo.InvariantCulture);
        }
        // NCalc reports malformed operator sequences without a parser location.
        catch (Exception exception) when (exception is NCalcParserException or
            InvalidOperationException { Message: "Unknown operator sequence." })
        {
            throw new ExpressionEvaluationException("Formula syntax is invalid.", exception);
        }
    }

    internal double EvaluateConstant(LogicalExpression node) => EvaluateNode(node, new(new Dictionary<string, double>(), null, null), 1);

    internal static IEnumerable<(string Name, int Arity)> FunctionSignatures(LogicalExpression node) => node switch
    {
        Function f => new[] { (f.Identifier.Name, f.Parameters.Count) }.Concat(f.Parameters.SelectMany(FunctionSignatures)),
        BinaryExpression b => FunctionSignatures(b.LeftExpression).Concat(FunctionSignatures(b.RightExpression)),
        UnaryExpression u => FunctionSignatures(u.Expression),
        _ => [],
    };

    private sealed record Bindings(IReadOnlyDictionary<string, double> Numbers, string? SpectrumName, ExactSpectrum? Spectrum);

    private double EvaluateNode(LogicalExpression node, Bindings bindings, int depth)
    {
        if (depth > MaxNodeDepth)
        {
            throw new ExpressionEvaluationException($"Formula exceeds the maximum depth of {MaxNodeDepth}.");
        }

        return node switch
        {
            ValueExpression { Value: int value } => value,
            ValueExpression { Value: long value } => value,
            ValueExpression { Value: double value } => RequireFinite(value, "Numeric literal"),
            Identifier identifier => bindings.Numbers.TryGetValue(identifier.Name, out var value)
                ? value
                : throw new ExpressionEvaluationException($"Variable '{identifier.Name}' is not bound."),
            UnaryExpression { Type: UnaryExpressionType.Positive } unary =>
                EvaluateNode(unary.Expression, bindings, depth + 1),
            UnaryExpression { Type: UnaryExpressionType.Negate } unary =>
                -EvaluateNode(unary.Expression, bindings, depth + 1),
            BinaryExpression binary => EvaluateBinary(binary, bindings, depth),
            Function function => EvaluateFunction(function, bindings, depth),
            _ => throw new ExpressionEvaluationException("Formula uses unsupported syntax or a nonnumeric literal."),
        };
    }

    private double EvaluateBinary(BinaryExpression node, Bindings bindings, int depth)
    {
        if (node.Type is not (BinaryExpressionType.Plus or BinaryExpressionType.Minus or BinaryExpressionType.Times or BinaryExpressionType.Div))
        {
            throw new ExpressionEvaluationException($"Operator '{node.Type}' is not supported.");
        }

        var left = EvaluateNode(node.LeftExpression, bindings, depth + 1);
        var right = EvaluateNode(node.RightExpression, bindings, depth + 1);
        var result = node.Type switch
        {
            BinaryExpressionType.Plus => left + right,
            BinaryExpressionType.Minus => left - right,
            BinaryExpressionType.Times => left * right,
            _ when right == 0 => throw new ExpressionEvaluationException("Division by zero is not allowed."),
            _ => left / right,
        };

        return RequireFinite(result, $"Operator '{node.Type}'");
    }

    private double EvaluateFunction(Function node, Bindings bindings, int depth)
    {
        var function = functions.Resolve(node.Identifier.Name, node.Parameters.Count);
        if (function.EvaluateSpectrum is { } evaluateSpectrum)
        {
            if (bindings.Spectrum is null || (function.Arity == 2 &&
                (node.Parameters[0] is not Identifier input || input.Name != bindings.SpectrumName)))
                throw new ExpressionEvaluationException($"Function '{function.Name}' requires the predefined input spectrum.");
            var x = EvaluateNode(node.Parameters[function.Arity - 1], bindings, depth + 1);
            return RequireFinite(evaluateSpectrum(bindings.Spectrum, x), $"Function '{function.Name}'");
        }

        var arguments = new double[node.Parameters.Count];
        for (var i = 0; i < arguments.Length; i++)
        {
            arguments[i] = EvaluateNode(node.Parameters[i], bindings, depth + 1);
        }

        try
        {
            return RequireFinite(function.Evaluate!(arguments), $"Function '{function.Name}'");
        }
        catch (ArithmeticException exception)
        {
            throw new ExpressionEvaluationException($"Function '{function.Name}' failed.", exception);
        }
    }

    private static double RequireFinite(double value, string source) => double.IsFinite(value)
        ? value
        : throw new ExpressionEvaluationException($"{source} must produce a finite number.");
}

internal sealed class ExpressionEvaluationException(string message, Exception? innerException = null)
    : Exception(message, innerException);
