using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Server.DeviceHostAdapter;

/// <summary>
/// Holds the single administrator pre-registered DeviceHost identity allowed in S1 (ADR-0002).
/// </summary>
public sealed class SingleRegisteredDeviceHostRegistry : IDeviceHostRegistry
{
    private readonly DeviceHostRegistration? _registration;

    public SingleRegisteredDeviceHostRegistry(DeviceHostRegistration? registration)
    {
        _registration = registration;
    }

    public DeviceHostRegistration? GetAuthorizedHost() => _registration;
}
