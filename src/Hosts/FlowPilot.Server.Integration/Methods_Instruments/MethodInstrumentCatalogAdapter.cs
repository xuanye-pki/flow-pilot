using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Server.Integration;

internal sealed class MethodInstrumentCatalogAdapter : IMethodInstrumentCatalog
{
    private static readonly IReadOnlyList<MethodInstrumentProduct> CachedProducts = Array.AsReadOnly(
        InstrumentModelCatalog.Products
            .Select(product => new MethodInstrumentProduct(product.Model, product.Tier))
            .ToArray());

    public IReadOnlyList<MethodInstrumentProduct> GetProducts() => CachedProducts;
}
