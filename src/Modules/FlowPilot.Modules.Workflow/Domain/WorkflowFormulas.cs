using System.Text.Json;
using System.Text.Json.Serialization;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Domain;

internal static class WorkflowFormulas
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
    };

    public static bool TryRead(JsonElement config, out WorkflowFormula? formula)
    {
        try
        {
            formula = config.Deserialize<WorkflowFormula>(Json);
            return formula is not null && !formula.SpectrumName.Contains('\0') &&
                formula.NumericVariables.All(v => v is not null && v.Type == "number" &&
                    !v.Name.Contains('\0') && v.Unit?.Contains('\0') != true) &&
                formula.Steps.All(s => s is not null && !s.Name.Contains('\0') &&
                    !s.Expression.Contains('\0') && s.Unit?.Contains('\0') != true);
        }
        catch (JsonException)
        {
            formula = null;
            return false;
        }
    }

    public static WorkflowDefinition Normalize(WorkflowDefinition definition) =>
        definition with
        {
            Nodes = definition.Nodes.Select(node =>
            {
                if (node.TypeId != ChiantiWorkflow.Processing || node.Config.TryGetProperty("configId", out _))
                    return node;

                var formula = Read(node);
                return node with { Config = JsonSerializer.SerializeToElement(formula, Json) };
            }).ToArray(),
        };

    public static WorkflowFormula Read(WorkflowNode node)
    {
        var formula = node.Config.Deserialize<WorkflowFormula>(Json)!;
        return formula with
        {
            NumericVariables = formula.NumericVariables.Select(v => v with { Unit = Unit(v.Unit) }).ToArray(),
            Steps = formula.Steps.Select(s => s with { Unit = Unit(s.Unit) }).ToArray(),
        };
    }

    public static IEnumerable<WorkflowIssue> CheckSampleFields(IReadOnlyDictionary<string, WorkflowFormula> formulas)
    {
        var declarations = formulas.SelectMany(pair => pair.Value.NumericVariables
            .Select((variable, i) => (NodeId: pair.Key, Variable: variable, Row: i + 2)));
        foreach (var group in declarations.GroupBy(d => d.Variable.Name, StringComparer.Ordinal))
        {
            if (!group.Select(d => d.NodeId).Distinct().Skip(1).Any() ||
                !group.Select(d => d.Variable.Unit).Distinct(StringComparer.Ordinal).Skip(1).Any())
                continue;

            foreach (var declaration in group)
                yield return new("SampleFieldConflict", $"样品行字段 [{group.Key}] 的单位不一致。",
                    declaration.NodeId, VariableRow: declaration.Row, Field: "unit");
        }
    }

    private static string? Unit(string? unit) => string.IsNullOrWhiteSpace(unit) ? null : unit;
}
