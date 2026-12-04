using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server;

internal sealed class WorkflowResultCoordinator(
    IWorkflowRuns runs,
    IManagedSpectrumStorage storage,
    ISpSpectrumCodec codec,
    IColourIntensityCalculations calculations,
    ILogger<WorkflowResultCoordinator> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    foreach (var runId in await runs.ListPendingResultRunIdsAsync(stoppingToken))
                    {
                        try
                        {
                            await AdvanceAsync(runId, stoppingToken);
                        }
                        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                        {
                            logger.LogWarning(ex, "Could not advance the result for workflow run {RunId}.", runId);
                        }
                    }
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Could not find workflow runs with pending results.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task AdvanceAsync(Guid runId, CancellationToken ct)
    {
        var work = await runs.GetPendingResultWorkAsync(runId, ct);
        if (work is null)
        {
            return;
        }

        if (work.Result?.CalculationId is { } calculationId)
        {
            var calculation = await calculations.GetAsync(calculationId, ct);
            if (calculation is null || !MatchesWork(calculation.Input, work))
            {
                throw new InvalidDataException("The stored calculation does not match the frozen registration input.");
            }

            await runs.RegisterResultAsync(work, calculationId, ct);
            return;
        }

        WorkflowResultExecution outcome;
        try
        {
            var calculation = await calculations.FindAsync(work.RunId, work.CalculationNodeId, ct)
                ?? await CalculateAsync(work, ct);
            if (!MatchesWork(calculation.Input, work))
            {
                throw new InvalidDataException("已计算的色强记录与当前节点的冻结输入不一致。");
            }

            outcome = new(calculation.CalculationId);
        }
        catch (InvalidDataException ex)
        {
            outcome = new(null, "InvalidColourIntensityInput", ex.Message);
        }
        catch (FormatException)
        {
            outcome = new(null, "InvalidColourIntensityInput", "无法解码正式原谱。");
        }

        await runs.SaveCalculationOutcomeAsync(work, outcome, ct);
    }

    private async Task<ColourIntensityCalculation> CalculateAsync(WorkflowResultWork work, CancellationToken ct)
    {
        (ArtifactRecord Artifact, byte[] Content)? published;
        try
        {
            published = await storage.ReadArtifactBytesAsync(work.ScanOutput.ArtifactId, ct);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("正式原谱的完整性校验失败。", ex);
        }

        if (published is not { } source || source.Artifact.ArtifactId != work.ScanOutput.ArtifactId ||
            source.Artifact.CommitOperationId != work.ScanEvidence.OperationId || source.Artifact.IsPartial ||
            source.Artifact.FormatId != ManagedStorageOptions.DefaultArtifactFormatId ||
            source.Artifact.PointCount != work.ScanEvidence.ReceivedPointCount)
        {
            throw new InvalidDataException("未找到与扫描节点交接记录一致的完整正式原谱。");
        }

        var document = codec.Decode(source.Content);
        var metadata = document.AcquisitionMetadata;
        if (metadata is null || metadata.IsPartial || metadata.InstrumentId != work.Target.InstrumentId ||
            !Guid.TryParse(metadata.AcquisitionId, out var acquisitionId) || acquisitionId != work.ScanOutput.AcquisitionId ||
            !Guid.TryParse(metadata.OperationId, out var operationId) || operationId != work.ScanEvidence.OperationId ||
            metadata.ReceivedPointCount != source.Artifact.PointCount)
        {
            throw new InvalidDataException("正式原谱的采集来源与扫描节点交接记录不一致。");
        }

        if (!document.DSets.TryGetValue(SpDSetNames.Spectrum, out var spectrum) ||
            spectrum.X.UnitType != SpUnitType.Nanometer || spectrum.Y.UnitType != SpUnitType.Absorbance)
        {
            throw new InvalidDataException("正式原谱需要以 nm 表示波长并包含吸光度。");
        }

        return await calculations.CalculateAsync(new(work.RunId, work.CalculationNodeId, acquisitionId, source.Artifact.ArtifactId,
            operationId, source.Artifact.ContentSha256, source.Artifact.PointCount, work.PathLengthMm),
            spectrum.X.Values, spectrum.Y.Values, ct);
    }

    private static bool MatchesWork(ColourIntensityInput input, WorkflowResultWork work) =>
        input.RunId == work.RunId && input.CalculationNodeId == work.CalculationNodeId &&
        input.AcquisitionId == work.ScanOutput.AcquisitionId && input.ArtifactId == work.ScanOutput.ArtifactId &&
        input.OperationId == work.ScanEvidence.OperationId && input.PointCount == work.ScanEvidence.ReceivedPointCount &&
        input.PathLengthMm == work.PathLengthMm;
}
