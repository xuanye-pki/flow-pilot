namespace FlowPilot.Modules.Instruments.Contracts;

public sealed record InstrumentProduct(string Model, string Tier);

public static class InstrumentModelCatalog
{
    public static IReadOnlyList<InstrumentProduct> Products { get; } = Array.AsReadOnly<InstrumentProduct>(
    [
        new("Lambda 35 Peak", "mid-range"),
        new("Lambda 365", "mid-range"),
        new("Lambda 365+", "mid-range"),
    ]);

    public static bool IsLambda35Compatible(
        RegisteredInstrument registered,
        DeviceHostSessionSnapshot? hostSession,
        string targetInstrumentId,
        string targetModel,
        out string incompatibleModel)
    {
        ArgumentNullException.ThrowIfNull(registered);

        var modelOk = registered.Model is null ||
            string.Equals(registered.Model, targetModel, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(registered.Model, "Phoenix", StringComparison.OrdinalIgnoreCase);
        var protocolOk = registered.ProtocolModel is null ||
            string.Equals(registered.ProtocolModel, "GA", StringComparison.OrdinalIgnoreCase);

        if (!modelOk || !protocolOk)
        {
            incompatibleModel = registered.Model ?? registered.ProtocolModel ?? "未知型号";
            return false;
        }

        if (hostSession is not null &&
            hostSession.SelectedInstrumentId == targetInstrumentId &&
            hostSession.HardwareIdentity is { } hw &&
            !string.Equals(hw.Model, "GA", StringComparison.OrdinalIgnoreCase))
        {
            incompatibleModel = hw.Model;
            return false;
        }

        incompatibleModel = string.Empty;
        return true;
    }
}
