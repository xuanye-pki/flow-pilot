using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Domain;

internal static class WorkflowFormulas
{
    public const int FormatVersion = 2;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
    };

    public static WorkflowFormula? Read(JsonElement config)
    {
        try
        {
            var formula = config.Deserialize<WorkflowFormula>(Json);
            if (formula is null || formula.SpectrumName.Contains('\0') ||
                formula.NumericVariables.Any(v => v is null || v.Type != "number" ||
                    v.Name.Contains('\0') || v.Unit?.Contains('\0') == true) ||
                formula.Steps.Any(s => s is null || s.Name.Contains('\0') ||
                    s.Expression.Contains('\0') || s.Unit?.Contains('\0') == true))
                return null;

            return formula with
            {
                NumericVariables = formula.NumericVariables.Select(v => v with { Unit = Unit(v.Unit) }).ToArray(),
                Steps = formula.Steps.Select(s => s with { Unit = Unit(s.Unit) }).ToArray(),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static WorkflowDefinition Normalize(WorkflowDefinition definition,
        IReadOnlyDictionary<string, WorkflowFormula> formulas) =>
        definition with
        {
            Nodes = definition.Nodes.Select(node => formulas.TryGetValue(node.Id, out var formula)
                ? node with { Config = JsonSerializer.SerializeToElement(formula, Json) }
                : node).ToArray(),
        };

    public static IEnumerable<WorkflowIssue> CheckSampleFields(IReadOnlyDictionary<string, WorkflowFormula> formulas)
    {
        var declarations = formulas.SelectMany(pair => pair.Value.NumericVariables
            .Select((variable, i) => (NodeId: pair.Key, Variable: variable, Row: i + 2)));
        foreach (var group in declarations.GroupBy(d => d.Variable.Name, StringComparer.Ordinal))
        {
            if (!group.Select(d => d.NodeId).Distinct().Skip(1).Any() ||
                !group.Select(d => (d.Variable.Type, d.Variable.Unit)).Distinct().Skip(1).Any())
                continue;

            var field = group.Select(d => d.Variable.Type).Distinct(StringComparer.Ordinal).Skip(1).Any() ? "type" : "unit";
            foreach (var declaration in group)
                yield return new("SampleFieldConflict", $"样品行字段 [{group.Key}] 的类型或单位不一致。",
                    declaration.NodeId, VariableRow: declaration.Row, Field: field);
        }
    }

    public static WorkflowProcessingConfigSnapshot Freeze(string definitionId, string nodeId, WorkflowFormula formula,
        WorkflowPortReference source, WorkflowFormulaAnalysis analysis, WorkflowProcessingMethodBinding? methodBinding = null)
    {
        var spectrum = new WorkflowSpectrumDeclaration(formula.SpectrumName, "spectrum", analysis.SpectrumUnit!, source);
        return new(FormatVersion, $"workflow/{definitionId}/{nodeId}", Revision(spectrum, formula), spectrum,
            formula.NumericVariables, formula.Steps, analysis.NumericPolicy, analysis.ProcessorId, analysis.ProcessorVersion,
            analysis.ParserVersion, analysis.ExpressionSemanticsVersion, analysis.Functions, methodBinding);
    }

    private static string Revision(WorkflowSpectrumDeclaration spectrum, WorkflowFormula formula)
    {
        // Length-prefixed UTF-8 fields and explicit null markers avoid ambiguities and JSON encoder dependencies.
        using var buffer = new MemoryStream();
        using var content = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        content.Write("workflow-formula/v1");
        content.Write(spectrum.Name);
        content.Write(spectrum.Type);
        content.Write(spectrum.Unit);
        content.Write(spectrum.Source.NodeId);
        content.Write(spectrum.Source.PortId);
        content.Write(formula.NumericVariables.Count);
        foreach (var variable in formula.NumericVariables.OrderBy(v => v.Name, StringComparer.Ordinal))
        {
            content.Write(variable.Name);
            content.Write(variable.Type);
            WriteUnit(variable.Unit);
        }
        content.Write(formula.Steps.Count);
        foreach (var step in formula.Steps)
        {
            content.Write(step.Name);
            content.Write(step.Expression);
            WriteUnit(step.Unit);
            content.Write(step.RegisterResult);
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));

        void WriteUnit(string? unit)
        {
            content.Write(unit is not null);
            if (unit is not null) content.Write(unit);
        }
    }

    private static string? Unit(string? unit) => string.IsNullOrWhiteSpace(unit) ? null : unit.Trim();
}
