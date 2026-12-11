using System.Text.RegularExpressions;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using NCalc;

namespace FlowPilot.Modules.ScientificProcessing.Infrastructure;

internal sealed class FormulaValidator(string spectrumName, FormulaSpectrum? spectrum)
{
    private readonly Dictionary<string, int> definitions = new(StringComparer.Ordinal);
    private readonly List<FormulaDiagnostic> issues = [];
    private readonly HashSet<FunctionVersion> usedFunctions = [];

    public IReadOnlyList<FunctionVersion> UsedFunctions =>
        usedFunctions.OrderBy(f => f.Name, StringComparer.Ordinal).ThenBy(f => f.Arity).ToArray();

    public IReadOnlyList<FormulaDiagnostic> Validate(IReadOnlyList<string> numericNames, IReadOnlyList<FormulaStep> steps)
    {
        Declare(spectrumName, null, 1);
        if (spectrum is null)
            issues.Add(new("SpectrumRequired", "请将光谱绑定到上游采集节点的已发布方法。", "binding", VariableRow: 1));

        for (var i = 0; i < numericNames.Count; i++)
            Declare(numericNames[i], null, i + 2);
        for (var i = 0; i < steps.Count; i++)
            Declare(steps[i].Name, i + 1, null);
        for (var i = 0; i < steps.Count; i++)
            CheckStep(steps[i], i + 1);
        if (!steps.Any(s => s.RegisterResult))
            issues.Add(new("ResultRequired", "至少将一个步骤登记为结果。", "registerResult", steps.Count > 0 ? 1 : null));
        return issues;
    }

    private void Declare(string name, int? step, int? row)
    {
        if (!Regex.IsMatch(name, @"\A[\p{L}_][\p{L}\p{Nd}_]*\z"))
            issues.Add(new("InvalidVariableName", "变量名须以字母或下划线开头，仅含字母、数字和下划线。", "name", step, row));
        else if (!definitions.TryAdd(name, step ?? 0))
            issues.Add(new("DuplicateVariable", $"变量 [{name}] 已定义。", "name", step, row));
    }

    private void CheckStep(FormulaStep step, int number)
    {
        var text = step.Expression;
        if (text.Length > ExpressionEngine.MaxFormulaLength)
        {
            issues.Add(new("ExpressionLimit", $"表达式不得超过 {ExpressionEngine.MaxFormulaLength} 个字符。",
                "expression", number, Start: ExpressionEngine.MaxFormulaLength, Length: text.Length - ExpressionEngine.MaxFormulaLength));
            return;
        }

        try
        {
            var root = ExpressionEngine.Parse(text);
            new StepCheck(text, definitions, spectrumName, spectrum, number, usedFunctions).Visit(root);
            if (root is Function { Identifier.Name: "YVal" } && spectrum is not null &&
                !string.IsNullOrWhiteSpace(step.Unit) && step.Unit != spectrum.Unit)
                issues.Add(new("UnitMismatch", $"取点单位应为 {spectrum.Unit}。", "unit", number));
        }
        catch (StepError error)
        {
            issues.Add(new(error.Code, error.Message, "expression", number, Start: error.Start, Length: error.Length));
        }
        catch (ExpressionEvaluationException error)
        {
            var start = SyntaxOffset(text, error.InnerException?.Message);
            issues.Add(new("InvalidExpression", "检查表达式语法。", "expression", number,
                Start: start, Length: start < text.Length ? 1 : 0));
        }
    }

    // NCalc reports a one-based (line:column) in parser errors, but its AST carries no spans.
    private static int SyntaxOffset(string text, string? message)
    {
        var match = Regex.Match(message ?? "", @"\((\d+):(\d+)\)");
        if (!match.Success)
        {
            var sequence = Regex.Match(text, @"[+*/-]\s*([*/])");
            return sequence.Success ? sequence.Groups[1].Index : text.Length;
        }
        var line = int.Parse(match.Groups[1].Value);
        var offset = text.Split('\n').Take(line - 1).Sum(s => s.Length + 1);
        return Math.Clamp(offset + int.Parse(match.Groups[2].Value) - 1, 0, text.Length);
    }

    private sealed class StepError(string code, string message, int start, int length) : Exception(message)
    {
        public string Code => code;
        public int Start => start;
        public int Length => length;
    }

