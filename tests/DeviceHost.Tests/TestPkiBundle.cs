using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FlowPilot.Tests.DeviceHost;

internal sealed class TestPkiBundle : IDisposable
{
    public string DirectoryPath { get; }
    public string CaCertPemPath { get; }
    public string ServerPfxPath { get; }
    public string AuthorizedClientPfxPath { get; }
    public string AuthorizedClientThumbprint { get; }
    public string MismatchedClientPfxPath { get; }
    public string UntrustedClientPfxPath { get; }
    public string Password { get; } = "test-pki-pw";

    private TestPkiBundle(
        string directoryPath,
        string caCertPemPath,
        string serverPfxPath,
        string authorizedClientPfxPath,
        string authorizedClientThumbprint,
        string mismatchedClientPfxPath,
        string untrustedClientPfxPath)
    {
        DirectoryPath = directoryPath;
        CaCertPemPath = caCertPemPath;
        ServerPfxPath = serverPfxPath;
        AuthorizedClientPfxPath = authorizedClientPfxPath;
        AuthorizedClientThumbprint = authorizedClientThumbprint;
        MismatchedClientPfxPath = mismatchedClientPfxPath;
        UntrustedClientPfxPath = untrustedClientPfxPath;
    }

    public static TestPkiBundle Create(string directoryPath)
    {
        Directory.CreateDirectory(directoryPath);
        const string password = "test-pki-pw";
        var now = DateTimeOffset.UtcNow;

        using var caKey = RSA.Create(2048);
        using var caCert = CreateCaCertificate("CN=FlowPilot-Test-CA", caKey, now);
        var caPemPath = Path.Combine(directoryPath, "ca.pem");
        File.WriteAllText(caPemPath, caCert.ExportCertificatePem());

        using var serverKey = RSA.Create(2048);
        using var serverCert = CreateSignedCert(
            "CN=127.0.0.1",
            serverKey,
            caCert,
            isServer: true,
            now);
        var serverPfxPath = Path.Combine(directoryPath, "server.pfx");
        File.WriteAllBytes(serverPfxPath, serverCert.Export(X509ContentType.Pfx, password));

        using var clientKey = RSA.Create(2048);
        using var clientCert = CreateSignedCert(
            "CN=host-authorized",
            clientKey,
            caCert,
            isServer: false,
            now);
        var clientPfxPath = Path.Combine(directoryPath, "client-authorized.pfx");
        File.WriteAllBytes(clientPfxPath, clientCert.Export(X509ContentType.Pfx, password));
        var authorizedThumbprint = clientCert.Thumbprint;

        using var mismatchKey = RSA.Create(2048);
        using var mismatchCert = CreateSignedCert(
            "CN=host-other",
            mismatchKey,
            caCert,
            isServer: false,
            now);
        var mismatchPfxPath = Path.Combine(directoryPath, "client-mismatch.pfx");
        File.WriteAllBytes(mismatchPfxPath, mismatchCert.Export(X509ContentType.Pfx, password));

        using var rogueCaKey = RSA.Create(2048);
        using var rogueCaCert = CreateCaCertificate("CN=FlowPilot-Rogue-CA", rogueCaKey, now);
        using var untrustedKey = RSA.Create(2048);
        using var untrustedCert = CreateSignedCert(
            "CN=host-authorized",
            untrustedKey,
            rogueCaCert,
            isServer: false,
            now);
        var untrustedPfxPath = Path.Combine(directoryPath, "client-untrusted.pfx");
        File.WriteAllBytes(untrustedPfxPath, untrustedCert.Export(X509ContentType.Pfx, password));

        return new TestPkiBundle(
            directoryPath,
            caPemPath,
            serverPfxPath,
            clientPfxPath,
            authorizedThumbprint,
            mismatchPfxPath,
            untrustedPfxPath);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(DirectoryPath))
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static X509Certificate2 CreateCaCertificate(string subject, RSA key, DateTimeOffset now)
    {
        var req = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        return req.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(2));
    }

    private static X509Certificate2 CreateSignedCert(
        string subject,
        RSA key,
        X509Certificate2 issuerCa,
        bool isServer,
        DateTimeOffset now)
    {
        var req = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection
            {
                new Oid(isServer ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2"),
            },
            false));

        if (isServer)
        {
            var san = new SubjectAlternativeNameBuilder();
            san.AddIpAddress(IPAddress.Loopback);
            san.AddDnsName("localhost");
            req.CertificateExtensions.Add(san.Build());
        }

        var serial = RandomNumberGenerator.GetBytes(16);
        using var certWithoutKey = req.Create(issuerCa, now.AddMinutes(-5), now.AddDays(1), serial);
        return certWithoutKey.CopyWithPrivateKey(key);
    }
}
