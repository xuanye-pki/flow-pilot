using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace FlowPilot.Tests.Host;

// Serialized with the other Program tests because Windows uses a machine-wide Server mutex.
[Collection("Postgres")]
[Trait("PostgresIsolation", "Exclusive")]
public sealed class ServerStartupTests
{
    [Fact]
    public async Task LivenessIsAvailableWithoutAnInstrumentOrDatabase()
    {
        var directory = Directory.CreateTempSubdirectory("fp-startup-");
        try
        {
            using var factory = new UnconfiguredServerFactory(directory.FullName);
            using var client = factory.CreateClient();
            using var response = await client.GetAsync("/health/live");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class UnconfiguredServerFactory(string lockDirectory) : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            [
                new("ConnectionStrings:FlowPilot", string.Empty),
                new("FlowPilot:Runtime:LockDirectory", lockDirectory),
                new("FlowPilot:DeviceHost:Enabled", "false"),
                new("FlowPilot:DeviceHost:Transport", "uds"),
                new("FlowPilot:DeviceHost:UdsSocketPath", string.Empty),
                new("FlowPilot:DeviceHost:TcpPort", "0"),
            ]));
            return base.CreateHost(builder);
        }
    }
}
