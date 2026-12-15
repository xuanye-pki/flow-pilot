using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace FlowPilot.Modules.ScientificData.Contracts.SpFormat;

public sealed class SpSpectrumDocument
{
    public string Id { get; init; } = string.Empty;

    public string Alias { get; init; } = string.Empty;

    public SpTechnique Technique { get; init; } = SpTechnique.UV;

    public bool IsCopyrighted { get; init; }

    public SpSavePermission SavePermission { get; init; } = SpSavePermission.Given;

    public bool IncludeEsChecksum { get; init; } = true;

    public IReadOnlyList<SpHistoryRecord> HistoryRecords { get; init; } = [];

    public IReadOnlyDictionary<string, IReadOnlyList<SpInstHeaderItem>> InstHeaders { get; init; } =
        new Dictionary<string, IReadOnlyList<SpInstHeaderItem>>(StringComparer.Ordinal);

    public IReadOnlyList<SpQcItem> QcItems { get; init; } = [];

    public IReadOnlyList<SpCustomField> CustomFields { get; init; } = [];

    public IReadOnlyDictionary<string, SpDSet2D> DSets { get; init; } =
        new Dictionary<string, SpDSet2D>(StringComparer.Ordinal);

    public SpAcquisitionMetadata? AcquisitionMetadata { get; init; }
}

public sealed class SpDSet2D
{
    public SpDSet2D(SpDimensionData x, SpDimensionData y)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);

        if (x.Values.Length != y.Values.Length)
        {
            throw new ArgumentException(
                $"X dimension length ({x.Values.Length}) must match Y dimension length ({y.Values.Length}).",
                nameof(y));
        }

        X = x;
        Y = y;
    }

    public SpDimensionData X { get; }

    public SpDimensionData Y { get; }

    public int PointCount => X.Values.Length;
}

public sealed class SpDimensionData
{
    [OverloadResolutionPriority(1)]
    public SpDimensionData(string name, SpUnitType unitType, ReadOnlySpan<double> values)
    {
        Name = name ?? string.Empty;
        UnitType = unitType;
        Values = [.. values];
    }

    public SpDimensionData(string name, SpUnitType unitType, ImmutableArray<double> values)
    {
        Name = name ?? string.Empty;
        UnitType = unitType;
        Values = values.IsDefault ? [] : values;
    }

    public string Name { get; }

    public SpUnitType UnitType { get; }

    public ImmutableArray<double> Values { get; }
}

public sealed record SpHistoryRecord(
    string Id,
    DateTime When,
    string Who,
    string What,
    string Comment,
    string Parameters);

public sealed record SpQcItem(
    string Name,
    SpQcResult Result,
    double Score,
    double Threshold1,
    double Threshold2);

public sealed record SpInstHeaderItem(
    string Name,
    bool IsSpecified,
    SpMetadataValue Value,
    string Unit = "");

public sealed record SpCustomField(
    string Name,
    SpMetadataValue Value);

public enum SpMetadataValueKind
{
    Null = 0,
    String = 1,
    Boolean = 2,
    Int32 = 3,
    Int64 = 4,
    Double = 5,
    Decimal = 6,
    DateTime = 7,
    Json = 8,
    NestedInstHeaderItem = 9,
    NestedCustomField = 10,
}

public sealed class SpMetadataValue
{
    private SpMetadataValue(
        SpMetadataValueKind kind,
        string? stringValue = null,
        bool? boolValue = null,
        int? int32Value = null,
        long? int64Value = null,
        double? doubleValue = null,
        decimal? decimalValue = null,
        DateTime? dateTimeValue = null,
        string? rawJson = null,
        SpInstHeaderItem? nestedInstHeaderItem = null,
        SpCustomField? nestedCustomField = null)
    {
        Kind = kind;
        StringValue = stringValue;
        BoolValue = boolValue;
        Int32Value = int32Value;
        Int64Value = int64Value;
        DoubleValue = doubleValue;
        DecimalValue = decimalValue;
        DateTimeValue = dateTimeValue;
        RawJson = rawJson;
        NestedInstHeaderItem = nestedInstHeaderItem;
        NestedCustomField = nestedCustomField;
    }

    public static SpMetadataValue Null { get; } = new(SpMetadataValueKind.Null);

    public SpMetadataValueKind Kind { get; }
    public string? StringValue { get; }
    public bool? BoolValue { get; }
    public int? Int32Value { get; }
    public long? Int64Value { get; }
    public double? DoubleValue { get; }
    public decimal? DecimalValue { get; }
    public DateTime? DateTimeValue { get; }
    public string? RawJson { get; }
    public SpInstHeaderItem? NestedInstHeaderItem { get; }
    public SpCustomField? NestedCustomField { get; }

    public static SpMetadataValue FromString(string? value) =>
        value is null ? Null : new SpMetadataValue(SpMetadataValueKind.String, stringValue: value);

    public static SpMetadataValue FromBoolean(bool value) =>
        new(SpMetadataValueKind.Boolean, boolValue: value);

    public static SpMetadataValue FromInt32(int value) =>
        new(SpMetadataValueKind.Int32, int32Value: value);

    public static SpMetadataValue FromInt64(long value) =>
        new(SpMetadataValueKind.Int64, int64Value: value);

    public static SpMetadataValue FromDouble(double value) =>
        new(SpMetadataValueKind.Double, doubleValue: value);

    public static SpMetadataValue FromDecimal(decimal value) =>
        new(SpMetadataValueKind.Decimal, decimalValue: value);

    public static SpMetadataValue FromDateTime(DateTime value) =>
        new(SpMetadataValueKind.DateTime, dateTimeValue: value);

    public static SpMetadataValue FromJson(string rawJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawJson);
        using var _ = JsonDocument.Parse(rawJson);
        return new SpMetadataValue(SpMetadataValueKind.Json, rawJson: rawJson);
    }

    public static SpMetadataValue FromNestedInstHeaderItem(SpInstHeaderItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new SpMetadataValue(SpMetadataValueKind.NestedInstHeaderItem, nestedInstHeaderItem: item);
    }

    public static SpMetadataValue FromNestedCustomField(SpCustomField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return new SpMetadataValue(SpMetadataValueKind.NestedCustomField, nestedCustomField: field);
    }
}

public sealed record SpAcquisitionMetadata
{
    public const string PhoenixBinary32WavelengthEncoding = "phoenix/ieee754-binary32-nm";

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? WavelengthEncoding { get; init; }

    public bool IsPartial { get; init; }
    public int ReceivedPointCount { get; init; }
    public int? ExpectedPointCount { get; init; }
    public double? ActualStartWavelengthNm { get; init; }
    public double? ActualEndWavelengthNm { get; init; }
    public double? NominalStartWavelengthNm { get; init; }
    public double? NominalEndWavelengthNm { get; init; }
    public string? InstrumentId { get; init; }
    public string? InstrumentModel { get; init; }
    public string? InstrumentSerialNumber { get; init; }
    public string? FirmwareVersion { get; init; }
    public string? AcquisitionId { get; init; }
    public string? OperationId { get; init; }
    public string? MethodSnapshotJson { get; init; }
    public string? MethodSnapshotSummary { get; init; }
    public DateTimeOffset? AcquiredAtUtc { get; init; }
}

public sealed record SpDecodeOptions
{
    public static SpDecodeOptions Default { get; } = new();

    public SpChecksumMode ChecksumMode { get; init; } = SpChecksumMode.AutoDetect;
}

public sealed record SpEncodedResult(
    ReadOnlyMemory<byte> Payload,
    string Sha256Hex,
    long ByteLength);
