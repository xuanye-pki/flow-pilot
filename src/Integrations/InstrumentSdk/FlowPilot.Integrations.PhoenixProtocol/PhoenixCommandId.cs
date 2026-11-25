namespace FlowPilot.Integrations.PhoenixProtocol;

public readonly record struct PhoenixCommandId(byte Command, byte SubCommand)
{
    public bool IsLinearAccessoryRange => Command is >= 0x80 and <= 0x89;

    public override string ToString() => $"(0x{Command:X2}, 0x{SubCommand:X2})";
}

public static class PhoenixCommandIds
{
    // Mainboard Motor (0x01)
    public static readonly PhoenixCommandId MotorReset = new(0x01, 0x01);
    public static readonly PhoenixCommandId MotorAbsMove = new(0x01, 0x02);
    public static readonly PhoenixCommandId MotorRelMove = new(0x01, 0x03);
    public static readonly PhoenixCommandId SetGratingWavelength = new(0x01, 0x04);
    public static readonly PhoenixCommandId SetMotorParam = new(0x01, 0x05);
    public static readonly PhoenixCommandId GetMotorParam = new(0x01, 0x06);
    public static readonly PhoenixCommandId MovePositionIndex = new(0x01, 0x07);
    public static readonly PhoenixCommandId GetMotorCurrentSteps = new(0x01, 0x08);
    public static readonly PhoenixCommandId MoveGratingByWavelength = new(0x01, 0x09);
    public static readonly PhoenixCommandId GetGratingWavelength = new(0x01, 0x0A);
    public static readonly PhoenixCommandId MoveGratingByStep = new(0x01, 0x0B);
    public static readonly PhoenixCommandId MoveSlitsPositionIndex = new(0x01, 0x0C);

    // Mainboard Scan (0x02)
    public static readonly PhoenixCommandId ScanActive = new(0x02, 0x01);
    public static readonly PhoenixCommandId TimeScanActive = new(0x02, 0x02);
    public static readonly PhoenixCommandId ReadPoint = new(0x02, 0x03);
    public static readonly PhoenixCommandId SetScanSpeed = new(0x02, 0x06);
    public static readonly PhoenixCommandId GetScanSpeed = new(0x02, 0x07);
    public static readonly PhoenixCommandId SetDarkSignal = new(0x02, 0x0A);
    public static readonly PhoenixCommandId GetDarkSignal = new(0x02, 0x0B);
    public static readonly PhoenixCommandId SetFilterResponseTime = new(0x02, 0x0C);
    public static readonly PhoenixCommandId GetFilterResponseTime = new(0x02, 0x0D);
    public static readonly PhoenixCommandId ReadPointGuest = new(0x02, 0x0E);
    public static readonly PhoenixCommandId SetFastDarkParam = new(0x02, 0x0F);
    public static readonly PhoenixCommandId GetFastDarkParam = new(0x02, 0x10);
    public static readonly PhoenixCommandId ScanPassive = new(0x02, 0x12);
    public static readonly PhoenixCommandId TimeScanPassive = new(0x02, 0x13);
    public static readonly PhoenixCommandId ScanPassiveRead = new(0x02, 0x14);
    public static readonly PhoenixCommandId TimeScanPassiveRead = new(0x02, 0x15);

    // Mainboard System (0x03)
    public static readonly PhoenixCommandId GetSysInfo = new(0x03, 0x01);
    public static readonly PhoenixCommandId GetSysState = new(0x03, 0x02);
    public static readonly PhoenixCommandId GetUserInfo = new(0x03, 0x03);
    public static readonly PhoenixCommandId UserLogin = new(0x03, 0x04);
    public static readonly PhoenixCommandId SetSysInfo = new(0x03, 0x05);
    public static readonly PhoenixCommandId SetFilterChangePoint = new(0x03, 0x06);
    public static readonly PhoenixCommandId GetFilterChangePoint = new(0x03, 0x07);
    public static readonly PhoenixCommandId SetLampChangePoint = new(0x03, 0x08);
    public static readonly PhoenixCommandId GetLampChangePoint = new(0x03, 0x09);
    public static readonly PhoenixCommandId SetPowerOnCalibrationState = new(0x03, 0x0A);
    public static readonly PhoenixCommandId GetPowerOnCalibrationState = new(0x03, 0x0B);
    public static readonly PhoenixCommandId WriteCalibrationParameters = new(0x03, 0x0C);
    public static readonly PhoenixCommandId ReadCalibrationParameters = new(0x03, 0x0D);

    // Mainboard Lamp (0x04)
    public static readonly PhoenixCommandId LampControl = new(0x04, 0x01);
    public static readonly PhoenixCommandId GetLampState = new(0x04, 0x02);

    // Mainboard Accessory control (0x05)
    public static readonly PhoenixCommandId GetAccessoryType = new(0x05, 0x01);
    public static readonly PhoenixCommandId ResetAccessory = new(0x05, 0x02);
    public static readonly PhoenixCommandId SetAccessoryForceForward = new(0x05, 0x03);
    public static readonly PhoenixCommandId GetAccessoryForceForward = new(0x05, 0x04);

    // Mainboard Reset (0x06)
    public static readonly PhoenixCommandId Reboot = new(0x06, 0x01);
    public static readonly PhoenixCommandId CancelStop = new(0x06, 0x02);

    // Mainboard Diagnostic (0x07) - core position map used by initialization
    public static readonly PhoenixCommandId ReadPositionIndex = new(0x07, 0x02);

    // Other (0xF0)
    public static readonly PhoenixCommandId Ping = new(0xF0, 0xF0);

    // Linear Cell Changer Accessory (0x80..0x83)
    public static readonly PhoenixCommandId LinearAccessoryMotorReset = new(0x80, 0x01);
    public static readonly PhoenixCommandId LinearAccessoryMotorAbsMove = new(0x80, 0x02);
    public static readonly PhoenixCommandId LinearAccessoryMotorRelMove = new(0x80, 0x03);
    public static readonly PhoenixCommandId LinearAccessoryMotorSetParam = new(0x80, 0x05);
    public static readonly PhoenixCommandId LinearAccessoryMotorGetParam = new(0x80, 0x06);
    public static readonly PhoenixCommandId LinearAccessoryPositionMove = new(0x80, 0x07);
    public static readonly PhoenixCommandId LinearAccessoryGetCurrentStep = new(0x80, 0x08);
    public static readonly PhoenixCommandId LinearAccessoryGetSysInfo = new(0x81, 0x01);
    public static readonly PhoenixCommandId LinearAccessoryGetState = new(0x81, 0x02);
    public static readonly PhoenixCommandId LinearAccessorySetPositions = new(0x83, 0x01);
    public static readonly PhoenixCommandId LinearAccessoryGetPositions = new(0x83, 0x02);

    // Extended Simulator / Accessory Commands (0xFF)
    public static readonly PhoenixCommandId InitSample = new(0xFF, 0x01);
    public static readonly PhoenixCommandId SetAutoZeroMode = new(0xFF, 0x02);
}
