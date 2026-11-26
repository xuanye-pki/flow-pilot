namespace FlowPilot.Modules.ScientificData.Contracts.SpFormat;

public enum SpTechnique
{
    Unknown = 0,
    IR = 1,
    UV = 2,
    FL = 3,
    TEA = 4,
}

public enum SpSavePermission
{
    Given = 0,
    CopyOnly = 1,
    Denied = 2,
}

public enum SpUnitType
{
    Wavenumber = 0,
    Nanometer = 1,
    Absorbance = 2,
    PercentTransmittance = 3,
    PercentReflectance = 4,
    Intensity = 5,
    Second = 6,
    Celsius = 7,
    Milligram = 8,
}

public enum SpQcResult
{
    NotDone = 0,
    Pass = 1,
    Warn1 = 2,
    Warn2 = 3,
}

public enum SpChecksumMode
{
    AutoDetect = 0,
    RequireEsChecksum = 1,
    Ignore = 2,
}

public static class SpDSetNames
{
    public const string EventMarker = "EventMarker";
    public const string Spectrum = "Spectrum";
    public const string Image = "Image";
}
