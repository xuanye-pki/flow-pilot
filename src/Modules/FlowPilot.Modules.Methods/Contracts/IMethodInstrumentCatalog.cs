namespace FlowPilot.Modules.Methods.Contracts;

public sealed record MethodInstrumentProduct(string Model, string Tier);

public interface IMethodInstrumentCatalog
{
    IReadOnlyList<MethodInstrumentProduct> GetProducts();
}
