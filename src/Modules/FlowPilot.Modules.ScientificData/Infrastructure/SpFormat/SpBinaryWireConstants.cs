namespace FlowPilot.Modules.ScientificData.Infrastructure.SpFormat;

internal static class SpBinaryWireConstants
{
    public const string MagicHeader = "PerkinElmer Spectrum DSet";

    public const int PropertiesVersion = 1;
    public const int HistoryRecordsVersion = 1;
    public const int InstHeadersVersion = 1;
    public const int QcItemsVersion = 1;
    public const int CustomFieldsVersion = 1;
    public const int DSetsVersion = 1;
    public const int DimensionSetVersion = 1;
    public const int DimensionBaseVersion = 1;
    public const int DimensionDataVersion = 1;
    public const int DimensionStreamBaseVersion = 1;

    public const string DSet2DTypeName = "Pki.Matchar.DSet.Implementation.DSet.DSet2D";
    public const string DimensionDataTypeName = "Pki.Matchar.DSet.Implementation.Dimensions.DimensionData";
    public const string DimensionStreamDataTypeName = "Pki.Matchar.DSet.Implementation.Dimensions.DimensionStreamData";

    public const string InstHeaderItemTypeName = "Pki.Matchar.DSet.Implementation.InstHeaderItem";
    public const string CustomFieldTypeName = "Pki.Matchar.DSet.Implementation.CustomField";

    public const string EsChecksumSalt = "E7A23D73F52F4243A7489FCAF8DF6FFC";
    public const int EsChecksumLength = 16;

    // Guard against malformed length prefixes causing unbounded allocations.
    public const int MaxCollectionCount = 1_000_000;
    public const int MaxDimensionPointCount = 10_000_000;
    public const int MaxJsonNestingDepth = 16;

    // Well-known FlowPilot S1 metadata keys stored inside standard CustomFields / InstHeaders.
    public const string FlowPilotMetadataFieldPrefix = "FlowPilot.Acquisition.";
    public const string FlowPilotInstrumentHeaderGroup = "FlowPilot.Instrument";
    public const string AcquisitionMetadataJsonFieldName = "FlowPilot.Acquisition.MetadataJson";
    public const string MethodSnapshotJsonFieldName = "FlowPilot.Acquisition.MethodSnapshotJson";
    public const string MethodSnapshotSummaryFieldName = "FlowPilot.Acquisition.MethodSnapshotSummary";
}
