using System.Globalization;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Modules.Methods.Domain;

internal static class MethodSampleTemplateRules
{
    private const decimal MaxVolumeMl = 999999.99m;
    private const int MaxSampleIdPrefixLength = 64;

    public static void Validate(MethodConfiguration configuration, List<MethodValidationIssue> issues, bool draftOnly = false)
    {
        if (configuration.SampleTemplate is not { } template) return;

        void Issue(string field, string code, string message) =>
            issues.Add(new($"configuration.sampleTemplate.{field}", code, message));

        if (template.ReplicatesPerSample is < 1 or > 9)
            Issue("replicatesPerSample", "InvalidSampleReplicateCount", "每个样品的重复次数必须为 1–9。");

        var quantitative = configuration is ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration;
        if (!quantitative && template.PreparationMode is { } preparationMode)
            ValidateNonQuantPreparationMode(configuration, preparationMode, Issue);

        if (template.FormatSettings is { } formatSettings)
            ValidateFormatSettings(formatSettings, Issue);

        static bool SafeText(string? text, int max) => text is null || (text.Length <= max && !text.Contains('\0'));
        static bool DecimalInput(string? text) => string.IsNullOrWhiteSpace(text) ||
            decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        var columns = new Dictionary<Guid, MethodSampleTemplateColumn>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasTag = false;
        if (template.Columns is null)
            Issue("columns", "MissingSampleColumns", "必须提供样品自定义列列表。");
        for (var i = 0; i < (template.Columns?.Count ?? 0); i++)
        {
            var path = $"columns[{i}]";
            if (template.Columns![i] is not { } column)
            {
                Issue(path, "MissingSampleColumn", "必须提供自定义列定义。");
                continue;
            }

            if (column.Id == Guid.Empty || !columns.TryAdd(column.Id, column))
                Issue($"{path}.id", "InvalidSampleColumnId", "自定义列必须具有不同的稳定标识。");
            if (string.IsNullOrWhiteSpace(column.Name) || !SafeText(column.Name, 120) || !names.Add(column.Name.Trim()))
                Issue($"{path}.name", "InvalidSampleColumnName", "自定义列名称必须非空且不重复（最多 120 字符）。");
            if (!SafeText(column.Unit, 40))
                Issue($"{path}.unit", "InvalidSampleColumnUnit", "单位不能包含空字符，且最多 40 字符。");
            switch (column.Kind)
            {
                case "DataEntry" when column.FieldType is "Number" or "Text":
                    if (column.Choices is not { Count: 0 })
                        Issue($"{path}.choices", "UnexpectedSampleChoices", "数据录入列不能包含选项。");
                    break;
                case "SampleTag" or "TextSelection" when column.FieldType == "Enum":
                    if (column.Kind == "SampleTag")
                    {
                        if (hasTag) Issue($"{path}.kind", "DuplicateSampleTag", "只能定义一个样品标签列。");
                        hasTag = true;
                    }
                    if (column.Choices is not { Count: > 0 } choices ||
                        choices.Any(c => string.IsNullOrWhiteSpace(c) || !SafeText(c, 120)) ||
                        choices.Select(c => c.Trim()).Distinct(StringComparer.Ordinal).Count() != choices.Count)
                        Issue($"{path}.choices", "InvalidSampleChoices", "下拉选项必须非空、唯一且每项最多 120 字符。");
                    break;
                default:
                    Issue($"{path}.kind", "InvalidSampleColumnKind", "仅支持数据录入（数字或文本）、文本选择及样品标签。");
                    break;
            }
        }

        var rowIds = new HashSet<Guid>();
        var groupRows = new Dictionary<Guid, MethodSampleTemplateRow>();
        var displayIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var usesPreparation = MethodSamplePreparationRules.IsDerived(template.PreparationMode);
        var allowDisplayConcentration = quantitative || usesPreparation;
        if (template.Display is { } display)
            ValidateDisplay(display, columns, allowDisplayConcentration, quantitative, !quantitative && configuration is not TimeDriveMethodConfiguration, Issue);
        if (template.Rows is null)
            Issue("rows", "MissingSampleRows", "必须提供样品模板行列表。");
        for (var i = 0; i < (template.Rows?.Count ?? 0); i++)
        {
            var path = $"rows[{i}]";
            if (template.Rows![i] is not { } row)
            {
                Issue(path, "MissingSampleRow", "必须提供样品模板行。");
                continue;
            }

            if (row.Id == Guid.Empty || !rowIds.Add(row.Id))
                Issue($"{path}.id", "InvalidSampleRowId", "样品模板行必须具有不同的稳定标识。");
            var validDisplayId = !string.IsNullOrWhiteSpace(row.SampleId) && SafeText(row.SampleId, 160);
            if (!validDisplayId)
                Issue($"{path}.sampleId", "InvalidSampleName", "样品名称必须非空且最多 160 字符。");
            if (row.Type is not ("Blank" or "Standard" or "Sample" or "Control"))
                Issue($"{path}.type", "InvalidSampleType", "请选择 Blank、Standard、Sample 或 Control。");
            if (!SafeText(row.Description, 1000))
                Issue($"{path}.description", "InvalidSampleText", "样品说明不可包含空字符，且最多 1000 字符。");
            if (!SafeText(row.Comments, 1000))
                Issue($"{path}.comments", "InvalidSampleText", "样品备注不可包含空字符，且最多 1000 字符。");

            var groupId = row.GroupId ?? row.Id;
            if (row.GroupId == Guid.Empty)
                Issue($"{path}.groupId", "InvalidSampleGroup", "组标识不能为空。");
            if (!groupRows.TryAdd(groupId, row))
            {
                var anchor = groupRows[groupId];
                if (row.Type is not ("Sample" or "Standard") || anchor.Type != row.Type)
                    Issue($"{path}.type", "IncompatibleSampleGroup", "只有同类型的 Sample 或 Standard 可以组成重复样品组。");
                if (anchor.SampleId?.Trim() != row.SampleId?.Trim())
                    Issue($"{path}.sampleId", "InconsistentSampleGroupName", "组内样品名称必须保持一致。");
            }
            if (validDisplayId && !displayIds.TryAdd(row.SampleId!.Trim(), groupId) && displayIds[row.SampleId.Trim()] != groupId)
                Issue($"{path}.sampleId", "DuplicateSampleName", "不同样品组不能使用相同的名称。");

            if (!SafeText(row.Concentration, 64) || !usesPreparation && (!DecimalInput(row.Concentration) ||
                (quantitative && (row.Type is "Standard" or "Control") && string.IsNullOrWhiteSpace(row.Concentration))))
                Issue($"{path}.concentration", "InvalidSampleConcentration", "浓度必须为有效数字；定量方法中的标准样品和质控样品需要浓度。");
            if (!SafeText(row.Factor, 64) || !DecimalInput(row.Factor))
                Issue($"{path}.factor", "InvalidSampleFactor", "因子必须为有效数字。");

            if (row.Values is not { } values)
            {
                Issue($"{path}.values", "MissingSampleValues", "必须提供自定义值映射。");
                continue;
            }
            foreach (var (columnId, value) in values)
            {
                if (!columns.TryGetValue(columnId, out var column))
                    Issue($"{path}.values.{columnId}", "UnknownSampleColumn", "此值引用了不存在的自定义列。");
                else if (!SafeText(value, 1000) ||
                    (column.FieldType == "Number" && !DecimalInput(value)) ||
                    (column.FieldType == "Enum" && !string.IsNullOrWhiteSpace(value) && column.Choices?.Contains(value) != true))
                    Issue($"{path}.values.{columnId}", "InvalidSampleColumnValue", $"“{column.Name}”中的值不符合此列的类型或选项。");
            }
            foreach (var column in columns.Values)
            {
                if (column.Required && string.IsNullOrWhiteSpace(values.GetValueOrDefault(column.Id)))
                    Issue($"{path}.values.{column.Id}", "RequiredSampleColumnValue", $"“{column.Name}”为必填项。");
            }
        }

        if (!draftOnly && template.FormatSettings?.RequireComplete == true && template.Rows is { } rows)
            ValidateCompleteness(rows, template.PreparationMode, quantitative, template.FormatSettings.DefaultVolumes, Issue);
    }

