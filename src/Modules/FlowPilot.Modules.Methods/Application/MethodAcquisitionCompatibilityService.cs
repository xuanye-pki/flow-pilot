using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application;

internal sealed class MethodAcquisitionCompatibilityService : IMethodAcquisitionCompatibility
{
    public IReadOnlyList<MethodCompatibilityIssue> EvaluateConfigurationCompatibility(
        WavelengthScanMethodRevision revision,
        Lambda35PeakCapabilities capabilities,
        IMethodValidation validator) =>
        MethodAcquisitionCompatibilityRules.EvaluateConfigurationCompatibility(revision, capabilities, validator);

    public IReadOnlyList<MethodCompatibilityIssue> EvaluateSampleTemplateCompatibility(
        MethodSampleTemplate? template)
    {
        var issues = new List<MethodCompatibilityIssue>();
        MethodAcquisitionCompatibilityRules.EvaluateSampleTemplateCompatibility(template, issues);
        return issues;
    }
}
