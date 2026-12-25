using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application;

internal sealed class MethodCapabilitiesService : IMethodCapabilities
{
    public Lambda35PeakCapabilities GetLambda35PeakCapabilities() =>
        MethodWireAndValidationRules.GetLambda35PeakCapabilities();

    public ReferenceScanProfile? GetReferenceScanProfile(string instrumentModel) =>
        MethodWireAndValidationRules.GetReferenceScanProfile(instrumentModel);

    public bool TryResolveSlitPositionIndex(double slitBandwidthNm, out int positionIndex) =>
        MpWavelengthScanMethodRules.TryResolveSlitPositionIndex(slitBandwidthNm, out positionIndex);
}