    private static void ValidateNonQuantPreparationMode(
        MethodConfiguration configuration, string mode, Action<string, string, string> issue)
    {
        var valid = configuration is TimeDriveMethodConfiguration
            ? mode is "None" or "Dilution" or "SubstrateConcentration"
            : mode is "None" or "Factor" or "Dilution" or "DissolvedSolid" or "DissolvedAndDilution";
        if (!valid)
        {
            issue("preparationMode", "InvalidSamplePreparationMode", configuration is TimeDriveMethodConfiguration
                ? "时间扫描制备方式必须为 None、Dilution 或 SubstrateConcentration。"
                : "制备方式必须为 None、Factor、Dilution、DissolvedSolid 或 DissolvedAndDilution。");
        }
    }

    private static void ValidateFormatSettings(
        MethodSampleTableFormatSettings settings, Action<string, string, string> issue)
    {
        const string prefix = "formatSettings";

        if (settings.SampleIdPrefix is { } sampleIdPrefix &&
            (sampleIdPrefix.Length > MaxSampleIdPrefixLength || sampleIdPrefix.Any(char.IsControl)))
        {
            issue($"{prefix}.sampleIdPrefix", "InvalidSampleIdPrefix",
                $"样品编号前缀不能包含控制字符，且最多 {MaxSampleIdPrefixLength} 个字符。");
        }
        else if (settings.AutoId == true && string.IsNullOrWhiteSpace(settings.SampleIdPrefix))
        {
            issue($"{prefix}.sampleIdPrefix", "InvalidSampleIdPrefix", "启用自动编号时必须填写样品编号前缀。");
        }

        if (settings.DesignMode is not (null or "Replicates" or "Measurements"))
        {
            issue($"{prefix}.designMode", "InvalidSampleDesignMode", "设计模式必须为 Replicates 或 Measurements。");
        }

        if (settings.SequenceOrder is not (null or "BySample" or "ByReplicate"))
        {
            issue($"{prefix}.sequenceOrder", "InvalidSampleSequenceOrder", "排列顺序必须为 BySample 或 ByReplicate。");
        }

        if (settings.ControlEveryRows is < 1 or > 999)
        {
            issue($"{prefix}.controlEveryRows", "InvalidControlInterval", "控制样间隔行数必须为 1–999 的整数。");
        }

        if (settings.DefaultVolumes is { } volumes)
        {
            CheckVolume(volumes.PreparationVolumeMl, $"{prefix}.defaultVolumes.preparationVolumeMl", issue);
            CheckVolume(volumes.AliquotVolumeMl, $"{prefix}.defaultVolumes.aliquotVolumeMl", issue);
            CheckVolume(volumes.FinalVolumeMl, $"{prefix}.defaultVolumes.finalVolumeMl", issue);
            CheckVolume(volumes.StartingVolumeMl, $"{prefix}.defaultVolumes.startingVolumeMl", issue);
            CheckVolume(volumes.AddedVolumeMl, $"{prefix}.defaultVolumes.addedVolumeMl", issue);
        }
    }

