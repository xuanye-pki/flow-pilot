using System.Text.Json;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;

namespace FlowPilot.Modules.ScientificData.Infrastructure.SpFormat;

internal static class SpAcquisitionMetadataMapper
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
    };

    public static (
        IReadOnlyDictionary<string, IReadOnlyList<SpInstHeaderItem>> InstHeaders,
        IReadOnlyList<SpCustomField> CustomFields)
        ProjectForWrite(SpSpectrumDocument document)
    {
        if (document.AcquisitionMetadata is null)
        {
            return (document.InstHeaders, document.CustomFields);
        }

        SpAcquisitionMetadata meta = document.AcquisitionMetadata;

        // Preserve caller-supplied CustomFields while replacing managed FlowPilot acquisition fields.
        var customFields = document.CustomFields
            .Where(f => !string.Equals(f.Name, SpBinaryWireConstants.AcquisitionMetadataJsonFieldName, StringComparison.Ordinal) &&
                        !string.Equals(f.Name, SpBinaryWireConstants.MethodSnapshotJsonFieldName, StringComparison.Ordinal) &&
                        !string.Equals(f.Name, SpBinaryWireConstants.MethodSnapshotSummaryFieldName, StringComparison.Ordinal))
            .ToList();

        string metadataJson = JsonSerializer.Serialize(meta, JsonOptions);
        customFields.Add(new SpCustomField(
            SpBinaryWireConstants.AcquisitionMetadataJsonFieldName,
            SpMetadataValue.FromString(metadataJson)));

        if (!string.IsNullOrEmpty(meta.MethodSnapshotJson))
        {
            customFields.Add(new SpCustomField(
                SpBinaryWireConstants.MethodSnapshotJsonFieldName,
                SpMetadataValue.FromString(meta.MethodSnapshotJson)));
        }

        if (!string.IsNullOrEmpty(meta.MethodSnapshotSummary))
        {
            customFields.Add(new SpCustomField(
                SpBinaryWireConstants.MethodSnapshotSummaryFieldName,
                SpMetadataValue.FromString(meta.MethodSnapshotSummary)));
        }

        // Also mirror instrument identity into InstHeaders if not already present so legacy tools can inspect it.
        var instHeaders = new Dictionary<string, IReadOnlyList<SpInstHeaderItem>>(document.InstHeaders, StringComparer.Ordinal);
        if (!instHeaders.ContainsKey(SpBinaryWireConstants.FlowPilotInstrumentHeaderGroup))
        {
            var items = new List<SpInstHeaderItem>();
            if (!string.IsNullOrEmpty(meta.InstrumentId))
            {
                items.Add(new SpInstHeaderItem("InstrumentId", true, SpMetadataValue.FromString(meta.InstrumentId)));
            }

            if (!string.IsNullOrEmpty(meta.InstrumentModel))
            {
                items.Add(new SpInstHeaderItem("Model", true, SpMetadataValue.FromString(meta.InstrumentModel)));
            }

            if (!string.IsNullOrEmpty(meta.InstrumentSerialNumber))
            {
                items.Add(new SpInstHeaderItem("SerialNumber", true, SpMetadataValue.FromString(meta.InstrumentSerialNumber)));
            }

            if (!string.IsNullOrEmpty(meta.FirmwareVersion))
            {
                items.Add(new SpInstHeaderItem("FirmwareVersion", true, SpMetadataValue.FromString(meta.FirmwareVersion)));
            }

            if (items.Count > 0)
            {
                instHeaders[SpBinaryWireConstants.FlowPilotInstrumentHeaderGroup] = items;
            }
        }

        return (instHeaders, customFields);
    }

    public static SpAcquisitionMetadata? ExtractFromRead(IReadOnlyList<SpCustomField> customFields)
    {
        SpCustomField? metadataField = customFields.FirstOrDefault(f =>
            string.Equals(f.Name, SpBinaryWireConstants.AcquisitionMetadataJsonFieldName, StringComparison.Ordinal));

        if (metadataField?.Value.Kind != SpMetadataValueKind.String ||
            string.IsNullOrWhiteSpace(metadataField.Value.StringValue))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SpAcquisitionMetadata>(metadataField.Value.StringValue, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new SpFormatException("Malformed FlowPilot acquisition metadata JSON in CustomFields.", ex);
        }
    }
}
