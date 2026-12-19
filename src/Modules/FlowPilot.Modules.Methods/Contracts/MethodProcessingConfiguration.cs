using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodProcessingConfiguration(
    [property: JsonRequired] IReadOnlyList<MethodProcessingStep> PreProcessChain,
    [property: JsonRequired] IReadOnlyList<MethodProcessingStep> PostProcessChain);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodProcessingStep(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Type,
    [property: JsonRequired] string Name,
    [property: JsonRequired] bool Enabled,
    [property: JsonRequired] IReadOnlyList<Guid> DependsOn,
    [property: JsonRequired] IReadOnlyDictionary<string, string> Parameters);

public sealed record MethodProcessingRevision(
    Guid MethodId,
    string Revision,
    long FirstSavedDraftVersion,
    DateTimeOffset FirstSavedAtUtc,
    MethodProcessingConfiguration Configuration);
