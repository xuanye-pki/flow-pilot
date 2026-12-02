using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.Server.DeviceHostAdapter;

namespace FlowPilot.Server;

internal static class DeviceHostStartup
{
    internal static bool TryConfigureListener(
        WebApplicationBuilder builder,
        IConfigurationSection deviceHostSection,
        string? rawTransport,
        ISingleInstanceLock singleInstanceLock)
    {
        if (!string.IsNullOrWhiteSpace(rawTransport) &&
            !string.Equals(rawTransport, "uds", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(rawTransport, "tcp", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"[FlowPilot.Server] Fatal: unsupported DeviceHost transport '{rawTransport}'. Expected 'uds' or 'tcp'.");
            return false;
        }

        var deviceHostEnabled = deviceHostSection.GetValue<bool?>("Enabled") == true;
        var hasUdsEndpoint = !string.IsNullOrWhiteSpace(deviceHostSection["UdsSocketPath"]) &&
            !string.Equals(rawTransport, "tcp", StringComparison.OrdinalIgnoreCase);
        var hasTcpEndpoint = deviceHostSection.GetValue<int?>("TcpPort") is > 0;
        if (!deviceHostEnabled && !hasUdsEndpoint && !hasTcpEndpoint)
        {
            return true;
        }

        var serverTransportOptions = new DeviceHostServerTransportOptions();
        deviceHostSection.Bind(serverTransportOptions);

        DeviceHostTransportMode mode;
        try
        {
            mode = serverTransportOptions.ValidateOrThrow();
        }
        catch (DeviceHostConfigurationException ex)
        {
            Console.Error.WriteLine($"[FlowPilot.Server] Fatal: invalid DeviceHost transport configuration: {ex.Message}");
            return false;
        }

        if (mode == DeviceHostTransportMode.Uds)
        {
            var fullUdsPath = Path.GetFullPath(serverTransportOptions.UdsSocketPath!);
            var udsDir = Path.GetDirectoryName(fullUdsPath);
            if (!string.IsNullOrWhiteSpace(udsDir))
            {
                Directory.CreateDirectory(udsDir);
            }

            // ADR-0003: Safe stale UDS cleanup requires the Server lock and a socket file.
            UdsSocketCleaner.CleanupStaleSocket(singleInstanceLock, fullUdsPath);
        }

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            DeviceHostServerTransportConfigurator.ConfigureKestrelListener(kestrel, serverTransportOptions);

            var configuredUrls = builder.Configuration["urls"]
                ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
            if (!string.IsNullOrWhiteSpace(configuredUrls))
            {
                foreach (var rawUrl in configuredUrls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri))
                    {
                        continue;
                    }

                    if (System.Net.IPAddress.TryParse(uri.Host, out var ip))
                    {
                        kestrel.Listen(ip, uri.Port);
                    }
                    else if (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
                    {
                        kestrel.ListenLocalhost(uri.Port);
                    }
                }
            }
        });

        return true;
    }
}
