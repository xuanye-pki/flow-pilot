using FlowPilot.DeviceHost.Protocol;

namespace FlowPilot.Tests.DeviceHost;

public sealed class TransportConfigAndProtocolTests
{
    [Fact]
    public void UdsTransportConfigRequiresSocketPathAndRejectsEmpty()
    {
        var validClient = new DeviceHostClientTransportOptions
        {
            Transport = "uds",
            UdsSocketPath = "/tmp/flowpilot-test.sock",
            DeviceHostId = "host-1",
        };
        validClient.ValidateOrThrow();

        var missingPathClient = new DeviceHostClientTransportOptions
        {
            Transport = "uds",
            UdsSocketPath = "",
            DeviceHostId = "host-1",
        };
        Assert.Throws<DeviceHostConfigurationException>(() => missingPathClient.ValidateOrThrow());

        var validServer = new DeviceHostServerTransportOptions
        {
            Transport = "uds",
            UdsSocketPath = "/tmp/flowpilot-test.sock",
        };
        validServer.ValidateOrThrow();

        var missingPathServer = new DeviceHostServerTransportOptions
        {
            Transport = "uds",
            UdsSocketPath = "   ",
        };
        Assert.Throws<DeviceHostConfigurationException>(() => missingPathServer.ValidateOrThrow());
    }

    [Fact]
    public void UnknownTransportRefusesStartupWithoutSilentDowngrade()
    {
        var badClient = new DeviceHostClientTransportOptions
        {
            Transport = "http",
            UdsSocketPath = "/tmp/flowpilot-test.sock",
            DeviceHostId = "host-1",
        };
        Assert.Throws<DeviceHostConfigurationException>(() => badClient.ValidateOrThrow());

        var badServer = new DeviceHostServerTransportOptions
        {
            Transport = "plaintext-tcp",
            UdsSocketPath = "/tmp/flowpilot-test.sock",
        };
        Assert.Throws<DeviceHostConfigurationException>(() => badServer.ValidateOrThrow());
    }

    [Fact]
    public void TcpTransportRequiresMandatoryMtlsCertificatesAndValidPort()
    {
        var serverMissingCerts = new DeviceHostServerTransportOptions
        {
            Transport = "tcp",
            TcpHost = "127.0.0.1",
            TcpPort = 5151,
            ServerCertificatePath = null,
            ClientCaCertificatePath = null,
        };
        Assert.Throws<DeviceHostConfigurationException>(() => serverMissingCerts.ValidateOrThrow());

        var serverMissingClientCa = new DeviceHostServerTransportOptions
        {
            Transport = "tcp",
            TcpHost = "127.0.0.1",
            TcpPort = 5151,
            ServerCertificatePath = "/tmp/server.pfx",
            ClientCaCertificatePath = "",
        };
        Assert.Throws<DeviceHostConfigurationException>(() => serverMissingClientCa.ValidateOrThrow());

        var clientMissingCert = new DeviceHostClientTransportOptions
        {
            Transport = "tcp",
            TcpHost = "127.0.0.1",
            TcpPort = 5151,
            DeviceHostId = "host-1",
            ClientCertificatePath = "",
            ServerCaCertificatePath = "/tmp/ca.pem",
        };
        Assert.Throws<DeviceHostConfigurationException>(() => clientMissingCert.ValidateOrThrow());

        var clientInvalidPort = new DeviceHostClientTransportOptions
        {
            Transport = "tcp",
            TcpHost = "127.0.0.1",
            TcpPort = 0,
            DeviceHostId = "host-1",
            ClientCertificatePath = "/tmp/client.pfx",
            ServerCaCertificatePath = "/tmp/ca.pem",
        };
        Assert.Throws<DeviceHostConfigurationException>(() => clientInvalidPort.ValidateOrThrow());
    }

    [Fact]
    public void ProtocolLimitsMatchAdr0005Bounds()
    {
        Assert.Equal(64, DeviceHostProtocolLimits.MaxBatchChunks);
        Assert.Equal(1024 * 1024, DeviceHostProtocolLimits.MaxBatchBytes);
        Assert.Equal(256, DeviceHostProtocolLimits.PerStreamQueueCapacity);
        Assert.True(DeviceHostProtocolLimits.MaxMessageBytes >= DeviceHostProtocolLimits.MaxBatchBytes);
        Assert.True(DeviceHostProtocolLimits.MaxChunkBytes <= DeviceHostProtocolLimits.MaxBatchBytes);
        Assert.True(DeviceHostProtocolLimits.MaxInFlightRequests > 0);
    }

    [Fact]
    public void SemanticDigestIsCanonicalAndDetectsParameterDifferences()
    {
        var d1 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200.0, 400.0, 1.0, 7);
        var d2 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200.0000, 400.0000, 1.0000, 7);
        var d3 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200.0, 400.0, 0.5, 7);
        var d4 = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200.0, 400.0, 1.0, 8);
        var fineA = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 190.0, 1100.0, 0.01001, 7);
        var fineB = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 190.0, 1100.0, 0.01004, 7);
        var edgeA = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 500.00001, 600.0, 1.0, 7);
        var edgeB = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 500.00004, 600.0, 1.0, 7);

        Assert.Equal(d1, d2);
        Assert.NotEqual(d1, d3);
        Assert.NotEqual(d1, d4);
        Assert.NotEqual(fineA, fineB);
        Assert.NotEqual(edgeA, edgeB);
        Assert.Equal(64, d1.Length);
    }

    [Fact]
    public void ChunkDigestComputesSha256OverRawPayload()
    {
        byte[] data = [1, 2, 3, 4, 5, 6];
        var digest1 = ChunkDigestCalculator.ComputeSha256Hex(data);
        var digest2 = ChunkDigestCalculator.ComputeSha256Hex(data);
        byte[] modified = [1, 2, 3, 4, 5, 7];
        var digest3 = ChunkDigestCalculator.ComputeSha256Hex(modified);

        Assert.Equal(digest1, digest2);
        Assert.NotEqual(digest1, digest3);
        Assert.Equal(64, digest1.Length);
    }
}
