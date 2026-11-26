using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;

namespace FlowPilot.Modules.ScientificData.Infrastructure.SpFormat;

internal static class SpBinaryReader
{
    public static SpSpectrumDocument Read(Stream source, SpDecodeOptions options)
    {
        if (!source.CanSeek)
        {
            using var buffered = new MemoryStream();
            source.CopyTo(buffered);
            buffered.Position = 0;
            return ReadSeekable(buffered, options);
        }

        return ReadSeekable(source, options);
    }

    private static SpSpectrumDocument ReadSeekable(Stream source, SpDecodeOptions options)
    {
        long startPosition = source.Position;

        try
        {
            using var reader = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);

            // 1. Magic header
            string header = ReadBoundedString(reader);
            if (!string.Equals(header, SpBinaryWireConstants.MagicHeader, StringComparison.Ordinal))
            {
                throw new SpFormatException($"Invalid .sp magic header: expected '{SpBinaryWireConstants.MagicHeader}'.");
            }

            // 2. Properties
            int propsVersion = reader.ReadInt32();
            EnsureVersion(propsVersion, SpBinaryWireConstants.PropertiesVersion, "Properties");
            string id = ReadBoundedString(reader);
            string alias = ReadBoundedString(reader);
            SpTechnique technique = ReadValidatedEnum<SpTechnique>(reader.ReadInt32(), "Technique");
            bool isCopyrighted = reader.ReadBoolean();
            SpSavePermission savePermission = ReadValidatedEnum<SpSavePermission>(reader.ReadInt32(), "SavePermission");

            // 3. HistoryRecords
            List<SpHistoryRecord> historyRecords = ReadHistoryRecords(reader);

            // 4. InstHeaders
            Dictionary<string, IReadOnlyList<SpInstHeaderItem>> instHeaders = ReadInstHeaders(reader);

            // 5. QcItems
            List<SpQcItem> qcItems = ReadQcItems(reader);

            // 6. CustomFields
            List<SpCustomField> customFields = ReadCustomFields(reader);

            // 7. DSets
            Dictionary<string, SpDSet2D> dSets = ReadDSets(reader);

            // 8. Trailing ES checksum
            long payloadEndPosition = source.Position;
            long remainingBytes = source.Length - payloadEndPosition;
            bool hasEsChecksum = VerifyTrailingChecksum(
                source,
                startPosition,
                payloadEndPosition - startPosition,
                remainingBytes,
                options.ChecksumMode);

            SpAcquisitionMetadata? acquisitionMetadata = SpAcquisitionMetadataMapper.ExtractFromRead(customFields);

            return new SpSpectrumDocument
            {
                Id = id,
                Alias = alias,
                Technique = technique,
                IsCopyrighted = isCopyrighted,
                SavePermission = savePermission,
                IncludeEsChecksum = hasEsChecksum,
                HistoryRecords = historyRecords,
                InstHeaders = instHeaders,
                QcItems = qcItems,
                CustomFields = customFields,
                DSets = dSets,
                AcquisitionMetadata = acquisitionMetadata,
            };
        }
        catch (SpFormatException)
        {
            throw;
        }
        catch (SpIntegrityException)
        {
            throw;
        }
        catch (EndOfStreamException ex)
        {
            throw new SpFormatException("Unexpected end of stream while decoding .sp payload.", ex);
        }
        catch (FormatException ex)
        {
            throw new SpFormatException("Malformed binary encoding in .sp payload.", ex);
        }
        catch (ArgumentException ex)
        {
            throw new SpFormatException("Invalid value encountered while decoding .sp payload.", ex);
        }
    }

    private static List<SpHistoryRecord> ReadHistoryRecords(BinaryReader reader)
    {
        int version = reader.ReadInt32();
        EnsureVersion(version, SpBinaryWireConstants.HistoryRecordsVersion, "HistoryRecords");
        int count = ReadValidatedCount(reader, "HistoryRecords");

        var records = new List<SpHistoryRecord>(count);
        for (int i = 0; i < count; i++)
        {
            string id = ReadBoundedString(reader);
            DateTime when = DateTime.FromBinary(reader.ReadInt64());
            string who = ReadBoundedString(reader);
            string what = ReadBoundedString(reader);
            string comment = ReadBoundedString(reader);
            string parameters = ReadBoundedString(reader);
            records.Add(new SpHistoryRecord(id, when, who, what, comment, parameters));
        }

        return records;
    }

    private static Dictionary<string, IReadOnlyList<SpInstHeaderItem>> ReadInstHeaders(BinaryReader reader)
    {
        int version = reader.ReadInt32();
        EnsureVersion(version, SpBinaryWireConstants.InstHeadersVersion, "InstHeaders");
        int dictCount = ReadValidatedCount(reader, "InstHeaders");

        var headers = new Dictionary<string, IReadOnlyList<SpInstHeaderItem>>(dictCount, StringComparer.Ordinal);
        for (int i = 0; i < dictCount; i++)
        {
            string key = ReadBoundedString(reader);
            int listCount = ReadValidatedCount(reader, "InstHeaderItems");
            var items = new List<SpInstHeaderItem>(listCount);
            for (int j = 0; j < listCount; j++)
            {
                string json = ReadBoundedString(reader);
                items.Add(SpMetadataJsonCodec.DeserializeInstHeaderItem(json));
            }

            if (!headers.TryAdd(key, items))
            {
                throw new SpFormatException($"Duplicate InstHeaders key '{key}'.");
            }
        }

        return headers;
    }

    private static List<SpQcItem> ReadQcItems(BinaryReader reader)
    {
        int version = reader.ReadInt32();
        EnsureVersion(version, SpBinaryWireConstants.QcItemsVersion, "QcItems");
        int count = ReadValidatedCount(reader, "QcItems");

        var items = new List<SpQcItem>(count);
        for (int i = 0; i < count; i++)
        {
            string name = ReadBoundedString(reader);
            SpQcResult result = ReadValidatedEnum<SpQcResult>(reader.ReadInt32(), "QcItem.Result");
            double score = reader.ReadDouble();
            double threshold1 = reader.ReadDouble();
            double threshold2 = reader.ReadDouble();
            items.Add(new SpQcItem(name, result, score, threshold1, threshold2));
        }

        return items;
    }

    private static List<SpCustomField> ReadCustomFields(BinaryReader reader)
    {
        int version = reader.ReadInt32();
        EnsureVersion(version, SpBinaryWireConstants.CustomFieldsVersion, "CustomFields");
        int count = ReadValidatedCount(reader, "CustomFields");

        var fields = new List<SpCustomField>(count);
        for (int i = 0; i < count; i++)
        {
            string json = ReadBoundedString(reader);
            fields.Add(SpMetadataJsonCodec.DeserializeCustomField(json));
        }

        return fields;
    }

    private static Dictionary<string, SpDSet2D> ReadDSets(BinaryReader reader)
    {
        int version = reader.ReadInt32();
        EnsureVersion(version, SpBinaryWireConstants.DSetsVersion, "DSets");
        int count = ReadValidatedCount(reader, "DSets");

        var dSets = new Dictionary<string, SpDSet2D>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            string key = ReadBoundedString(reader);
            string dSetTypeName = ReadBoundedString(reader);

            SpDSet2D dSet = dSetTypeName switch
            {
                SpBinaryWireConstants.DSet2DTypeName => ReadDSet2D(reader),
                _ => throw new SpFormatException($"Unsupported or unknown DSet type '{dSetTypeName}'."),
            };

            if (!dSets.TryAdd(key, dSet))
            {
                throw new SpFormatException($"Duplicate DSet key '{key}'.");
            }
        }

        return dSets;
    }

    private static SpDSet2D ReadDSet2D(BinaryReader reader)
    {
        int version = reader.ReadInt32();
        EnsureVersion(version, SpBinaryWireConstants.DimensionSetVersion, "DimensionSet");
        int dimensionCount = reader.ReadInt32();
        if (dimensionCount != 2)
        {
            throw new SpFormatException($"DSet2D must contain exactly 2 dimensions, found {dimensionCount}.");
        }

        SpDimensionData x = ReadWhitelistedDimension(reader);
        SpDimensionData y = ReadWhitelistedDimension(reader);

        if (x.Values.Length != y.Values.Length)
        {
            throw new SpFormatException(
                $"DSet2D X dimension length ({x.Values.Length}) does not match Y dimension length ({y.Values.Length}).");
        }

        return new SpDSet2D(x, y);
    }

    private static SpDimensionData ReadWhitelistedDimension(BinaryReader reader)
    {
        string dimensionTypeName = ReadBoundedString(reader);
        return dimensionTypeName switch
        {
            SpBinaryWireConstants.DimensionDataTypeName => ReadDimensionData(reader),
            SpBinaryWireConstants.DimensionStreamDataTypeName => ReadDimensionStreamData(reader),
            _ => throw new SpFormatException($"Unsupported or unknown Dimension type '{dimensionTypeName}'."),
        };
    }

    private static SpDimensionData ReadDimensionData(BinaryReader reader)
    {
        int dataVersion = reader.ReadInt32();
        EnsureVersion(dataVersion, SpBinaryWireConstants.DimensionDataVersion, "DimensionData");

        (string name, SpUnitType unitType, long pointCount) = ReadDimensionBase(reader);

        int byteLength = reader.ReadInt32();
        long expectedByteLength = checked(pointCount * sizeof(double));
        if (byteLength < 0 || byteLength != expectedByteLength)
        {
            throw new SpFormatException(
                $"DimensionData byte length ({byteLength}) does not match point count ({pointCount} * 8 = {expectedByteLength}).");
        }

        ImmutableArray<double> values = ReadDoubleArray(reader, (int)pointCount, byteLength);
        return new SpDimensionData(name, unitType, values);
    }

    private static SpDimensionData ReadDimensionStreamData(BinaryReader reader)
    {
        int streamVersion = reader.ReadInt32();
        EnsureVersion(streamVersion, SpBinaryWireConstants.DimensionStreamBaseVersion, "DimensionStreamData");

        (string name, SpUnitType unitType, long pointCount) = ReadDimensionBase(reader);

        long byteLength = reader.ReadInt64();
        long expectedByteLength = checked(pointCount * sizeof(double));
        if (byteLength < 0 || byteLength != expectedByteLength || byteLength > int.MaxValue)
        {
            throw new SpFormatException(
                $"DimensionStreamData byte length ({byteLength}) does not match point count ({pointCount} * 8 = {expectedByteLength}).");
        }

        ImmutableArray<double> values = ReadDoubleArray(reader, (int)pointCount, (int)byteLength);
        return new SpDimensionData(name, unitType, values);
    }

    private static (string Name, SpUnitType UnitType, long PointCount) ReadDimensionBase(BinaryReader reader)
    {
        int baseVersion = reader.ReadInt32();
        EnsureVersion(baseVersion, SpBinaryWireConstants.DimensionBaseVersion, "DimensionBase");

        string name = ReadBoundedString(reader);
        SpUnitType unitType = ReadValidatedEnum<SpUnitType>(reader.ReadInt32(), "Dimension.UnitType");
        long length = reader.ReadInt64();
        if (length < 0 || length > SpBinaryWireConstants.MaxDimensionPointCount)
        {
            throw new SpFormatException($"Invalid dimension point count: {length}.");
        }

        return (name, unitType, length);
    }

    private static ImmutableArray<double> ReadDoubleArray(BinaryReader reader, int pointCount, int byteLength)
    {
        if (byteLength == 0)
        {
            return [];
        }

        long available = reader.BaseStream.Length - reader.BaseStream.Position;
        if (available < byteLength)
        {
            throw new SpFormatException(
                $"Truncated dimension data: expected {byteLength} bytes, only {available} bytes remaining.");
        }

        byte[] raw = reader.ReadBytes(byteLength);
        if (raw.Length != byteLength)
        {
            throw new SpFormatException(
                $"Truncated dimension data: expected {byteLength} bytes, read {raw.Length} bytes.");
        }

        var builder = ImmutableArray.CreateBuilder<double>(pointCount);
        ReadOnlySpan<byte> span = raw.AsSpan();
        for (int i = 0; i < pointCount; i++)
        {
            builder.Add(BinaryPrimitives.ReadDoubleLittleEndian(span.Slice(i * sizeof(double), sizeof(double))));
        }

        return builder.MoveToImmutable();
    }

    private static bool VerifyTrailingChecksum(
        Stream source,
        long startPosition,
        long payloadLength,
        long remainingBytes,
        SpChecksumMode checksumMode)
    {
        if (remainingBytes == 0)
        {
            if (checksumMode == SpChecksumMode.RequireEsChecksum)
            {
                throw new SpIntegrityException("Missing required 16-byte trailing ES checksum.");
            }

            return false;
        }

        if (remainingBytes != SpBinaryWireConstants.EsChecksumLength)
        {
            throw new SpFormatException(
                $"Unexpected trailing byte count ({remainingBytes}): expected either 0 or {SpBinaryWireConstants.EsChecksumLength} bytes.");
        }

        if (checksumMode == SpChecksumMode.Ignore)
        {
            source.Seek(startPosition + payloadLength + SpBinaryWireConstants.EsChecksumLength, SeekOrigin.Begin);
            return true;
        }

        byte[] expectedHash = new byte[SpBinaryWireConstants.EsChecksumLength];
        source.Seek(startPosition + payloadLength, SeekOrigin.Begin);
        source.ReadExactly(expectedHash, 0, expectedHash.Length);

        byte[] actualHash = SpChecksumUtility.ComputeSaltedEsMd5(source, startPosition, payloadLength);
        if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
        {
            throw new SpIntegrityException("Trailing ES checksum verification failed: payload or checksum was tampered.");
        }

        return true;
    }

    private static string ReadBoundedString(BinaryReader reader)
    {
        // Peek 7-bit encoded byte length against remaining stream bytes to avoid huge allocations on corrupt input.
        Stream stream = reader.BaseStream;
        long before = stream.Position;
        int byteLength = Read7BitEncodedLength(reader);
        long remaining = stream.Length - stream.Position;
        if (byteLength < 0 || byteLength > remaining)
        {
            throw new SpFormatException(
                $"Corrupt string length prefix ({byteLength} bytes) exceeds remaining stream length ({remaining} bytes).");
        }

        stream.Position = before;
        return reader.ReadString();
    }

    private static int Read7BitEncodedLength(BinaryReader reader)
    {
        int result = 0;
        int shift = 0;
        for (int i = 0; i < 5; i++)
        {
            byte b = reader.ReadByte();
            result |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return result;
            }

            shift += 7;
        }

        throw new SpFormatException("Malformed 7-bit encoded string length prefix.");
    }

    private static int ReadValidatedCount(BinaryReader reader, string sectionName)
    {
        int count = reader.ReadInt32();
        if (count < 0 || count > SpBinaryWireConstants.MaxCollectionCount)
        {
            throw new SpFormatException($"Invalid {sectionName} count: {count}.");
        }

        return count;
    }

    private static void EnsureVersion(int actual, int expected, string sectionName)
    {
        if (actual != expected)
        {
            throw new SpFormatException($"Unsupported {sectionName} version {actual}; expected {expected}.");
        }
    }

    private static TEnum ReadValidatedEnum<TEnum>(int rawValue, string fieldName)
        where TEnum : struct, Enum
    {
        var value = (TEnum)(object)rawValue;
        if (!Enum.IsDefined(value))
        {
            throw new SpFormatException($"Invalid {fieldName} enum value: {rawValue}.");
        }

        return value;
    }
}
