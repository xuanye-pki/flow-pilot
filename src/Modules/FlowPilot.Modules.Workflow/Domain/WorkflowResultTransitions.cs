using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Domain;

internal sealed class WorkflowResultTransitions : IWorkflowResultTransitions
{
    public WorkflowCalculationDecision EvaluateCalculationOutcome(WorkflowCalculationObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);

        if (observation.Status == "Accepted")
        {
            if (observation.RecoveryState is not ("Attention" or "Blocked") ||
                observation.RecoveryCode is not { } recoveryCode)
            {
                return new WorkflowCalculationDecision(ShouldWait: true, Outcome: null, ShouldContinue: false);
            }

            var recoveryOutcome = new WorkflowResultExecution(
                observation.CalculationId,
                recoveryCode,
                observation.RecoveryMessage);
            return new WorkflowCalculationDecision(ShouldWait: false, recoveryOutcome, ShouldContinue: false);
        }

        if (observation.DiagnosticCode is { } diagnosticCode)
        {
            var diagnosticOutcome = new WorkflowResultExecution(
                observation.CalculationId,
                diagnosticCode,
                observation.DiagnosticMessage);
            return new WorkflowCalculationDecision(ShouldWait: false, diagnosticOutcome, ShouldContinue: false);
        }

        var outcome = EvaluateArtifactIssue(observation.CalculationId, observation.HasResult, observation.ArtifactState)
            ?? new WorkflowResultExecution(observation.CalculationId);
        return new WorkflowCalculationDecision(
            ShouldWait: false,
            outcome,
            ShouldContinue: outcome.FailureCode is null);
    }

    public bool ShouldSaveCalculationOutcome(WorkflowCalculationExecution? existing, WorkflowResultExecution outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        var unchanged = existing is not null &&
            existing.CalculationId == outcome.CalculationId &&
            existing.FailureCode == outcome.FailureCode &&
            existing.Reason == outcome.Reason &&
            outcome.FailureCode is not null;
        return !unchanged;
    }

    public WorkflowResultExecution? EvaluateArtifactIssue(Guid calculationId, bool hasResult, string? artifactState) =>
        (hasResult, artifactState) switch
        {
            (true, _) => null,
            (false, "Missing") => new WorkflowResultExecution(
                calculationId,
                "CalculationArtifactMissing",
                "已提交的正式产物当前丢失。"),
            (false, "Corrupt") => new WorkflowResultExecution(
                calculationId,
                "CalculationArtifactCorrupt",
                "正式产物未通过完整性校验。"),
            _ => new WorkflowResultExecution(
                calculationId,
                "CalculationArtifactNotFound",
                "此计算尚无可用正式产物。"),
        };

    public WorkflowResultExecution? EvaluateRegistrationInput(
        WorkflowBoundCalculationInput input,
        WorkflowRegistrationObservation? observation)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (input.Execution is not { CalculationId: { } calculationId, FailureCode: null })
        {
            return new WorkflowResultExecution(
                input.Execution?.CalculationId,
                "CalculationRegistrationInputMismatch",
                "登记所需的正式科学计算尚未完成。");
        }

        if (observation is not { Status: "Completed" } ||
            !observation.MatchesFrozenInput ||
            !observation.MatchesConfirmedSampleInput)
        {
            return new WorkflowResultExecution(
                calculationId,
                "CalculationRegistrationInputMismatch",
                "保存的科学计算与冻结的登记输入不一致。");
        }

        return EvaluateArtifactIssue(calculationId, observation.HasResult, observation.ArtifactState);
    }
}
