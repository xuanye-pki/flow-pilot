using System.Net;

namespace FlowPilot.DeviceHost.Protocol;

public enum DeviceHostTransportMode
{
    Uds = 0,
    TcpMtls = 1,
}

public sealed class DeviceHostConfigurationException(string message) : InvalidOperationException(message);

/// <summary>
/// Server-side transport configuration for listening to DeviceHost connections.
/// Supports UDS (default) and local/remote TCP with mandatory mTLS. Never silently downgrades.
/// </summary>
public sealed class DeviceHostServerTransportOptions
{
    public string Transport { get; set; } = "uds";
    public string? UdsSocketPath { get; set; }
    public string TcpHost { get; set; } = "127.0.0.1";
    public int TcpPort { get; set; }
    public string? ServerCertificatePath { get; set; }
    public string? ServerCertificatePasswordEnvVar { get; set; }
    public string? ServerCertificatePassword { get; set; }
    public string? ClientCaCertificatePath { get; set; }

    public DeviceHostTransportMode ValidateOrThrow()
    {
        if (string.Equals(Transport, "uds", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(UdsSocketPath))
            {
                throw new DeviceHostConfigurationException(
                    "DeviceHost Server UDS transport requires a non-empty UdsSocketPath.");
            }

            return DeviceHostTransportMode.Uds;
        }

        if (string.Equals(Transport, "tcp", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(TcpHost))
            {
                throw new DeviceHostConfigurationException(
                    "DeviceHost Server TCP transport requires a non-empty TcpHost.");
            }

            if (!IPAddress.TryParse(TcpHost, out _) &&
                !string.Equals(TcpHost, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                throw new DeviceHostConfigurationException(
                    $"DeviceHost Server TCP transport TcpHost '{TcpHost}' must be an IP address or 'localhost'.");
            }

            if (TcpPort is <= 0 or > 65535)
            {
                throw new DeviceHostConfigurationException(
                    $"DeviceHost Server TCP transport requires TcpPort in 1..65535 (got {TcpPort}).");
            }

            if (string.IsNullOrWhiteSpace(ServerCertificatePath))
            {
                throw new DeviceHostConfigurationException(
                    "DeviceHost Server TCP transport requires ServerCertificatePath for mandatory mTLS.");
            }

            if (string.IsNullOrWhiteSpace(ClientCaCertificatePath))
            {
                throw new DeviceHostConfigurationException(
                    "DeviceHost Server TCP transport requires ClientCaCertificatePath for mandatory mTLS.");
            }

            return DeviceHostTransportMode.TcpMtls;
        }

        throw new DeviceHostConfigurationException(
            $"Unsupported DeviceHost Server transport '{Transport}'. Expected 'uds' or 'tcp' (no silent downgrade allowed).");
    }

    public string? ResolveServerCertificatePassword()
    {
        if (!string.IsNullOrWhiteSpace(ServerCertificatePasswordEnvVar))
        {
            return Environment.GetEnvironmentVariable(ServerCertificatePasswordEnvVar);
        }

        return ServerCertificatePassword;
    }
}

/// <summary>
/// DeviceHost-side transport configuration for dialing FlowPilot.Server.
/// Supports UDS (default) and TCP with mandatory mTLS. Never silently downgrades.
/// </summary>
public sealed class DeviceHostClientTransportOptions
{
    public string DeviceHostId { get; set; } = string.Empty;
    public string Transport { get; set; } = "uds";
    public string? UdsSocketPath { get; set; }
    public string TcpHost { get; set; } = "127.0.0.1";
    public int TcpPort { get; set; }
    public string? ClientCertificatePath { get; set; }
    public string? ClientCertificatePasswordEnvVar { get; set; }
    public string? ClientCertificatePassword { get; set; }
    public string? ServerCaCertificatePath { get; set; }
    public string? ExpectedServerTargetHost { get; set; }

    public DeviceHostTransportMode ValidateOrThrow()
    {
        if (string.IsNullOrWhiteSpace(DeviceHostId))
        {
            throw new DeviceHostConfigurationException(
                "DeviceHost client configuration requires a non-empty pre-registered DeviceHostId.");
        }

        if (string.Equals(Transport, "uds", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(UdsSocketPath))
            {
                throw new DeviceHostConfigurationException(
                    "DeviceHost UDS transport requires a non-empty UdsSocketPath.");
            }

            return DeviceHostTransportMode.Uds;
        }

        if (string.Equals(Transport, "tcp", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(TcpHost))
            {
                throw new DeviceHostConfigurationException(
                    "DeviceHost TCP transport requires a non-empty TcpHost.");
            }

            if (TcpPort is <= 0 or > 65535)
            {
                throw new DeviceHostConfigurationException(
                    $"DeviceHost TCP transport requires TcpPort in 1..65535 (got {TcpPort}).");
            }

            if (string.IsNullOrWhiteSpace(ClientCertificatePath))
            {
                throw new DeviceHostConfigurationException(
                    "DeviceHost TCP transport requires ClientCertificatePath for mandatory mTLS.");
            }

            if (string.IsNullOrWhiteSpace(ServerCaCertificatePath))
            {
                throw new DeviceHostConfigurationException(
                    "DeviceHost TCP transport requires ServerCaCertificatePath for mandatory mTLS.");
            }

            return DeviceHostTransportMode.TcpMtls;
        }

        throw new DeviceHostConfigurationException(
            $"Unsupported DeviceHost client transport '{Transport}'. Expected 'uds' or 'tcp' (no silent downgrade allowed).");
    }

    public string? ResolveClientCertificatePassword()
    {
        if (!string.IsNullOrWhiteSpace(ClientCertificatePasswordEnvVar))
        {
            return Environment.GetEnvironmentVariable(ClientCertificatePasswordEnvVar);
        }

        return ClientCertificatePassword;
    }
}
