namespace FlowPilot.Modules.Methods.Contracts;

public interface IMethodCapabilities
{
    Lambda35PeakCapabilities GetLambda35PeakCapabilities();
    ReferenceScanProfile? GetReferenceScanProfile(string instrumentModel);
    bool TryResolveSlitPositionIndex(double slitBandwidthNm, out int positionIndex);
}
