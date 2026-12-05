using System.Text.Json;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Domain;

internal static class WorkflowDefinitionRules
{
    public static IReadOnlyList<WorkflowIssue> CheckDraft(SaveWorkflowDraft request)
    {
        var issues = CheckStructure(request.Definition);
        if (request.Positions is null)
        {
            issues.Add(new("InvalidPositions", "提供节点的画布位置。"));
        }
        else if (issues.Count == 0)
        {
            var nodeIds = request.Definition.Nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var (id, position) in request.Positions)
            {
                if (!nodeIds.Contains(id) || position is null || !double.IsFinite(position.X) || !double.IsFinite(position.Y))
                {
                    issues.Add(new("InvalidPosition", "画布位置须引用存在的节点并使用有限坐标。", NodeId: id));
                }
            }
        }

        return issues;
    }

    public static (WorkflowExecutionPlan? Plan, IReadOnlyList<WorkflowIssue> Issues) Compile(WorkflowDefinition definition)
    {
        var issues = CheckStructure(definition);
        if (issues.Count > 0)
        {
            return (null, issues);
        }

        if (string.IsNullOrWhiteSpace(definition.Title))
        {
            issues.Add(new("WorkflowTitleRequired", "填写工作流名称。"));
        }

        var steps = new Dictionary<string, WorkflowPlanStep>(StringComparer.Ordinal);
        foreach (var node in definition.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Title))
            {
                issues.Add(new("NodeTitleRequired", "填写节点名称。", NodeId: node.Id));
            }

            if (node.TypeVersion != ChiantiWorkflow.NodeVersion)
            {
                issues.Add(new("UnknownNodeVersion", $"此节点类型只支持 {ChiantiWorkflow.NodeVersion}。", NodeId: node.Id));
            }

            var step = CompileStep(node);
            if (step is null)
            {
                issues.Add(new("InvalidNodeParameters", $"检查「{node.Title}」的参数。", NodeId: node.Id));
            }
            else
            {
                steps.Add(node.Id, step);
            }
        }

        var order = OrderNodes(definition, issues);
        CheckBindings(definition, order, issues);
        return issues.Count == 0
            ? (new WorkflowExecutionPlan(definition.Title, order.OrderBy(pair => pair.Value).Select(pair => steps[pair.Key]).ToArray(), definition.Bindings), issues)
            : (null, issues);
    }

    private static List<WorkflowIssue> CheckStructure(WorkflowDefinition? definition)
    {
        List<WorkflowIssue> issues = [];
        if (definition is null || definition.SchemaVersion != 1 || definition.DefinitionId != ChiantiWorkflow.DefinitionId ||
            !IsDraftText(definition.Title) || definition.Nodes is null || definition.Edges is null || definition.Bindings is null)
        {
            issues.Add(new("InvalidDefinition", "提供适用于 Chianti 的第 1 版工作流定义。"));
            return issues;
        }

        var nodeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in definition.Nodes)
        {
            if (node is null || string.IsNullOrWhiteSpace(node.Id) || node.Id.Contains('\0') || !nodeIds.Add(node.Id))
            {
                issues.Add(new("InvalidNodeId", "每个节点须有唯一标识。", NodeId: node?.Id));
            }
            else if (!ChiantiWorkflow.NodeTypes.Contains(node.TypeId))
            {
                issues.Add(new("UnknownNodeType", "此工作流不支持该节点类型。", NodeId: node.Id));
            }
            else if (!IsDraftText(node.Title) || string.IsNullOrWhiteSpace(node.TypeVersion) || node.TypeVersion.Contains('\0') ||
                !HasConfigShape(node))
            {
                issues.Add(new("InvalidNodeParameters", "提供节点名称、类型版本及匹配的参数字段。", NodeId: node.Id));
            }
        }

        var edgeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edge in definition.Edges)
        {
            if (edge is null || string.IsNullOrWhiteSpace(edge.Id) || edge.Id.Contains('\0') || !edgeIds.Add(edge.Id))
            {
                issues.Add(new("InvalidEdgeId", "每条控制边须有唯一标识。", EdgeId: edge?.Id));
            }
            else if (!nodeIds.Contains(edge.Source) || !nodeIds.Contains(edge.Target))
            {
                issues.Add(new("UnknownEdgeNode", "控制边须连接存在的节点。", EdgeId: edge.Id));
            }
        }

        foreach (var binding in definition.Bindings)
        {
            if (binding?.From is null || binding.To is null ||
                !nodeIds.Contains(binding.From.NodeId) || !nodeIds.Contains(binding.To.NodeId) ||
                string.IsNullOrWhiteSpace(binding.From.PortId) || binding.From.PortId.Contains('\0') ||
                string.IsNullOrWhiteSpace(binding.To.PortId) || binding.To.PortId.Contains('\0'))
            {
                issues.Add(new("InvalidBindingReference", "绑定须引用存在的节点和端口。", Binding: binding));
            }
        }

        return issues;
    }

    private static bool IsDraftText(string? value) => value is not null && !value.Contains('\0');

    private static bool HasConfigShape(WorkflowNode node)
    {
        if (node.Config.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return node.TypeId switch
        {
            ChiantiWorkflow.Manual => HasFields(node.Config, ("instruction", JsonValueKind.String)),
            ChiantiWorkflow.Scan => node.Config.TryGetProperty("speedCode", out _)
                ? HasFields(node.Config, ("startNm", JsonValueKind.Number), ("endNm", JsonValueKind.Number),
                    ("intervalNm", JsonValueKind.Number), ("speedCode", JsonValueKind.Number))
                : HasFields(node.Config, ("startNm", JsonValueKind.Number), ("endNm", JsonValueKind.Number),
                    ("intervalNm", JsonValueKind.Number)),
            ChiantiWorkflow.ColourIntensity => HasFields(node.Config, ("pathlengthMm", JsonValueKind.Number)),
            ChiantiWorkflow.Register => !node.Config.EnumerateObject().Any(),
            _ => false,
        };
    }

    private static bool HasFields(JsonElement config, params (string Name, JsonValueKind Kind)[] required) =>
        config.EnumerateObject().Count() == required.Length &&
        required.All(field => config.TryGetProperty(field.Name, out var value) && value.ValueKind == field.Kind &&
            (field.Kind != JsonValueKind.Number || value.TryGetDouble(out var number) && double.IsFinite(number)) &&
            (field.Kind != JsonValueKind.String || IsDraftText(value.GetString())));

    private static WorkflowPlanStep? CompileStep(WorkflowNode node)
    {
        var step = new WorkflowPlanStep(node.Id, node.Title, node.TypeId, node.TypeVersion);
        var config = node.Config;
        switch (node.TypeId)
        {
            case ChiantiWorkflow.Manual:
                return config.GetProperty("instruction").GetString() is { } instruction && !string.IsNullOrWhiteSpace(instruction)
                    ? step with { ManualConfirmation = new(instruction) }
                    : null;

            case ChiantiWorkflow.Scan:
                var start = config.GetProperty("startNm").GetDouble();
                var end = config.GetProperty("endNm").GetDouble();
                var interval = config.GetProperty("intervalNm").GetDouble();
                var speed = ChiantiWorkflow.DefaultScanSpeedCode;
                if (config.TryGetProperty("speedCode", out var speedValue) && !speedValue.TryGetInt32(out speed))
                {
                    return null;
                }

                return start is >= 190 and <= 1100 && end is >= 190 and <= 1100 && interval is >= 0.01 and <= 100 &&
                    Math.Abs(end - start) >= interval && speed is >= 0 and <= 10
                    ? step with { Scan = new(start, end, interval, speed) }
                    : null;

            case ChiantiWorkflow.ColourIntensity:
                var pathlength = config.GetProperty("pathlengthMm").GetDouble();
                return pathlength > 0 ? step with { ColourIntensity = new(pathlength) } : null;

            default:
                return step;
        }
    }

    private static Dictionary<string, int> OrderNodes(WorkflowDefinition definition, List<WorkflowIssue> issues)
    {
        var next = new Dictionary<string, WorkflowEdge>(StringComparer.Ordinal);
        var incoming = new HashSet<string>(StringComparer.Ordinal);
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        var ambiguous = false;
        foreach (var edge in definition.Edges)
        {
            var uniqueOutgoing = next.TryAdd(edge.Source, edge);
            var uniqueIncoming = incoming.Add(edge.Target);
            if (!uniqueOutgoing || !uniqueIncoming)
            {
                ambiguous = true;
                issues.Add(new("BranchingControlPath", "每个节点最多有一条控制入边和一条控制出边。", EdgeId: edge.Id));
            }
        }

        if (ambiguous)
        {
            return order;
        }

        var entries = definition.Nodes.Where(node => !incoming.Contains(node.Id)).ToArray();
        if (entries.Length != 1 || definition.Edges.Count != definition.Nodes.Count - 1)
        {
            var affected = entries.FirstOrDefault(node => node.TypeId != ChiantiWorkflow.Manual)
                ?? entries.Skip(1).FirstOrDefault() ?? definition.Nodes.FirstOrDefault();
            issues.Add(new("InvalidControlPath", "控制边须把所有节点连成一条无环路径。", NodeId: affected?.Id));
            return order;
        }

        var id = entries[0].Id;
        while (order.TryAdd(id, order.Count) && next.TryGetValue(id, out var edge))
        {
            id = edge.Target;
        }

        if (order.Count != definition.Nodes.Count)
        {
            var unvisited = definition.Nodes.First(node => !order.ContainsKey(node.Id));
            issues.Add(new("InvalidControlPath", "存在未连通的节点或控制环路。", NodeId: unvisited.Id));
            order.Clear();
        }
        else
        {
            var nodesById = definition.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
            if (!order.OrderBy(pair => pair.Value).Select(pair => nodesById[pair.Key].TypeId).SequenceEqual(ChiantiWorkflow.NodeTypes))
            {
                issues.Add(new("InvalidChiantiSequence", "Chianti 须依次完成制样确认、可见光扫描、色强计算和结果登记。",
                    NodeId: id));
            }
        }

        return order;
    }

    private static void CheckBindings(WorkflowDefinition definition, Dictionary<string, int> order, List<WorkflowIssue> issues)
    {
        var nodes = definition.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var inputs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in definition.Bindings)
        {
            var source = nodes[binding.From.NodeId];
            var target = nodes[binding.To.NodeId];
            if (OutputPort(source.TypeId) != binding.From.PortId || InputPort(target.TypeId) != binding.To.PortId ||
                binding.From.PortId != binding.To.PortId)
            {
                issues.Add(new("InvalidBindingPort", "数据绑定须连接类型匹配的输出和输入端口。", Binding: binding));
                continue;
            }

            if (!inputs.Add(target.Id))
            {
                issues.Add(new("DuplicateInputBinding", "每个输入只能绑定一次。", NodeId: target.Id, Binding: binding));
            }

            if (source.Id == target.Id || order.Count > 0 && order[source.Id] >= order[target.Id])
            {
                issues.Add(new("NonUpstreamBinding", "数据来源须先于目标节点执行。", NodeId: target.Id, Binding: binding));
            }
        }

        foreach (var node in definition.Nodes)
        {
            if (InputPort(node.TypeId) is not null && !inputs.Contains(node.Id))
            {
                issues.Add(new("MissingInputBinding", "为节点绑定所需输入。", NodeId: node.Id));
            }
        }
    }

    private static string? OutputPort(string typeId) => typeId switch
    {
        ChiantiWorkflow.Scan => "spectrum",
        ChiantiWorkflow.ColourIntensity => "colourIntensity",
        _ => null,
    };

    private static string? InputPort(string typeId) => typeId switch
    {
        ChiantiWorkflow.ColourIntensity => "spectrum",
        ChiantiWorkflow.Register => "colourIntensity",
        _ => null,
    };
}
