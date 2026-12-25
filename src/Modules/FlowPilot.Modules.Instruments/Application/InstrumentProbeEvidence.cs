using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Modules.Instruments.Application;

internal sealed record InstrumentProbeEvidence(
    InstrumentConnectionTest Target,
    DeviceHardwareIdentity Identity,
    DateTime VerifiedAtUtc);