    private sealed class StepCheck(string text, IReadOnlyDictionary<string, int> definitions,
        string spectrumName, FormulaSpectrum? spectrum, int number, HashSet<FunctionVersion> usedFunctions)
    {
        private static readonly ExpressionEngine Engine = new(FunctionRegistry.ScalarFunctions);
        private int cursor;

        // Visit operands in source order so repeated references have distinct locations.
        // Return true only for constant scalar subtrees, safe to evaluate without sample inputs.
        public bool Visit(LogicalExpression node, int depth = 1, bool arithmetic = false)
        {
            SkipDelimiters();
            if (depth > ExpressionEngine.MaxNodeDepth)
                throw Error("ExpressionLimit", $"表达式深度不得超过 {ExpressionEngine.MaxNodeDepth}。");
            switch (node)
            {
                case ValueExpression value when value.Value is int or long || value.Value is double d && double.IsFinite(d):
                    while (cursor < text.Length && (char.IsAsciiLetterOrDigit(text[cursor]) || text[cursor] == '.' ||
                        (cursor > 0 && text[cursor - 1] is 'e' or 'E' && text[cursor] is '+' or '-')))
                        cursor++;
                    return true;
                case Identifier identifier:
                    CheckReference(identifier.Name, arithmetic);
                    return false;
                case UnaryExpression { Type: UnaryExpressionType.Positive or UnaryExpressionType.Negate } unary:
                    return Visit(unary.Expression, depth + 1, true);
                case BinaryExpression { Type: BinaryExpressionType.Plus or BinaryExpressionType.Minus or
                    BinaryExpressionType.Times or BinaryExpressionType.Div } binary:
                    var left = Visit(binary.LeftExpression, depth + 1, true);
                    var right = Visit(binary.RightExpression, depth + 1, true);
                    return left && right;
                case Function function:
                    return CheckFunction(function, depth);
                default:
                    throw Error("InvalidExpression", "只支持数值、变量、四则运算和已开放的函数。");
            }
        }

        private void CheckReference(string name, bool arithmetic)
        {
            var length = name.Length + 2;
            if (!text.AsSpan(cursor).StartsWith($"[{name}]", StringComparison.Ordinal))
                throw Error("InvalidReference", "变量引用须使用方括号。", name.Length);
            if (!definitions.TryGetValue(name, out var defined))
                throw Error("UndefinedVariable", $"未定义变量 [{name}]。", length);
            if (defined == number)
                throw Error("SelfReference", $"变量 [{name}] 不能引用自身。", length);
            if (defined > number)
                throw Error("ForwardReference", $"变量 [{name}] 在第 {defined} 步定义。", length);
            if (name == spectrumName)
                throw arithmetic
                    ? Error("PlannedFunction", "光谱算术已规划、尚未开放（阶段 2）。", length)
                    : Error("SpectrumNotNumeric", "光谱变量只能用作 YVal 的第一个参数。", length);
            cursor += length;
        }

        private bool CheckFunction(Function function, int depth)
        {
            var name = function.Identifier.Name;
            var args = function.Parameters;
            if (FunctionRegistry.PlannedFunctions.Contains(name))
                throw Error("PlannedFunction", $"{name} 已规划、尚未开放（阶段 2）。", name.Length);
            var scalar = FunctionRegistry.ScalarFunctions.Find(name);
            if (name != "YVal" && scalar is null)
                throw Error("UnknownFunction", $"未开放函数 {name}。", name.Length);
            if (name == "YVal" ? args.Count is not (1 or 2) : args.Count != scalar!.Arity)
                throw Error("InvalidArity", $"{name} 的参数个数不正确。", name.Length);
            usedFunctions.Add(name == "YVal"
                ? new(name, args.Count, FunctionRegistry.YValVersion)
                : new(scalar!.Name, scalar.Arity, scalar.Version));
            cursor = text.IndexOf('(', cursor) + 1;
            if (name != "YVal")
            {
                var constant = true;
                foreach (var arg in args) constant &= Visit(arg, depth + 1);
                return constant;
            }

            if (args.Count == 2)
            {
                SkipDelimiters();
                if (args[0] is not Identifier id || id.Name != spectrumName ||
                    !text.AsSpan(cursor).StartsWith($"[{spectrumName}]", StringComparison.Ordinal))
                {
                    var argumentStart = cursor;
                    Visit(args[0], depth + 1);
                    throw new StepError("SpectrumExpected", "YVal 的第一个参数须为预定义光谱变量。",
                        argumentStart, cursor - argumentStart);
                }
                cursor += spectrumName.Length + 2;
            }

            var start = cursor;
            while (start < text.Length && (char.IsWhiteSpace(text[start]) || text[start] is ',' or ')')) start++;
            var coordinate = args[args.Count - 1];
            if (Visit(coordinate, depth + 1) && spectrum is not null)
            {
                double x;
                try { x = Engine.EvaluateConstant(coordinate); }
                catch (ExpressionEvaluationException)
                {
                    throw new StepError("InvalidCoordinate", "坐标必须为有限数值。", start, cursor - start);
                }
                if (!IsSampled(spectrum, x))
                    throw new StepError("NotSampled", "坐标不在绑定方法的采样点上。", start, cursor - start);
            }
            return false;
        }

        private static bool IsSampled(FormulaSpectrum scan, double x)
        {
            if (x < Math.Min(scan.StartNm, scan.EndNm) || x > Math.Max(scan.StartNm, scan.EndNm) ||
                scan.IntervalNm <= 0) return false;
            var index = Math.Round((x - scan.StartNm) / scan.IntervalNm);
            // Reconstruct the method's decimal grid before converting a point to binary64.
            var sampled = (decimal)scan.StartNm + (decimal)index * (decimal)scan.IntervalNm;
            return x == (double)sampled;
        }

        private void SkipDelimiters()
        {
            while (cursor < text.Length && (char.IsWhiteSpace(text[cursor]) || "()+-*/, ".Contains(text[cursor])))
                cursor++;
        }

        private StepError Error(string code, string message, int length = 1) =>
            new(code, message, cursor, Math.Min(length, text.Length - cursor));
    }
}
