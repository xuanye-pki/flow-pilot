using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FlowPilot.Server.Integration;

internal sealed class WorkflowScanCoordinator(
    IWorkflowRuns runs,
    IMeasurementAcquisitionService measurement,
    IWorkflowScanTransitions transitions,
    ILogger<WorkflowScanCoordinator> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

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
            await runs.SaveScanProgressAsync(runId, scan, transitions.MarkSubmissionUncertain(scan), ct);
            return;
        }

        if (result.Acquisition is { } acquisition)
        {
            await SaveObservationAsync(runId, scan, acquisition, ct);
        }
        else if (result.Status is StartAcquisitionStatus.Accepted or StartAcquisitionStatus.IdempotentReplay)
        {
            await runs.SaveScanProgressAsync(runId, scan, transitions.MarkSubmissionUncertain(scan), ct);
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
        else if (transitions.ShouldMarkSubmissionUncertain(scan, DateTimeOffset.UtcNow))
        {
            // A process exit can leave this scan inside the submission boundary. Only the original request is queried.
            await runs.SaveScanProgressAsync(runId, scan, transitions.MarkSubmissionUncertain(scan), ct);
        }
    }

    private async Task SaveObservationAsync(Guid runId, WorkflowScanExecution previous, AcquisitionRecord acquisition, CancellationToken ct)
    {
        var method = acquisition.MethodSnapshot;
        var observation = new WorkflowScanObservation(
            acquisition.AcquisitionId,
            acquisition.RequestId,
            acquisition.OperationId,
            acquisition.InstrumentId,
            method.MethodRevisionId,
            method.StartWavelengthNm,
            method.EndWavelengthNm,
            method.IntervalNm,
            checked((int)method.ScanSpeedCode),
            acquisition.State.ToString(),
            acquisition.CoverageState.ToString(),
            acquisition.ReceivedPointCount,
            acquisition.ExpectedPointCount,
            acquisition.ArtifactId,
            acquisition.FailureReason);

        var decision = transitions.EvaluateObservation(previous, observation);
        var observed = decision.Updated;
        if (decision.RequiresArtifactCheck && observation.ArtifactId is { } artifactId)
        {
            WorkflowArtifactCheckStatus artifactStatus;
            try
            {
                artifactStatus = await IsReadableArtifactAsync(observation.AcquisitionId, artifactId, ct)
                    ? WorkflowArtifactCheckStatus.Readable
                    : WorkflowArtifactCheckStatus.Unreadable;
            }
            catch (InvalidDataException ex)
            {
                logger.LogWarning(
                    ex,
                    decision.IsFullArtifactCheck
                        ? "Formal spectrum integrity verification failed for acquisition {AcquisitionId}."
                        : "Formal partial spectrum integrity verification failed for acquisition {AcquisitionId}.",
                    observation.AcquisitionId);
                artifactStatus = WorkflowArtifactCheckStatus.IntegrityFailed;
            }

            observed = transitions.ApplyArtifactCheck(decision, observation, artifactStatus);
        }

        if (observed != previous)
        {
            await runs.SaveScanProgressAsync(runId, previous, observed, ct);
        }
    }

    private async Task<bool> IsReadableArtifactAsync(Guid acquisitionId, Guid artifactId, CancellationToken ct) =>
        (await measurement.GetArtifactDownloadAsync(acquisitionId, ct))?.ArtifactId == artifactId;
}
