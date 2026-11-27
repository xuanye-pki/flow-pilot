using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using FlowPilot.DeviceHost.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace FlowPilot.Server.DeviceHostAdapter;

/// <summary>
/// Configures Kestrel HTTP/2 listener for Server–DeviceHost gRPC dual streams,
/// supporting config-driven UDS (default) and TCP with mandatory mTLS (ADR-0002).
/// Invalid configuration refuses startup; never silently downgrades.
/// </summary>
public static class DeviceHostServerTransportConfigurator
{
    public static DeviceHostTransportMode ConfigureKestrelListener(
        KestrelServerOptions kestrel,
        DeviceHostServerTransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(kestrel);
        ArgumentNullException.ThrowIfNull(options);

        var mode = options.ValidateOrThrow();
        kestrel.Limits.MaxRequestBodySize = DeviceHostProtocolLimits.MaxMessageBytes;

        if (mode == DeviceHostTransportMode.Uds)
        {
            var fullPath = Path.GetFullPath(options.UdsSocketPath!);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            kestrel.ListenUnixSocket(fullPath, listenOptions =>
            {
                listenOptions.Protocols = HttpProtocols.Http2;
            });

            return mode;
        }

        // TCP mode: mandatory mTLS with explicit custom CA validation.
        if (!File.Exists(options.ServerCertificatePath))
        {
            throw new DeviceHostConfigurationException(
                $"Server certificate file not found: '{options.ServerCertificatePath}'.");
        }

        if (!File.Exists(options.ClientCaCertificatePath))
        {
            throw new DeviceHostConfigurationException(
                $"Client CA certificate file not found: '{options.ClientCaCertificatePath}'.");
        }

        var serverCert = DeviceHostTlsCertificateHelper.LoadCertificateWithKey(
            options.ServerCertificatePath!,
            options.ResolveServerCertificatePassword());
        var clientCaCert = X509CertificateLoader.LoadCertificateFromFile(options.ClientCaCertificatePath!);

        var ip = string.Equals(options.TcpHost, "localhost", StringComparison.OrdinalIgnoreCase)
            ? IPAddress.Loopback
            : IPAddress.Parse(options.TcpHost);

        kestrel.Listen(ip, options.TcpPort, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http2;
            listenOptions.UseHttps(httpsOptions =>
            {
                httpsOptions.ServerCertificate = serverCert;
                httpsOptions.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
                httpsOptions.ClientCertificateValidation = (cert, chain, sslPolicyErrors) =>
                    DeviceHostTlsCertificateHelper.ValidateCertificateAgainstCa(cert, clientCaCert);
            });
        });

        return mode;
    }
}
