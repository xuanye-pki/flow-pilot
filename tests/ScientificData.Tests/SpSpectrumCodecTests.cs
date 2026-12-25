using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Infrastructure.SpFormat;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Tests.ScientificData;

public sealed class SpSpectrumCodecTests
{
    private const string LegacyEsSalt = "E7A23D73F52F4243A7489FCAF8DF6FFC";
    private readonly ISpSpectrumCodec _codec = new SpSpectrumCodec();

    [Fact]
    public void RoundTrip_PreservesDiscreteStepperGratingWavelengthsAtIeee754Precision()
    {
        // Real discrete stepper-grating coordinates (600.0115 -> 400.0016 nm, +/-0.012 nm step variance)
        double[] wavelengthsNm =
        [
            600.0115d,
            599.0003d,
            598.0119d,
            550.0042d,
            499.9887d,
            450.0108d,
            401.0091d,
            400.0016d,
        ];
        double[] absorbances =
        [
            0.00123456789012345d,
            0.01456789012345678d,
            0.12345678901234567d,
            0.87654321098765432d,
            1.2345678901234567d,
            0.6543210987654321d,
            0.09876543210987654d,
            -0.0d, // Negative zero IEEE-754 bit pattern must survive verbatim
        ];

        var document = new SpSpectrumDocument
        {
            Id = "acq-2026-11-26-0001",
            Alias = "Lambda35Peak-PassiveScan",
            Technique = SpTechnique.UV,
            IsCopyrighted = false,
            SavePermission = SpSavePermission.Given,
            IncludeEsChecksum = true,
            DSets = new Dictionary<string, SpDSet2D>
            {
                [SpDSetNames.Spectrum] = new SpDSet2D(
                    new SpDimensionData("Wavelength", SpUnitType.Nanometer, wavelengthsNm),
                    new SpDimensionData("Absorbance", SpUnitType.Absorbance, absorbances)),
            },
        };

        byte[] encoded = _codec.Encode(document);

        // Verify exact Pki.Matchar.DSet magic header (7-bit length 0x19 + 25 UTF-8 bytes)
        Assert.True(encoded.Length > 26);
        Assert.Equal(25, encoded[0]);
        Assert.Equal("PerkinElmer Spectrum DSet", Encoding.UTF8.GetString(encoded, 1, 25));

        SpSpectrumDocument decoded = _codec.Decode(encoded);

        Assert.Equal(document.Id, decoded.Id);
        Assert.Equal(document.Alias, decoded.Alias);
        Assert.Equal(SpTechnique.UV, decoded.Technique);
        Assert.False(decoded.IsCopyrighted);
        Assert.Equal(SpSavePermission.Given, decoded.SavePermission);
        Assert.True(decoded.IncludeEsChecksum);

        SpDSet2D spectrum = Assert.Contains(SpDSetNames.Spectrum, decoded.DSets);
        Assert.Equal("Wavelength", spectrum.X.Name);
        Assert.Equal(SpUnitType.Nanometer, spectrum.X.UnitType);
        Assert.Equal("Absorbance", spectrum.Y.Name);
        Assert.Equal(SpUnitType.Absorbance, spectrum.Y.UnitType);

        Assert.Equal(wavelengthsNm.Length, spectrum.X.Values.Length);
        Assert.Equal(absorbances.Length, spectrum.Y.Values.Length);

        for (int i = 0; i < wavelengthsNm.Length; i++)
        {
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(wavelengthsNm[i]),
                BitConverter.DoubleToInt64Bits(spectrum.X.Values[i]));
            Assert.Equal(
                BitConverter.DoubleToInt64Bits(absorbances[i]),
                BitConverter.DoubleToInt64Bits(spectrum.Y.Values[i]));
        }
    }

    [Fact]
    public void RoundTrip_PartialSpectrum_PreservesCoverageMetadataAndDoesNotFillMissingPoints()
    {
        double[] partialWavelengths = [600.0115d, 599.0003d, 598.0119d, 597.0089d];
        double[] partialSignals = [0.0512d, 0.0524d, 0.0531d, 0.0540d];
        const string methodSnapshotJson = """{"mode":"PassiveScan","startNm":600,"endNm":400,"intervalNm":1,"scanSpeed":"480nm/min"}""";
        var acquiredAt = new DateTimeOffset(2026, 11, 26, 8, 30, 0, TimeSpan.Zero);

        var metadata = new SpAcquisitionMetadata
        {
            IsPartial = true,
            ReceivedPointCount = 4,
            ExpectedPointCount = 201,
            ActualStartWavelengthNm = 600.0115d,
            ActualEndWavelengthNm = 597.0089d,
            NominalStartWavelengthNm = 600.0d,
            NominalEndWavelengthNm = 400.0d,
            InstrumentId = "inst-lambda35-01",
            InstrumentModel = "Lambda 35 Peak",
            InstrumentSerialNumber = "L35P-2026-0042",
            FirmwareVersion = "0.4.5.18",
            AcquisitionId = "acq-partial-01",
            OperationId = "op-0001",
            MethodSnapshotJson = methodSnapshotJson,
            MethodSnapshotSummary = "PassiveScan 600-400 nm @ 1 nm, 480 nm/min",
            AcquiredAtUtc = acquiredAt,
        };

        var document = new SpSpectrumDocument
        {
            Id = "acq-partial-01",
            Alias = "Interrupted Wine Sample",
            Technique = SpTechnique.UV,
            IncludeEsChecksum = true,
            AcquisitionMetadata = metadata,
            DSets = new Dictionary<string, SpDSet2D>
            {
                [SpDSetNames.Spectrum] = new SpDSet2D(
                    new SpDimensionData("Wavelength", SpUnitType.Nanometer, partialWavelengths),
                    new SpDimensionData("Absorbance", SpUnitType.Absorbance, partialSignals)),
            },
        };

        SpEncodedResult encoded = _codec.EncodeWithSha256(document);

        // Verify SHA-256 independently against System.Security.Cryptography.SHA256
        string independentSha256 = Convert.ToHexStringLower(SHA256.HashData(encoded.Payload.Span));
        Assert.Equal(independentSha256, encoded.Sha256Hex);
        Assert.Equal(encoded.Payload.Length, encoded.ByteLength);
        Assert.Equal(independentSha256, _codec.ComputeSha256Hex(encoded.Payload.Span));

        using var streamCopy = new MemoryStream();
        string streamSha256 = _codec.EncodeToStream(document, streamCopy);
        Assert.Equal(independentSha256, streamSha256);
        streamCopy.Position = 0;
        Assert.Equal(independentSha256, _codec.ComputeSha256Hex(streamCopy));

        SpSpectrumDocument decoded = _codec.Decode(encoded.Payload.Span);
        SpDSet2D spectrum = Assert.Contains(SpDSetNames.Spectrum, decoded.DSets);

        // Must retain exact 4 received points; never pad to ExpectedPointCount (201)
        Assert.Equal(4, spectrum.PointCount);
        Assert.Equal(partialWavelengths, spectrum.X.Values.ToArray());
        Assert.Equal(partialSignals, spectrum.Y.Values.ToArray());

        Assert.NotNull(decoded.AcquisitionMetadata);
        Assert.Equal(metadata, decoded.AcquisitionMetadata);

        // Instrument identity is also mirrored into InstHeaders for legacy readers
        IReadOnlyList<SpInstHeaderItem> instGroup = Assert.Contains("FlowPilot.Instrument", decoded.InstHeaders);
        Assert.Contains(instGroup, item => item.Name == "SerialNumber" && item.Value.StringValue == "L35P-2026-0042");
        Assert.Contains(instGroup, item => item.Name == "FirmwareVersion" && item.Value.StringValue == "0.4.5.18");
    }

    [Fact]
    public void RoundTrip_EmptyPartialSpectrum_ZeroPointsPreservedWithoutFabrication()
    {
        var document = new SpSpectrumDocument
        {
            Id = "acq-empty-01",
            Alias = "Aborted Before First Point",
            Technique = SpTechnique.UV,
            AcquisitionMetadata = new SpAcquisitionMetadata
            {
                IsPartial = true,
                ReceivedPointCount = 0,
                ExpectedPointCount = 201,
            },
            DSets = new Dictionary<string, SpDSet2D>
            {
                [SpDSetNames.Spectrum] = new SpDSet2D(
                    new SpDimensionData("Wavelength", SpUnitType.Nanometer, []),
                    new SpDimensionData("Absorbance", SpUnitType.Absorbance, [])),
            },
        };

        byte[] encoded = _codec.Encode(document);
        SpSpectrumDocument decoded = _codec.Decode(encoded);

        SpDSet2D spectrum = Assert.Contains(SpDSetNames.Spectrum, decoded.DSets);
        Assert.Equal(0, spectrum.PointCount);
        Assert.True(decoded.AcquisitionMetadata?.IsPartial);
        Assert.Equal(0, decoded.AcquisitionMetadata?.ReceivedPointCount);
    }

    [Fact]
    public void RoundTrip_AllMetadataSectionsAndNonSeekableStream()
    {
        var timestamp = new DateTime(2026, 11, 26, 9, 15, 30, DateTimeKind.Utc);
        var document = new SpSpectrumDocument
        {
            Id = "spec-full-metadata",
            Alias = "Full Metadata Sample",
            Technique = SpTechnique.UV,
            IsCopyrighted = false,
            SavePermission = SpSavePermission.CopyOnly,
            IncludeEsChecksum = true,
            HistoryRecords =
            [
                new SpHistoryRecord("h-1", timestamp, "operator-a", "Acquire", "Initial scan", "600-400nm"),
            ],
            InstHeaders = new Dictionary<string, IReadOnlyList<SpInstHeaderItem>>
            {
                ["Optics"] =
                [
                    new SpInstHeaderItem("SlitWidth", true, SpMetadataValue.FromDouble(2.0d), "nm"),
                    new SpInstHeaderItem("LampOn", true, SpMetadataValue.FromBoolean(true)),
                    new SpInstHeaderItem(
                        "NestedGroup",
                        true,
                        SpMetadataValue.FromNestedInstHeaderItem(
                            new SpInstHeaderItem("LampType", true, SpMetadataValue.FromString("Deuterium")))),
                ],
            },
            QcItems =
            [
                new SpQcItem("BaselineNoise", SpQcResult.Pass, 0.0004d, 0.001d, 0.002d),
            ],
            CustomFields =
            [
                new SpCustomField("BatchNumber", SpMetadataValue.FromInt32(42)),
                new SpCustomField("SequenceId", SpMetadataValue.FromInt64(9_000_000_001L)),
                new SpCustomField("DilutionFactor", SpMetadataValue.FromDecimal(1.25m)),
                new SpCustomField("RecordedAt", SpMetadataValue.FromDateTime(timestamp)),
                new SpCustomField("ExtraJson", SpMetadataValue.FromJson("""{"k":"v","n":3}""")),
                new SpCustomField(
                    "NestedField",
                    SpMetadataValue.FromNestedCustomField(
                        new SpCustomField("SubKey", SpMetadataValue.FromString("SubVal")))),
            ],
            DSets = new Dictionary<string, SpDSet2D>
            {
                [SpDSetNames.Spectrum] = new SpDSet2D(
                    new SpDimensionData("Wavelength", SpUnitType.Nanometer, [500.004d, 499.012d]),
                    new SpDimensionData("Transmittance", SpUnitType.PercentTransmittance, [88.5d, 87.9d])),
            },
        };

        byte[] encoded = _codec.Encode(document);

        using var nonSeekable = new NonSeekableReadStream(encoded);
        SpSpectrumDocument decoded = _codec.Decode(nonSeekable);

        Assert.Equal(SpSavePermission.CopyOnly, decoded.SavePermission);
        SpHistoryRecord hr = Assert.Single(decoded.HistoryRecords);
        Assert.Equal("h-1", hr.Id);
        Assert.Equal(timestamp, hr.When);
        Assert.Equal("operator-a", hr.Who);

        IReadOnlyList<SpInstHeaderItem> optics = Assert.Contains("Optics", decoded.InstHeaders);
        Assert.Equal(3, optics.Count);
        Assert.Equal(2.0d, optics[0].Value.DoubleValue);
        Assert.Equal("nm", optics[0].Unit);
        Assert.Equal(true, optics[1].Value.BoolValue);
        Assert.Equal("Deuterium", optics[2].Value.NestedInstHeaderItem?.Value.StringValue);

        SpQcItem qc = Assert.Single(decoded.QcItems);
        Assert.Equal(SpQcResult.Pass, qc.Result);
        Assert.Equal(0.0004d, qc.Score);

        Assert.Equal(42, decoded.CustomFields.Single(f => f.Name == "BatchNumber").Value.Int32Value);
        Assert.Equal(9_000_000_001L, decoded.CustomFields.Single(f => f.Name == "SequenceId").Value.Int64Value);
        Assert.Equal(1.25m, decoded.CustomFields.Single(f => f.Name == "DilutionFactor").Value.DecimalValue);
        Assert.Equal(timestamp, decoded.CustomFields.Single(f => f.Name == "RecordedAt").Value.DateTimeValue);
        Assert.Equal("""{"k":"v","n":3}""", decoded.CustomFields.Single(f => f.Name == "ExtraJson").Value.RawJson);
        Assert.Equal("SubVal", decoded.CustomFields.Single(f => f.Name == "NestedField").Value.NestedCustomField?.Value.StringValue);
    }

    [Fact]
    public void Decode_ReadsIndependentlyConstructedLegacyPkiMatcharDSetWireFormatWithSaltedMd5()
    {
        // Build a legacy UV-Touch Pki.Matchar.DSet stream independently byte-for-byte
        byte[] legacyBytes = BuildRawLegacySpPayload(
            dSetTypeName: "Pki.Matchar.DSet.Implementation.DSet.DSet2D",
            dimensionTypeName: "Pki.Matchar.DSet.Implementation.Dimensions.DimensionData",
            useStreamDimension: false,
            wavelengths: [600.0115d, 500.0021d, 400.0016d],
            absorbances: [0.101d, 0.502d, 0.203d],
            instHeaderJson: """{"Name":"InstrumentModel","IsSpecified":true,"Value":"Lambda 35","Unit":"","ValueType":"System.String, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"}""",
            includeSaltedMd5: true);

        SpSpectrumDocument decoded = _codec.Decode(legacyBytes, new SpDecodeOptions { ChecksumMode = SpChecksumMode.RequireEsChecksum });

        Assert.Equal("legacy-id-01", decoded.Id);
        Assert.Equal("Legacy Alias", decoded.Alias);
        Assert.True(decoded.IncludeEsChecksum);

        IReadOnlyList<SpInstHeaderItem> legacyGroup = Assert.Contains("System", decoded.InstHeaders);
        Assert.Equal("Lambda 35", legacyGroup[0].Value.StringValue);

        SpDSet2D spectrum = Assert.Contains("Spectrum", decoded.DSets);
        Assert.Equal([600.0115d, 500.0021d, 400.0016d], spectrum.X.Values.ToArray());
        Assert.Equal([0.101d, 0.502d, 0.203d], spectrum.Y.Values.ToArray());
    }

    [Fact]
    public void Decode_SupportsLegacyDimensionStreamDataReadCompatibility()
    {
        byte[] legacyStreamBytes = BuildRawLegacySpPayload(
            dSetTypeName: "Pki.Matchar.DSet.Implementation.DSet.DSet2D",
            dimensionTypeName: "Pki.Matchar.DSet.Implementation.Dimensions.DimensionStreamData",
            useStreamDimension: true,
            wavelengths: [550.008d, 549.001d],
            absorbances: [0.33d, 0.34d],
            includeSaltedMd5: false);

        SpSpectrumDocument decoded = _codec.Decode(legacyStreamBytes);

        Assert.False(decoded.IncludeEsChecksum);
        SpDSet2D spectrum = Assert.Contains("Spectrum", decoded.DSets);
        Assert.Equal([550.008d, 549.001d], spectrum.X.Values.ToArray());
        Assert.Equal([0.33d, 0.34d], spectrum.Y.Values.ToArray());
    }

    [Fact]
    public void Checksum_WithoutEsChecksum_AcceptedByAutoDetectButRejectedByRequireEsChecksum()
    {
        var document = new SpSpectrumDocument
        {
            Id = "no-es",
            IncludeEsChecksum = false,
            DSets = new Dictionary<string, SpDSet2D>
            {
                [SpDSetNames.Spectrum] = new SpDSet2D(
                    new SpDimensionData("X", SpUnitType.Nanometer, [500.0d]),
                    new SpDimensionData("Y", SpUnitType.Absorbance, [0.5d])),
            },
        };

        byte[] encoded = _codec.Encode(document);
        SpSpectrumDocument decoded = _codec.Decode(encoded);
        Assert.False(decoded.IncludeEsChecksum);

        Assert.Throws<SpIntegrityException>(() =>
            _codec.Decode(encoded, new SpDecodeOptions { ChecksumMode = SpChecksumMode.RequireEsChecksum }));
    }

    [Fact]
    public void Checksum_TamperedPayloadOrTamperedChecksum_ThrowsSpIntegrityException()
    {
        var document = new SpSpectrumDocument
        {
            Id = "signed-01",
            IncludeEsChecksum = true,
            DSets = new Dictionary<string, SpDSet2D>
            {
                [SpDSetNames.Spectrum] = new SpDSet2D(
                    new SpDimensionData("X", SpUnitType.Nanometer, [600.0115d, 599.0003d]),
                    new SpDimensionData("Y", SpUnitType.Absorbance, [0.123d, 0.456d])),
            },
        };

        byte[] encoded = _codec.Encode(document);

        // Tamper 1 bit in the trailing checksum
        byte[] tamperedChecksum = (byte[])encoded.Clone();
        tamperedChecksum[^1] ^= 0x01;
        Assert.Throws<SpIntegrityException>(() => _codec.Decode(tamperedChecksum));

        // Tamper 1 bit inside the double payload (before the 16-byte checksum)
        byte[] tamperedPayload = (byte[])encoded.Clone();
        tamperedPayload[^20] ^= 0x01;
        Assert.Throws<SpIntegrityException>(() => _codec.Decode(tamperedPayload));
    }

    [Fact]
    public void Decode_RejectsInvalidMagicHeader()
    {
        using var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write("Invalid Magic Header");
        }

        Assert.Throws<SpFormatException>(() => _codec.Decode(ms.ToArray()));
    }

    [Fact]
    public void Decode_RejectsUnknownDSetTypeNameWithoutReflection()
    {
        byte[] malicious = BuildRawLegacySpPayload(
            dSetTypeName: "System.Diagnostics.Process, System",
            dimensionTypeName: "Pki.Matchar.DSet.Implementation.Dimensions.DimensionData",
            useStreamDimension: false,
            wavelengths: [500.0d],
            absorbances: [0.1d],
            includeSaltedMd5: false);

        var ex = Assert.Throws<SpFormatException>(() => _codec.Decode(malicious));
        Assert.Contains("DSet", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decode_RejectsUnknownDimensionTypeNameWithoutReflection()
    {
        byte[] malicious = BuildRawLegacySpPayload(
            dSetTypeName: "Pki.Matchar.DSet.Implementation.DSet.DSet2D",
            dimensionTypeName: "Pki.Matchar.DSet.Implementation.Dimensions.UnknownDimension",
            useStreamDimension: false,
            wavelengths: [500.0d],
            absorbances: [0.1d],
            includeSaltedMd5: false);

        var ex = Assert.Throws<SpFormatException>(() => _codec.Decode(malicious));
        Assert.Contains("Dimension", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decode_RejectsDisallowedMetadataValueTypeWithoutReflection()
    {
        byte[] malicious = BuildRawLegacySpPayload(
            dSetTypeName: "Pki.Matchar.DSet.Implementation.DSet.DSet2D",
            dimensionTypeName: "Pki.Matchar.DSet.Implementation.Dimensions.DimensionData",
            useStreamDimension: false,
            wavelengths: [500.0d],
            absorbances: [0.1d],
            instHeaderJson: """{"Name":"Exploit","IsSpecified":true,"Value":{"FileName":"sh"},"Unit":"","ValueType":"System.Diagnostics.ProcessStartInfo, System.Diagnostics.Process"}""",
            includeSaltedMd5: false);

        var ex = Assert.Throws<SpFormatException>(() => _codec.Decode(malicious));
        Assert.Contains("ValueType", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(30)]
    [InlineData(80)]
    public void Decode_RejectsTruncatedStreams(int truncatedLength)
    {
        var document = new SpSpectrumDocument
        {
            Id = "trunc-test",
            IncludeEsChecksum = true,
            DSets = new Dictionary<string, SpDSet2D>
            {
                [SpDSetNames.Spectrum] = new SpDSet2D(
                    new SpDimensionData("X", SpUnitType.Nanometer, [600.0d, 599.0d, 598.0d]),
                    new SpDimensionData("Y", SpUnitType.Absorbance, [0.1d, 0.2d, 0.3d])),
            },
        };

        byte[] full = _codec.Encode(document);
        Assert.True(truncatedLength < full.Length);

        Assert.Throws<SpFormatException>(() => _codec.Decode(full.AsSpan(0, truncatedLength)));
    }

    [Fact]
    public void Decode_RejectsTrailingGarbageBytes()
    {
        var document = new SpSpectrumDocument
        {
            Id = "trailing-garbage",
            IncludeEsChecksum = true,
            DSets = new Dictionary<string, SpDSet2D>
            {
                [SpDSetNames.Spectrum] = new SpDSet2D(
                    new SpDimensionData("X", SpUnitType.Nanometer, [500.0d]),
                    new SpDimensionData("Y", SpUnitType.Absorbance, [0.2d])),
            },
        };

        byte[] full = _codec.Encode(document);
        byte[] withGarbage = [.. full, 0xDE, 0xAD, 0xBE, 0xEF];

        Assert.Throws<SpFormatException>(() => _codec.Decode(withGarbage));
    }

    [Fact]
    public void Decode_RejectsMismatchedXYDimensionLengths()
    {
        byte[] mismatched = BuildRawLegacySpPayload(
            dSetTypeName: "Pki.Matchar.DSet.Implementation.DSet.DSet2D",
            dimensionTypeName: "Pki.Matchar.DSet.Implementation.Dimensions.DimensionData",
            useStreamDimension: false,
            wavelengths: [600.0d, 599.0d],
            absorbances: [0.1d],
            includeSaltedMd5: false);

        Assert.Throws<SpFormatException>(() => _codec.Decode(mismatched));
    }

    [Fact]
    public void AddScientificDataModule_RegistersISpSpectrumCodec()
    {
        var services = new TestServiceCollection();
        services.AddScientificDataModule();

        ServiceDescriptor descriptor = Assert.Single(services, d => d.ServiceType == typeof(ISpSpectrumCodec));
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        Assert.Equal(typeof(SpSpectrumCodec), descriptor.ImplementationType);
    }

    private sealed class TestServiceCollection : List<ServiceDescriptor>, IServiceCollection
    {
    }

    private static byte[] BuildRawLegacySpPayload(
        string dSetTypeName,
        string dimensionTypeName,
        bool useStreamDimension,
        double[] wavelengths,
        double[] absorbances,
        string? instHeaderJson = null,
        bool includeSaltedMd5 = false)
    {
        using var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write("PerkinElmer Spectrum DSet");

            // Properties
            bw.Write(1);
            bw.Write("legacy-id-01");
            bw.Write("Legacy Alias");
            bw.Write(2); // UV
            bw.Write(false);
            bw.Write(0); // Given

            // HistoryRecords (empty)
            bw.Write(1);
            bw.Write(0);

            // InstHeaders
            bw.Write(1);
            if (instHeaderJson is null)
            {
                bw.Write(0);
            }
            else
            {
                bw.Write(1);
                bw.Write("System");
                bw.Write(1);
                bw.Write(instHeaderJson);
            }

            // QcItems (empty)
            bw.Write(1);
            bw.Write(0);

            // CustomFields (empty)
            bw.Write(1);
            bw.Write(0);

            // DSets
            bw.Write(1);
            bw.Write(1);
            bw.Write("Spectrum");
            bw.Write(dSetTypeName);

            // DimensionSet
            bw.Write(1);
            bw.Write(2);
            WriteRawDimension(bw, dimensionTypeName, useStreamDimension, "Wavelength", 1, wavelengths);
            WriteRawDimension(bw, dimensionTypeName, useStreamDimension, "Absorbance", 2, absorbances);
            bw.Flush();
        }

        if (includeSaltedMd5)
        {
            byte[] payload = ms.ToArray();
            byte[] saltBytes = Encoding.ASCII.GetBytes(LegacyEsSalt);
            byte[] combined = new byte[payload.Length + saltBytes.Length];
            Buffer.BlockCopy(payload, 0, combined, 0, payload.Length);
            Buffer.BlockCopy(saltBytes, 0, combined, payload.Length, saltBytes.Length);
#pragma warning disable CA5351
            byte[] md5 = MD5.HashData(combined);
#pragma warning restore CA5351
            ms.Write(md5, 0, md5.Length);
        }

        return ms.ToArray();
    }

    private static void WriteRawDimension(
        BinaryWriter bw,
        string dimensionTypeName,
        bool useStreamDimension,
        string name,
        int unitType,
        double[] values)
    {
        bw.Write(dimensionTypeName);
        bw.Write(1); // DimensionData / DimensionStreamBase version
        bw.Write(1); // DimensionBase version
        bw.Write(name);
        bw.Write(unitType);
        bw.Write((long)values.Length);

        byte[] raw = new byte[values.Length * sizeof(double)];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(raw.AsSpan(i * sizeof(double), sizeof(double)), values[i]);
        }

        if (useStreamDimension)
        {
            bw.Write((long)raw.Length);
        }
        else
        {
            bw.Write(raw.Length);
        }

        bw.Write(raw);
    }

    private sealed class NonSeekableReadStream(byte[] data) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int available = data.Length - _position;
            if (available <= 0)
            {
                return 0;
            }

            int toCopy = Math.Min(count, available);
            Buffer.BlockCopy(data, _position, buffer, offset, toCopy);
            _position += toCopy;
            return toCopy;
        }
    }
}
