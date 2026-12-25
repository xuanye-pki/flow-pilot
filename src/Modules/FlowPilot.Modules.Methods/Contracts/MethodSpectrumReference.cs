namespace FlowPilot.Modules.Methods.Contracts;

/// <summary>Exact reference to one sealed managed acquisition artifact, not a file path or display name.</summary>
public sealed record MethodSpectrumReference(Guid AcquisitionId, Guid ArtifactId, string FormatId, string ContentSha256)
{
    public static bool IsPinField(string key) => key is "referenceAcquisitionId" or "referenceArtifactId" or "referenceFormatId" or "referenceSha256";

    public static bool RequiresReference(string type, IReadOnlyDictionary<string, string> parameters) =>
        type == "Difference" ||
        type == "Arithmetic" &&
        parameters.GetValueOrDefault("operand") == "Reference" &&
        parameters.GetValueOrDefault("operator") is not ("log" or "ln" or "sqr" or "sqrt");

    public static MethodSpectrumReference? Read(IReadOnlyDictionary<string, string> parameters)
    {
        var format = parameters.GetValueOrDefault("referenceFormatId");
        var hash = parameters.GetValueOrDefault("referenceSha256");
        return Guid.TryParseExact(parameters.GetValueOrDefault("referenceAcquisitionId"), "D", out var acquisition) && acquisition != Guid.Empty &&
            Guid.TryParseExact(parameters.GetValueOrDefault("referenceArtifactId"), "D", out var artifact) && artifact != Guid.Empty &&
            format is { Length: > 0 and <= 80 } && format.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') &&
            hash is { Length: 64 } && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
            ? new(acquisition, artifact, format, hash) : null;
    }
}
