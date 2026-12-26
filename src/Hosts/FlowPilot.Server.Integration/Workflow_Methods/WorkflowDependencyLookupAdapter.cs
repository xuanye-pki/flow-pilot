using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowPilot.Server.Integration;

internal sealed class WorkflowDependencyLookupAdapter(
    IMethodQueries methods,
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
            if (revision is not null && await methods.IsMethodArchivedAsync(revision.MethodId, ct))
                return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: "已归档的方法不能新增工作流绑定。");
            if (revision is { Parameters: not null, ExpectedPointCount: { } points, ResultUnit: not null, ScanSpeedNmPerMin: not null, MethodType: WavelengthScanMethodConstants.DefaultMethodType, AcquisitionType: WavelengthScanMethodConstants.MpAcquisitionType })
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
                        points));
            }

            return new(WorkflowMethodLookupStatus.NotFound, DiagnosticMessage: "未找到指定的已发布采集方法修订。");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not look up published scan method revision {MethodRevisionId}.", methodRevisionId);
            return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: "无法查询采集方法修订。");
        }
    }

    public async Task<WorkflowProcessingMethodLookupResult> LookupProcessingMethodRevisionAsync(Guid methodRevisionId, CancellationToken ct = default)
    {
        if (methodRevisionId == Guid.Empty)
        {
            return new(WorkflowMethodLookupStatus.NotFound, DiagnosticMessage: "处理方法修订标识无效。");
        }

        try
        {
            var revision = await methods.GetRevisionAsync(methodRevisionId, ct).ConfigureAwait(false);
            if (revision is null)
            {
                var draft = await methods.GetMethodAsync(methodRevisionId, ct).ConfigureAwait(false);
                return draft is not null
                    ? new(WorkflowMethodLookupStatus.DraftOnly, DiagnosticMessage: "引用的处理方法尚未发布。")
                    : new(WorkflowMethodLookupStatus.NotFound, DiagnosticMessage: "未找到指定的已发布处理方法修订。");
            }

            if (await methods.IsMethodArchivedAsync(revision.MethodId, ct).ConfigureAwait(false))
                return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: "已归档的方法不能新增工作流绑定。");

            if (revision.Configuration is not { } configuration)
                return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: "所选方法修订缺少完整配置。");

            var processing = configuration.Processing;
            var enabledSteps = (processing?.PreProcessChain ?? [])
                .Concat(processing?.PostProcessChain ?? [])
                .Where(step => step.Enabled)
                .ToArray();
            if (enabledSteps.Length == 0)
                return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: "所选方法修订没有启用的数据处理步骤。");

            if (enabledSteps.Any(step => step.Type != "Equation" || step.Equation is null))
                return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: "所选方法修订包含当前工作流计算引擎暂不支持的处理步骤。");

            var spectrumNames = new HashSet<string>(StringComparer.Ordinal);
            var sampleVariables = new Dictionary<string, WorkflowNumericVariable>(StringComparer.Ordinal);
            var equations = new List<WorkflowEquation>(enabledSteps.Length);

            foreach (var step in enabledSteps)
            {
                foreach (var operand in step.Equation!.Operands)
                {
                    if (operand.Shape == "NumericSeries" && !operand.IsResult)
                    {
                        spectrumNames.Add(operand.Name);
                    }
                    else if (operand.Shape == "Scalar" && operand.Scope == "Sample" && !operand.IsResult)
                    {
                        var normalizedUnit = string.IsNullOrWhiteSpace(operand.Unit) ? null : operand.Unit.Trim();
                        if (sampleVariables.TryGetValue(operand.Name, out var existing))
                        {
                            if (existing.Unit != normalizedUnit)
                                return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: $"方法处理变量 [{operand.Name}] 的单位不一致。");
                        }
                        else
                        {
                            sampleVariables.Add(operand.Name, new(operand.Name, "number", normalizedUnit));
                        }
                    }
                    else
                    {
                        return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: $"所选方法修订包含当前工作流计算引擎暂不支持的操作数：{operand.Name}。");
                    }
                }

                var variableName = step.Parameters.GetValueOrDefault("variableName");
                var name = string.IsNullOrWhiteSpace(variableName) ? step.Name ?? "" : variableName.Trim();
                equations.Add(new(name, step.Equation.Text, RegisterResult: true, Unit: null));
            }

            if (spectrumNames.Count > 1)
                return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: "所选方法修订引用了多个不同的光谱变量，当前工作流不支持自动绑定。");

            var spectrumName = spectrumNames.Count == 1 ? spectrumNames.Single() : "Spectrum";
            var formula = new WorkflowFormula(sampleVariables.Values.ToArray(), equations, spectrumName);
            return new(
                WorkflowMethodLookupStatus.Published,
                new WorkflowProcessingMethodSource(
                    revision.RevisionId,
                    revision.MethodId,
                    revision.MethodName,
                    revision.RevisionNumber,
                    configuration.InstrumentModel,
                    revision.MethodType,
                    formula));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not look up published processing method revision {MethodRevisionId}.", methodRevisionId);
            return new(WorkflowMethodLookupStatus.Unavailable, DiagnosticMessage: "无法查询处理方法修订。");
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

internal sealed class WorkflowFormulaAdapter(IFormulaValidationService formulaValidation) : IWorkflowFormulaValidator
{
    public void RequireExecutable(WorkflowProcessingConfigSnapshot snapshot)
    {
        try
        {
            formulaValidation.RequireSupportedSnapshot(MapSnapshot(snapshot));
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
            snapshot.SampleFields.Select(field => new CalculationSampleField(field.Name, field.Type, field.Unit)).ToArray(),
            snapshot.MethodBinding is { } binding
                ? new MethodProcessingSource(
                    binding.BindingMode,
                    binding.MethodRevisionId,
                    binding.MethodId,
                    binding.MethodName,
                    binding.MethodRevisionNumber,
                    binding.InstrumentModel,
                    binding.MethodType)
                : null);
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
        var analysis = formulaValidation.Analyze(formula.SpectrumName,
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
