using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

// These identities belong to the method template. A runtime sample is owned by Samples.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodSampleTemplate(
    [property: JsonRequired] IReadOnlyList<MethodSampleTemplateRow> Rows,
    [property: JsonRequired] IReadOnlyList<MethodSampleTemplateColumn> Columns);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodSampleTemplateRow(
    [property: JsonRequired] Guid Id,
    Guid? GroupId,
    [property: JsonRequired] string SampleId,
    [property: JsonRequired] string Type,
    string? Description,
    string? Comments,
    string? Concentration,
    string? Factor,
    [property: JsonRequired] IReadOnlyDictionary<Guid, string?> Values,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Cell = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TargetTemperatureCOverride = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodSampleAutoSampler? AutoSampler = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodSampleSipper? Sipper = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodSampleSipper(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FillSecondsOverride = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PurgeSecondsOverride = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DelaySecondsOverride = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodSampleAutoSampler(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Position = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReturnPosition = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ProbeDepthMmOverride = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FillSecondsOverride = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PurgeSecondsOverride = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DelaySecondsOverride = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodSampleTemplateColumn(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] string Name,
    [property: JsonRequired] string Kind,
    [property: JsonRequired] string FieldType,
    string? Unit,
    bool Required,
    [property: JsonRequired] IReadOnlyList<string> Choices);