    private static void CheckVolume(decimal? value, string field, Action<string, string, string> issue)
    {
        if (value is { } ml && (ml <= 0m || ml > MaxVolumeMl))
            issue(field, "InvalidSampleDefaultVolume", "默认体积必须大于 0 且不超过 999999.99 mL。");
    }

    private static void ValidateCompleteness(
        IReadOnlyList<MethodSampleTemplateRow> rows,
        string? preparationMode,
        bool quantitative,
        MethodSampleDefaultVolumes? defaults,
        Action<string, string, string> issue)
    {
        if (rows.Count == 0)
        {
            issue("rows", "IncompleteSampleTable", "启用完整性要求时必须至少包含一个样品。");
            return;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i] is not { } row || row.Type == "Blank") continue;
            var path = $"rows[{i}]";

            if (preparationMode == "Factor" && string.IsNullOrWhiteSpace(row.Factor))
                issue($"{path}.factor", "IncompleteSampleTable", "启用完整性要求时非空白样品必须填写因子。");

            if (preparationMode == "Concentration" &&
                !(quantitative && row.Type is "Standard" or "Control") &&
                string.IsNullOrWhiteSpace(row.Concentration))
                issue($"{path}.concentration", "IncompleteSampleTable", "启用完整性要求时非空白样品必须填写浓度。");

