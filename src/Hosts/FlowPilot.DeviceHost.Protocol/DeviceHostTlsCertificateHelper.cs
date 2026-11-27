using System.Security.Cryptography.X509Certificates;

namespace FlowPilot.DeviceHost.Protocol;

/// <summary>
/// Shared TLS certificate loading and custom CA chain validation helper used by both
/// FlowPilot.Server.DeviceHostAdapter and FlowPilot.DeviceHost.
/// </summary>
public static class DeviceHostTlsCertificateHelper
{
    public static X509Certificate2 LoadCertificateWithKey(string certPath, string? password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(certPath);

        if (certPath.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase) ||
            certPath.EndsWith(".p12", StringComparison.OrdinalIgnoreCase))
        {
            return X509CertificateLoader.LoadPkcs12FromFile(certPath, password, X509KeyStorageFlags.Exportable);
        }

        return X509Certificate2.CreateFromPemFile(certPath);
    }

    public static bool ValidateCertificateAgainstCa(X509Certificate2? peerCert, X509Certificate2 caCert)
    {
        if (peerCert is null)
        {
            return false;
        }

        ArgumentNullException.ThrowIfNull(caCert);

        using var customChain = new X509Chain();
        customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        customChain.ChainPolicy.CustomTrustStore.Add(caCert);
        customChain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;

        return customChain.Build(peerCert);
    }
}
