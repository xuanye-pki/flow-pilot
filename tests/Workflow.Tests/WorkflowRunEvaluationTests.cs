using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Modules.Workflow.Domain;

namespace FlowPilot.Modules.Workflow.Tests;

public sealed class WorkflowRunEvaluationTests
{
    private readonly WorkflowRunEvaluation _evaluation = new();

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("Bad\0Name", null)]
    [InlineData("  Alice  ", "Alice")]
    public void NormalizeDisplayName_TrimsAndRejectsBlankControlOrOverlong(string? raw, string? expected)
    {
        Assert.Equal(expected, _evaluation.NormalizeDisplayName(raw));
    }

    [Fact]
    public void NormalizeDisplayName_RejectsOver200Chars()
    {
        Assert.NotNull(_evaluation.NormalizeDisplayName(new string('A', 200)));
        Assert.Null(_evaluation.NormalizeDisplayName(new string('A', 201)));
    }

    [Fact]
    public void ResolveActiveWait_PrefersCurrentWaitAndFallsBackToLegacyPreparation()
    {
        var step = new WorkflowPlanStep("prep", "Prepare", WorkflowNodeTypes.ManualConfirm, "1",
            ManualConfirmation: new("Prepare sample", WorkflowStepRoles.Preparation));
        var explicitWait = new WorkflowRunWait(Guid.NewGuid(), "prep", "Prepare", WorkflowStepRoles.Preparation, "explicit");
        var legacyWaitId = Guid.NewGuid();
        var baseRun = new WorkflowRun(
            Guid.NewGuid(),
            new(Guid.NewGuid(), "Sample A"),
            new(Guid.NewGuid(), ChiantiWorkflow.DefinitionId, 1, 1, DateTimeOffset.UtcNow),
            "Workflow",
            WorkflowRunStatus.WaitingForPreparation,
            step,
            new(legacyWaitId, "legacy"),
            DateTimeOffset.UtcNow);

        Assert.Equal(legacyWaitId, _evaluation.ResolveActiveWait(baseRun)?.WaitId);
        Assert.Equal(explicitWait.WaitId, _evaluation.ResolveActiveWait(baseRun with { CurrentWait = explicitWait })?.WaitId);
    }

    [Fact]
    public void IsNextStepScan_ReturnsTrueOnlyWhenNextStepIsMeasurementScan()
    {
        var prep = new WorkflowPlanStep("prep", "Prep", WorkflowNodeTypes.ManualConfirm, "1");
        var scan = new WorkflowPlanStep("scan", "Scan", WorkflowNodeTypes.MeasurementScan, "1");
        var reg = new WorkflowPlanStep("reg", "Register", WorkflowNodeTypes.ResultRegister, "1");
        var revision = new WorkflowRevision(
            Guid.NewGuid(),
            ChiantiWorkflow.DefinitionId,
            1,
            1,
            DateTimeOffset.UtcNow,
            new("Title", [prep, scan, reg], [], 1, []));

        Assert.True(_evaluation.IsNextStepScan(revision, "prep"));
        Assert.False(_evaluation.IsNextStepScan(revision, "scan"));
        Assert.False(_evaluation.IsNextStepScan(revision, "reg"));
        Assert.False(_evaluation.IsNextStepScan(null, "prep"));
    }

    [Fact]
    public void SelectRegisteredCalculationId_PrefersRegisteredMatchingConfigId()
    {
        var registeredId = Guid.NewGuid();
        var unregisteredId = Guid.NewGuid();
        var step = new WorkflowPlanStep("reg", "Reg", WorkflowNodeTypes.ResultRegister, "1");
        var run = new WorkflowRun(
            Guid.NewGuid(),
            new(Guid.NewGuid(), "Sample"),
            new(Guid.NewGuid(), ChiantiWorkflow.DefinitionId, 1, 1, DateTimeOffset.UtcNow),
            "Workflow",
            WorkflowRunStatus.Completed,
            step,
            null,
            DateTimeOffset.UtcNow,
            Result: new(unregisteredId),
            Calculations:
            [
                new("c1", "Unregistered", "wine-colour-intensity/v1", 10, "scan", unregisteredId, "Completed"),
                new("c2", "Registered", "wine-colour-intensity/v1", 10, "scan", registeredId, "Completed"),
            ],
            Registration: new("reg", DateTimeOffset.UtcNow, [registeredId]));

        Assert.Equal(registeredId, _evaluation.SelectRegisteredCalculationId(run, "wine-colour-intensity/v1"));
    }

    [Fact]
    public void HasMatchingRegisteredSteps_RequiresExactOrderedMatchForCalculation()
    {
        var calcId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        WorkflowRegisteredStep[] registered =
        [
            new(otherId, "other", 1, "x"),
            new(calcId, "calc", 1, "a"),
            new(calcId, "calc", 2, "b"),
        ];

        Assert.True(_evaluation.HasMatchingRegisteredSteps(
            registered, calcId, "calc", [new(1, "a"), new(2, "b")]));
        Assert.False(_evaluation.HasMatchingRegisteredSteps(
            registered, calcId, "calc", [new(2, "b"), new(1, "a")]));
        Assert.False(_evaluation.HasMatchingRegisteredSteps(
            registered, calcId, "calc", [new(1, "a")]));
    }
}