            if (!quantitative)
            {
                var inputs = row.PreparationOverrides;
                void Require(string? value, string key, string label, decimal? fallback = null)
                {
                    if (string.IsNullOrWhiteSpace(value) && fallback is null)
                        issue($"{path}.preparationOverrides.{key}", "IncompleteSampleTable", $"启用完整性要求时非空白样品必须填写{label}。");
                }
                if (preparationMode is "DissolvedSolid" or "DissolvedAndDilution")
                {
                    Require(inputs?.WeightMg, "weightMg", "重量");
                    Require(inputs?.PreparationVolumeMl, "preparationVolumeMl", "制备体积", defaults?.PreparationVolumeMl);
                }
                if (preparationMode is "Dilution" or "DissolvedAndDilution")
                {
                    Require(inputs?.AliquotVolumeMl, "aliquotVolumeMl", "取液体积", defaults?.AliquotVolumeMl);
                    Require(inputs?.FinalVolumeMl, "finalVolumeMl", "终体积", defaults?.FinalVolumeMl);
                }
                if (preparationMode == "SubstrateConcentration")
                {
                    Require(inputs?.SubstrateConcentration, "substrateConcentration", "底物浓度");
                    Require(inputs?.StartingVolumeMl, "startingVolumeMl", "初始体积", defaults?.StartingVolumeMl);
                    Require(inputs?.AddedVolumeMl, "addedVolumeMl", "添加体积", defaults?.AddedVolumeMl);
                }
            }
            else if (preparationMode is "DissolvedSolid" or "DissolvedAndDilution" &&
                row.Type is not ("Standard" or "Control"))
            {
                if (string.IsNullOrWhiteSpace(row.DissolvedSolid?.WeightMg))
                    issue($"{path}.dissolvedSolid.weightMg", "IncompleteSampleTable", "启用完整性要求时非空白样品必须填写重量。");
                if (string.IsNullOrWhiteSpace(row.DissolvedSolid?.PreparationVolumeMl))
                    issue($"{path}.dissolvedSolid.preparationVolumeMl", "IncompleteSampleTable", "启用完整性要求时非空白样品必须填写制备体积。");
                if (preparationMode == "DissolvedAndDilution")
                {
                    if (string.IsNullOrWhiteSpace(row.DissolvedSolid?.Dilution?.AliquotVolumeMl))
                        issue($"{path}.dissolvedSolid.dilution.aliquotVolumeMl", "IncompleteSampleTable", "启用完整性要求时非空白样品必须填写取液体积。");
                    if (string.IsNullOrWhiteSpace(row.DissolvedSolid?.Dilution?.FinalVolumeMl))
                        issue($"{path}.dissolvedSolid.dilution.finalVolumeMl", "IncompleteSampleTable", "启用完整性要求时非空白样品必须填写终体积。");
                }
            }
        }
    }

    private static void ValidateDisplay(MethodSampleTableDisplay display,
        IReadOnlyDictionary<Guid, MethodSampleTemplateColumn> columns, bool allowConcentration, bool concentrationRequired, bool hasFactor,
        Action<string, string, string> issue)
    {
        if (display.Columns is null || display.Columns.Count > columns.Count + 6)
        {
            issue("display.columns", "InvalidSampleTableDisplayColumns", "格式配置不能包含多于已有列的选项。");
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < display.Columns.Count; i++)
        {
            var path = $"display.columns[{i}]";
            var entry = display.Columns[i];
            if (entry?.ColumnId is not { } id || !seen.Add(id))
            {
                issue($"{path}.columnId", "InvalidDisplayColumnId", "列标识必须存在且不能重复。");
                continue;
            }

            (bool Numeric, bool Required)? traits = id switch
            {
                "sampleId" or "type" => (false, true),
                "description" or "comments" => (false, false),
                "concentration" when allowConcentration => (true, concentrationRequired),
                "factor" when hasFactor => (true, false),
                _ => null,
            };
            if (traits is null && Guid.TryParseExact(id, "D", out var customId) &&
                id == customId.ToString("D") && columns.TryGetValue(customId, out var column))
                traits = (column.FieldType == "Number", column.Required);
            if (traits is null)
            {
                issue($"{path}.columnId", "UnknownDisplayColumn", "该方法的样品表中没有此可配置列。");
                continue;
            }
            if (entry.Hidden && traits.Value.Required)
                issue($"{path}.hidden", "RequiredDisplayColumn", "必填列不能隐藏。");
            if (entry.PrecisionMode is not null && (!traits.Value.Numeric || entry.PrecisionMode is not ("DecimalPlaces" or "SignificantFigures")))
                issue($"{path}.precisionMode", "InvalidDisplayPrecisionMode", "只有数字列可以设置小数位数或有效数字。");
            if (entry.PrecisionMode switch
                {
                    null => entry.Digits is not null,
                    "DecimalPlaces" => entry.Digits is not (>= 0 and <= 9),
                    "SignificantFigures" => entry.Digits is not (>= 1 and <= 9),
                    _ => false,
                })
                issue($"{path}.digits", "InvalidDisplayDigits", "小数位数须为 0–9，有效数字须为 1–9。");
        }
    }
}
