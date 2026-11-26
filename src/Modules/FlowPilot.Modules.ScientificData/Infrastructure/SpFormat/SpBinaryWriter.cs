using System.Buffers.Binary;
using System.Text;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;

namespace FlowPilot.Modules.ScientificData.Infrastructure.SpFormat;

internal static class SpBinaryWriter
{
    public static void Write(Stream destination, SpSpectrumDocument document)
    {
        if (!destination.CanSeek)
        {
            using var buffer = new MemoryStream();
            WriteSeekable(buffer, document);
            buffer.Position = 0;
            buffer.CopyTo(destination);
            return;
        }

        WriteSeekable(destination, document);
    }

    private static void WriteSeekable(Stream destination, SpSpectrumDocument document)
    {
        long startPosition = destination.Position;

        (IReadOnlyDictionary<string, IReadOnlyList<SpInstHeaderItem>> instHeaders,
            IReadOnlyList<SpCustomField> customFields) = SpAcquisitionMetadataMapper.ProjectForWrite(document);

        using (var writer = new BinaryWriter(destination, Encoding.UTF8, leaveOpen: true))
        {
            // 1. Magic header
            writer.Write(SpBinaryWireConstants.MagicHeader);

            // 2. Properties
            writer.Write(SpBinaryWireConstants.PropertiesVersion);
            writer.Write(document.Id ?? string.Empty);
            writer.Write(document.Alias ?? string.Empty);
            writer.Write((int)document.Technique);
            writer.Write(document.IsCopyrighted);
            writer.Write((int)document.SavePermission);

            // 3. HistoryRecords
            writer.Write(SpBinaryWireConstants.HistoryRecordsVersion);
            writer.Write(document.HistoryRecords.Count);
            foreach (SpHistoryRecord record in document.HistoryRecords)
            {
                writer.Write(record.Id ?? string.Empty);
                writer.Write(record.When.ToBinary());
                writer.Write(record.Who ?? string.Empty);
                writer.Write(record.What ?? string.Empty);
                writer.Write(record.Comment ?? string.Empty);
                writer.Write(record.Parameters ?? string.Empty);
            }

            // 4. InstHeaders
            writer.Write(SpBinaryWireConstants.InstHeadersVersion);
            writer.Write(instHeaders.Count);
            foreach (KeyValuePair<string, IReadOnlyList<SpInstHeaderItem>> entry in instHeaders)
            {
                writer.Write(entry.Key ?? string.Empty);
                IReadOnlyList<SpInstHeaderItem> items = entry.Value ?? [];
                writer.Write(items.Count);
                foreach (SpInstHeaderItem item in items)
                {
                    writer.Write(SpMetadataJsonCodec.SerializeInstHeaderItem(item));
                }
            }

            // 5. QcItems
            writer.Write(SpBinaryWireConstants.QcItemsVersion);
            writer.Write(document.QcItems.Count);
            foreach (SpQcItem qcItem in document.QcItems)
            {
                writer.Write(qcItem.Name ?? string.Empty);
                writer.Write((int)qcItem.Result);
                writer.Write(qcItem.Score);
                writer.Write(qcItem.Threshold1);
                writer.Write(qcItem.Threshold2);
            }

            // 6. CustomFields
            writer.Write(SpBinaryWireConstants.CustomFieldsVersion);
            writer.Write(customFields.Count);
            foreach (SpCustomField field in customFields)
            {
                writer.Write(SpMetadataJsonCodec.SerializeCustomField(field));
            }

            // 7. DSets
            writer.Write(SpBinaryWireConstants.DSetsVersion);
            writer.Write(document.DSets.Count);
            foreach (KeyValuePair<string, SpDSet2D> entry in document.DSets)
            {
                writer.Write(entry.Key ?? string.Empty);
                WriteDSet2D(writer, entry.Value);
            }

            writer.Flush();
        }

        // 8. Trailing salted MD5 ES checksum (when enabled)
        if (document.IncludeEsChecksum)
        {
            long payloadLength = destination.Position - startPosition;
            byte[] esHash = SpChecksumUtility.ComputeSaltedEsMd5(destination, startPosition, payloadLength);
            destination.Seek(startPosition + payloadLength, SeekOrigin.Begin);
            destination.Write(esHash, 0, esHash.Length);
        }
    }

    private static void WriteDSet2D(BinaryWriter writer, SpDSet2D dSet)
    {
        writer.Write(SpBinaryWireConstants.DSet2DTypeName);

        // DimensionSet
        writer.Write(SpBinaryWireConstants.DimensionSetVersion);
        writer.Write(2); // X and Y dimensions

        WriteDimensionData(writer, dSet.X);
        WriteDimensionData(writer, dSet.Y);
    }

    private static void WriteDimensionData(BinaryWriter writer, SpDimensionData dimension)
    {
        writer.Write(SpBinaryWireConstants.DimensionDataTypeName);

        // DimensionData version + DimensionBase version & fields
        writer.Write(SpBinaryWireConstants.DimensionDataVersion);
        writer.Write(SpBinaryWireConstants.DimensionBaseVersion);
        writer.Write(dimension.Name ?? string.Empty);
        writer.Write((int)dimension.UnitType);
        writer.Write((long)dimension.Values.Length);

        int byteLength = checked(dimension.Values.Length * sizeof(double));
        writer.Write(byteLength);

        if (byteLength == 0)
        {
            return;
        }

        byte[] raw = new byte[byteLength];
        Span<byte> span = raw.AsSpan();
        for (int i = 0; i < dimension.Values.Length; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(span.Slice(i * sizeof(double), sizeof(double)), dimension.Values[i]);
        }

        writer.Write(raw);
    }
}
