using System.Globalization;
using System.Text;
using System.Text.Json;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;

namespace FlowPilot.Modules.ScientificData.Infrastructure.SpFormat;

internal static class SpMetadataJsonCodec
{
    public static string SerializeInstHeaderItem(SpInstHeaderItem item)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteInstHeaderItem(writer, item, depth: 0);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public static SpInstHeaderItem DeserializeInstHeaderItem(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return ReadInstHeaderItem(document.RootElement, depth: 0);
        }
        catch (SpFormatException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new SpFormatException("Malformed JSON in InstHeaderItem section.", ex);
        }
    }

    public static string SerializeCustomField(SpCustomField field)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCustomField(writer, field, depth: 0);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public static SpCustomField DeserializeCustomField(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return ReadCustomField(document.RootElement, depth: 0);
        }
        catch (SpFormatException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new SpFormatException("Malformed JSON in CustomField section.", ex);
        }
    }

    private static void WriteInstHeaderItem(Utf8JsonWriter writer, SpInstHeaderItem item, int depth)
    {
        EnsureDepth(depth);
        writer.WriteStartObject();
        writer.WriteString("Name", item.Name ?? string.Empty);
        writer.WriteBoolean("IsSpecified", item.IsSpecified);
        writer.WritePropertyName("Value");
        WriteValue(writer, item.Value ?? SpMetadataValue.Null, depth + 1);
        writer.WriteString("Unit", item.Unit ?? string.Empty);
        WriteValueTypeProperty(writer, item.Value ?? SpMetadataValue.Null);
        writer.WriteEndObject();
    }

    private static void WriteCustomField(Utf8JsonWriter writer, SpCustomField field, int depth)
    {
        EnsureDepth(depth);
        writer.WriteStartObject();
        writer.WriteString("Name", field.Name ?? string.Empty);
        writer.WritePropertyName("Value");
        WriteValue(writer, field.Value ?? SpMetadataValue.Null, depth + 1);
        WriteValueTypeProperty(writer, field.Value ?? SpMetadataValue.Null);
        writer.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter writer, SpMetadataValue value, int depth)
    {
        EnsureDepth(depth);
        switch (value.Kind)
        {
            case SpMetadataValueKind.Null:
                writer.WriteNullValue();
                break;
            case SpMetadataValueKind.String:
                writer.WriteStringValue(value.StringValue);
                break;
            case SpMetadataValueKind.Boolean:
                writer.WriteBooleanValue(value.BoolValue ?? false);
                break;
            case SpMetadataValueKind.Int32:
                writer.WriteNumberValue(value.Int32Value ?? 0);
                break;
            case SpMetadataValueKind.Int64:
                writer.WriteNumberValue(value.Int64Value ?? 0L);
                break;
            case SpMetadataValueKind.Double:
                writer.WriteNumberValue(value.DoubleValue ?? 0d);
                break;
            case SpMetadataValueKind.Decimal:
                writer.WriteNumberValue(value.DecimalValue ?? 0m);
                break;
            case SpMetadataValueKind.DateTime:
                writer.WriteStringValue((value.DateTimeValue ?? default).ToString("O", CultureInfo.InvariantCulture));
                break;
            case SpMetadataValueKind.Json:
                using (var doc = JsonDocument.Parse(value.RawJson ?? "null"))
                {
                    doc.RootElement.WriteTo(writer);
                }
                break;
            case SpMetadataValueKind.NestedInstHeaderItem:
                WriteInstHeaderItem(writer, value.NestedInstHeaderItem!, depth + 1);
                break;
            case SpMetadataValueKind.NestedCustomField:
                WriteCustomField(writer, value.NestedCustomField!, depth + 1);
                break;
            default:
                throw new SpFormatException($"Unsupported metadata value kind: {value.Kind}.");
        }
    }

    private static void WriteValueTypeProperty(Utf8JsonWriter writer, SpMetadataValue value)
    {
        string? clrTypeName = value.Kind switch
        {
            SpMetadataValueKind.Null => null,
            SpMetadataValueKind.String => "System.String",
            SpMetadataValueKind.Boolean => "System.Boolean",
            SpMetadataValueKind.Int32 => "System.Int32",
            SpMetadataValueKind.Int64 => "System.Int64",
            SpMetadataValueKind.Double => "System.Double",
            SpMetadataValueKind.Decimal => "System.Decimal",
            SpMetadataValueKind.DateTime => "System.DateTime",
            SpMetadataValueKind.Json => "System.Text.Json.JsonElement",
            SpMetadataValueKind.NestedInstHeaderItem => SpBinaryWireConstants.InstHeaderItemTypeName,
            SpMetadataValueKind.NestedCustomField => SpBinaryWireConstants.CustomFieldTypeName,
            _ => throw new SpFormatException($"Unsupported metadata value kind: {value.Kind}."),
        };

        if (clrTypeName is null)
        {
            writer.WriteNull("ValueType");
        }
        else
        {
            writer.WriteString("ValueType", clrTypeName);
        }
    }

    private static SpInstHeaderItem ReadInstHeaderItem(JsonElement root, int depth)
    {
        EnsureDepth(depth);
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new SpFormatException("InstHeaderItem JSON payload must be a JSON object.");
        }

        string name = ReadOptionalString(root, "Name");
        bool isSpecified = root.TryGetProperty("IsSpecified", out JsonElement specifiedEl) &&
                           specifiedEl.ValueKind == JsonValueKind.True;
        string unit = ReadOptionalString(root, "Unit");
        string? valueType = ReadOptionalNullableString(root, "ValueType");
        bool hasValue = root.TryGetProperty("Value", out JsonElement valueEl);

        SpMetadataValue value = hasValue
            ? ReadTypedValue(valueEl, valueType, depth + 1)
            : SpMetadataValue.Null;

        return new SpInstHeaderItem(name, isSpecified, value, unit);
    }

    private static SpCustomField ReadCustomField(JsonElement root, int depth)
    {
        EnsureDepth(depth);
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new SpFormatException("CustomField JSON payload must be a JSON object.");
        }

        string name = ReadOptionalString(root, "Name");
        string? valueType = ReadOptionalNullableString(root, "ValueType");
        bool hasValue = root.TryGetProperty("Value", out JsonElement valueEl);

        SpMetadataValue value = hasValue
            ? ReadTypedValue(valueEl, valueType, depth + 1)
            : SpMetadataValue.Null;

        return new SpCustomField(name, value);
    }

    private static SpMetadataValue ReadTypedValue(JsonElement element, string? rawValueType, int depth)
    {
        EnsureDepth(depth);
        string? normalizedType = NormalizeClrTypeName(rawValueType);

        // Enforce strict static whitelist on ValueType even when Value is null/non-null,
        // so unknown/untrusted type names are always rejected without reflection.
        if (normalizedType is not null && !IsWhitelistedValueType(normalizedType))
        {
            throw new SpFormatException($"Unsupported or disallowed metadata ValueType '{rawValueType}'.");
        }

        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return SpMetadataValue.Null;
        }

        return normalizedType switch
        {
            "System.String" => SpMetadataValue.FromString(
                element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText()),
            "System.Boolean" => SpMetadataValue.FromBoolean(element.GetBoolean()),
            "System.Byte" or "System.Int16" or "System.Int32" => SpMetadataValue.FromInt32(element.GetInt32()),
            "System.Int64" => SpMetadataValue.FromInt64(element.GetInt64()),
            "System.Single" or "System.Double" => SpMetadataValue.FromDouble(element.GetDouble()),
            "System.Decimal" => SpMetadataValue.FromDecimal(element.GetDecimal()),
            "System.DateTime" => SpMetadataValue.FromDateTime(
                DateTime.Parse(
                    element.GetString() ?? throw new SpFormatException("Invalid DateTime metadata value."),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind)),
            "System.Text.Json.JsonElement" => SpMetadataValue.FromJson(element.GetRawText()),
            SpBinaryWireConstants.InstHeaderItemTypeName => SpMetadataValue.FromNestedInstHeaderItem(
                ReadInstHeaderItem(element, depth + 1)),
            SpBinaryWireConstants.CustomFieldTypeName => SpMetadataValue.FromNestedCustomField(
                ReadCustomField(element, depth + 1)),
            null => ReadUntypedJsonValue(element),
            _ => throw new SpFormatException($"Unsupported or disallowed metadata ValueType '{rawValueType}'."),
        };
    }

    private static SpMetadataValue ReadUntypedJsonValue(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => SpMetadataValue.FromString(element.GetString()),
            JsonValueKind.True => SpMetadataValue.FromBoolean(true),
            JsonValueKind.False => SpMetadataValue.FromBoolean(false),
            JsonValueKind.Number => element.TryGetInt64(out long i64)
                ? SpMetadataValue.FromInt64(i64)
                : SpMetadataValue.FromDouble(element.GetDouble()),
            JsonValueKind.Object or JsonValueKind.Array => SpMetadataValue.FromJson(element.GetRawText()),
            _ => SpMetadataValue.Null,
        };
    }

    private static bool IsWhitelistedValueType(string normalizedType) => normalizedType is
        "System.String" or
        "System.Boolean" or
        "System.Byte" or
        "System.Int16" or
        "System.Int32" or
        "System.Int64" or
        "System.Single" or
        "System.Double" or
        "System.Decimal" or
        "System.DateTime" or
        "System.Text.Json.JsonElement" or
        SpBinaryWireConstants.InstHeaderItemTypeName or
        SpBinaryWireConstants.CustomFieldTypeName;

    private static string? NormalizeClrTypeName(string? rawValueType)
    {
        if (string.IsNullOrWhiteSpace(rawValueType))
        {
            return null;
        }

        int commaIndex = rawValueType.IndexOf(',', StringComparison.Ordinal);
        return (commaIndex >= 0 ? rawValueType[..commaIndex] : rawValueType).Trim();
    }

    private static string ReadOptionalString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement el) || el.ValueKind == JsonValueKind.Null)
        {
            return string.Empty;
        }

        if (el.ValueKind != JsonValueKind.String)
        {
            throw new SpFormatException($"Expected string property '{propertyName}' in metadata JSON.");
        }

        return el.GetString() ?? string.Empty;
    }

    private static string? ReadOptionalNullableString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement el) || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (el.ValueKind != JsonValueKind.String)
        {
            throw new SpFormatException($"Expected string or null property '{propertyName}' in metadata JSON.");
        }

        return el.GetString();
    }

    private static void EnsureDepth(int depth)
    {
        if (depth > SpBinaryWireConstants.MaxJsonNestingDepth)
        {
            throw new SpFormatException("Metadata JSON nesting depth exceeded maximum allowed limit.");
        }
    }
}
