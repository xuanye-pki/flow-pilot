using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodAcquisitionCompatibilityRules
{
    public static IReadOnlyList<MethodCompatibilityIssue> EvaluateConfigurationCompatibility(
        WavelengthScanMethodRevision revision,
        Lambda35PeakCapabilities capabilities,
        IMethodValidation validator)
    {
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(validator);

        var issues = new List<MethodCompatibilityIssue>();
        if (revision.MethodType != WavelengthScanMethodConstants.DefaultMethodType)
        {
            issues.Add(new("UnsupportedMethodType", "此方法类型不支持扫描执行。"));
            return issues;
        }

        if (!string.Equals(revision.AcquisitionType, capabilities.AcquisitionType, StringComparison.Ordinal))
        {
            issues.Add(new MethodCompatibilityIssue(
                "UnsupportedAcquisitionType",
                $"方法采集类型（{revision.AcquisitionType}）与当前工作区支持的 {capabilities.AcquisitionType} 不匹配。"));
        }

        if (revision.Publication is { } publication)
        {
            EvaluateFrozenConfigurationCompatibility(revision, publication.Configuration, capabilities, validator, issues);
            return issues;
        }

        // Legacy revisions published before publication provenance was stored retain parameter-only validation.
        var validation = validator.ValidateDraft(new ValidateMethodDraftRequest(
            revision.MethodName,
            new ScanMethodConfiguration(1, capabilities.TargetModel, revision.Parameters),
            revision.MethodDescription));
        foreach (var issue in validation.Issues)
        {
            issues.Add(new MethodCompatibilityIssue(issue.Code, issue.Message, issue.Field));
        }

        return issues;
    }

    public static void EvaluateFrozenConfigurationCompatibility(
        WavelengthScanMethodRevision revision,
        MethodConfiguration? frozen,
        Lambda35PeakCapabilities capabilities,
        IMethodValidation validator,
        List<MethodCompatibilityIssue> issues)
    {
        if (frozen is null)
        {
            issues.Add(new MethodCompatibilityIssue(
                "MethodExecutionUnavailable",
                "已发布方法缺少冻结配置，无法在当前机型上执行。",
                "configuration"));
            return;
        }

        if (frozen.SchemaVersion != 1)
        {
            issues.Add(new MethodCompatibilityIssue(
                "UnsupportedSchemaVersion",
                $"方法配置版本（{frozen.SchemaVersion}）与当前执行器支持的版本（1）不兼容。",
                "configuration.schemaVersion"));
        }

        if (!string.Equals(frozen.InstrumentModel, capabilities.TargetModel, StringComparison.Ordinal))
        {
            issues.Add(new MethodCompatibilityIssue(
                "InstrumentModelIncompatible",
                $"冻结方法目标机型（{frozen.InstrumentModel}）与当前执行器支持机型（{capabilities.TargetModel}）不兼容。",
                "configuration.instrumentModel"));
        }

        if (MethodPeakThresholdPair.HasAny(frozen.Processing))
        {
            issues.Add(new MethodCompatibilityIssue(
                "MethodPeakThresholdsExecutionUnavailable",
                "独立的吸光度和透射率峰阈值仅支持草稿和预览，不能执行。",
                "configuration.processing"));
        }

        if (frozen.Processing is { } processing &&
            (processing.PreProcessChain?.Any(step => step?.Enabled == true) == true ||
             processing.PostProcessChain?.Any(step => step?.Enabled == true) == true))
        {
            issues.Add(new MethodCompatibilityIssue(
                "MethodProcessingExecutionUnavailable",
                "已启用的数据处理步骤目前仅支持编辑，不能执行。",
                "configuration.processing"));
        }

        if (frozen.Accessories?.Peltier?.Enabled == true)
        {
            issues.Add(new MethodCompatibilityIssue(
                "MethodTemperatureExecutionUnavailable",
                "温控附件仅支持离线配置，尚未验证真实执行能力。",
                "configuration.accessories.peltier.enabled"));
        }

        if (frozen.Accessories?.Sipper?.Enabled == true)
        {
            issues.Add(new MethodCompatibilityIssue(
                "MethodFluidicsExecutionUnavailable",
                "Sipper 仅支持离线配置，尚未验证真实执行能力。",
                "configuration.accessories.sipper.enabled"));
        }

        if (frozen.Accessories?.Stirrer?.Enabled == true)
        {
            issues.Add(new MethodCompatibilityIssue(
                "MethodFluidicsExecutionUnavailable",
                "磁力搅拌器仅支持离线配置，尚未验证真实执行能力。",
                "configuration.accessories.stirrer.enabled"));
        }

        if (frozen.Accessories?.LegacyAutoSampler?.Enabled == true)
        {
            issues.Add(new MethodCompatibilityIssue(
                "MethodAutoSamplerExecutionUnavailable",
                "AutoSampler 仅支持离线配置，尚未验证真实执行能力。",
                "configuration.accessories.legacyAutoSampler.enabled"));
        }

        if (frozen.Accessories?.LinearCellChanger?.Enabled == true)
        {
            issues.Add(new MethodCompatibilityIssue(
                "MethodAccessoryExecutionUnavailable",
                "线性池架仅支持配置，尚未验证真实执行能力。",
                "configuration.accessories.linearCellChanger.enabled"));
        }

        if (frozen is not ScanMethodConfiguration scan)
        {
            issues.Add(new MethodCompatibilityIssue(
                "MethodExecutionUnavailable",
                "冻结配置不是可执行的扫描方法。",
                "configuration"));
        }
        else
        {
            if (scan.Use100Baseline)
            {
                issues.Add(new MethodCompatibilityIssue(
                    "MethodExecutionUnavailable",
                    "不支持启用 100%T / 0A 基线的扫描配置。",
                    "configuration.use100Baseline"));
            }

            if (scan.Use0Baseline)
            {
                issues.Add(new MethodCompatibilityIssue(
                    "MethodExecutionUnavailable",
                    "不支持启用 0%T 基线的扫描配置。",
                    "configuration.use0Baseline"));
            }

            if (scan.Cycles is { Count: > 1 })
            {
                issues.Add(new MethodCompatibilityIssue(
                    "MethodCycleExecutionUnavailable",
                    "多周期扫描仅支持草稿编辑和预估，不能执行。",
                    "configuration.cycles.count"));
            }
            else if (scan.Cycles is { Count: < 1 })
            {
                issues.Add(new MethodCompatibilityIssue(
                    "MethodExecutionUnavailable",
                    "扫描周期配置无效，无法执行。",
                    "configuration.cycles.count"));
            }

            if (scan.ReferenceAcquisition is not null || scan.Acquisition is null)
            {
                issues.Add(new MethodCompatibilityIssue(
                    "MethodExecutionUnavailable",
                    $"目前仅支持执行 {capabilities.TargetModel} 的原生扫描参数配置。",
                    "configuration"));
            }
            else if (scan.Acquisition.MeasurementMode is not
                (WavelengthScanMethodConstants.AbsorbanceMode or WavelengthScanMethodConstants.PercentTransmittanceMode))
            {
                issues.Add(new MethodCompatibilityIssue(
                    "MethodExecutionUnavailable",
                    $"目前仅支持执行 {capabilities.TargetModel} 的吸光度或透射率扫描。",
                    "configuration.acquisition.measurementMode"));
            }
        }

        EvaluateSampleTemplateCompatibility(frozen.SampleTemplate, issues);

        // Allow peak threshold pairs here so ValidateDraft continues checking the rest of the frozen configuration
        // without duplicating or short-circuiting the MethodPeakThresholdsExecutionUnavailable issue above.
        var frozenValidation = validator.ValidateDraft(
            new ValidateMethodDraftRequest(revision.MethodName, frozen, revision.MethodDescription),
            allowPeakThresholdPair: true);
        foreach (var issue in frozenValidation.Issues)
        {
            if (!issues.Any(existing =>
                string.Equals(existing.Code, issue.Code, StringComparison.Ordinal) &&
                string.Equals(existing.Field, issue.Field, StringComparison.Ordinal)))
            {
                issues.Add(new MethodCompatibilityIssue(issue.Code, issue.Message, issue.Field));
            }
        }
    }

    public static void EvaluateSampleTemplateCompatibility(
        MethodSampleTemplate? template,
        List<MethodCompatibilityIssue> issues)
    {
        if (template is null) return;

        if (template.Rows is { Count: > 1 })
        {
            issues.Add(new MethodCompatibilityIssue(
                MethodAcquisitionCompatibilityConstants.MultiSampleAcquisitionNotSupportedCode,
                $"独立单次扫描采集不支持多样品表运行（当前包含 {template.Rows.Count} 行样品），不能自动退化为单次扫描。",
                "configuration.sampleTemplate.rows"));
        }

        if (template.ReplicatesPerSample is > 1)
        {
            issues.Add(new MethodCompatibilityIssue(
                MethodAcquisitionCompatibilityConstants.MultiSampleAcquisitionNotSupportedCode,
                $"独立单次扫描采集不支持重复测定（replicatesPerSample={template.ReplicatesPerSample}），不能自动退化为单次扫描。",
                "configuration.sampleTemplate.replicatesPerSample"));
        }

        if (template.FormatSettings is { } fmt &&
            (fmt.ControlAtStart == true || fmt.ControlAtEnd == true || fmt.ControlEveryRows is not null))
        {
            issues.Add(new MethodCompatibilityIssue(
                MethodAcquisitionCompatibilityConstants.MultiSampleAcquisitionNotSupportedCode,
                "独立单次扫描采集不支持自动插入控制样配置（controlAtStart / controlEveryRows / controlAtEnd），不能自动退化为单次扫描。",
                "configuration.sampleTemplate.formatSettings"));
        }

        if (template.Rows?.Any(r => r?.Type == "Control") == true)
        {
            issues.Add(new MethodCompatibilityIssue(
                MethodAcquisitionCompatibilityConstants.MultiSampleAcquisitionNotSupportedCode,
                "独立单次扫描采集不支持控制样（Control）行运行，不能自动退化为单次扫描。",
                "configuration.sampleTemplate.rows"));
        }
    }
}
