using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.S0Probe.Safety;

public sealed class UnsafeCommandBlockedException : InvalidOperationException
{
    public PhoenixCommandId CommandId { get; }

    public UnsafeCommandBlockedException(PhoenixCommandId commandId, string? detail = null)
        : base(detail ?? $"Command {S0CommandWhitelist.GetCommandName(commandId)} {commandId} is not in the S0 safety whitelist and was blocked before transmission.")
    {
        CommandId = commandId;
    }
}

public static class S0CommandWhitelist
{
    private static readonly HashSet<PhoenixCommandId> AllowedSet =
    [
        // Read-only S0 queries
        PhoenixCommandIds.Ping,
        PhoenixCommandIds.GetSysInfo,
        PhoenixCommandIds.GetSysState,
        PhoenixCommandIds.GetUserInfo,
        PhoenixCommandIds.GetPowerOnCalibrationState,
        PhoenixCommandIds.GetScanSpeed,

        // Controlled S0 session & passive scan commands
        PhoenixCommandIds.UserLogin,
        PhoenixCommandIds.SetScanSpeed,
        PhoenixCommandIds.ScanPassive,
        PhoenixCommandIds.ScanPassiveRead,
        PhoenixCommandIds.CancelStop,
    ];

    private static readonly Dictionary<PhoenixCommandId, string> CommandNames = new()
    {
        [PhoenixCommandIds.Ping] = nameof(PhoenixCommandIds.Ping),
        [PhoenixCommandIds.GetSysInfo] = nameof(PhoenixCommandIds.GetSysInfo),
        [PhoenixCommandIds.GetSysState] = nameof(PhoenixCommandIds.GetSysState),
        [PhoenixCommandIds.GetUserInfo] = nameof(PhoenixCommandIds.GetUserInfo),
        [PhoenixCommandIds.UserLogin] = nameof(PhoenixCommandIds.UserLogin),
        [PhoenixCommandIds.SetSysInfo] = nameof(PhoenixCommandIds.SetSysInfo),
        [PhoenixCommandIds.GetPowerOnCalibrationState] = nameof(PhoenixCommandIds.GetPowerOnCalibrationState),
        [PhoenixCommandIds.SetPowerOnCalibrationState] = nameof(PhoenixCommandIds.SetPowerOnCalibrationState),
        [PhoenixCommandIds.WriteCalibrationParameters] = nameof(PhoenixCommandIds.WriteCalibrationParameters),
        [PhoenixCommandIds.ReadCalibrationParameters] = nameof(PhoenixCommandIds.ReadCalibrationParameters),
        [PhoenixCommandIds.GetScanSpeed] = nameof(PhoenixCommandIds.GetScanSpeed),
        [PhoenixCommandIds.SetScanSpeed] = nameof(PhoenixCommandIds.SetScanSpeed),
        [PhoenixCommandIds.ScanActive] = nameof(PhoenixCommandIds.ScanActive),
        [PhoenixCommandIds.TimeScanActive] = nameof(PhoenixCommandIds.TimeScanActive),
        [PhoenixCommandIds.ScanPassive] = nameof(PhoenixCommandIds.ScanPassive),
        [PhoenixCommandIds.TimeScanPassive] = nameof(PhoenixCommandIds.TimeScanPassive),
        [PhoenixCommandIds.ScanPassiveRead] = nameof(PhoenixCommandIds.ScanPassiveRead),
        [PhoenixCommandIds.TimeScanPassiveRead] = nameof(PhoenixCommandIds.TimeScanPassiveRead),
        [PhoenixCommandIds.Reboot] = nameof(PhoenixCommandIds.Reboot),
        [PhoenixCommandIds.CancelStop] = nameof(PhoenixCommandIds.CancelStop),
        [PhoenixCommandIds.LampControl] = nameof(PhoenixCommandIds.LampControl),
        [PhoenixCommandIds.ResetAccessory] = nameof(PhoenixCommandIds.ResetAccessory),
        [PhoenixCommandIds.LinearAccessoryMotorReset] = nameof(PhoenixCommandIds.LinearAccessoryMotorReset),
        [PhoenixCommandIds.LinearAccessoryPositionMove] = nameof(PhoenixCommandIds.LinearAccessoryPositionMove),
    };

    public static IReadOnlySet<PhoenixCommandId> AllowedCommands => AllowedSet;

    public static bool IsAllowed(PhoenixCommandId commandId) => AllowedSet.Contains(commandId);

    public static void EnsureAllowed(PhoenixCommandId commandId, PhoenixDeviceType destination = PhoenixDeviceType.Mainboard)
    {
        if (destination != PhoenixDeviceType.Mainboard)
        {
            throw new UnsafeCommandBlockedException(
                commandId,
                $"Command {GetCommandName(commandId)} {commandId} targeting destination {destination} is blocked by the S0 safety whitelist (only Mainboard is permitted).");
        }

        if (!AllowedSet.Contains(commandId))
        {
            throw new UnsafeCommandBlockedException(commandId);
        }
    }

    public static string GetCommandName(PhoenixCommandId commandId)
        => CommandNames.TryGetValue(commandId, out var name)
            ? name
            : $"0x{commandId.Command:X2}/0x{commandId.SubCommand:X2}";
}
