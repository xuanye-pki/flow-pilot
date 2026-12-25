using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace Methods.Tests;

public sealed class MethodCapabilityCatalogTests
{
    [Fact]
    public void Capabilities_UsesInstrumentCatalogForModelAndTierEligibility()
    {
        var catalog = new FakeCatalog(
        [
            new("Lambda 365", "mid-range"),
            new("Custom UV", "research"),
        ]);

        var known = MethodProcessingRules.Capabilities("Lambda 365", "mid-range", catalog).ToArray();
        Assert.Contains(known, c => c.InstrumentModel == "Lambda 365" && c.InstrumentTier == "mid-range" && c.MethodType == "ThermalDenaturation");

        var custom = MethodProcessingRules.Capabilities("Custom UV", "research", catalog).ToArray();
        Assert.NotEmpty(custom);
        Assert.All(custom, c =>
        {
            Assert.Equal("Custom UV", c.InstrumentModel);
            Assert.Equal("research", c.InstrumentTier);
        });
        Assert.DoesNotContain(custom, c => c.MethodType == "ThermalDenaturation");

        Assert.Empty(MethodProcessingRules.Capabilities("Lambda 365", "research", catalog));
        Assert.Empty(MethodProcessingRules.Capabilities("Lambda 35 Peak", "mid-range", catalog));
    }

    [Fact]
    public void Capabilities_FromCatalog_ReturnsAllCatalogProductsAndRejectsNullCatalog()
    {
        var catalog = new FakeCatalog(
        [
            new("Lambda 35 Peak", "mid-range"),
            new("Lambda 365+", "mid-range"),
        ]);

        var all = MethodProcessingRules.Capabilities(catalog).ToArray();
        Assert.Contains(all, c => c.InstrumentModel == "Lambda 35 Peak" && c.MethodType == "Scan");
        Assert.DoesNotContain(all, c => c.InstrumentModel == "Lambda 35 Peak" && c.MethodType == "ThermalDenaturation");
        Assert.Contains(all, c => c.InstrumentModel == "Lambda 365+" && c.MethodType == "ThermalDenaturation");
        Assert.DoesNotContain(all, c => c.InstrumentModel == "Lambda 365");

        Assert.Throws<ArgumentNullException>(() => MethodProcessingRules.Capabilities(null!));
        Assert.Throws<ArgumentNullException>(() => MethodProcessingRules.Capabilities("Lambda 365", "mid-range", null!));
    }

    private sealed class FakeCatalog(IReadOnlyList<MethodInstrumentProduct> products) : IMethodInstrumentCatalog
    {
        public IReadOnlyList<MethodInstrumentProduct> GetProducts() => products;
    }
}
