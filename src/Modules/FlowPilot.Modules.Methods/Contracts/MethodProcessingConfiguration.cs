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
    [property: JsonRequired] IReadOnlyDictionary<string, string> Parameters,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodEquationDefinition? Equation = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodEquationDefinition(
    [property: JsonRequired] string Kind,
    [property: JsonRequired] string Text,
    [property: JsonRequired] IReadOnlyList<MethodEquationOperand> Operands)
{
    public const string Formula = "Formula";
    public const int MaxTextLength = 512;
    public const int MaxOperands = 12;
    public const int MaxNameLength = 48;

    public bool IsWellFormed() =>
        Kind == Formula && Text is not null && Text.Length <= MaxTextLength && !Text.Contains('\0') &&
        Operands is not null && Operands.Count <= MaxOperands &&
        Operands.All(operand => operand is not null && operand.IsWellFormed()) &&
        Operands.Select(operand => operand.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Operands.Count;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodEquationOperand(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string Shape,
    [property: JsonRequired] string Scope,
    string? Unit = null,
    bool IsResult = false)
{
    internal bool IsWellFormed() =>
        Name is { Length: > 0 and <= MethodEquationDefinition.MaxNameLength } && Name == Name.Trim() &&
        Name.All(c => c is not '[' and not ']' && !char.IsControl(c)) &&
        (Shape is "Scalar" && Scope is "Sample" or "Standard" && !IsResult ||
         Shape is "NumericSeries" && Scope is "All" or "Sample" or "Standard" or "Blank" or "Control") &&
        (Unit is null || Unit is { Length: > 0 and <= 24 } && Unit == Unit.Trim() && Unit.All(c => !char.IsControl(c)));
}

public sealed record MethodProcessingRevision(
    Guid MethodId,
    string Revision,
    long FirstSavedDraftVersion,
    DateTimeOffset FirstSavedAtUtc,
    MethodProcessingConfiguration Configuration);
