using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;

namespace FlowPilot.Server;

internal sealed class WorkflowDependencyLookupAdapter(
    IWavelengthScanMethods methods,
    IScientificCalculations calculations,
    ILogger<WorkflowDependencyLookupAdapter> logger) : IWorkflowDependencyLookup
{
    public async Task<WorkflowMethodLookupResult> LookupMethodRevisionAsync(Guid methodRevisionId, CancellationToken ct = default)
    {
        if (methodRevisionId == Guid.Empty)
        {
            return new(WorkflowMethodLookupStatus.NotFound, DiagnosticMessage: "采集方法修订标识无效。");
        }

        try
        {
            var revision = await methods.GetRevisionAsync(methodRevisionId, ct).ConfigureAwait(false);
            if (revision is not null)
            {
                var p = revision.Parameters;
                return new(
                    WorkflowMethodLookupStatus.Published,
                    new WorkflowScan(
                        revision.RevisionId,
                        revision.MethodId,
                        revision.MethodCode,
                        revision.MethodName,
                        revision.RevisionNumber,
                        p.StartWavelengthNm,
                        p.EndWavelengthNm,
                        p.IntervalNm,
                        p.ScanSpeedCode,
                        p.MeasurementMode,
                        revision.ResultUnit,
                        revision.ExpectedPointCount));
            }

            return new(WorkflowMethodLookupStatus.NotFound, DiagnosticMessage: "未找到指定的已发布采集方法修订。");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not look up published scan method revision {MethodRevisionId}.", methodRevisionId);
            return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: "无法查询采集方法修订。");
        }
    }

    public Task<WorkflowProcessingConfigSummary?> LookupProcessingConfigAsync(string configId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(configId))
        {
            return Task.FromResult<WorkflowProcessingConfigSummary?>(null);
        }

        var config = calculations.FindPublishedConfig(configId);
        return Task.FromResult<WorkflowProcessingConfigSummary?>(config is null
            ? null
            : new(config.ConfigId, config.DisplayName, config.FormulaRevision, config.OutputUnit, config.ReferencePathLengthMm));
    }
}
