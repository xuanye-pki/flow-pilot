using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace FlowPilot.Tests.Host;

public sealed class ServerStartupTests
{
    [Fact]
    public async Task LivenessIsAvailableWithoutAnInstrumentOrDatabase()
    {
        using var factory = new UnconfiguredServerFactory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    private sealed class UnconfiguredServerFactory : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            [
                new("ConnectionStrings:FlowPilot", string.Empty),
                new("FlowPilot:DeviceHost:Enabled", "false"),
            ]));
            return base.CreateHost(builder);
        }
    }
}
