using System.Text.Json;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Domain;

internal static class WorkflowDefinitionRules
{
    private enum PortType
    {
        Spectrum,
        CalculationResult,
    }

    private sealed record PortSpec(string Id, PortType Type, bool Required = true, bool Multiple = false);
    private sealed record MethodProcessingNodeConfig(string SourceMode, string? MethodRevisionId);

    public static IReadOnlyList<WorkflowIssue> CheckDraft(
        SaveWorkflowDraft request,
        out WorkflowDefinition definition,
        string? expectedDefinitionId = null)
    {
        var issues = CheckStructure(request.Definition, expectedDefinitionId ?? ChiantiWorkflow.DefinitionId, out var formulas, out _);
        definition = request.Definition;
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

        if (issues.Count == 0 && formulas.Count > 0)
            definition = WorkflowFormulas.Normalize(definition, formulas);
        return issues;
    }

    public static async Task<(WorkflowExecutionPlan? Plan, IReadOnlyList<WorkflowIssue> Issues)> CompileAsync(
        WorkflowDefinition definition,
        IWorkflowDependencyLookup dependencies,
        IWorkflowFormulaValidator formulaValidator,
        CancellationToken ct = default,
        string? expectedDefinitionId = null)
    {
        var issues = CheckStructure(definition, expectedDefinitionId ?? ChiantiWorkflow.DefinitionId, out var formulas, out var methodBindings);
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

            if (formulas.ContainsKey(node.Id) || methodBindings.ContainsKey(node.Id))
            {
                continue;
            }

            var step = await CompileStepAsync(node, dependencies, issues, ct);
            if (step is not null)
            {
                steps.Add(node.Id, step);
            }
        }

        var order = OrderNodes(definition, issues);
        CheckOrdering(definition, order, issues);
        CheckBindings(definition, order, issues);

