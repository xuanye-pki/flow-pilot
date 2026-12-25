using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodProcessingConfiguration(
    [property: JsonRequired] IReadOnlyList<MethodProcessingStep> PreProcessChain,
    [property: JsonRequired] IReadOnlyList<MethodProcessingStep> PostProcessChain);

// Negotiated only for Scan draft authoring. The values remain raw strings in the existing step dictionary.
public static class MethodPeakThresholdPair
{
    public const string AbsorbanceKey = "thresholdA";
    public const string TransmittanceKey = "thresholdT";
    public const string HeaderName = "X-FlowPilot-Peak-Thresholds";
    public const string VersionToken = "1";
    public const int Version = 1;

    public const string ClientUnsupportedCode = "MethodPeakThresholdsClientUnsupported";
    public const string ClientUnsupportedMessage = "此方法含独立的吸光度和透射率峰阈值。请使用支持此设置的 Flow Pilot 版本。";

    public static bool HasAny(MethodProcessingConfiguration? processing) =>
        processing?.PreProcessChain?.Any(HasReservedKey) == true ||
        processing?.PostProcessChain?.Any(HasReservedKey) == true;

    private static bool HasReservedKey(MethodProcessingStep? step) =>
        step?.Parameters is { } p && (p.ContainsKey(AbsorbanceKey) || p.ContainsKey(TransmittanceKey));
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodProcessingStep(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Type,
    [property: JsonRequired] bool Enabled,
    [property: JsonRequired] IReadOnlyList<Guid> DependsOn,
    [property: JsonRequired] IReadOnlyDictionary<string, string> Parameters,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodEquationDefinition? Equation = null,
    string? Name = null)
{
    // Accept legacy labels on input, but only equations own a name.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; } = Type == "Equation" ? Name : null;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodEquationDefinition(
    [property: JsonRequired] string Kind,
    [property: JsonRequired] string Text,
    [property: JsonRequired] IReadOnlyList<MethodEquationOperand> Operands,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodEquationResultColumn? EquationResult = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodEquationCondition? Condition = null)
{
    public const string Formula = "Formula";
    public const int MaxTextLength = 512;
    public const int MaxOperands = 12;
    public const int MaxNameLength = 48;

    public bool IsWellFormed() =>
        Kind == Formula && Text is not null && Text.Length <= MaxTextLength && !Text.Contains('\0') &&
        Operands is not null && Operands.Count <= MaxOperands &&
        Operands.All(operand => operand is not null && operand.IsWellFormed()) &&
        Operands.Select(operand => operand.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Operands.Count &&
        (EquationResult is null || EquationResult.IsWellFormed()) &&
        (Condition is null || Condition.IsWellFormed());
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodEquationDecimalSetting(
    [property: JsonRequired] string Mode,
    [property: JsonRequired] int SignificantFigure,
    [property: JsonRequired] int DecimalPlace)
{
    internal bool IsWellFormed() =>
        Mode is "SignificantFigure" or "DecimalPlace" &&
        SignificantFigure is >= 1 and <= 15 &&
        DecimalPlace is >= 0 and <= 15;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodEquationResultColumn(
    [property: JsonRequired] string ColumnName,
    string? Unit = null,
    string? Color = null,
    MethodEquationDecimalSetting? DecimalSetting = null)
{
    public const int MaxColumnNameLength = 64;
    public const int MaxUnitLength = 24;

    internal bool IsWellFormed() =>
        ColumnName is { Length: > 0 and <= MaxColumnNameLength } && ColumnName == ColumnName.Trim() &&
        ColumnName.All(c => !char.IsControl(c)) &&
        (Unit is null || Unit.Length <= MaxUnitLength && Unit == Unit.Trim() && Unit.All(c => !char.IsControl(c))) &&
        (Color is null || Color is "default" or "teal" or "blue" or "amber" or "rose" or "violet") &&
        (DecimalSetting is null || DecimalSetting.IsWellFormed());
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodEquationConditionAction(
    [property: JsonRequired] string ActionType,
    string? Extra = null,
    bool ApplyToRow = false,
    string? FillColor = null)
{
    public const int MaxExtraLength = 64;

    internal bool IsWellFormed() =>
        ActionType is "None" or "ReplaceWithText" or "AddText" or "StyleChangeOnly" &&
        (Extra is null || Extra.Length <= MaxExtraLength && Extra.All(c => !char.IsControl(c))) &&
        (ActionType is not ("None" or "StyleChangeOnly") || string.IsNullOrEmpty(Extra)) &&
        (FillColor is null || FillColor is "" or "positive" or "information" or "caution" or "negative" or "neutral");
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodEquationCondition(
    string? TargetVariable,
    [property: JsonRequired] string Operator,
    string? Value1,
    string? Value2,
    [property: JsonRequired] MethodEquationConditionAction TrueAction,
    [property: JsonRequired] MethodEquationConditionAction FalseAction)
{
    public const int MaxOperandLength = 64;

    internal bool IsWellFormed() =>
        (TargetVariable is null || TargetVariable.Length <= MaxOperandLength && TargetVariable.All(c => !char.IsControl(c))) &&
        Operator is "<>" or "<=" or ">=" or "<" or ">" or "=" or "Between" or "NotBetween" &&
        (Value1 is null || Value1.Length <= MaxOperandLength && Value1.All(c => !char.IsControl(c))) &&
        (Value2 is null || Value2.Length <= MaxOperandLength && Value2.All(c => !char.IsControl(c))) &&
        TrueAction is not null && TrueAction.IsWellFormed() &&
        FalseAction is not null && FalseAction.IsWellFormed();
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
