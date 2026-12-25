using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Domain;

internal static class WorkflowRunRules
{
    public const string FrozenVersionUnavailable = "FrozenVersionUnavailable";

    public static WorkflowRunStatus StatusForStep(WorkflowPlanStep? step) => step?.TypeId switch
    {
        null => WorkflowRunStatus.Completed,
        ChiantiWorkflow.Manual when step.ManualConfirmation?.Role == ChiantiWorkflow.ReviewRole => WorkflowRunStatus.WaitingForReview,
        ChiantiWorkflow.Manual => WorkflowRunStatus.WaitingForPreparation,
        ChiantiWorkflow.Scan => WorkflowRunStatus.PendingScan,
        ChiantiWorkflow.Processing => WorkflowRunStatus.PendingCalculation,
        ChiantiWorkflow.Register => WorkflowRunStatus.PendingRegistration,
        _ => throw new InvalidDataException($"Unsupported plan step type '{step?.TypeId}'."),
    };

    public static WorkflowPlanStep? NextStepAfter(WorkflowExecutionPlan plan, string nodeId)
    {
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            if (plan.Steps[i].Id == nodeId)
            {
                return i + 1 < plan.Steps.Count ? plan.Steps[i + 1] : null;
            }
        }

        return null;
    }

    public static Dictionary<string, int> StepIndexMap(WorkflowExecutionPlan plan)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            map[plan.Steps[i].Id] = i;
        }

        return map;
    }

    public static string? SamplePreparationNodeId(WorkflowExecutionPlan plan) =>
        plan.Steps.FirstOrDefault(step => step.ManualConfirmation?.Role == ChiantiWorkflow.PreparationRole)?.Id;

    public static WorkflowSampleRow? RequiredSampleRow(
        Guid runId,
        Guid? sampleRowId,
        string waitNodeId,
        WorkflowExecutionPlan plan)
    {
        if (plan.SampleFields.Count == 0 || waitNodeId != SamplePreparationNodeId(plan))
        {
            return null;
        }

        return new(runId, sampleRowId ?? throw MissingSampleEvidence(), plan.SampleFields);
    }

    public static WorkflowPreparationReceipt? ToReceipt(
        Guid runId,
        Guid waitId,
        Guid? responseKey,
        string? operatorName,
        DateTime? confirmedAtUtc,
        string? storedNextNodeId,
        string fallbackNextNodeId,
        WorkflowSampleRow? sampleRow,
        WorkflowSampleInputEvidence? evidence)
    {
        if (responseKey is not { } key)
        {
            return null;
        }

        WorkflowConfirmedSampleInput? input = null;
        if (sampleRow is not null)
        {
            if (evidence is null || evidence.AnalysisScopeId != runId || evidence.WaitId != waitId ||
                evidence.ResponseKey != key || evidence.Input.RowId != sampleRow.RowId ||
                !TryOrderSampleValues(sampleRow, new(evidence.Input.RowId, evidence.Input.Fields), out var fields, out _))
            {
                throw MissingSampleEvidence();
            }

            input = new(sampleRow.RowId, evidence.Input.InputRevisionId, fields);
        }

        return new(runId, waitId, key, operatorName!, new(confirmedAtUtc!.Value),
            storedNextNodeId ?? fallbackNextNodeId, input);
    }

    public static WorkflowCompatibilityException MissingSampleEvidence() =>
        new("WorkflowSampleInputEvidenceMissing", "缺少与制样确认对应的样品行输入依据。");

    public static bool TryOrderSampleValues(
        WorkflowSampleRow? row,
        WorkflowSampleInputSubmission? submission,
        out WorkflowSampleValue[] ordered,
        out string? reason)
    {
        ordered = [];
        reason = null;
        if (row is null)
        {
            if (submission is null)
            {
                return true;
            }

            reason = "该待办不接受样品行字段。";
            return false;
        }

        if (submission?.Fields is not { } fields)
        {
            reason = "请提交本次样品行的全部必填字段。";
            return false;
        }

        var definitions = row.Fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
        var values = new Dictionary<string, WorkflowSampleValue>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field?.Name is null || !definitions.TryGetValue(field.Name, out var definition))
            {
                reason = "包含未声明的样品行字段。";
                return false;
            }

            if (field.Unit != definition.Unit || !double.IsFinite(field.Value) || field.Value <= 0 ||
                !values.TryAdd(field.Name, new(definition.Name, definition.Unit, field.Value)))
            {
                reason = $"样品行字段 {definition.Name} 的单位、数值或出现次数无效。";
                return false;
            }
        }

        foreach (var field in row.Fields)
        {
            if (values.ContainsKey(field.Name))
            {
                continue;
            }

            reason = $"缺少样品行字段 {field.Name}。";
            return false;
        }

        ordered = row.Fields.Select(field => values[field.Name]).ToArray();
        return true;
    }

    public static WorkflowScanExecution CreateScan(WorkflowScanTarget target, WorkflowScan parameters, string nodeId) =>
        new($"workflow-scan-{Guid.NewGuid():N}", target, parameters, WorkflowScanPhase.Submitting, DateTimeOffset.UtcNow, NodeId: nodeId);

    public static bool CanRejectScanSubmission(string runStatus, WorkflowScanExecution scan) =>
        scan.Evidence is null && scan.Output is null &&
        ((runStatus == nameof(WorkflowRunStatus.PendingScan) && scan.Phase == WorkflowScanPhase.Submitting) ||
         (runStatus == nameof(WorkflowRunStatus.ScanNeedsAttention) &&
          scan.Phase == WorkflowScanPhase.NeedsAttention &&
          scan.FailureCode == WorkflowScanExecution.SubmissionUncertain));

    public static (WorkflowRunStatus Status, string NextNodeId, WorkflowPlanStep? NextStep) EvaluateScanProgress(
        WorkflowExecutionPlan plan,
        string currentNodeId,
        WorkflowScanExecution previous,
        WorkflowScanExecution current)
    {
        if (current.Phase == WorkflowScanPhase.HandedOff)
        {
            var nextStep = NextStepAfter(plan, previous.NodeId);
            return (StatusForStep(nextStep), nextStep?.Id ?? previous.NodeId, nextStep);
        }

        var status = current.Phase == WorkflowScanPhase.NeedsAttention
            ? WorkflowRunStatus.ScanNeedsAttention
            : WorkflowRunStatus.PendingScan;
        return (status, currentNodeId, null);
    }

    public static bool IsPendingResultWork(
        string runStatus,
        string currentNodeId,
        IReadOnlyList<WorkflowCalculationExecution> calculations,
        WorkflowResultExecution? result)
    {
        if (runStatus is nameof(WorkflowRunStatus.PendingCalculation) or nameof(WorkflowRunStatus.PendingRegistration))
        {
            return true;
        }

        var currentCalc = calculations.SingleOrDefault(c => c.NodeId == currentNodeId);
        return runStatus == nameof(WorkflowRunStatus.CalculationNeedsAttention) &&
               (currentCalc?.FailureCode ?? result?.FailureCode) == FrozenVersionUnavailable;
    }

    public static WorkflowResultWork? BuildPendingResultWork(
        Guid runId,
        WorkflowExecutionPlan plan,
        string currentNodeId,
        IReadOnlyList<WorkflowScanExecution> scans,
        IReadOnlyList<WorkflowCalculationExecution> calculations)
    {
        var currentStep = plan.Steps.Single(step => step.Id == currentNodeId);

        if (currentStep.TypeId == ChiantiWorkflow.Processing)
        {
            var input = ResolveProcessingInput(plan, currentStep, scans, calculations);
            return new(runId, currentStep, NextStepAfter(plan, currentStep.Id), ProcessingInput: input);
        }

        if (currentStep.TypeId == ChiantiWorkflow.Register)
        {
            var regBindings = plan.Bindings
                .Where(binding => binding.To == new WorkflowPortReference(currentStep.Id, "results"))
                .ToArray();
            if (regBindings.Length == 0)
            {
                throw new InvalidDataException("The stored registration node has no bound calculation inputs.");
            }

            var inputs = regBindings
                .Select(binding =>
                {
                    var calcStep = plan.Steps.Single(step => step.Id == binding.From.NodeId && step.TypeId == ChiantiWorkflow.Processing);
                    return ResolveProcessingInput(plan, calcStep, scans, calculations);
                })
                .ToArray();

            return new(runId, currentStep, NextStepAfter(plan, currentStep.Id), RegistrationInputs: inputs);
        }

        return null;
    }

    public static WorkflowBoundCalculationInput ResolveProcessingInput(
        WorkflowExecutionPlan plan,
        WorkflowPlanStep processingStep,
        IReadOnlyList<WorkflowScanExecution> scans,
        IReadOnlyList<WorkflowCalculationExecution> calculations)
    {
        var spectrumBinding = plan.Bindings.SingleOrDefault(
            binding => binding.To == new WorkflowPortReference(processingStep.Id, "spectrum"));
        if (spectrumBinding is null)
        {
            throw new InvalidDataException($"Processing step '{processingStep.Id}' has no bound spectrum input.");
        }

        var scan = scans.SingleOrDefault(s => s.NodeId == spectrumBinding.From.NodeId);
        if (scan is not { Phase: WorkflowScanPhase.HandedOff, Output: { } output, Evidence: { } evidence } ||
            evidence.AcquisitionId != output.AcquisitionId || evidence.ArtifactId != output.ArtifactId)
        {
            throw new InvalidDataException("The stored workflow result binding does not match the formal scan handoff.");
        }

        var existing = calculations.SingleOrDefault(c => c.NodeId == processingStep.Id);
        var processing = processingStep.Processing
            ?? throw new InvalidDataException($"Processing step '{processingStep.Id}' is missing frozen processing configuration.");
        var snapshot = processing.ProcessingConfigSnapshot;
        if (snapshot is not null && snapshot.Spectrum.Source != spectrumBinding.From)
        {
            throw new InvalidDataException("The frozen spectrum declaration does not match the formal scan binding.");
        }

        return new(
            processingStep.Id,
            processingStep.Title,
            processing.ConfigId,
            processing.PathlengthMm,
            spectrumBinding.From.NodeId,
            scan.Target,
            output,
            evidence,
            existing,
            snapshot);
    }

    public static (bool ReadyToAdvance, WorkflowRunStatus NewStatus, string NewNodeId, WorkflowPlanStep? NextStep)
        EvaluateCalculationOutcomeTransition(
            WorkflowResultWork work,
            string currentStatus,
            string currentNodeId,
            string calculationNodeId,
            WorkflowResultExecution result)
    {
        var readyToAdvance = result is { CalculationId: not null, FailureCode: null };
        if (readyToAdvance && work.CurrentStep.TypeId == ChiantiWorkflow.Processing)
        {
            var nextStep = work.NextStep;
            return (true, StatusForStep(nextStep), nextStep?.Id ?? calculationNodeId, nextStep);
        }

        if (!readyToAdvance)
        {
            return (false, WorkflowRunStatus.CalculationNeedsAttention, calculationNodeId, null);
        }

        return (true, Enum.Parse<WorkflowRunStatus>(currentStatus), currentNodeId, null);
    }
}
