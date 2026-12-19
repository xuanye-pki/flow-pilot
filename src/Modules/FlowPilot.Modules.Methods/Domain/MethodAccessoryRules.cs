using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodAccessoryRules
{
    // Frozen Spectrum UV editor capabilities. PTCK-specific models are not implied here.
    public static IReadOnlyList<int> CellCounts(string model) => model switch
    {
        "Lambda 365+" or "Lambda 365" => [5, 8],
        MethodConfigurationRules.ScanModel => [8],
        "Lambda 45" => [5, 6, 8, 9, 13],
        _ => [],
    };

    public static bool HasActiveSampleHandling(MethodConfiguration configuration) =>
        configuration.Accessories?.LinearCellChanger?.Enabled == true
        || configuration.Accessories?.LegacyAutoSampler?.Enabled == true;

    public static void Validate(MethodConfiguration configuration, List<MethodValidationIssue> issues)
    {
        var holder = configuration.Accessories?.LinearCellChanger;
        const string path = "configuration.accessories.linearCellChanger";
        if (configuration.Accessories?.LegacyAutoSampler?.Enabled == true)
        {
            if (holder?.Enabled == true)
                issues.Add(new($"{path}.enabled", "ExclusiveSampleAccessories", "线性池架和 Legacy AutoSampler 不能同时启用。"));
            else
                issues.Add(new("configuration.accessories.legacyAutoSampler.enabled", "LegacyAutoSamplerConfigurationUnavailable",
                    "Legacy AutoSampler 的配置暂不可用。"));
        }

        // PostgreSQL JSONB cannot store a NUL, including in an inactive accessory's description.
        if (holder?.Description is { } description && (description.Length > 1000 || description.Contains('\0')))
            issues.Add(new($"{path}.description", "InvalidAccessoryDescription", "线性池架说明不可含空字符且最多 1000 字符。"));

        if (holder?.Enabled != true) return;

        var temperature = MethodPeltierRules.GetCapability(configuration.InstrumentModel);
        var counts = configuration.Accessories?.Peltier is { Enabled: true, Kind: "PTCK" }
            && temperature?.ControllerKind == "PTCK" ? temperature.LinkedCellChangerSlotCounts : CellCounts(configuration.InstrumentModel);
        var countValid = counts.Contains(holder.SlotCount);
        if (!countValid)
            issues.Add(new($"{path}.slotCount", "UnsupportedCellChanger", "此仪器型号不支持所选线性池架。"));

        bool Physical(int slot) => slot >= 1 && slot <= holder.SlotCount;
        var enabled = holder.EnabledSlots is { Count: > 0 } ? holder.EnabledSlots.ToHashSet() : null;
        if (enabled is null || enabled.Count != holder.EnabledSlots.Count || enabled.Any(slot => !Physical(slot)))
            issues.Add(new($"{path}.enabledSlots", "InvalidCellChangerSlots", "请选择至少一个不重复且有效的物理槽位。"));
        else if (countValid)
        {
            var rows = configuration.SampleTemplate?.Rows;
            for (var i = 0; i < (rows?.Count ?? 0); i++)
                if (rows![i] is { } row && (row.Cell is not { } cell || !enabled.Contains(cell)))
                    issues.Add(new($"configuration.sampleTemplate.rows[{i}].cell", "InvalidSampleCell", "样品位置必须是已启用的线性池架槽位。"));
        }

        // A physical Autozero cell can be reserved independently from the sample slot mask.
        if (!holder.AutozeroEveryCell && (holder.AutozeroCell is not { } zero || !Physical(zero)))
            issues.Add(new($"{path}.autozeroCell", "InvalidCellChangerAutozeroCell", "固定 Autozero 位置必须是有效的物理槽位。"));
    }
}
