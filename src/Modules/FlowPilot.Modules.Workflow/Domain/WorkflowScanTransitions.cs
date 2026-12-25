using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Modules.Workflow.Domain;

internal sealed class WorkflowScanTransitions : IWorkflowScanTransitions
{
    private static readonly TimeSpan DefaultSubmissionObservationWindow = TimeSpan.FromSeconds(10);

    public TimeSpan SubmissionObservationWindow => DefaultSubmissionObservationWindow;

    public bool ShouldMarkSubmissionUncertain(WorkflowScanExecution scan, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(scan);
        return scan.Phase == WorkflowScanPhase.Submitting &&
               nowUtc - scan.ClaimedAtUtc >= DefaultSubmissionObservationWindow;
    }

    public WorkflowScanExecution MarkSubmissionUncertain(WorkflowScanExecution scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        return NeedsAttention(scan, WorkflowScanExecution.SubmissionUncertain, "扫描受理尚未核实，正在查询原请求。");
    }

    public WorkflowScanObservationDecision EvaluateObservation(
        WorkflowScanExecution previous,
        WorkflowScanObservation observation)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(observation);

        // Execution parameters are the sole source of truth for what was submitted.
        // Do not validate against the plan defaults, which may later be overridden before execution.
        var parameters = previous.Parameters;
        if (observation.InstrumentId != previous.Target.InstrumentId ||
            (previous.Evidence is { } evidence &&
                (evidence.AcquisitionId != observation.AcquisitionId || evidence.RequestId != observation.RequestId ||
                    (evidence.OperationId is { } operationId && operationId != observation.OperationId))) ||
            observation.MethodRevisionId != parameters.MethodRevisionId ||
            observation.StartWavelengthNm != parameters.StartNm || observation.EndWavelengthNm != parameters.EndNm ||
            observation.IntervalNm != parameters.IntervalNm || observation.ScanSpeedCode != parameters.SpeedCode)
        {
            return new WorkflowScanObservationDecision(
                NeedsAttention(previous, "ScanEvidenceMismatch", "采集记录与原操作、已冻结的目标或扫描参数不一致。"),
                RequiresArtifactCheck: false,
                IsFullArtifactCheck: false);
        }

        var observed = previous with
        {
            Evidence = new WorkflowScanEvidence(
                observation.AcquisitionId,
                observation.RequestId,
                observation.OperationId,
                observation.AcquisitionState,
                observation.CoverageState,
                observation.ReceivedPointCount,
                observation.ExpectedPointCount,
                observation.CoverageState == "Partial" ? null : observation.ArtifactId),
            FailureCode = null,
            Reason = null,
        };

        switch (observation.AcquisitionState)
        {
            case "Accepted":
            case "Armed":
            case "Running":
                return new WorkflowScanObservationDecision(
                    observed with { Phase = WorkflowScanPhase.Acquiring },
                    RequiresArtifactCheck: false,
                    IsFullArtifactCheck: false);

            case "Completing":
                return new WorkflowScanObservationDecision(
                    observed with { Phase = WorkflowScanPhase.AwaitingArtifact },
                    RequiresArtifactCheck: false,
                    IsFullArtifactCheck: false);

            case "Completed":
                if (observation.CoverageState != "Full" ||
                    observation.ReceivedPointCount != observation.ExpectedPointCount)
                {
                    var incomplete = NeedsAttention(observed, "IncompleteSpectrum", "原谱覆盖不完整。");
                    return new WorkflowScanObservationDecision(
                        incomplete,
                        RequiresArtifactCheck: CanCheckPartialArtifact(observation),
                        IsFullArtifactCheck: false);
                }

                if (observation.ArtifactId is null)
                {
                    return new WorkflowScanObservationDecision(
                        observed with { Phase = WorkflowScanPhase.AwaitingArtifact },
                        RequiresArtifactCheck: false,
                        IsFullArtifactCheck: false);
                }

                return new WorkflowScanObservationDecision(
                    observed,
                    RequiresArtifactCheck: true,
                    IsFullArtifactCheck: true);

            default:
                var attention = NeedsAttention(
                    observed,
                    observation.AcquisitionState,
                    observation.FailureReason ?? "原采集需要处置。");
                return new WorkflowScanObservationDecision(
                    attention,
                    RequiresArtifactCheck: CanCheckPartialArtifact(observation),
                    IsFullArtifactCheck: false);
        }
    }

    public WorkflowScanExecution ApplyArtifactCheck(
        WorkflowScanObservationDecision decision,
        WorkflowScanObservation observation,
        WorkflowArtifactCheckStatus artifactStatus)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(observation);

        var observed = decision.Updated;
        if (!decision.RequiresArtifactCheck || observation.ArtifactId is not { } artifactId)
        {
            return observed;
        }

        if (decision.IsFullArtifactCheck)
        {
            return artifactStatus switch
            {
                WorkflowArtifactCheckStatus.Readable => observed with
                {
                    Phase = WorkflowScanPhase.HandedOff,
                    Output = new WorkflowScanOutput(observation.AcquisitionId, artifactId),
                },
                WorkflowArtifactCheckStatus.Unreadable => observed with
                {
                    Phase = WorkflowScanPhase.AwaitingArtifact,
                },
                WorkflowArtifactCheckStatus.IntegrityFailed => NeedsAttention(
                    observed,
                    WorkflowScanExecution.SpectrumIntegrityError,
                    "正式原谱的完整性校验失败。"),
                _ => throw new ArgumentOutOfRangeException(nameof(artifactStatus), artifactStatus, null),
            };
        }

        return artifactStatus switch
        {
            WorkflowArtifactCheckStatus.Readable => observed with
            {
                Evidence = observed.Evidence! with { ArtifactId = artifactId },
            },
            WorkflowArtifactCheckStatus.Unreadable => observed,
            WorkflowArtifactCheckStatus.IntegrityFailed => NeedsAttention(
                observed,
                WorkflowScanExecution.SpectrumIntegrityError,
                $"{observed.Reason} 正式部分谱的完整性校验失败。"),
            _ => throw new ArgumentOutOfRangeException(nameof(artifactStatus), artifactStatus, null),
        };
    }

    private static bool CanCheckPartialArtifact(WorkflowScanObservation observation) =>
        observation.CoverageState == "Partial" && observation.ArtifactId is not null;

    private static WorkflowScanExecution NeedsAttention(WorkflowScanExecution scan, string code, string reason) =>
        scan with { Phase = WorkflowScanPhase.NeedsAttention, FailureCode = code, Reason = reason };
}
