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
}