        var resolvedFormulas = new Dictionary<string, WorkflowFormula>(formulas, StringComparer.Ordinal);
        if (methodBindings.Count > 0)
        {
            foreach (var (id, bindingConfig) in methodBindings)
            {
                var sources = UpstreamSpectrumSources(definition, order, id);
                var node = definition.Nodes.Single(n => n.Id == id);
                Guid targetRevisionId;
                WorkflowPlanStep? scanSource = sources.Length == 1 ? steps.GetValueOrDefault(sources[0].From.NodeId) : null;
                if (bindingConfig.SourceMode == "default")
                {
                    if (!string.IsNullOrEmpty(bindingConfig.MethodRevisionId))
                    {
                        issues.Add(new("InvalidNodeParameters", $"「{node.Title}」使用默认采集修订时不能同时指定 methodRevisionId。", NodeId: id));
                        continue;
                    }
                    if (sources.Length > 1)
                    {
                        issues.Add(new("AmbiguousProcessingMethodSource", $"「{node.Title}」连有多个上游采集来源，请显式指定处理方法修订。", NodeId: id));
                        continue;
                    }
                    if (scanSource?.Scan is null)
                    {
                        // Missing input binding or acquisition lookup failure is already reported.
                        continue;
                    }
                    targetRevisionId = scanSource.Scan.MethodRevisionId;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(bindingConfig.MethodRevisionId))
                    {
                        issues.Add(new("ProcessingMethodRevisionRequired", $"请为「{node.Title}」选择已发布的处理方法修订。", NodeId: id));
                        continue;
                    }
                    if (!Guid.TryParse(bindingConfig.MethodRevisionId, out targetRevisionId) || targetRevisionId == Guid.Empty)
                    {
                        issues.Add(new("InvalidNodeParameters", $"「{node.Title}」的处理方法修订标识无效。", NodeId: id));
                        continue;
                    }
                }

                var lookup = await dependencies.LookupProcessingMethodRevisionAsync(targetRevisionId, ct);
                if (lookup.Status != WorkflowMethodLookupStatus.Published || lookup.Source is not { } methodSource)
                {
                    var (code, fallback) = lookup.Status switch
                    {
                        WorkflowMethodLookupStatus.DraftOnly => ("ProcessingMethodRevisionNotPublished", $"「{node.Title}」引用的处理方法尚未发布。"),
                        WorkflowMethodLookupStatus.NotFound => ("ProcessingMethodRevisionNotFound", $"未找到「{node.Title}」引用的处理方法修订。"),
                        _ => ("ProcessingMethodRevisionUnavailable", $"「{node.Title}」引用的处理方法修订当前不可用。"),
                    };
                    issues.Add(new(code, lookup.DiagnosticMessage ?? fallback, NodeId: id));
                    continue;
                }

                resolvedFormulas.Add(id, methodSource.Formula);
                var analysis = formulaValidator.Analyze(id, methodSource.Formula, scanSource?.Scan);
                issues.AddRange(scanSource is null ? analysis.Issues.Where(i => i.Code != "SpectrumRequired") : analysis.Issues);
                if (scanSource?.Scan is null) continue;

                if (methodSource.Formula.NumericVariables.Count > 0 && !steps.Values.Any(step =>
                    step.ManualConfirmation?.Role == ChiantiWorkflow.PreparationRole && order[step.Id] < order[scanSource.Id]))
                    issues.Add(new("SamplePreparationRequired",
                        "使用样品行字段时，关联采集之前必须经过制样确认。", NodeId: id));

                if (analysis.Issues.Count > 0) continue;

                var methodBinding = new WorkflowProcessingMethodBinding(
                    bindingConfig.SourceMode,
                    methodSource.MethodRevisionId,
                    methodSource.MethodId,
                    methodSource.MethodName,
                    methodSource.MethodRevisionNumber,
                    methodSource.InstrumentModel,
                    methodSource.MethodType);
                var snapshot = WorkflowFormulas.Freeze(definition.DefinitionId, id, methodSource.Formula, sources[0].From, analysis, methodBinding);
                steps.Add(id, new(node.Id, node.Title, node.TypeId, node.TypeVersion,
                    Processing: new(snapshot.ConfigId, node.Title, snapshot.FormulaRevision, null, null, snapshot)));
            }
        }

        if (resolvedFormulas.Count > 0)
        {
            issues.AddRange(WorkflowFormulas.CheckSampleFields(resolvedFormulas));
        }

        if (formulas.Count > 0)
        {
            foreach (var (id, formula) in formulas)
            {
                var sources = UpstreamSpectrumSources(definition, order, id);
                var source = sources.Length == 1 ? steps.GetValueOrDefault(sources[0].From.NodeId) : null;
                var analysis = formulaValidator.Analyze(id, formula, source?.Scan);
                // Binding, ordering and method lookup failures already identify the missing source.
                issues.AddRange(source is null ? analysis.Issues.Where(i => i.Code != "SpectrumRequired") : analysis.Issues);
                if (source?.Scan is null) continue;

                if (formula.NumericVariables.Count > 0 && !steps.Values.Any(step =>
                    step.ManualConfirmation?.Role == ChiantiWorkflow.PreparationRole && order[step.Id] < order[source.Id]))
                    issues.Add(new("SamplePreparationRequired",
                        "使用样品行字段时，关联采集之前必须经过制样确认。", NodeId: id));

                if (analysis.Issues.Count > 0) continue;

                var node = definition.Nodes.Single(n => n.Id == id);
                var snapshot = WorkflowFormulas.Freeze(definition.DefinitionId, id, formula, sources[0].From, analysis);
                steps.Add(id, new(node.Id, node.Title, node.TypeId, node.TypeVersion,
                    Processing: new(snapshot.ConfigId, node.Title, snapshot.FormulaRevision, null, null, snapshot)));
            }
        }

        return issues.Count == 0
            ? (new WorkflowExecutionPlan(
                definition.Title,
                order.OrderBy(pair => pair.Value).Select(pair => steps[pair.Key]).ToArray(),
                definition.Bindings,
                WorkflowFormulas.FormatVersion,
                resolvedFormulas.Values.SelectMany(formula => formula.NumericVariables)
                    .DistinctBy(field => field.Name, StringComparer.Ordinal).ToArray()), issues)
            : (null, issues);
    }

    private static WorkflowBinding[] UpstreamSpectrumSources(WorkflowDefinition definition, Dictionary<string, int> order, string nodeId) =>
        definition.Bindings.Where(b => b.To.NodeId == nodeId && b.To.PortId == "spectrum" &&
            b.From.PortId == "spectrum" && order.TryGetValue(b.From.NodeId, out var from) &&
            order.TryGetValue(nodeId, out var to) && from < to).ToArray();

    private static List<WorkflowIssue> CheckStructure(
        WorkflowDefinition? definition,
        string expectedDefinitionId,
        out Dictionary<string, WorkflowFormula> formulas,
        out Dictionary<string, MethodProcessingNodeConfig> methodBindings)
    {
        formulas = new(StringComparer.Ordinal);
        methodBindings = new(StringComparer.Ordinal);
        List<WorkflowIssue> issues = [];
        if (definition is null || definition.SchemaVersion != 1 ||
            string.IsNullOrWhiteSpace(expectedDefinitionId) || expectedDefinitionId.Contains('\0') ||
            definition.DefinitionId != expectedDefinitionId ||
            !IsDraftText(definition.Title) || definition.Nodes is null || definition.Edges is null || definition.Bindings is null)
        {
            var message = string.Equals(expectedDefinitionId, ChiantiWorkflow.DefinitionId, StringComparison.Ordinal)
                ? "提供适用于 Chianti 的第 1 版工作流定义。"
                : $"提供适用于 {expectedDefinitionId} 的第 1 版工作流定义。";
            issues.Add(new("InvalidDefinition", message));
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
                !HasConfigShape(node, formulas, methodBindings))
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

    private static bool HasConfigShape(WorkflowNode node, Dictionary<string, WorkflowFormula> formulas,
        Dictionary<string, MethodProcessingNodeConfig> methodBindings)
    {
        if (node.Config.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (node.TypeId == ChiantiWorkflow.Processing && node.Config.TryGetProperty("sourceMode", out _))
        {
            if (!TryReadMethodProcessingConfig(node.Config, out var parsed)) return false;
            methodBindings.Add(node.Id, parsed);
            return true;
        }

        if (node.TypeId == ChiantiWorkflow.Processing && !node.Config.TryGetProperty("configId", out _))
        {
            if (WorkflowFormulas.Read(node.Config) is not { } formula) return false;
            formulas.Add(node.Id, formula);
            return true;
        }

        return node.TypeId switch
        {
            ChiantiWorkflow.Manual => HasManualConfigShape(node.Config),
            ChiantiWorkflow.Scan => HasExactFields(node.Config, ("methodRevisionId", false, true)),
            ChiantiWorkflow.Processing => HasExactFields(node.Config,
                ("configId", false, true), ("pathlengthMm", true, false)),
            ChiantiWorkflow.Register => !node.Config.EnumerateObject().Any(),
            _ => false,
        };
    }

    private static bool TryReadMethodProcessingConfig(JsonElement config, out MethodProcessingNodeConfig parsed)
    {
        parsed = default!;
        var count = config.EnumerateObject().Count();
        if (count is < 1 or > 2 || !IsValidStringField(config, "sourceMode", allowNull: false))
            return false;
        var mode = config.GetProperty("sourceMode").GetString();
        if (mode is not ("default" or "explicit"))
            return false;
        string? revisionId = null;
        if (count == 2)
        {
            if (!IsValidStringField(config, "methodRevisionId", allowNull: true))
                return false;
            revisionId = config.GetProperty("methodRevisionId").GetString();
        }
        parsed = new(mode, revisionId);
        return true;
    }

    private static bool HasManualConfigShape(JsonElement config)
    {
        var count = config.EnumerateObject().Count();
        if (count is < 1 or > 2)
        {
            return false;
        }

        if (!IsValidStringField(config, "instruction", allowNull: false))
        {
            return false;
        }

        if (count == 2 && !IsValidStringField(config, "role", allowNull: false))
        {
            return false;
        }

        return true;
    }

    private static bool HasExactFields(JsonElement config, params (string Name, bool IsNumber, bool AllowNull)[] fields) =>
        config.EnumerateObject().Count() == fields.Length &&
        fields.All(field => field.IsNumber
            ? config.TryGetProperty(field.Name, out var num) &&
              num.ValueKind == JsonValueKind.Number &&
              num.TryGetDouble(out var number) && double.IsFinite(number)
            : IsValidStringField(config, field.Name, field.AllowNull));

    private static bool IsValidStringField(JsonElement config, string name, bool allowNull)
    {
        if (!config.TryGetProperty(name, out var value))
        {
            return false;
        }

        if (allowNull && value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        return value.ValueKind == JsonValueKind.String && IsDraftText(value.GetString());
    }

    private static async Task<WorkflowPlanStep?> CompileStepAsync(
        WorkflowNode node,
        IWorkflowDependencyLookup dependencies,
        List<WorkflowIssue> issues,
        CancellationToken ct)
    {
        var step = new WorkflowPlanStep(node.Id, node.Title, node.TypeId, node.TypeVersion);
        var config = node.Config;
        switch (node.TypeId)
        {
            case ChiantiWorkflow.Manual:
            {
                var instruction = config.GetProperty("instruction").GetString();
                var role = config.TryGetProperty("role", out var roleProp)
                    ? roleProp.GetString()
                    : ChiantiWorkflow.PreparationRole;
                if (string.IsNullOrWhiteSpace(instruction) ||
                    role is not (ChiantiWorkflow.PreparationRole or ChiantiWorkflow.ReviewRole))
                {
                    issues.Add(new("InvalidNodeParameters", $"检查「{node.Title}」的确认说明或角色配置。", NodeId: node.Id));
                    return null;
                }

                return step with { ManualConfirmation = new(instruction, role) };
            }

            case ChiantiWorkflow.Scan:
            {
                var rawRevisionId = config.GetProperty("methodRevisionId").GetString();
                if (string.IsNullOrWhiteSpace(rawRevisionId))
                {
                    issues.Add(new("MethodRevisionRequired", $"请为「{node.Title}」选择已发布的采集方法修订。", NodeId: node.Id));
                    return null;
                }

                if (!Guid.TryParse(rawRevisionId, out var revisionId) || revisionId == Guid.Empty)
                {
                    issues.Add(new("InvalidNodeParameters", $"「{node.Title}」的采集方法修订标识无效。", NodeId: node.Id));
                    return null;
                }

                var lookup = await dependencies.LookupMethodRevisionAsync(revisionId, ct);
                switch (lookup.Status)
                {
                    case WorkflowMethodLookupStatus.Published when lookup.FrozenScan is not null:
                        return step with { Scan = lookup.FrozenScan };
                    case WorkflowMethodLookupStatus.DraftOnly:
                        issues.Add(new("MethodRevisionNotPublished",
                            lookup.DiagnosticMessage ?? $"「{node.Title}」引用的采集方法尚未发布。", NodeId: node.Id));
                        return null;
                    case WorkflowMethodLookupStatus.NotFound:
                        issues.Add(new("MethodRevisionNotFound",
                            lookup.DiagnosticMessage ?? $"未找到「{node.Title}」引用的采集方法修订。", NodeId: node.Id));
                        return null;
                    default:
                        issues.Add(new("MethodRevisionUnavailable",
                            lookup.DiagnosticMessage ?? $"「{node.Title}」引用的采集方法修订当前不可用。", NodeId: node.Id));
                        return null;
                }
            }

            case ChiantiWorkflow.Processing:
                issues.Add(new("WorkflowLegacyProcessingUnsupported",
                    $"「{node.Title}」的旧目录处理配置仅支持独立重处理，请改用工作流处理步骤。", NodeId: node.Id));
                return null;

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

        return order;
    }

    private static void CheckOrdering(WorkflowDefinition definition, Dictionary<string, int> order, List<WorkflowIssue> issues)
    {
        if (order.Count == 0)
        {
            return;
        }

        var nodesById = definition.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var ordered = order.OrderBy(pair => pair.Value).Select(pair => nodesById[pair.Key]).ToArray();

        var registrations = ordered.Where(node => node.TypeId == ChiantiWorkflow.Register).ToArray();
        if (registrations.Length == 0)
        {
            issues.Add(new("RegistrationRequired", "每条线性工作流必须包含一个结果登记节点。"));
        }
        else
        {
            foreach (var extra in registrations.Skip(1))
            {
                issues.Add(new("MultipleRegistrationNodes", "每条线性工作流最多只能包含一个结果登记节点。", NodeId: extra.Id));
            }
        }

        var firstScanIndex = Array.FindIndex(ordered, node => node.TypeId == ChiantiWorkflow.Scan);
        if (firstScanIndex >= 0)
        {
            for (var i = firstScanIndex + 1; i < ordered.Length; i++)
            {
                var node = ordered[i];
                if (node.TypeId == ChiantiWorkflow.Manual && EffectiveManualRole(node) == ChiantiWorkflow.PreparationRole)
                {
                    issues.Add(new("PreparationMustPrecedeScan", "制样确认必须先于可见光扫描执行。", NodeId: node.Id));
                }
            }
        }

        var firstRegisterIndex = Array.FindIndex(ordered, node => node.TypeId == ChiantiWorkflow.Register);
        if (firstRegisterIndex >= 0 && firstRegisterIndex != ordered.Length - 1)
        {
            issues.Add(new("RegistrationMustBeLast", "结果登记必须位于线性工作流的最后一步。", NodeId: ordered[firstRegisterIndex].Id));
        }

        var lastScanOrProcessingIndex = Array.FindLastIndex(
            ordered,
            node => node.TypeId is ChiantiWorkflow.Scan or ChiantiWorkflow.Processing);
        for (var i = 0; i < ordered.Length; i++)
        {
            var node = ordered[i];
            if (node.TypeId != ChiantiWorkflow.Manual || EffectiveManualRole(node) != ChiantiWorkflow.ReviewRole)
            {
                continue;
            }

            if (lastScanOrProcessingIndex >= 0 && i < lastScanOrProcessingIndex)
            {
                issues.Add(new("ReviewMustFollowProcessing", "人工复核必须在采集和科学计算完成之后执行。", NodeId: node.Id));
            }

            if (firstRegisterIndex >= 0 && i > firstRegisterIndex)
            {
                issues.Add(new("ReviewMustPrecedeRegistration", "人工复核必须先于结果登记执行。", NodeId: node.Id));
            }
        }
    }

    private static string EffectiveManualRole(WorkflowNode node) =>
        node.Config.TryGetProperty("role", out var roleProp) && roleProp.ValueKind == JsonValueKind.String
            ? roleProp.GetString() ?? ChiantiWorkflow.PreparationRole
            : ChiantiWorkflow.PreparationRole;

    private static void CheckBindings(WorkflowDefinition definition, Dictionary<string, int> order, List<WorkflowIssue> issues)
    {
        var nodes = definition.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var boundTargets = new HashSet<(string NodeId, string PortId)>();
        var boundSources = new HashSet<(string TargetNodeId, string TargetPortId, string SourceNodeId, string SourcePortId)>();

        foreach (var binding in definition.Bindings)
        {
            var source = nodes[binding.From.NodeId];
            var target = nodes[binding.To.NodeId];
            var output = FindOutputPort(source.TypeId, binding.From.PortId);
            var input = FindInputPort(target.TypeId, binding.To.PortId);
            if (output is null || input is null || output.Type != input.Type)
            {
                issues.Add(new("InvalidBindingPort", "数据绑定须连接类型匹配的输出和输入端口。", Binding: binding));
                continue;
            }

            if (input.Multiple)
            {
                boundTargets.Add((target.Id, input.Id));
                if (!boundSources.Add((target.Id, input.Id, source.Id, output.Id)))
                {
                    issues.Add(new("DuplicateInputBinding", "同一来源不能重复绑定到登记节点。", NodeId: target.Id, Binding: binding));
                }
            }
            else if (!boundTargets.Add((target.Id, input.Id)))
            {
                issues.Add(new("DuplicateInputBinding", "每个输入只能绑定一次。", NodeId: target.Id, Binding: binding));
            }

            if (source.Id == target.Id || (order.Count > 0 && order[source.Id] >= order[target.Id]))
            {
                issues.Add(new("NonUpstreamBinding", "数据来源须先于目标节点执行。", NodeId: target.Id, Binding: binding));
            }
        }

        foreach (var node in definition.Nodes)
        {
            foreach (var port in InputPorts(node.TypeId))
            {
                if (port.Required && !boundTargets.Contains((node.Id, port.Id)))
                {
                    issues.Add(new("MissingInputBinding", "为节点绑定所需输入。", NodeId: node.Id));
                }
            }
        }
    }

    private static IReadOnlyList<PortSpec> OutputPorts(string typeId) => typeId switch
    {
        ChiantiWorkflow.Scan => [new("spectrum", PortType.Spectrum)],
        ChiantiWorkflow.Processing => [new("result", PortType.CalculationResult)],
        _ => [],
    };

    private static IReadOnlyList<PortSpec> InputPorts(string typeId) => typeId switch
    {
        ChiantiWorkflow.Processing => [new("spectrum", PortType.Spectrum, Required: true, Multiple: false)],
        ChiantiWorkflow.Register => [new("results", PortType.CalculationResult, Required: true, Multiple: true)],
        _ => [],
    };

    private static PortSpec? FindOutputPort(string typeId, string portId) =>
        OutputPorts(typeId).FirstOrDefault(port => port.Id == portId);

    private static PortSpec? FindInputPort(string typeId, string portId) =>
        InputPorts(typeId).FirstOrDefault(port => port.Id == portId);
}
