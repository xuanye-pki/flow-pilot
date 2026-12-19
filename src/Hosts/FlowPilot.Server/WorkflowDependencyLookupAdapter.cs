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
            if (revision is { MethodType: WavelengthScanMethodConstants.DefaultMethodType, AcquisitionType: WavelengthScanMethodConstants.MpAcquisitionType })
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

internal sealed class WorkflowFormulaAdapter : IWorkflowFormulaValidator
{
    public void RequireExecutable(WorkflowProcessingConfigSnapshot snapshot)
    {
        try
        {
            FormulaValidation.RequireSupportedSnapshot(MapSnapshot(snapshot));
        }
        catch (CalculationRequestException ex)
        {
            throw new WorkflowCompatibilityException("WorkflowFormulaExecutionUnavailable", ex.Message);
        }
    }

    internal static ProcessingConfigSnapshot MapSnapshot(WorkflowProcessingConfigSnapshot snapshot)
    {
        var functions = snapshot.Functions.Select(f => new FunctionVersion(f.Name, f.Arity, f.Version)).ToArray();
        return new(snapshot.ConfigId, snapshot.FormulaRevision, snapshot.NumericPolicy, null,
            snapshot.Steps.Select(step => new ExpressionStepSnapshot(snapshot.ProcessorId, snapshot.ProcessorVersion,
                snapshot.FormulaRevision, step.Expression, snapshot.ParserVersion, snapshot.ExpressionSemanticsVersion,
                functions, [], step.Name, step.Unit, step.RegisterResult)).ToArray(),
            snapshot.FormatVersion, new(snapshot.Spectrum.Name, snapshot.Spectrum.Type, snapshot.Spectrum.Unit,
                snapshot.Spectrum.Source.NodeId, snapshot.Spectrum.Source.PortId),
            snapshot.SampleFields.Select(field => new CalculationSampleField(field.Name, field.Type, field.Unit)).ToArray());
    }

    internal static CalculationSampleInput? MapSampleInput(Guid runId, WorkflowProcessingConfigSnapshot snapshot, WorkflowRun? run)
    {
        if (snapshot.SampleFields.Count == 0) return null;
        var waits = (run?.Waits ?? []).Where(wait => wait.SampleRow is not null).ToArray();
        if (waits is not [{ SampleRow: { } row, Receipt: { SampleInput: { } confirmed } receipt } wait] ||
            run?.RunId != runId || row.AnalysisScopeId != runId || row.RowId == Guid.Empty || row.RowId != confirmed.RowId ||
            receipt.RunId != runId || receipt.WaitId != wait.WaitId || confirmed.InputRevisionId == Guid.Empty)
            throw new CalculationRequestException("WorkflowSampleInputEvidenceMissing", "缺少匹配的已确认样品行或输入修订。");

        var fields = snapshot.SampleFields.Select(declaration =>
        {
            var matches = confirmed.Fields.Where(field => field.Name == declaration.Name).ToArray();
            if (matches is not [var matched] || matched.Unit != declaration.Unit || !double.IsFinite(matched.Value) || matched.Value <= 0)
                throw new CalculationRequestException("InvalidWorkflowSampleInput", $"已确认样品字段 {declaration.Name} 不匹配或数值无效。");
            return new CalculationSampleValue(matched.Name, matched.Unit, matched.Value);
        }).ToArray();
        return new(row.AnalysisScopeId, confirmed.RowId, confirmed.InputRevisionId, fields);
    }

    public WorkflowFormulaAnalysis Analyze(string nodeId, WorkflowFormula formula, WorkflowScan? scan)
    {
        var spectrum = scan is null ? null : new FormulaSpectrum(scan.StartNm, scan.EndNm, scan.IntervalNm,
            scan.MeasurementMode == WavelengthScanMethodConstants.AbsorbanceMode ? "Abs" : scan.ResultUnit);
        var analysis = FormulaValidation.Analyze(formula.SpectrumName,
            formula.NumericVariables.Select(v => v.Name).ToArray(),
            formula.Steps.Select(s => new FormulaStep(s.Name, s.Expression, s.Unit, s.RegisterResult)).ToArray(), spectrum);
        var issues = analysis.Issues.Select(i => new WorkflowIssue(i.Code, i.Message, nodeId, StepNumber: i.StepNumber,
                VariableRow: i.VariableRow, Field: i.Field, Start: i.Start, Length: i.Length)).ToArray();
        var version = analysis.Version;
        return new(issues, spectrum?.Unit, analysis.NumericPolicy, version.ProcessorId, version.ProcessorVersion,
            version.ParserVersion, version.ExpressionSemanticsVersion,
            version.Functions.Select(f => new WorkflowFunctionVersion(f.Name, f.Arity, f.Version)).ToArray());
    }
}
