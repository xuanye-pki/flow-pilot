namespace FlowPilot.Modules.Methods.Contracts;

public sealed record MethodCompatibilityIssue(
    string Code,
    string Message,
    string? Field = null);

public static class MethodAcquisitionCompatibilityConstants
{
    public const string MultiSampleAcquisitionNotSupportedCode = "MultiSampleAcquisitionNotSupported";
}

public interface IMethodAcquisitionCompatibility
{
    IReadOnlyList<MethodCompatibilityIssue> EvaluateConfigurationCompatibility(
        WavelengthScanMethodRevision revision,
        Lambda35PeakCapabilities capabilities,
        IMethodValidation validator);

    IReadOnlyList<MethodCompatibilityIssue> EvaluateSampleTemplateCompatibility(
        MethodSampleTemplate? template);
}
