using System.Text.Json;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Domain;

internal static class ChiantiWorkflow
{
    public const string DefinitionId = "chianti-colour-analysis";
    public const string NodeVersion = "1.0.0";
    public const string Manual = WorkflowNodeTypes.ManualConfirm;
    public const string Scan = WorkflowNodeTypes.MeasurementScan;
    public const string Processing = WorkflowNodeTypes.ProcessingScientific;
    public const string Register = WorkflowNodeTypes.ResultRegister;
    public const string PreparationRole = WorkflowStepRoles.Preparation;
    public const string ReviewRole = WorkflowStepRoles.Review;

    public static readonly IReadOnlyList<string> NodeTypes = [Manual, Scan, Processing, Register];

    public static readonly WorkflowDraft InitialDraft = new(
        1,
        new WorkflowDefinition(1, DefinitionId, "Chianti 单样品色强分析",
            [
                Node("prepare", "制样确认", Manual, new { instruction = "完成制样并确认样品已就绪。", role = PreparationRole }),
                Node("scan", "可见光扫描", Scan, new { methodRevisionId = (string?)null }),
                Node("colour", "色强计算", Processing, new { configId = "wine-colour-intensity/v1", pathlengthMm = 2 }),
                Node("register", "结果登记", Register, new { }),
            ],
            [
                new("prepare-scan", "prepare", "scan"),
                new("scan-colour", "scan", "colour"),
                new("colour-register", "colour", "register"),
            ],
            [
                new(new("scan", "spectrum"), new("colour", "spectrum")),
                new(new("colour", "result"), new("register", "results")),
            ]),
        new Dictionary<string, WorkflowPosition>(StringComparer.Ordinal)
        {
            ["prepare"] = new(0, 0),
            ["scan"] = new(236, 0),
            ["colour"] = new(236, 140),
            ["register"] = new(472, 140),
        },
        null);

    private static WorkflowNode Node(string id, string title, string type, object config) =>
        new(id, title, type, NodeVersion, JsonSerializer.SerializeToElement(config));
}
