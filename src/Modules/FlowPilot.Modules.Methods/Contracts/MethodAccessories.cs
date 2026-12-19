using System.Text.Json.Serialization;

namespace FlowPilot.Modules.Methods.Contracts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MethodAccessories(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LinearCellChangerSettings? LinearCellChanger = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LegacyAutoSamplerSettings? LegacyAutoSampler = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LinearCellChangerSettings(
    [property: JsonRequired] bool Enabled,
    [property: JsonRequired] int SlotCount,
    [property: JsonRequired] IReadOnlyList<int> EnabledSlots,
    [property: JsonRequired] bool AutozeroEveryCell,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AutozeroCell = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LegacyAutoSamplerSettings([property: JsonRequired] bool Enabled);
