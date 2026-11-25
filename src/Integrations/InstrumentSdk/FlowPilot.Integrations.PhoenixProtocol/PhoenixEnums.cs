namespace FlowPilot.Integrations.PhoenixProtocol;

public enum PhoenixDeviceType : byte
{
    PcSom = 0,
    Mainboard = 1,
    Accessories = 2,
    Unknown = 3,
}

public enum PhoenixMessageType : byte
{
    Data = 0,
    Ack = 1,
    Nack = 2,
    Unknown = 3,
}

public enum PhoenixAckCode : byte
{
    Ok = 0,
    DestUnreachable = 1,
}

public enum PhoenixResponseType : byte
{
    Success = 0,
    Failure = 1,
    InvalidCommand = 2,
    InvalidParameter = 3,
    NotLogin = 4,
    SystemBusy = 5,
    MotorRunTimeout = 6,
    SystemInInit = 7,
    CommandNotExecuted = 8,
    LoginFailed = 9,
    LampStateError = 10,
    SystemInReset = 11,
    MoreData = 0x80,
    FileNotFound = 0xC3,
    FileFormatMismatch = 0xC4,

    /// <summary>
    /// Internal sentinel retained for legacy UV-Touch enum compatibility.
    /// Pomelo.Phoenix suppresses this value before wire transmission and PhoenixClient ignores it;
    /// real firmware terminal behavior for CancelStop requires S0 hardware verification.
    /// </summary>
    Cancelled = 99,
}

public enum PhoenixSystemState : byte
{
    Idle = 0,
    Busy = 1,
    Init = 2,
    Error = 3,
}

public enum PhoenixLoginType : byte
{
    Login = 0,
    Logout = 1,
}

public enum PhoenixLoginSource : byte
{
    Idle = 0,
    PcCom = 1,
    SomCom = 2,
    PcNet = 3,
}

public enum PhoenixMotorType : byte
{
    Grating = 0,
    ProGrating = 1,
    LampSelect = 2,
    Filter = 3,
    EntranceSlit = 4,
    ExitSlit = 5,
}

public enum PhoenixGratingMotorType : byte
{
    Grating = 0,
    ProGrating = 1,
    All = 2,
}

public enum PhoenixLampType : byte
{
    None = 0,
    Deuterium = 1,
    Tungsten = 2,
    All = 3,
}

public enum PhoenixSwitchState : byte
{
    Off = 0,
    On = 1,
}

public enum PhoenixScanSpeed : byte
{
    Speed7_5 = 0,
    Speed15 = 1,
    Speed30 = 2,
    Speed60 = 3,
    Speed120 = 4,
    Speed240 = 5,
    Speed300 = 6,
    Speed480 = 7,
    Speed960 = 8,
    Speed1920 = 9,
    Speed2880 = 10,
}

public enum PhoenixFilterResponseTime : byte
{
    Zero = 0,
    ZeroPointOne = 1,
    ZeroPointTwo = 2,
    ZeroPointFive = 3,
    One = 4,
    Two = 5,
    Five = 6,
    Ten = 7,
}

public enum PhoenixAutoZeroMode : byte
{
    Sample = 0,
    Percent100 = 1,
    Percent0 = 2,
    Sphere = 3,
}

public enum PhoenixAccessoryChannel : byte
{
    Accessory1 = 0,
    Accessory2 = 1,
}

public enum PhoenixAccessoryType : short
{
    None = 0,
    CellChanger8Plus1 = 16716,
    CellChanger6Plus1 = 16717,
}

public enum PhoenixCellType : byte
{
    None = 0,
    CellChanger = 1,
    AutoSampler = 2,
}

public enum PhoenixScanMode : byte
{
    Scan = 1,
    Wavelength = 2,
    TimeDrive = 3,
}
