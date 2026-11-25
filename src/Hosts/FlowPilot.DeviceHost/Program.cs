using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
using var host = builder.Build();

host.Services.GetRequiredService<ILoggerFactory>()
    .CreateLogger("FlowPilot.DeviceHost")
    .LogInformation("DeviceHost scaffold started. No instrument adapter is configured.");

await host.RunAsync();
