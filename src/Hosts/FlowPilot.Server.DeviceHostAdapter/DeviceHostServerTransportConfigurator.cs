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

        var serverCert = LoadCertificateWithKey(options.ServerCertificatePath!, options.ResolveServerCertificatePassword());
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
                    ValidateClientCertificateAgainstCa(cert, clientCaCert);
            });
        });

        return mode;
    }

    public static X509Certificate2 LoadCertificateWithKey(string certPath, string? password)
    {
        if (certPath.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase) ||
            certPath.EndsWith(".p12", StringComparison.OrdinalIgnoreCase))
        {
            return X509CertificateLoader.LoadPkcs12FromFile(certPath, password, X509KeyStorageFlags.Exportable);
        }

        return X509Certificate2.CreateFromPemFile(certPath);
    }

    public static bool ValidateClientCertificateAgainstCa(X509Certificate2? clientCert, X509Certificate2 caCert)
    {
        if (clientCert is null)
        {
            return false;
        }

        using var customChain = new X509Chain();
        customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        customChain.ChainPolicy.CustomTrustStore.Add(caCert);
        customChain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;

        return customChain.Build(clientCert);
    }
}
