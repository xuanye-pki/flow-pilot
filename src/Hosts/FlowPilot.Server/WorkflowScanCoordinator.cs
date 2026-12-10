using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server;

internal sealed class WorkflowScanCoordinator(
    IWorkflowRuns runs,
    IMeasurementAcquisitionService measurement,
    ILogger<WorkflowScanCoordinator> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SubmissionObservationWindow = TimeSpan.FromSeconds(10);

    public async Task SubmitAsync(Guid runId, string sampleName, WorkflowScanExecution scan, CancellationToken ct)
    {
        StartAcquisitionResult result;
        try
        {
            var method = scan.Parameters;
            result = await measurement.StartAcquisitionAsync(new(
                scan.IdempotencyKey,
                scan.Target.InstrumentId,
                method.StartNm,
                method.EndNm,
                method.IntervalNm,
                checked((uint)method.SpeedCode),
                sampleName,
                method.MethodRevisionId), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "The scan submission for workflow run {RunId} did not return an admission result.", runId);
            await runs.SaveScanProgressAsync(runId, scan, SubmissionUncertain(scan), ct);
            return;
        }

        if (result.Acquisition is { } acquisition)
        {
            await SaveObservationAsync(runId, scan, acquisition, ct);
        }
        else if (result.Status is StartAcquisitionStatus.Accepted or StartAcquisitionStatus.IdempotentReplay)
        {
            await runs.SaveScanProgressAsync(runId, scan, SubmissionUncertain(scan), ct);
        }
        else
        {
            await runs.RejectScanSubmissionAsync(runId, scan.IdempotencyKey, result.Status.ToString(),
                result.ErrorMessage ?? "测量服务拒绝了扫描受理。", ct);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    foreach (var runId in await runs.ListUnsettledScanRunIdsAsync(stoppingToken))
                    {
                        try
                        {
                            await ObserveAsync(runId, stoppingToken);
                        }
                        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                        {
                            logger.LogWarning(ex, "Could not observe the scan for workflow run {RunId}.", runId);
                        }
                    }
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Could not find unsettled workflow scans.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task ObserveAsync(Guid runId, CancellationToken ct)
    {
        var run = await runs.GetRunAsync(runId, ct);
        if (run?.Scan is not { } scan || scan.Phase == WorkflowScanPhase.HandedOff)
        {
            return;
        }

        var acquisition = scan.Evidence is { } evidence
            ? await measurement.GetAcquisitionAsync(evidence.AcquisitionId, ct)
            : await measurement.GetAcquisitionByIdempotencyKeyAsync(scan.IdempotencyKey, ct);

        if (acquisition is not null)
        {
            await SaveObservationAsync(runId, scan, acquisition, ct);
        }
        else if (scan.Phase == WorkflowScanPhase.Submitting &&
            DateTimeOffset.UtcNow - scan.ClaimedAtUtc >= SubmissionObservationWindow)
        {
            // A process exit can leave this scan inside the submission boundary. Only the original request is queried.
            await runs.SaveScanProgressAsync(runId, scan, SubmissionUncertain(scan), ct);
        }
    }

    private async Task SaveObservationAsync(Guid runId, WorkflowScanExecution previous, AcquisitionRecord acquisition, CancellationToken ct)
    {
        var method = acquisition.MethodSnapshot;
        // Execution parameters are the sole source of truth for what was submitted.
        // Do not validate against the plan defaults, which may later be overridden before execution.
        var parameters = previous.Parameters;
        if (acquisition.InstrumentId != previous.Target.InstrumentId ||
            (previous.Evidence is { } evidence &&
                (evidence.AcquisitionId != acquisition.AcquisitionId || evidence.RequestId != acquisition.RequestId ||
                    (evidence.OperationId is { } operationId && operationId != acquisition.OperationId))) ||
            method.MethodRevisionId != parameters.MethodRevisionId ||
            method.StartWavelengthNm != parameters.StartNm || method.EndWavelengthNm != parameters.EndNm ||
            method.IntervalNm != parameters.IntervalNm || method.ScanSpeedCode != parameters.SpeedCode)
        {
            await runs.SaveScanProgressAsync(runId, previous,
                NeedsAttention(previous, "ScanEvidenceMismatch", "采集记录与原操作、已冻结的目标或扫描参数不一致。"), ct);
            return;
        }

        var observed = previous with
        {
            Evidence = new(acquisition.AcquisitionId, acquisition.RequestId, acquisition.OperationId, acquisition.State.ToString(),
                acquisition.CoverageState.ToString(), acquisition.ReceivedPointCount, acquisition.ExpectedPointCount,
                acquisition.CoverageState == SpectrumCoverageState.Partial ? null : acquisition.ArtifactId),
            FailureCode = null,
            Reason = null,
        };
        observed = acquisition.State switch
        {
            AcquisitionState.Accepted or AcquisitionState.Armed or AcquisitionState.Running =>
                observed with { Phase = WorkflowScanPhase.Acquiring },
            AcquisitionState.Completing =>
                observed with { Phase = WorkflowScanPhase.AwaitingArtifact },
            AcquisitionState.Completed => await CheckHandoffAsync(observed, acquisition, ct),
            _ => await CheckPartialArtifactAsync(
                NeedsAttention(observed, acquisition.State.ToString(), acquisition.FailureReason ?? "原采集需要处置。"),
                acquisition, ct),
        };

        if (observed != previous)
        {
            await runs.SaveScanProgressAsync(runId, previous, observed, ct);
        }
    }

    private async Task<WorkflowScanExecution> CheckPartialArtifactAsync(
        WorkflowScanExecution observed, AcquisitionRecord acquisition, CancellationToken ct)
    {
        if (acquisition.CoverageState != SpectrumCoverageState.Partial || acquisition.ArtifactId is not { } artifactId)
        {
            return observed;
        }

        try
        {
            return await IsReadableArtifactAsync(acquisition.AcquisitionId, artifactId, ct)
                ? observed with { Evidence = observed.Evidence! with { ArtifactId = artifactId } }
                : observed;
        }
        catch (InvalidDataException ex)
        {
            logger.LogWarning(ex, "Formal partial spectrum integrity verification failed for acquisition {AcquisitionId}.",
                acquisition.AcquisitionId);
            return NeedsAttention(observed, WorkflowScanExecution.SpectrumIntegrityError,
                $"{observed.Reason} 正式部分谱的完整性校验失败。");
        }
    }

    private async Task<WorkflowScanExecution> CheckHandoffAsync(WorkflowScanExecution scan, AcquisitionRecord acquisition, CancellationToken ct)
    {
        if (acquisition.CoverageState != SpectrumCoverageState.Full ||
            acquisition.ReceivedPointCount != acquisition.ExpectedPointCount)
        {
            return await CheckPartialArtifactAsync(
                NeedsAttention(scan, "IncompleteSpectrum", "原谱覆盖不完整。"), acquisition, ct);
        }

        if (acquisition.ArtifactId is not { } artifactId)
        {
            return scan with { Phase = WorkflowScanPhase.AwaitingArtifact };
        }

        try
        {
            return await IsReadableArtifactAsync(acquisition.AcquisitionId, artifactId, ct)
                ? scan with { Phase = WorkflowScanPhase.HandedOff, Output = new(acquisition.AcquisitionId, artifactId) }
                : scan with { Phase = WorkflowScanPhase.AwaitingArtifact };
        }
        catch (InvalidDataException ex)
        {
            logger.LogWarning(ex, "Formal spectrum integrity verification failed for acquisition {AcquisitionId}.", acquisition.AcquisitionId);
            return NeedsAttention(scan, WorkflowScanExecution.SpectrumIntegrityError, "正式原谱的完整性校验失败。");
        }
    }

    private async Task<bool> IsReadableArtifactAsync(Guid acquisitionId, Guid artifactId, CancellationToken ct) =>
        (await measurement.GetArtifactDownloadAsync(acquisitionId, ct))?.ArtifactId == artifactId;

    private static WorkflowScanExecution SubmissionUncertain(WorkflowScanExecution scan) =>
        NeedsAttention(scan, WorkflowScanExecution.SubmissionUncertain, "扫描受理尚未核实，正在查询原请求。");

    private static WorkflowScanExecution NeedsAttention(WorkflowScanExecution scan, string code, string reason) =>
        scan with { Phase = WorkflowScanPhase.NeedsAttention, FailureCode = code, Reason = reason };
}
