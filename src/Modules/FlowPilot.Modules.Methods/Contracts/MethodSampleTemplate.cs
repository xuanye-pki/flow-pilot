using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

public enum MethodPreparationSupport
{
    None,
    DissolvedSolid,
    DissolvedAndDilution,
}

// These identities belong to the method template. A runtime sample is owned by Samples.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodSampleTemplate(
    [property: JsonRequired] IReadOnlyList<MethodSampleTemplateRow> Rows,
    [property: JsonRequired] IReadOnlyList<MethodSampleTemplateColumn> Columns,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodSampleTableDisplay? Display = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PreparationMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ReplicatesPerSample = null)
{
    // Once opted in, even manual mode can hold dormant data that old clients must not drop.
    [JsonIgnore]
    public bool RequiresPreparationClient => RequiredPreparationSupport != MethodPreparationSupport.None;

    [JsonIgnore]
    public MethodPreparationSupport RequiredPreparationSupport =>
        PreparationMode == "DissolvedAndDilution" || Rows?.Any(row => row?.DissolvedSolid?.Dilution is not null) == true
            ? MethodPreparationSupport.DissolvedAndDilution
            : PreparationMode is not null || Rows?.Any(row => row?.DissolvedSolid is not null) == true
                ? MethodPreparationSupport.DissolvedSolid : MethodPreparationSupport.None;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodSampleTableDisplay(
    [property: JsonRequired] IReadOnlyList<MethodSampleColumnDisplay> Columns);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodSampleColumnDisplay(
    [property: JsonRequired] string ColumnId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Hidden = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PrecisionMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Digits = null);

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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodSampleSipper? Sipper = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodDissolvedSolidInputs? DissolvedSolid = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodDissolvedSolidInputs(
    string? WeightMg, string? PreparationVolumeMl,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MethodDilutionInputs? Dilution = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodDilutionInputs(string? AliquotVolumeMl, string? FinalVolumeMl);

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
