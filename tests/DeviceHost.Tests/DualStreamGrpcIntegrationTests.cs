using System.Data.Common;
using System.Net;
using System.Net.Sockets;
using FlowPilot.DeviceHost.Grpc;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Protocol.V1;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using FlowPilot.InstrumentSimulator.Spectra;
using Contracts = FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Server.DeviceHostAdapter;
using FlowPilot.Tests.Support;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FlowPilot.Tests.DeviceHost;

public sealed class DualStreamGrpcIntegrationTests : IAsyncDisposable
{
    private readonly string _tempDir;
    private readonly List<IAsyncDisposable> _asyncDisposables = [];
    private readonly List<IDisposable> _disposables = [];

    public DualStreamGrpcIntegrationTests()
    {
        _tempDir = ShortTempDirectory.Create("fp-g");
    }

    public async ValueTask DisposeAsync()
    {
        for (var i = _asyncDisposables.Count - 1; i >= 0; i--)
        {
            try
            {
                await _asyncDisposables[i].DisposeAsync();
            }
            catch
            {
                // Ignore cleanup errors.
            }
        }

        for (var i = _disposables.Count - 1; i >= 0; i--)
        {
            try
            {
                _disposables[i].Dispose();
            }
            catch
            {
                // Ignore cleanup errors.
            }
        }

        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    private PhoenixVirtualInstrument StartSimulator(out SimulatorFaultController faults, Action<PhoenixInstrumentOptions>? configure = null)
    {
        var opts = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "SIM-L35-GRPC",
            Model = "GA",
        };
        opts.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        configure?.Invoke(opts);
        faults = new SimulatorFaultController();
        var sim = new PhoenixVirtualInstrument(opts, faults: faults);
        sim.Start();
        _asyncDisposables.Add(sim);
        return sim;
    }

    private static async Task VerifyCleanSessionAsync(DeviceHostBridgeCoordinator coordinator)
    {
        var live = await coordinator.QueryHostSessionStateAsync();
        Assert.True(live.Reachable);
        var snapshot = coordinator.GetSessionSnapshot();
        coordinator.SynchronizeRecoveryAcceptance(snapshot, snapshot.AuthorityEpoch, confirmation: null);
        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().CanExecuteNewScan);
        snapshot = coordinator.GetSessionSnapshot();
        Assert.True(coordinator.TryReopenAcceptanceAfterReconciliation(snapshot, snapshot.AuthorityEpoch));
    }

    private async Task<PhoenixResidentSession> StartPhoenixSessionAsync(
        int simPort, string dbName, bool sendSimulatorScanSampleName = false)
    {
        var dbPath = Path.Combine(_tempDir, dbName);
        var heldLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(dbPath),
            LockDirectory = Path.Combine(_tempDir, "locks"),
        });
        _disposables.Add(heldLock);

        var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = simPort,
                CommandTimeout = TimeSpan.FromSeconds(5),
                StopTimeout = TimeSpan.FromSeconds(3),
                SendSimulatorScanSampleName = sendSimulatorScanSampleName,
            });
        _asyncDisposables.Add(session);
        return session;
    }

    private async Task<(WebApplication App, DeviceHostBridgeCoordinator Coordinator)> StartGrpcServerAsync(
        DeviceHostServerTransportOptions serverOptions,
        DeviceHostRegistration preRegisteredHost,
        Contracts.IDeviceHostGateObserver? gateObserver = null,
        Contracts.IInstrumentRuntimeService? runtimeService = null,
        InstrumentsPersistenceOptions? persistenceOptions = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            DeviceHostServerTransportConfigurator.ConfigureKestrelListener(kestrel, serverOptions);
        });
        if (gateObserver is not null)
        {
            builder.Services.AddSingleton(gateObserver);
        }

        if (runtimeService is not null)
        {
            builder.Services.AddSingleton(runtimeService);
        }
        if (persistenceOptions is not null)
        {
            builder.Services.AddSingleton(persistenceOptions);
        }
        builder.Services.AddServerDeviceHostAdapter(preRegisteredHost);

        var app = builder.Build();
        app.MapDeviceHostGrpcBridge();
        await app.StartAsync();
        _asyncDisposables.Add(app);

        var coordinator = app.Services.GetRequiredService<DeviceHostBridgeCoordinator>();
        return (app, coordinator);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Fact]
    public async Task ServerShutdownClosesBothStreamsWithoutWaitingForDeviceHostToDisconnect()
    {
        var simulator = StartSimulator(out _);
        var session = await StartPhoenixSessionAsync(simulator.Port, "shutdown.db");
        var socketPath = Path.Combine(_tempDir, "shutdown.sock");
        var (app, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = socketPath },
            new DeviceHostRegistration("host-1"));
        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "uds",
                UdsSocketPath = socketPath,
            },
            session);
        _asyncDisposables.Add(client);

        var connection = await client.ConnectAsync();
        Assert.True(connection.ControlAccepted);
        Assert.True(connection.SpectrumAccepted);

        var shutdown = app.StopAsync();
        try
        {
            await shutdown.WaitAsync(TimeSpan.FromSeconds(3));
            var snapshot = coordinator.GetSessionSnapshot();
            Assert.False(snapshot.ControlStreamConnected);
            Assert.False(snapshot.SpectrumStreamConnected);
            Assert.False(snapshot.CanAcceptNewOrdinaryWork);
            Assert.True(snapshot.RequiresReconciliation);
        }
        finally
        {
            await client.DisposeAsync();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task SameArtifactSwitchesBetweenUdsAndTcpMtlsWithIndependentUnderlyingConnections()
    {
        // --- 1. UDS Mode ---
        var simUds = StartSimulator(out _);
        var sessionUds = await StartPhoenixSessionAsync(simUds.Port, "uds.db");
        var udsSocketPath = Path.Combine(_tempDir, "bridge.sock");

        var (_, udsCoordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions
            {
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            new DeviceHostRegistration("host-1"));

        var udsClient = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            sessionUds);
        _asyncDisposables.Add(udsClient);

        var udsConnect = await udsClient.ConnectAsync();
        Assert.True(udsConnect.ControlAccepted);
        Assert.True(udsConnect.SpectrumAccepted);

        var udsSnap = udsCoordinator.GetSessionSnapshot();
        Assert.True(udsSnap.ControlStreamConnected);
        Assert.True(udsSnap.SpectrumStreamConnected);
        Assert.True(udsSnap.CanAcceptNewOrdinaryWork);
        // Proves ControlStream and RawSpectrumStream run on two distinct underlying connections!
        Assert.False(string.IsNullOrWhiteSpace(udsSnap.ControlConnectionId));
        Assert.False(string.IsNullOrWhiteSpace(udsSnap.SpectrumConnectionId));
        Assert.NotEqual(udsSnap.ControlConnectionId, udsSnap.SpectrumConnectionId);

        // Execute scan + spool fetch + Durable ACK over UDS.
        await VerifyEndToEndScanFetchAndAckAsync(udsCoordinator, "op-uds-1", "cmd-uds-1");

        // --- 2. TCP (Mandatory mTLS) Mode on the SAME binary/types, config-only switch ---
        var pki = TestPkiBundle.Create(Path.Combine(_tempDir, "pki"));
        _disposables.Add(pki);
        var pwdEnvVar = $"FLOWPILOT_TEST_CERT_PWD_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(pwdEnvVar, pki.Password);
        _disposables.Add(new EnvVarCleanup(pwdEnvVar));
        var tcpPort = GetFreeTcpPort();

        var simTcp = StartSimulator(out _);
        var sessionTcp = await StartPhoenixSessionAsync(simTcp.Port, "tcp.db");

        var (_, tcpCoordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions
            {
                Transport = "tcp",
                TcpHost = "127.0.0.1",
                TcpPort = tcpPort,
                ServerCertificatePath = pki.ServerPfxPath,
                ServerCertificatePasswordEnvVar = pwdEnvVar,
                ClientCaCertificatePath = pki.CaCertPemPath,
            },
            new DeviceHostRegistration("host-1", AllowedClientCertThumbprint: pki.AuthorizedClientThumbprint));

        var tcpClient = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "tcp",
                TcpHost = "127.0.0.1",
                TcpPort = tcpPort,
                ClientCertificatePath = pki.AuthorizedClientPfxPath,
                ClientCertificatePasswordEnvVar = pwdEnvVar,
                ServerCaCertificatePath = pki.CaCertPemPath,
            },
            sessionTcp);
        _asyncDisposables.Add(tcpClient);

        var tcpConnect = await tcpClient.ConnectAsync();
        Assert.True(tcpConnect.ControlAccepted);
        Assert.True(tcpConnect.SpectrumAccepted);

        var tcpSnap = tcpCoordinator.GetSessionSnapshot();
        Assert.True(tcpSnap.ControlStreamConnected);
        Assert.True(tcpSnap.SpectrumStreamConnected);
        Assert.True(tcpSnap.CanAcceptNewOrdinaryWork);
        Assert.NotEqual(tcpSnap.ControlConnectionId, tcpSnap.SpectrumConnectionId);

        await VerifyEndToEndScanFetchAndAckAsync(tcpCoordinator, "op-tcp-1", "cmd-tcp-1");
    }

    [Fact]
    public async Task RejectsUnknownHostExtraHostDuplicateControlAndSessionOrGenerationMismatch()
    {
        var sim = StartSimulator(out _);
        var session = await StartPhoenixSessionAsync(sim.Port, "auth-uds.db");
        var udsSocketPath = Path.Combine(_tempDir, "auth.sock");

        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions
            {
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            new DeviceHostRegistration("host-registered"));

        // 1. Unknown DeviceHostId rejected.
        var unknownClient = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-unknown",
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            session);
        _asyncDisposables.Add(unknownClient);
        var unknownResult = await unknownClient.ConnectAsync();
        Assert.False(unknownResult.ControlAccepted);
        Assert.Equal(RejectCode.UnknownHost, unknownResult.ControlRejectCode);

        // 2. Authorized Host connects cleanly.
        var validClient = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-registered",
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            session);
        _asyncDisposables.Add(validClient);
        var validResult = await validClient.ConnectAsync();
        Assert.True(validResult.ControlAccepted);
        Assert.True(validResult.SpectrumAccepted);
        Assert.True(Guid.TryParse(validResult.BoundAccessSessionId, out _));
        Assert.Equal(validResult.BoundAccessSessionId, coordinator.GetSessionSnapshot().AccessSessionId);

        // 3. Duplicate active ControlStream for the SAME host is rejected WITHOUT kicking active stream!
        var dupClient = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-registered",
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            session);
        _asyncDisposables.Add(dupClient);
        var dupResult = await dupClient.ConnectAsync();
        Assert.False(dupResult.ControlAccepted);
        Assert.Equal(RejectCode.DuplicateActiveControl, dupResult.ControlRejectCode);
        Assert.True(coordinator.GetSessionSnapshot().ControlStreamConnected);

        // 4. Extra second Host rejected.
        var extraClient = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-second",
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            session);
        _asyncDisposables.Add(extraClient);
        var extraResult = await extraClient.ConnectAsync();
        Assert.False(extraResult.ControlAccepted);
        Assert.Equal(RejectCode.ExtraHostNotAllowed, extraResult.ControlRejectCode);

        // 5. RawSpectrumStream with mismatched HostSessionId or AccessGeneration is rejected!
        var (rawHandler, rawChannel) = DeviceHostDualStreamClient.CreateIndependentChannel(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-registered",
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            });
        _disposables.Add(rawHandler);
        _disposables.Add(rawChannel);
        var rawGrpcClient = new DeviceHostBridge.DeviceHostBridgeClient(rawChannel);

        using (var badSessionCall = rawGrpcClient.RawSpectrumStream())
        {
            await badSessionCall.RequestStream.WriteAsync(new SpectrumHostMessage
            {
                CorrelationId = "bad-session",
                Bind = new SpectrumBindRequest
                {
                    ProtocolVersion = DeviceHostProtocolVersion.Current,
                    DeviceHostId = "host-registered",
                    HostSessionId = "wrong-session-id",
                    HostGeneration = session.Store.HostGeneration,
                    AccessGeneration = validResult.BoundAccessGeneration,
                    AccessSessionId = validResult.BoundAccessSessionId,
                },
            });
            Assert.True(await badSessionCall.ResponseStream.MoveNext(CancellationToken.None));
            Assert.False(badSessionCall.ResponseStream.Current.BindResponse.Accepted);
            Assert.Equal(RejectCode.SessionMismatch, badSessionCall.ResponseStream.Current.BindResponse.RejectCode);
        }

        using (var badAccessSessionCall = rawGrpcClient.RawSpectrumStream())
        {
            await badAccessSessionCall.RequestStream.WriteAsync(new SpectrumHostMessage
            {
                CorrelationId = "bad-access-session",
                Bind = new SpectrumBindRequest
                {
                    ProtocolVersion = DeviceHostProtocolVersion.Current,
                    DeviceHostId = "host-registered",
                    HostSessionId = session.Store.HostSessionId,
                    HostGeneration = session.Store.HostGeneration,
                    AccessGeneration = validResult.BoundAccessGeneration,
                    AccessSessionId = "wrong-access-session-id",
                },
            });
            Assert.True(await badAccessSessionCall.ResponseStream.MoveNext(CancellationToken.None));
            Assert.False(badAccessSessionCall.ResponseStream.Current.BindResponse.Accepted);
            Assert.Equal(RejectCode.SessionMismatch, badAccessSessionCall.ResponseStream.Current.BindResponse.RejectCode);
        }

        using (var badGenCall = rawGrpcClient.RawSpectrumStream())
        {
            await badGenCall.RequestStream.WriteAsync(new SpectrumHostMessage
            {
                CorrelationId = "bad-gen",
                Bind = new SpectrumBindRequest
                {
                    ProtocolVersion = DeviceHostProtocolVersion.Current,
                    DeviceHostId = "host-registered",
                    HostSessionId = session.Store.HostSessionId,
                    HostGeneration = session.Store.HostGeneration,
                    AccessGeneration = validResult.BoundAccessGeneration + 99,
                    AccessSessionId = validResult.BoundAccessSessionId,
                },
            });
            Assert.True(await badGenCall.ResponseStream.MoveNext(CancellationToken.None));
            Assert.False(badGenCall.ResponseStream.Current.BindResponse.Accepted);
            Assert.Equal(RejectCode.GenerationMismatch, badGenCall.ResponseStream.Current.BindResponse.RejectCode);
        }
    }

    [Fact]
    public async Task TcpMtlsRejectsMissingUntrustedAndIdentityMismatchedClientCertificates()
    {
        var pki = TestPkiBundle.Create(Path.Combine(_tempDir, "pki-reject"));
        _disposables.Add(pki);
        var tcpPort = GetFreeTcpPort();
        var sim = StartSimulator(out _);
        var session = await StartPhoenixSessionAsync(sim.Port, "mtls-reject.db");
        var pwdEnvVar = $"FLOWPILOT_TEST_CERT_PWD_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(pwdEnvVar, pki.Password);
        _disposables.Add(new EnvVarCleanup(pwdEnvVar));

        await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions
            {
                Transport = "tcp",
                TcpHost = "127.0.0.1",
                TcpPort = tcpPort,
                ServerCertificatePath = pki.ServerPfxPath,
                ServerCertificatePasswordEnvVar = pwdEnvVar,
                ClientCaCertificatePath = pki.CaCertPemPath,
            },
            new DeviceHostRegistration("host-1", AllowedClientCertThumbprint: pki.AuthorizedClientThumbprint));

        // 1. Trusted CA cert whose thumbprint/identity does NOT match registered Host -> rejected by Server app auth.
        var mismatchedClient = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "tcp",
                TcpHost = "127.0.0.1",
                TcpPort = tcpPort,
                ClientCertificatePath = pki.MismatchedClientPfxPath,
                ClientCertificatePasswordEnvVar = pwdEnvVar,
                ServerCaCertificatePath = pki.CaCertPemPath,
            },
            session);
        _asyncDisposables.Add(mismatchedClient);
        var mismatchResult = await mismatchedClient.ConnectAsync();
        Assert.False(mismatchResult.ControlAccepted);
        Assert.Equal(RejectCode.CertIdentityMismatch, mismatchResult.ControlRejectCode);

        // 2. Untrusted client cert (signed by rogue CA) -> rejected at TLS layer!
        var untrustedClient = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "tcp",
                TcpHost = "127.0.0.1",
                TcpPort = tcpPort,
                ClientCertificatePath = pki.UntrustedClientPfxPath,
                ClientCertificatePasswordEnvVar = pwdEnvVar,
                ServerCaCertificatePath = pki.CaCertPemPath,
            },
            session);
        _asyncDisposables.Add(untrustedClient);
        await Assert.ThrowsAnyAsync<Exception>(() => untrustedClient.ConnectAsync());

        // 3. Missing client certificate -> rejected at TLS layer!
        using var noCertHandler = new SocketsHttpHandler
        {
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
            },
        };
        using var noCertChannel = GrpcChannel.ForAddress($"https://127.0.0.1:{tcpPort}", new GrpcChannelOptions
        {
            HttpHandler = noCertHandler,
        });
        var noCertClient = new DeviceHostBridge.DeviceHostBridgeClient(noCertChannel);
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var call = noCertClient.ControlStream();
            await call.RequestStream.WriteAsync(new ControlHostMessage
            {
                CorrelationId = "no-cert",
                Hello = new ControlHello
                {
                    ProtocolVersion = DeviceHostProtocolVersion.Current,
                    DeviceHostId = "host-1",
                    HostSessionId = session.Store.HostSessionId,
                    HostGeneration = session.Store.HostGeneration,
                },
            });
            await call.ResponseStream.MoveNext(CancellationToken.None);
        });
    }

    [Fact]
    public async Task DispatchedSampleLabelReachesSimulatorThroughGrpc()
    {
        var sim = StartSimulator(out _);
        ((InMemorySpectrumSource)sim.SpectrumSource).Register(
            "chianti-1", InMemorySpectrumSource.CreateFlatAbsorbance("chianti-1", 190, 1100, 1, 0.8));
        var session = await StartPhoenixSessionAsync(sim.Port, "sample-label.db", sendSimulatorScanSampleName: true);
        var udsSocketPath = Path.Combine(_tempDir, "sample-label.sock");
        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = udsSocketPath },
            new DeviceHostRegistration("host-1"));
        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = udsSocketPath },
            session);
        _asyncDisposables.Add(client);
        await client.ConnectAsync();

        var snap = coordinator.GetSessionSnapshot();
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 205, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-sample-label", "cmd-sample-label", "PassiveScan", "v1", digest, 200, 205, 1, (uint)PhoenixScanSpeed.Speed480,
            snap.ConnectionSessionId, snap.AccessSessionId, snap.AuthorityEpoch, SampleLabel: "chianti-1"));
        Assert.Equal(DeviceCommandStatus.Accepted, dispatch.Status);

        await WaitUntilOperationSettledAsync(coordinator, "op-sample-label");
        Assert.Equal("chianti-1", sim.State.LastScanSpectrumName);
    }

    [Theory]
    [InlineData("simulator", true)]
    [InlineData("physical", false)]
    public async Task SelectedTargetDeviceSourceControlsSimulatorSampleSelectionThroughGrpc(
        string deviceSource, bool expectSampleCommand)
    {
        var sim = StartSimulator(out _);
        ((InMemorySpectrumSource)sim.SpectrumSource).Register(
            "chianti-1", InMemorySpectrumSource.CreateFlatAbsorbance("chianti-1", 190, 1100, 1, 0.8));
        var received = new System.Collections.Concurrent.ConcurrentQueue<PhoenixCommandId>();
        sim.CommandReceived += received.Enqueue;

        var dbPath = Path.Combine(_tempDir, $"target-source-{deviceSource}.db");
        var heldLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(dbPath),
            LockDirectory = Path.Combine(_tempDir, "locks"),
        });
        _disposables.Add(heldLock);
        await using var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                AwaitSelectedInstrument = true,
                CommandTimeout = TimeSpan.FromSeconds(5),
                StopTimeout = TimeSpan.FromSeconds(3),
            });

        var udsSocketPath = Path.Combine(_tempDir, "ts.sock");
        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = udsSocketPath },
            new DeviceHostRegistration("host-1"),
            persistenceOptions: new InstrumentsPersistenceOptions { UseManagedInstrumentSelection = true });
        await using var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = udsSocketPath },
            session);
        var connect = await client.ConnectAsync();
        Assert.True(connect.ControlAccepted && connect.SpectrumAccepted, connect.ControlRejectReason ?? connect.SpectrumRejectReason);

        var hw = sim.State.GetSystemInfo();
        var target = new Contracts.RegisteredInstrument(
            $"inst-{deviceSource}", "Test", hw.Model, hw.SerialNumber, "127.0.0.1", sim.Port, true,
            DeviceSource: deviceSource, ProtocolModel: hw.Model);
        var change = await coordinator.ChangeTargetAsync(target, authorityEpoch: 2, recoverTarget: false, CancellationToken.None);
        Assert.True(change.Succeeded, change.Detail);
        await VerifyCleanSessionAsync(coordinator);

        var snap = coordinator.GetSessionSnapshot();
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 205, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            $"op-src-{deviceSource}", $"cmd-src-{deviceSource}", "PassiveScan", "v1", digest, 200, 205, 1, (uint)PhoenixScanSpeed.Speed480,
            snap.ConnectionSessionId, snap.AccessSessionId, snap.AuthorityEpoch, SampleLabel: "chianti-1"));
        Assert.True(dispatch.Status == DeviceCommandStatus.Accepted, $"{dispatch.Status}: {dispatch.Detail}");

        await WaitUntilOperationSettledAsync(coordinator, $"op-src-{deviceSource}");
        Assert.Equal(expectSampleCommand, received.Contains(new PhoenixCommandId(0xFE, 0x01)));
        Assert.Equal(expectSampleCommand, sim.State.LastScanSpectrumName == "chianti-1");
    }

    [Fact]
    public async Task StreamDisconnectRequiresReconciliationAndReopensAutomaticallyAfterVerifiedHandoff()
    {
        var sim = StartSimulator(out _);
        var session = await StartPhoenixSessionAsync(sim.Port, "gate.db");
        var udsSocketPath = Path.Combine(_tempDir, "gate.sock");

        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions
            {
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            new DeviceHostRegistration("host-1"));

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            session);
        _asyncDisposables.Add(client);

        await client.ConnectAsync();
        Assert.True(coordinator.GetSessionSnapshot().CanAcceptNewOrdinaryWork);

        // Run a scan so there are unacked chunks in Spool.
        var initialSnap = coordinator.GetSessionSnapshot();
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-pre-drop", "cmd-pre-drop", "PassiveScan", "v1", digest, 200, 210, 1, (uint)PhoenixScanSpeed.Speed480,
            initialSnap.ConnectionSessionId, initialSnap.AccessSessionId, initialSnap.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.Accepted, dispatch.Status);

        // Wait until scan completes on DeviceHost.
        await WaitUntilOperationSettledAsync(coordinator, "op-pre-drop");

        var hostGenBefore = session.Store.HostGeneration;
        var connGenBefore = session.Store.ConnectionGeneration;

        // Disconnect ONLY RawSpectrumStream -> new ordinary acceptance MUST close immediately!
        await client.DisconnectSpectrumStreamAsync();
        await WaitUntilAsync(() => !coordinator.GetSessionSnapshot().SpectrumStreamConnected);

        var snapAfterDrop = coordinator.GetSessionSnapshot();
        Assert.False(snapAfterDrop.CanAcceptNewOrdinaryWork);
        Assert.True(snapAfterDrop.RequiresReconciliation);
        Assert.False(snapAfterDrop.RequiresOperatorConfirmation);

        var rejectedWhileClosed = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-blocked", "cmd-blocked", "PassiveScan", "v1", digest, 200, 210, 1, (uint)PhoenixScanSpeed.Speed480));
        Assert.Equal(DeviceCommandStatus.Rejected, rejectedWhileClosed.Status);

        // Reconnect RawSpectrumStream:
        // - Does NOT increment HostGeneration or ConnectionGeneration
        // - Evidence handoff (FetchSpoolChunks + AckSpoolRange) resumes immediately
        // - New ordinary acceptance stays closed until automatic verification and reliable handoff complete.
        var reconnect = await client.ReconnectRawSpectrumStreamOnlyAsync();
        Assert.True(reconnect.Accepted);
        Assert.Equal(hostGenBefore, session.Store.HostGeneration);
        Assert.Equal(connGenBefore, session.Store.ConnectionGeneration);
        Assert.False(coordinator.GetSessionSnapshot().CanAcceptNewOrdinaryWork);

        await coordinator.QueryHostSessionStateAsync();
        var beforeHandoff = coordinator.GetSessionSnapshot();
        Assert.False(coordinator.TryReopenAcceptanceAfterReconciliation(beforeHandoff, beforeHandoff.AuthorityEpoch));
        Assert.False(coordinator.TryMarkRecoveryReadyForConfirmation(beforeHandoff));

        var batch = await coordinator.FetchSpoolChunksAsync("op-pre-drop", "primary", 0);
        Assert.NotEmpty(batch.Chunks);
        var ack = await coordinator.AckSpoolRangeAsync("op-pre-drop", "primary", 0, batch.Chunks[^1].ChunkIndex);
        Assert.True(ack.Accepted);
        Assert.Equal((uint)batch.Chunks.Count, ack.DeletedCount);

        Assert.False(coordinator.GetSessionSnapshot().CanAcceptNewOrdinaryWork);

        await coordinator.QueryHostSessionStateAsync();
        var verifiedSession = coordinator.GetSessionSnapshot();
        Assert.False(coordinator.TryReopenAcceptanceAfterReconciliation(
            verifiedSession with { AccessSessionId = "stale-access" }, verifiedSession.AuthorityEpoch));

        // An HTTP/2 connection can carry both the old and replacement spectrum calls.
        await client.DisconnectSpectrumStreamAsync();
        await WaitUntilAsync(() => !coordinator.GetSessionSnapshot().SpectrumStreamConnected);
        Assert.True((await client.ReconnectRawSpectrumStreamOnlyAsync()).Accepted);
        await coordinator.QueryHostSessionStateAsync();
        var replacementSession = coordinator.GetSessionSnapshot();
        coordinator.SynchronizeRecoveryAcceptance(replacementSession, replacementSession.AuthorityEpoch, confirmation: null);
        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().CanExecuteNewScan);
        Assert.False(coordinator.TryReopenAcceptanceAfterReconciliation(verifiedSession, verifiedSession.AuthorityEpoch));
        Assert.False(coordinator.GetSessionSnapshot().CanAcceptNewOrdinaryWork);

        verifiedSession = coordinator.GetSessionSnapshot();
        Assert.True(coordinator.TryReopenAcceptanceAfterReconciliation(verifiedSession, verifiedSession.AuthorityEpoch));
        Assert.True(coordinator.GetSessionSnapshot().CanAcceptNewOrdinaryWork);
        await WaitUntilAsync(async () => (await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        // A persisted field intervention is not a transport-only recovery and must not be auto-confirmed.
        await session.Journal.MarkRequiresRecoveryConfirmationAsync("Operator must inspect the chamber.");
        session.SetCanAcceptNewOrdinaryWork(false);
        await coordinator.QueryHostSessionStateAsync();
        var interventionSession = coordinator.GetSessionSnapshot();
        Assert.False(coordinator.TryReopenAcceptanceAfterReconciliation(interventionSession, interventionSession.AuthorityEpoch));
    }

    [Theory]
    [InlineData("GA", "DIFFERENT-SERIAL")]
    [InlineData("OtherModel", "SIM-L35-GRPC")]
    public async Task AutomaticRecoveryRejectsHardwareThatDoesNotMatchServerRegistration(string expectedModel, string expectedSerial)
    {
        var simulator = StartSimulator(out _);
        var session = await StartPhoenixSessionAsync(simulator.Port, "identity.db");
        var socket = Path.Combine(_tempDir, "identity.sock");
        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = socket },
            new DeviceHostRegistration("host-1"),
            runtimeService: new FakeInstrumentRuntimeService(1),
            persistenceOptions: new InstrumentsPersistenceOptions
            {
                DefaultInstrumentModel = expectedModel,
                DefaultInstrumentSerialNumber = expectedSerial,
            });
        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = socket }, session);
        _asyncDisposables.Add(client);
        var connection = await client.ConnectAsync();
        Assert.True(connection.ControlAccepted && connection.SpectrumAccepted);
        var live = await coordinator.QueryHostSessionStateAsync();
        Assert.True(live.Reachable);
        var snapshot = coordinator.GetSessionSnapshot();
        Assert.False(coordinator.TryReopenAcceptanceAfterReconciliation(snapshot, snapshot.AuthorityEpoch));
        Assert.False(coordinator.GetSessionSnapshot().CanAcceptNewOrdinaryWork);
    }

    [Fact]
    public async Task StopIsStrictlyPrioritizedUnderControlAndDataCongestion()
    {
        var sim = StartSimulator(out var faults);
        var session = await StartPhoenixSessionAsync(sim.Port, "stop-prio.db");
        var udsSocketPath = Path.Combine(_tempDir, "stop-prio.sock");

        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions
            {
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            new DeviceHostRegistration("host-1"));

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            session);
        _asyncDisposables.Add(client);

        await client.ConnectAsync();

        // Pause scan mid-flight so Stop hits an active scan under congestion.
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 3);
        var snap = coordinator.GetSessionSnapshot();
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 260, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-congested", "cmd-congested", "PassiveScan", "v1", digest, 200, 260, 1, (uint)PhoenixScanSpeed.Speed480,
            snap.ConnectionSessionId, snap.AccessSessionId, snap.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.Accepted, dispatch.Status);

        await barrier.WaitUntilReachedAsync(CancellationToken.None);

        // Flood the normal control queue with 200 normal messages.
        for (var i = 0; i < 200; i++)
        {
            await coordinator.EnqueueNormalControlPingAsync($"flood-{i}");
        }

        // DispatchStop MUST preempt normal queue and complete quickly!
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var stopResult = await coordinator.DispatchStopAsync(new DeviceStopRequest(
            "stop-urgent-1", "op-congested", "emergency-stop", PriorityUrgent: true));
        sw.Stop();
        barrier.Release();

        Assert.Equal(DeviceStopStatus.Stopped, stopResult.Status);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Expected urgent Stop < 2s, took {sw.Elapsed}.");
    }

    [Fact]
    public async Task ControlStreamProactivelyPushesStatusSnapshotAndUpdatesCoordinatorWithoutReconnect()
    {
        var sim = StartSimulator(out var faults);
        var session = await StartPhoenixSessionAsync(sim.Port, "push-snap.db");
        var udsSocketPath = Path.Combine(_tempDir, "push-snap.sock");
        var observer = new RecordingHostStatusObserver();

        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions
            {
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            new DeviceHostRegistration("host-1"),
            observer);

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "uds",
                UdsSocketPath = udsSocketPath,
            },
            session);
        _asyncDisposables.Add(client);

        await client.ConnectAsync();
        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().CanExecuteNewScan);

        var initialSnap = coordinator.GetSessionSnapshot();
        Assert.Equal(Contracts.InstrumentLinkState.Connected, initialSnap.InstrumentLinkState);
        Assert.True(initialSnap.CanExecuteNewScan);
        Assert.Empty(initialSnap.BlockingReasons ?? []);

        // Start scan paused at barrier -> DeviceHost proactively pushes active-operation snapshot.
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 3);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-push-1", "cmd-push-1", "PassiveScan", "v1", digest, 200, 210, 1, (uint)PhoenixScanSpeed.Speed480,
            initialSnap.ConnectionSessionId, initialSnap.AccessSessionId, initialSnap.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.Accepted, dispatch.Status);

        await barrier.WaitUntilReachedAsync(CancellationToken.None);

        await WaitUntilAsync(() =>
        {
            var snap = coordinator.GetSessionSnapshot();
            return snap.ActiveOperationId == "op-push-1" &&
                   !snap.CanExecuteNewScan &&
                   (snap.BlockingReasons?.Any(r => r.Code == Contracts.HostBlockingReasonCode.ActiveOperationInProgress) ?? false);
        });

        var activeSnap = coordinator.GetSessionSnapshot();
        Assert.Equal("op-push-1", activeSnap.ActiveOperationId);
        Assert.False(activeSnap.CanExecuteNewScan);
        Assert.Contains(activeSnap.BlockingReasons!, r => r.Code == Contracts.HostBlockingReasonCode.ActiveOperationInProgress);
        Assert.True(observer.HostStatusChanges.Count >= 1);

        // Release and ACK spool -> DeviceHost proactively pushes clean Connected / CanExecuteNewScan = true snapshot!
        barrier.Release();
        await WaitUntilOperationSettledAsync(coordinator, "op-push-1");
        var batch = await coordinator.FetchSpoolChunksAsync("op-push-1", "primary", 0);
        await coordinator.AckSpoolRangeAsync("op-push-1", "primary", 0, batch.Chunks[^1].ChunkIndex);

        await WaitUntilAsync(() =>
        {
            var snap = coordinator.GetSessionSnapshot();
            return snap.ActiveOperationId is null && snap.PendingSpoolChunks == 0 && snap.CanExecuteNewScan;
        });

        var cleanAfterAck = coordinator.GetSessionSnapshot();
        Assert.True(cleanAfterAck.CanExecuteNewScan);
        Assert.Equal(Contracts.InstrumentLinkState.Connected, cleanAfterAck.InstrumentLinkState);
        Assert.Empty(cleanAfterAck.BlockingReasons ?? []);
    }

    private sealed class RecordingHostStatusObserver : Contracts.IDeviceHostGateObserver
    {
        public List<Contracts.DeviceHostSessionSnapshot> HostStatusChanges { get; } = [];
        public List<Contracts.DeviceHostSessionSnapshot> TelemetryChanges { get; } = [];
        public void OnCommunicationDisconnected(string reason) { }
        public void OnCommunicationReconnected(string deviceHostId, bool hasUnreconciledState) { }
        public void OnHostStatusChanged(Contracts.DeviceHostSessionSnapshot snapshot)
        {
            lock (HostStatusChanges)
            {
                HostStatusChanges.Add(snapshot);
            }
        }
        public void OnInstrumentTelemetryChanged(Contracts.DeviceHostSessionSnapshot snapshot)
        {
            lock (TelemetryChanges)
            {
                TelemetryChanges.Add(snapshot);
            }
        }
    }

    [Fact]
    public async Task InstrumentTelemetryUpdatedEnforcesSessionInstrumentAndTimestampOrdering()
    {
        var registry = new SingleRegisteredDeviceHostRegistry(new DeviceHostRegistration("host-1"));
        var observer = new RecordingHostStatusObserver();
        var persistenceOptions = new Contracts.InstrumentsPersistenceOptions
        {
            UseManagedInstrumentSelection = true,
            DefaultInstrumentId = "inst-a",
        };
        var coordinator = new DeviceHostBridgeCoordinator(
            registry,
            gateObserver: observer,
            persistenceOptions: persistenceOptions);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var controlReader = new TestAsyncStreamReader<ControlHostMessage>();
        var spectrumReader = new TestAsyncStreamReader<SpectrumHostMessage>();
        var controlWriter = new ControllableServerStreamWriter<ControlServerMessage>();
        var spectrumWriter = new ControllableServerStreamWriter<SpectrumServerMessage>();

        var controlTask = coordinator.HandleControlStreamAsync(
            controlReader, controlWriter, "conn-ctrl-1", isTls: false, clientCertificate: null, cts.Token);

        controlReader.Enqueue(new ControlHostMessage
        {
            CorrelationId = "hello-1",
            Hello = new ControlHello
            {
                ProtocolVersion = DeviceHostProtocolVersion.Current,
                DeviceHostId = "host-1",
                HostSessionId = "host-sess-1",
                HostGeneration = 1,
                ConnectionSessionId = "conn-sess-1",
                ConnectionGeneration = 1,
                HasUnreconciledState = false,
                StatusSnapshot = new HostStatusSnapshot
                {
                    HostSessionId = "host-sess-1",
                    HostGeneration = 1,
                    ConnectionSessionId = "conn-sess-1",
                    ConnectionGeneration = 1,
                    SelectedInstrumentId = "inst-a",
                    InstrumentLinkState = FlowPilot.DeviceHost.Protocol.V1.InstrumentLinkState.Connected,
                    InstrumentState = InstrumentStateCode.Idle,
                },
            },
        });

        var welcome = await controlWriter.WaitNextWrittenAsync(cts.Token);
        Assert.True(welcome.Welcome.Accepted);

        var spectrumTask = coordinator.HandleRawSpectrumStreamAsync(
            spectrumReader, spectrumWriter, "conn-spec-1", isTls: false, clientCertificate: null, cts.Token);

        spectrumReader.Enqueue(new SpectrumHostMessage
        {
            CorrelationId = "bind-1",
            Bind = new SpectrumBindRequest
            {
                ProtocolVersion = DeviceHostProtocolVersion.Current,
                DeviceHostId = "host-1",
                HostSessionId = "host-sess-1",
                HostGeneration = 1,
                AccessSessionId = welcome.Welcome.BoundAccessSessionId,
                AccessGeneration = welcome.Welcome.BoundAccessGeneration,
            },
        });
        Assert.True((await spectrumWriter.WaitNextWrittenAsync(cts.Token)).BindResponse.Accepted);

        // Bind managed target inst-a.
        var changeTargetTask = coordinator.ChangeTargetAsync(
            new Contracts.RegisteredInstrument("inst-a", "A", "GA", "SIM-A", "127.0.0.1", 7000, true, ProtocolModel: "GA"),
            authorityEpoch: 2,
            recoverTarget: false,
            cts.Token);
        ControlServerMessage rebuildReq;
        do
        {
            rebuildReq = await controlWriter.WaitNextWrittenAsync(cts.Token);
        } while (rebuildReq.PayloadCase != ControlServerMessage.PayloadOneofCase.RebuildInstrument);
        controlReader.Enqueue(new ControlHostMessage
        {
            CorrelationId = rebuildReq.CorrelationId,
            RebuildInstrumentResponse = new RebuildInstrumentSessionResponse
            {
                Accepted = true,
                Succeeded = true,
                ConnectionSessionId = "conn-sess-1",
                ConnectionGeneration = 1,
                InstrumentLinkState = FlowPilot.DeviceHost.Protocol.V1.InstrumentLinkState.Connected,
                StatusSnapshot = new HostStatusSnapshot
                {
                    HostSessionId = "host-sess-1",
                    HostGeneration = 1,
                    ConnectionSessionId = "conn-sess-1",
                    ConnectionGeneration = 1,
                    SelectedInstrumentId = "inst-a",
                    InstrumentLinkState = FlowPilot.DeviceHost.Protocol.V1.InstrumentLinkState.Connected,
                    InstrumentState = InstrumentStateCode.Idle,
                },
            },
        });
        await changeTargetTask;

        var t1 = new DateTimeOffset(2026, 12, 23, 4, 0, 1, TimeSpan.Zero);
        var t2 = t1.AddSeconds(1);

        HostEventNotice BuildNotice(string hostSess, long hostGen, string connSess, long connGen, string instId, double? wl, DateTimeOffset? ts)
        {
            var status = new HostStatusSnapshot
            {
                HostSessionId = hostSess,
                HostGeneration = hostGen,
                ConnectionSessionId = connSess,
                ConnectionGeneration = connGen,
                SelectedInstrumentId = instId,
                InstrumentLinkState = FlowPilot.DeviceHost.Protocol.V1.InstrumentLinkState.Connected,
                InstrumentState = InstrumentStateCode.Idle,
            };
            if (wl is { } value)
            {
                var snap = new InstrumentTelemetrySnapshot
                {
                    WavelengthNm = value,
                };
                if (ts is { } observedAt)
                {
                    snap.ObservedAtUtc = observedAt.ToString("O");
                }
                status.Telemetry = snap;
            }
            return new HostEventNotice
            {
                EventType = "InstrumentTelemetryUpdated",
                StatusSnapshot = status,
            };
        }

        // First telemetry of the session missing ObservedAtUtc must be rejected.
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-missing-ts", EventNotice = BuildNotice("host-sess-1", 1, "conn-sess-1", 1, "inst-a", 333.0, null) });
        // Unbound newer session / different instrument arriving before formal snapshot must be rejected.
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-unbound", EventNotice = BuildNotice("host-sess-1", 1, "conn-sess-2", 2, "inst-b", 555.0, t2) });
        // Wrong HostSessionId / HostGeneration / ConnectionSessionId / SelectedInstrumentId must be rejected.
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-host-sess", EventNotice = BuildNotice("host-sess-x", 1, "conn-sess-1", 1, "inst-a", 444.0, t2) });
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-host-gen", EventNotice = BuildNotice("host-sess-1", 9, "conn-sess-1", 1, "inst-a", 444.0, t2) });
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-conn-sess", EventNotice = BuildNotice("host-sess-1", 1, "conn-sess-old", 1, "inst-a", 444.0, t2) });
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-inst", EventNotice = BuildNotice("host-sess-1", 1, "conn-sess-1", 1, "inst-b", 444.0, t2) });
        // Valid matching session telemetry at t2 must be accepted.
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-ok", EventNotice = BuildNotice("host-sess-1", 1, "conn-sess-1", 1, "inst-a", 260.25, t2) });
        // Stale telemetry at t1 < t2 for the same session must be rejected.
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-stale", EventNotice = BuildNotice("host-sess-1", 1, "conn-sess-1", 1, "inst-a", 200.0, t1) });
        // Matching session null telemetry must clear telemetry.
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-clear", EventNotice = BuildNotice("host-sess-1", 1, "conn-sess-1", 1, "inst-a", null, t2.AddSeconds(1)) });
        // Late telemetry earlier than watermark after clear in the same session must still be rejected.
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-stale-after-clear", EventNotice = BuildNotice("host-sess-1", 1, "conn-sess-1", 1, "inst-a", 205.0, t1) });
        // A newer telemetry packet at t3 proves the earlier post-clear packet had already been processed and rejected.
        var t3 = t2.AddSeconds(2);
        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "t-after-clear-new", EventNotice = BuildNotice("host-sess-1", 1, "conn-sess-1", 1, "inst-a", 275.5, t3) });

        await WaitUntilAsync(() => observer.TelemetryChanges.Count == 3);
        Assert.Equal("inst-a", observer.TelemetryChanges[0].SelectedInstrumentId);
        Assert.Equal(260.25, observer.TelemetryChanges[0].Telemetry?.WavelengthNm);
        Assert.Equal("inst-a", observer.TelemetryChanges[1].SelectedInstrumentId);
        Assert.Null(observer.TelemetryChanges[1].Telemetry);
        Assert.Equal("inst-a", observer.TelemetryChanges[2].SelectedInstrumentId);
        Assert.Equal(275.5, observer.TelemetryChanges[2].Telemetry?.WavelengthNm);
        Assert.Equal(275.5, coordinator.GetSessionSnapshot().Telemetry?.WavelengthNm);

        await cts.CancelAsync();
        controlReader.Complete();
        spectrumReader.Complete();
        await Task.WhenAll(controlTask, spectrumTask);
    }

    [Fact]
    public async Task ControlWelcomeIssuesGloballyUniqueAccessSessionIdAcrossRestartsAndHostRejectsStalePermitTripletWithoutExecution()
    {
        var sim = StartSimulator(out _);
        var session = await StartPhoenixSessionAsync(sim.Port, "triplet-uds.db");
        var uds1 = Path.Combine(_tempDir, "triplet-1.sock");

        var (_, coordinator1) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = uds1 },
            new DeviceHostRegistration("host-1"));

        var client1 = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = uds1 },
            session);
        _asyncDisposables.Add(client1);

        var conn1 = await client1.ConnectAsync();
        Assert.True(conn1.ControlAccepted);
        Assert.True(conn1.SpectrumAccepted);
        Assert.True(Guid.TryParse(conn1.BoundAccessSessionId, out _));

        var snap1 = coordinator1.GetSessionSnapshot();
        Assert.Equal(conn1.BoundAccessSessionId, snap1.AccessSessionId);
        Assert.Equal(session.Store.ConnectionSessionId, snap1.ConnectionSessionId);

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest(
            "PassiveScan", "v1", 200, 205, 1, (uint)PhoenixScanSpeed.Speed480);

        // Stale ConnectionSessionId -> StalePermit + NotExecuted without journaling!
        var staleConn = await coordinator1.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-stale-conn", "cmd-stale-conn", "PassiveScan", "v1", digest, 200, 205, 1, (uint)PhoenixScanSpeed.Speed480,
            "conn-stale", snap1.AccessSessionId, snap1.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.StalePermit, staleConn.Status);
        Assert.Equal(DeviceOperationState.NotExecuted, staleConn.ExecutionState);
        Assert.Null(await session.Journal.GetOperationAsync("op-stale-conn"));

        // Stale AccessSessionId -> StalePermit + NotExecuted without journaling!
        var staleAccess = await coordinator1.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-stale-access", "cmd-stale-access", "PassiveScan", "v1", digest, 200, 205, 1, (uint)PhoenixScanSpeed.Speed480,
            snap1.ConnectionSessionId, "access-stale", snap1.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.StalePermit, staleAccess.Status);
        Assert.Equal(DeviceOperationState.NotExecuted, staleAccess.ExecutionState);
        Assert.Null(await session.Journal.GetOperationAsync("op-stale-access"));

        // Stale AuthorityEpoch -> StalePermit + NotExecuted without journaling!
        var staleEpoch = await coordinator1.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-stale-epoch", "cmd-stale-epoch", "PassiveScan", "v1", digest, 200, 205, 1, (uint)PhoenixScanSpeed.Speed480,
            snap1.ConnectionSessionId, snap1.AccessSessionId, snap1.AuthorityEpoch + 1));
        Assert.Equal(DeviceCommandStatus.StalePermit, staleEpoch.Status);
        Assert.Equal(DeviceOperationState.NotExecuted, staleEpoch.ExecutionState);
        Assert.Null(await session.Journal.GetOperationAsync("op-stale-epoch"));

        // Disconnect client1 and connect to a fresh Server coordinator2 (simulating Server restart):
        // AccessSessionId MUST be globally unique across Server restarts!
        await client1.DisconnectAllAsync();
        var uds2 = Path.Combine(_tempDir, "triplet-2.sock");
        var (_, coordinator2) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = uds2 },
            new DeviceHostRegistration("host-1"));

        var client2 = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = uds2 },
            session);
        _asyncDisposables.Add(client2);

        var conn2 = await client2.ConnectAsync();
        Assert.True(conn2.ControlAccepted);
        Assert.True(conn2.SpectrumAccepted);
        Assert.NotEqual(conn1.BoundAccessSessionId, conn2.BoundAccessSessionId);

        var snap2 = coordinator2.GetSessionSnapshot();
        Assert.Equal(conn2.BoundAccessSessionId, snap2.AccessSessionId);

        // Frozen permit from Server 1 (snap1.AccessSessionId) MUST be rejected by DeviceHost after reconnect to Server 2!
        var staleFromOldServer = await coordinator2.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-from-server1", "cmd-from-server1", "PassiveScan", "v1", digest, 200, 205, 1, (uint)PhoenixScanSpeed.Speed480,
            snap1.ConnectionSessionId, snap1.AccessSessionId, snap1.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.StalePermit, staleFromOldServer.Status);
        Assert.Equal(DeviceOperationState.NotExecuted, staleFromOldServer.ExecutionState);
        Assert.Null(await session.Journal.GetOperationAsync("op-from-server1"));
    }

    [Fact]
    public async Task CoordinatorUsesRuntimeServiceAsAuthorityEpochSourceOfTruthAndSyncsViaWelcomeAndGateUpdate()
    {
        var sim = StartSimulator(out _);
        var session = await StartPhoenixSessionAsync(sim.Port, "epoch-truth.db");
        var udsPath = Path.Combine(_tempDir, "epoch-truth.sock");
        var fakeRuntime = new FakeInstrumentRuntimeService(initialAuthorityEpoch: 7);

        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = udsPath },
            new DeviceHostRegistration("host-1"),
            gateObserver: null,
            runtimeService: fakeRuntime);

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = udsPath },
            session);
        _asyncDisposables.Add(client);

        var conn = await client.ConnectAsync();
        Assert.True(conn.ControlAccepted);
        Assert.True(conn.SpectrumAccepted);
        await VerifyCleanSessionAsync(coordinator);
        Assert.Equal(7L, conn.BoundAuthorityEpoch);
        Assert.Equal(7L, client.BoundAuthorityEpoch);
        Assert.Equal(7L, coordinator.GetSessionSnapshot().AuthorityEpoch);

        // Local CLI stop notice must increment AuthorityEpoch in runtime service and push GateUpdateNotice to DeviceHost!
        session.NotifyLocalCliStopExecuted("op-cli-stop", 3, "Local CLI emergency stop");
        await WaitUntilAsync(async () => client.BoundAuthorityEpoch == 8L && !(await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        Assert.Equal(8L, client.BoundAuthorityEpoch);
        Assert.Equal(8L, fakeRuntime.CurrentEpoch);
        Assert.Equal(8L, coordinator.GetSessionSnapshot().AuthorityEpoch);

        // Confirm recovery reopens acceptance and pushes new AuthorityEpoch via GateUpdateNotice.
        var confirmResult = await fakeRuntime.TryApplyTechnicalConfirmationAsync(
            new TechnicalConfirmationRequest("inst-phoenix-1", "op-user", "verified", fakeRuntime.CurrentVersion));
        Assert.True((await coordinator.QueryHostSessionStateAsync()).Reachable);
        var verified = coordinator.GetSessionSnapshot();
        Assert.True(coordinator.TryMarkRecoveryReadyForConfirmation(verified));
        Assert.False(coordinator.SynchronizeRecoveryAcceptance(verified, confirmResult.Runtime!.AuthorityEpoch,
            new TechnicalConfirmationSummary(Guid.NewGuid(), "inst-phoenix-1", "op-user", "verified",
                fakeRuntime.CurrentVersion - 1, fakeRuntime.CurrentVersion, DateTimeOffset.UtcNow)));
        await WaitUntilAsync(async () => client.BoundAuthorityEpoch == 9L && (await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
        await VerifyCleanSessionAsync(coordinator);
        Assert.Equal(9L, client.BoundAuthorityEpoch);

        // Disconnecting RawSpectrumStream revokes permit (incrementing AuthorityEpoch) and notifies DeviceHost on ControlStream!
        await client.DisconnectSpectrumStreamAsync();
        await WaitUntilAsync(() => client.BoundAuthorityEpoch == 10L && !coordinator.GetSessionSnapshot().SpectrumStreamConnected);
        Assert.Equal(10L, fakeRuntime.CurrentEpoch);
        Assert.Equal(10L, client.BoundAuthorityEpoch);

        // Full reconnect receives authoritative epoch 10 in ControlWelcome!
        await client.DisconnectAllAsync();
        await WaitUntilAsync(() => !coordinator.GetSessionSnapshot().ControlStreamConnected);
        var connAfterReconnect = await client.ConnectAsync();
        Assert.True(connAfterReconnect.ControlAccepted);
        Assert.Equal(10L, connAfterReconnect.BoundAuthorityEpoch);
        Assert.Equal(10L, client.BoundAuthorityEpoch);
    }

    [Fact]
    public async Task IdleTcpDisconnectPushesReconnectSnapshotAndAutoRecoversWithNewConnectionSessionIdAndInvalidatesOldPermit()
    {
        var freePort = GetFreeTcpPort();
        var sim = StartSimulator(out _, o => o.Port = freePort);
        var dbPath = Path.Combine(_tempDir, "grpc-idle-autorecover.db");
        var heldLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(dbPath),
            LockDirectory = Path.Combine(_tempDir, "locks"),
        });
        _disposables.Add(heldLock);

        var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = freePort,
                ExpectedSerialNumber = "SIM-L35-GRPC",
                ExpectedModel = "GA",
                ConnectTimeout = TimeSpan.FromMilliseconds(200),
                CommandTimeout = TimeSpan.FromSeconds(2),
                FastReconnectWindow = TimeSpan.FromMilliseconds(400),
                FastReconnectBackoffs = [TimeSpan.FromMilliseconds(80)],
                OfflineRetryInterval = TimeSpan.FromMilliseconds(100),
                IdleObservationInterval = TimeSpan.FromMilliseconds(60),
            });
        _asyncDisposables.Add(session);

        var udsPath = Path.Combine(_tempDir, "grpc-idle-autorecover.sock");
        var fakeRuntime = new FakeInstrumentRuntimeService(initialAuthorityEpoch: 1);
        var observer = new RecordingHostStatusObserver();
        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = udsPath },
            new DeviceHostRegistration("host-1"),
            gateObserver: observer,
            runtimeService: fakeRuntime);

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = udsPath },
            session);
        _asyncDisposables.Add(client);

        var conn = await client.ConnectAsync();
        Assert.True(conn.ControlAccepted && conn.SpectrumAccepted);
        await VerifyCleanSessionAsync(coordinator);
        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().CanExecuteNewScan);
        var oldSnap = coordinator.GetSessionSnapshot();

        // Drop instrument TCP while idle -> Host pushes RECONNECTING_FAST / OFFLINE_RETRYING without triggering confirmation!
        await sim.DisposeAsync();
        await WaitUntilAsync(() => !coordinator.GetSessionSnapshot().CanExecuteNewScan &&
                                   coordinator.GetSessionSnapshot().InstrumentLinkState is Contracts.InstrumentLinkState.ReconnectingFast or Contracts.InstrumentLinkState.OfflineRetrying);

        Assert.False(coordinator.GetSessionSnapshot().RequiresOperatorConfirmation);
        Assert.Equal(1L, fakeRuntime.CurrentEpoch);

        // Bring simulator back -> Host reconnects, mints new ConnectionSessionId, pushes CONNECTED & auto-recovers!
        StartSimulator(out _, o => o.Port = freePort);
        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().CanExecuteNewScan &&
                                   coordinator.GetSessionSnapshot().InstrumentLinkState == Contracts.InstrumentLinkState.Connected);

        var newSnap = coordinator.GetSessionSnapshot();
        Assert.NotEqual(oldSnap.ConnectionSessionId, newSnap.ConnectionSessionId);
        Assert.True(newSnap.ConnectionGeneration > oldSnap.ConnectionGeneration);
        Assert.False(newSnap.RequiresOperatorConfirmation);
        Assert.False(coordinator.TryReopenAcceptanceAfterReconciliation(oldSnap, newSnap.AuthorityEpoch));
        await VerifyCleanSessionAsync(coordinator);

        // Old frozen ConnectionSessionId MUST be rejected with StalePermit!
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 205, 1, (uint)PhoenixScanSpeed.Speed480);
        var staleDispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-stale-after-idle-reconn", "cmd-stale-after-idle-reconn", "PassiveScan", "v1", digest,
            200, 205, 1, (uint)PhoenixScanSpeed.Speed480,
            oldSnap.ConnectionSessionId, oldSnap.AccessSessionId, oldSnap.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.StalePermit, staleDispatch.Status);
        Assert.Equal(DeviceOperationState.NotExecuted, staleDispatch.ExecutionState);
    }

    [Fact]
    [Trait("PlatformSensitive", "true")]
    public async Task RebuildInstrumentSessionViaControlStreamRebuildsTcpAndPreservesOperatorConfirmationGate()
    {
        var sim = StartSimulator(out var faults);
        var session = await StartPhoenixSessionAsync(sim.Port, "grpc-rebuild.db");
        var udsPath = Path.Combine(_tempDir, "grpc-rebuild.sock");
        var fakeRuntime = new FakeInstrumentRuntimeService(initialAuthorityEpoch: 2);
        var observer = new RecordingHostStatusObserver();

        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = udsPath },
            new DeviceHostRegistration("host-1"),
            gateObserver: observer,
            runtimeService: fakeRuntime);

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = udsPath },
            session);
        _asyncDisposables.Add(client);

        var conn = await client.ConnectAsync();
        Assert.True(conn.ControlAccepted && conn.SpectrumAccepted);
        await VerifyCleanSessionAsync(coordinator);
        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().CanExecuteNewScan);
        var oldConnSessionId = coordinator.GetSessionSnapshot().ConnectionSessionId;

        // Put DeviceHost into POLLING_TIMEOUT_HOLD via idle GetSysState drop, AND mark local recovery confirmation required.
        faults.InjectCommandFault(PhoenixCommandIds.GetSysState, new CommandFaultRule(DropSilently: true, RemainingCount: 1));
        var obs = await session.ObserveIdleSystemStateAsync();
        Assert.False(obs.Succeeded);
        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().InstrumentLinkState == Contracts.InstrumentLinkState.PollingTimeoutHold);

        await session.Journal.MarkRequiresRecoveryConfirmationAsync("Pending recovery confirmation before rebuild");
        coordinator.MarkReconciliationRequired("Operator confirmation pending");

        var rebuildResult = await ((Contracts.IDeviceHostGateway)coordinator).RebuildInstrumentSessionAsync("Operator rebuild from Server");
        Assert.True(rebuildResult.Accepted);
        Assert.True(rebuildResult.Succeeded, rebuildResult.Detail);
        Assert.Equal(Contracts.InstrumentLinkState.Connected, rebuildResult.InstrumentLinkState);
        Assert.NotEqual(oldConnSessionId, rebuildResult.ConnectionSessionId);

        var snapAfter = coordinator.GetSessionSnapshot();
        Assert.Equal(Contracts.InstrumentLinkState.Connected, snapAfter.InstrumentLinkState);
        Assert.Equal(rebuildResult.ConnectionSessionId, snapAfter.ConnectionSessionId);
        // Rebuilding a connection cannot clear a persisted field problem or manufacture a confirmation.
        Assert.Contains(snapAfter.BlockingReasons!, r => r.Code == Contracts.HostBlockingReasonCode.RecoveryConfirmationRequired);
        Assert.False(coordinator.TryReopenAcceptanceAfterReconciliation(snapAfter, snapAfter.AuthorityEpoch));
        Assert.False(snapAfter.CanExecuteNewScan);
    }

    [Fact]
    public async Task MidScanTcpDisconnectRevokesServerPermitWhileGrpcRemainsConnected()
    {
        var freePort = GetFreeTcpPort();
        var sim = StartSimulator(out var faults, o => o.Port = freePort);
        var dbPath = Path.Combine(_tempDir, "grpc-midscan-revoke.db");
        var heldLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(dbPath),
            LockDirectory = Path.Combine(_tempDir, "locks"),
        });
        _disposables.Add(heldLock);

        var session = await PhoenixResidentSession.StartStrictAsync(
            heldLock,
            dbPath,
            new PhoenixConnectionOptions
            {
                Host = "127.0.0.1",
                Port = freePort,
                ExpectedSerialNumber = "SIM-L35-GRPC",
                ExpectedModel = "GA",
                ConnectTimeout = TimeSpan.FromMilliseconds(200),
                CommandTimeout = TimeSpan.FromSeconds(2),
                FastReconnectWindow = TimeSpan.FromMilliseconds(400),
                FastReconnectBackoffs = [TimeSpan.FromMilliseconds(80)],
                OfflineRetryInterval = TimeSpan.FromMilliseconds(100),
                IdleObservationInterval = TimeSpan.FromSeconds(30),
            });
        _asyncDisposables.Add(session);

        var udsPath = Path.Combine(_tempDir, "grpc-midscan-revoke.sock");
        var fakeRuntime = new FakeInstrumentRuntimeService(initialAuthorityEpoch: 1);
        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = udsPath },
            new DeviceHostRegistration("host-1"),
            gateObserver: null,
            runtimeService: fakeRuntime);

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = udsPath },
            session);
        _asyncDisposables.Add(client);

        var conn = await client.ConnectAsync();
        Assert.True(conn.ControlAccepted && conn.SpectrumAccepted);
        await VerifyCleanSessionAsync(coordinator);
        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().CanExecuteNewScan);

        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 3);
        var snap = coordinator.GetSessionSnapshot();
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 220, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-mid-grpc", "cmd-mid-grpc", "PassiveScan", "v1", digest,
            200, 220, 1, (uint)PhoenixScanSpeed.Speed480,
            snap.ConnectionSessionId, snap.AccessSessionId, snap.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.Accepted, dispatch.Status);

        await barrier.WaitUntilReachedAsync(CancellationToken.None);
        faults.InjectDisconnectBeforePassiveRead(readOrdinal: 1);
        barrier.Release();

        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().RequiresOperatorConfirmation && !coordinator.GetSessionSnapshot().CanAcceptNewOrdinaryWork);
        Assert.True(fakeRuntime.CurrentEpoch > 1);
        Assert.True(coordinator.GetSessionSnapshot().ControlStreamConnected);
        Assert.True(coordinator.GetSessionSnapshot().SpectrumStreamConnected);
    }

    [Fact]
    public async Task GateUpdateNoticeSyncsConfirmedOperationsToDeviceHostSqliteAndClearsUnknownBlocking()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "gate-sync-live.db");
        var opGuid = Guid.NewGuid();
        var opId = opGuid.ToString("D");
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);

        // Seed an unsettled operation and restart SQLite so it becomes Recovered Unknown.
        await using (var preStore = await DeviceHostStore.OpenAndRecoverAsync(dbPath))
        {
            await preStore.TryJournalPreInvokeAsync(opId, Guid.NewGuid().ToString("D"), "PassiveScan", "v1", digest, preStore.HostGeneration);
            await preStore.TransitionOperationStateAsync(opId, JournalExecutionState.InFlight, observedPoints: 3);
        }

        var session = await StartPhoenixSessionAsync(sim.Port, "gate-sync-live.db");
        Assert.Contains(opId, session.Journal.RecoveredUnknownOperationIds);

        var udsPath = Path.Combine(_tempDir, "gate-sync-live.sock");
        var fakeRuntime = new FakeInstrumentRuntimeService(initialAuthorityEpoch: 5);
        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = udsPath },
            new DeviceHostRegistration("host-1"),
            gateObserver: null,
            runtimeService: fakeRuntime);

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = udsPath },
            session);
        _asyncDisposables.Add(client);

        var conn = await client.ConnectAsync();
        Assert.True(conn.ControlAccepted);
        Assert.True(conn.SpectrumAccepted);

        Assert.True((await coordinator.QueryHostSessionStateAsync()).Reachable);
        var confId = Guid.NewGuid();
        var confAt = DateTimeOffset.UtcNow;
        Assert.False(coordinator.SynchronizeRecoveryAcceptance(coordinator.GetSessionSnapshot(), 6,
            new TechnicalConfirmationSummary(confId, "inst-phoenix-1", "op-user", "verified chamber", 1, 2, confAt, [opGuid])));

        await WaitUntilAsync(async () => (await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan && session.Journal.RecoveredUnknownOperationIds.Count == 0);
        Assert.Empty(session.Journal.RecoveredUnknownOperationIds);
        Assert.True((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);

        var confirmed = await session.Journal.GetConfirmedRecoveryOperationsAsync();
        var rec = Assert.Single(confirmed);
        Assert.Equal(opId, rec.OperationId);
        Assert.Equal(confId.ToString("D"), rec.ConfirmationId);

        var journalOp = await session.Journal.GetOperationAsync(opId);
        Assert.NotNull(journalOp);
        Assert.Equal(JournalExecutionState.Unknown, journalOp!.State);
    }

    [Fact]
    public async Task ControlHelloLocalUnknownBackfillsConfirmedOperationsViaControlWelcomeOnReconnect()
    {
        var sim = StartSimulator(out _);
        var dbPath = Path.Combine(_tempDir, "welcome-backfill.db");
        var opGuid = Guid.NewGuid();
        var opId = opGuid.ToString("D");
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);

        await using (var preStore = await DeviceHostStore.OpenAndRecoverAsync(dbPath))
        {
            await preStore.TryJournalPreInvokeAsync(opId, Guid.NewGuid().ToString("D"), "PassiveScan", "v1", digest, preStore.HostGeneration);
            await preStore.TransitionOperationStateAsync(opId, JournalExecutionState.InFlight, observedPoints: 2);
            await preStore.MarkRequiresRecoveryConfirmationAsync("Missed GateUpdateNotice before restart");
        }

        var session = await StartPhoenixSessionAsync(sim.Port, "welcome-backfill.db");
        Assert.Contains(opId, session.Journal.RecoveredUnknownOperationIds);

        var confId = Guid.NewGuid();
        var confAt = DateTimeOffset.UtcNow;
        var fakeRuntime = new FakeInstrumentRuntimeService(initialAuthorityEpoch: 12);
        fakeRuntime.SeedConfirmedOperation(opGuid, confId, confAt);

        var udsPath = Path.Combine(_tempDir, "welcome-backfill.sock");
        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = udsPath },
            new DeviceHostRegistration("host-1"),
            gateObserver: null,
            runtimeService: fakeRuntime);

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = udsPath },
            session);
        _asyncDisposables.Add(client);

        var conn = await client.ConnectAsync();
        Assert.True(conn.ControlAccepted);
        Assert.True(conn.SpectrumAccepted);

        await WaitUntilAsync(() =>
        {
            var currentSnap = coordinator.GetSessionSnapshot();
            return session.Journal.RecoveredUnknownOperationIds.Count == 0 &&
                   !session.Journal.HasUnreconciledState &&
                   !(currentSnap.BlockingReasons?.Any(r => r.Code == Contracts.HostBlockingReasonCode.UnconfirmedUnknownOperation) ?? false);
        });
        Assert.Empty(session.Journal.RecoveredUnknownOperationIds);
        Assert.False(session.Journal.HasUnreconciledState);

        var confirmed = await session.Journal.GetConfirmedRecoveryOperationsAsync();
        var rec = Assert.Single(confirmed);
        Assert.Equal(opId, rec.OperationId);
        Assert.Equal(confId.ToString("D"), rec.ConfirmationId);

        var snap = coordinator.GetSessionSnapshot();
        Assert.DoesNotContain(snap.BlockingReasons ?? [], r => r.Code == Contracts.HostBlockingReasonCode.UnconfirmedUnknownOperation);
    }

    private sealed class FakeInstrumentRuntimeService(long initialAuthorityEpoch) : IInstrumentRuntimeService
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<Guid, TechnicalConfirmationSummary> _confirmedOps = [];
        private long _epoch = initialAuthorityEpoch;
        private long _version = 1;
        private string _gateState = InstrumentGateStates.Open;
        private bool _requiresConfirm;
        public Task? CommunicationRevocationBarrier { get; init; }

        public void SeedConfirmedOperation(Guid operationId, Guid confirmationId, DateTimeOffset confirmedAtUtc)
        {
            lock (_lock)
            {
                _confirmedOps[operationId] = new TechnicalConfirmationSummary(
                    confirmationId, "inst-phoenix-1", "seed-op", "Seeded confirmation", 1, 2, confirmedAtUtc);
            }
        }

        public long CurrentEpoch { get { lock (_lock) return _epoch; } }
        public long CurrentVersion { get { lock (_lock) return _version; } }

        public Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(string instrumentId, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                return Task.FromResult<InstrumentRuntimeSnapshot?>(Snapshot(instrumentId));
            }
        }

        public async Task<InstrumentRuntimeSnapshot> UpdateGateStateAsync(
            string instrumentId, string gateState, string? gateReason, bool requiresOperatorConfirmation,
            long? hostGeneration = null, long? connectionGeneration = null, CancellationToken cancellationToken = default)
        {
            if (gateState == InstrumentGateStates.BlockedCommunication && CommunicationRevocationBarrier is not null)
            {
                await CommunicationRevocationBarrier.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }

            lock (_lock)
            {
                if (string.Equals(gateState, InstrumentGateStates.BlockedCommunication, StringComparison.Ordinal))
                {
                    if (!string.Equals(_gateState, InstrumentGateStates.BlockedCommunication, StringComparison.Ordinal))
                    {
                        _epoch++;
                    }
                }
                else if (!string.Equals(gateState, InstrumentGateStates.Open, StringComparison.Ordinal))
                {
                    _epoch++;
                }

                _gateState = gateState;
                _requiresConfirm = requiresOperatorConfirmation;
                _version++;
                return Snapshot(instrumentId);
            }
        }

        public Task<TechnicalConfirmationResult> TryApplyTechnicalConfirmationAsync(TechnicalConfirmationRequest request, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                _epoch++;
                _gateState = InstrumentGateStates.Open;
                _requiresConfirm = false;
                _version++;
                return Task.FromResult(new TechnicalConfirmationResult(TechnicalConfirmationStatus.Confirmed, Guid.NewGuid(), Snapshot(request.InstrumentId)));
            }
        }

        private InstrumentRuntimeSnapshot Snapshot(string instrumentId) => new(
            instrumentId, "host-1", _epoch, 1, 1, null, _gateState, null, _requiresConfirm, false, _version, DateTimeOffset.UtcNow);

        public Task<InstrumentRuntimeSnapshot> EnsureDefaultInstrumentSeededAsync(bool openGateImmediately = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<InstrumentOperationRecord?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(string instrumentId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<InstrumentOperationRecord>>([]);
        public Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(string instrumentId, CancellationToken cancellationToken = default) => Task.FromResult<TechnicalConfirmationSummary?>(null);
        public Task<ArmOperationResult> TryArmOperationAsync(ArmOperationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArmOperationResult> TryArmOperationInTransactionAsync(DbConnection connection, DbTransaction transaction, ArmOperationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AdvanceOperationStateResult> TryAdvanceOperationAsync(AdvanceOperationStateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ReleaseActiveOperationSlotAsync(string instrumentId, Guid operationId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task MarkOperationRequiresRecoveryConfirmationAsync(Guid operationId, string? detail = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                var matched = operationIds.Where(id => _confirmedOps.ContainsKey(id)).Distinct().ToArray();
                if (matched.Length == 0)
                {
                    return Task.FromResult(new ConfirmedOperationsBackfillResult([]));
                }

                var latest = matched.Select(id => _confirmedOps[id]).OrderByDescending(s => s.ConfirmedAtUtc).First();
                return Task.FromResult(new ConfirmedOperationsBackfillResult(matched, latest.ConfirmationId, latest.ConfirmedAtUtc));
            }
        }
        public Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                var result = new Dictionary<Guid, TechnicalConfirmationSummary>();
                foreach (var id in operationIds)
                {
                    if (_confirmedOps.TryGetValue(id, out var summary))
                    {
                        result[id] = summary;
                    }
                }

                return Task.FromResult<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>>(result);
            }
        }
    }

    private static async Task VerifyEndToEndScanFetchAndAckAsync(
        DeviceHostBridgeCoordinator coordinator,
        string operationId,
        string deviceCommandId)
    {
        var snap = coordinator.GetSessionSnapshot();
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest(
            "PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);

        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            operationId, deviceCommandId, "PassiveScan", "v1", digest, 200, 210, 1, (uint)PhoenixScanSpeed.Speed480,
            snap.ConnectionSessionId, snap.AccessSessionId, snap.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.Accepted, dispatch.Status);

        var query = await WaitUntilOperationSettledAsync(coordinator, operationId);
        Assert.Equal(DeviceOperationState.Completed, query.ExecutionState);
        Assert.True(query.ObservedPoints >= 11);
        Assert.True(query.UnackedChunkCount > 0);

        var batch = await coordinator.FetchSpoolChunksAsync(operationId, "primary", 0);
        Assert.NotEmpty(batch.Chunks);
        foreach (var chunk in batch.Chunks)
        {
            Assert.Equal(ChunkDigestCalculator.ComputeSha256Hex(chunk.Payload), chunk.ChunkDigest);
        }

        var ack = await coordinator.AckSpoolRangeAsync(operationId, "primary", 0, batch.Chunks[^1].ChunkIndex);
        Assert.True(ack.Accepted);
        Assert.Equal((uint)batch.Chunks.Count, ack.DeletedCount);

        var afterAckQuery = await coordinator.QueryOperationAsync(operationId);
        Assert.Equal(0u, afterAckQuery.UnackedChunkCount);
    }

    private static async Task<DeviceOperationQueryResult> WaitUntilOperationSettledAsync(
        DeviceHostBridgeCoordinator coordinator,
        string operationId)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var q = await coordinator.QueryOperationAsync(operationId);
            if (q.Found && q.ExecutionState is DeviceOperationState.Completed or DeviceOperationState.Interrupted or DeviceOperationState.Failed)
            {
                return q;
            }

            await Task.Delay(25);
        }

        return await coordinator.QueryOperationAsync(operationId);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task DispatchCommandQueuedOnSerialChannelAbortsAsNotExecutedWhenSpectrumDisconnectRevokesPermit()
    {
        var sim = StartSimulator(out var faults);
        var session = await StartPhoenixSessionAsync(sim.Port, "grpc-revoke-serial.db");
        var udsPath = Path.Combine(_tempDir, "grpc-revoke-serial.sock");
        var allowDatabaseRevocation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeRuntime = new FakeInstrumentRuntimeService(initialAuthorityEpoch: 3)
        {
            CommunicationRevocationBarrier = allowDatabaseRevocation.Task,
        };

        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = udsPath },
            new DeviceHostRegistration("host-1"),
            gateObserver: null,
            runtimeService: fakeRuntime);

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions { DeviceHostId = "host-1", Transport = "uds", UdsSocketPath = udsPath },
            session);
        _asyncDisposables.Add(client);

        var conn = await client.ConnectAsync();
        Assert.True(conn.ControlAccepted);
        Assert.True(conn.SpectrumAccepted);
        await VerifyCleanSessionAsync(coordinator);
        await WaitUntilAsync(async () => (await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan && client.BoundAuthorityEpoch == 3);

        var snap = coordinator.GetSessionSnapshot();

        // Occupy _serialChannel with a delayed GetSysState so the dispatched scan waits on _serialChannel.
        faults.InjectFrameInterference(
            PhoenixCommandIds.GetSysState,
            new FrameInterferenceRule(ResponseDelay: TimeSpan.FromMilliseconds(350), RemainingCount: 1));
        var idleObsTask = session.ObserveIdleSystemStateAsync();
        await Task.Delay(40);

        var digest = SemanticDigestCalculator.ComputePassiveScanDigest(
            "PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-grpc-revoke-serial",
            "cmd-grpc-revoke-serial",
            "PassiveScan",
            "v1",
            digest,
            200,
            210,
            1,
            (uint)PhoenixScanSpeed.Speed480,
            snap.ConnectionSessionId,
            snap.AccessSessionId,
            snap.AuthorityEpoch));
        Assert.Equal(DeviceCommandStatus.Accepted, dispatch.Status);

        try
        {
            await client.DisconnectSpectrumStreamAsync();
            Assert.False((await session.EvaluateExecutionEligibilityAsync()).CanExecuteNewScan);
            Assert.Equal(3, client.BoundAuthorityEpoch);
            Assert.True((await idleObsTask).Succeeded);
            await WaitUntilAsync(async () =>
            {
                var r = await session.Journal.GetOperationAsync("op-grpc-revoke-serial");
                return r is { State: JournalExecutionState.NotExecuted };
            });
        }
        finally
        {
            allowDatabaseRevocation.TrySetResult();
        }
        await WaitUntilAsync(() => client.BoundAuthorityEpoch == 4);

        var record = await session.Journal.GetOperationAsync("op-grpc-revoke-serial");
        Assert.NotNull(record);
        Assert.Equal(JournalExecutionState.NotExecuted, record!.State);
        Assert.Equal(0u, record.ObservedPoints);
        Assert.Null(session.ActiveOperationId);
    }

    [Fact]
    public async Task ConfirmRecoveryGateUpdateIsNotDroppedWhenNormalQueueIsFullAndCoalescesWithRevocation()
    {
        var registry = new SingleRegisteredDeviceHostRegistry(new DeviceHostRegistration("host-1"));
        var fakeRuntime = new FakeInstrumentRuntimeService(initialAuthorityEpoch: 5);
        var coordinator = new DeviceHostBridgeCoordinator(registry, runtimeService: fakeRuntime);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var controlReader = new TestAsyncStreamReader<ControlHostMessage>();
        var spectrumReader = new TestAsyncStreamReader<SpectrumHostMessage>();
        var controlWriter = new ControllableServerStreamWriter<ControlServerMessage>();
        var spectrumWriter = new ControllableServerStreamWriter<SpectrumServerMessage>();

        var controlTask = coordinator.HandleControlStreamAsync(
            controlReader, controlWriter, "conn-ctrl-1", isTls: false, clientCertificate: null, cts.Token);

        controlReader.Enqueue(new ControlHostMessage
        {
            CorrelationId = "hello-1",
            Hello = new ControlHello
            {
                ProtocolVersion = DeviceHostProtocolVersion.Current,
                DeviceHostId = "host-1",
                HostSessionId = "host-sess-1",
                HostGeneration = 1,
                ConnectionSessionId = "conn-sess-1",
                ConnectionGeneration = 1,
                HasUnreconciledState = true,
                HardwareIdentity = new HardwareIdentityInfo { SerialNumber = "simulator", Model = "GA" },
                StatusSnapshot = new HostStatusSnapshot
                {
                    InstrumentLinkState = FlowPilot.DeviceHost.Protocol.V1.InstrumentLinkState.Connected,
                    InstrumentState = InstrumentStateCode.Idle,
                },
            },
        });

        var welcome = await controlWriter.WaitNextWrittenAsync(cts.Token);
        Assert.Equal(ControlServerMessage.PayloadOneofCase.Welcome, welcome.PayloadCase);
        Assert.True(welcome.Welcome.Accepted);

        var spectrumTask = coordinator.HandleRawSpectrumStreamAsync(
            spectrumReader, spectrumWriter, "conn-spec-1", isTls: false, clientCertificate: null, cts.Token);

        spectrumReader.Enqueue(new SpectrumHostMessage
        {
            CorrelationId = "bind-1",
            Bind = new SpectrumBindRequest
            {
                ProtocolVersion = DeviceHostProtocolVersion.Current,
                DeviceHostId = "host-1",
                HostSessionId = "host-sess-1",
                HostGeneration = 1,
                AccessGeneration = welcome.Welcome.BoundAccessGeneration,
                AccessSessionId = welcome.Welcome.BoundAccessSessionId,
            },
        });

        var bindResp = await spectrumWriter.WaitNextWrittenAsync(cts.Token);
        Assert.Equal(SpectrumServerMessage.PayloadOneofCase.BindResponse, bindResp.PayloadCase);
        Assert.True(bindResp.BindResponse.Accepted);

        // Pause control writer on the first ping (so RunWriterLoopAsync is blocked inside WriteAsync),
        // then saturate all 256 slots of _normalQueue.
        controlWriter.PauseWrites();
        var writeEntered = controlWriter.WaitForNextPausedWriteAsync();
        await coordinator.EnqueueNormalControlPingAsync("ping-in-flight", cts.Token);
        await writeEntered.WaitAsync(cts.Token);

        for (var i = 0; i < DeviceHostProtocolLimits.PerStreamQueueCapacity; i++)
        {
            await coordinator.EnqueueNormalControlPingAsync($"ping-{i}", cts.Token);
        }

        // Confirm recovery while _normalQueue is completely full -> MUST NOT drop or block!
        var op1 = Guid.NewGuid();
        var conf1 = Guid.NewGuid();
        var confAt1 = DateTimeOffset.UtcNow;
        Assert.False(coordinator.SynchronizeRecoveryAcceptance(coordinator.GetSessionSnapshot(), 6,
            new TechnicalConfirmationSummary(conf1, "inst-phoenix-1", "op-user", "verified-1", 1, 2, confAt1, [op1])));

        controlWriter.ResumeWrites();
        var inFlightPing = await controlWriter.WaitNextWrittenAsync(cts.Token);
        Assert.Equal(ControlServerMessage.PayloadOneofCase.HeartbeatPing, inFlightPing.PayloadCase);

        var gateAfterInFlight = await controlWriter.WaitNextWrittenAsync(cts.Token);
        Assert.Equal(ControlServerMessage.PayloadOneofCase.GateUpdate, gateAfterInFlight.PayloadCase);
        Assert.True(gateAfterInFlight.GateUpdate.CanAcceptNewOrdinaryWork);
        Assert.Equal(6L, gateAfterInFlight.GateUpdate.AuthorityEpoch);
        Assert.Contains(op1.ToString("D"), gateAfterInFlight.GateUpdate.ConfirmedOperationIds);

        // Drain the remaining 256 queued pings before the second phase so the writer is idle again.
        for (var i = 0; i < DeviceHostProtocolLimits.PerStreamQueueCapacity; i++)
        {
            var queuedPing = await controlWriter.WaitNextWrittenAsync(cts.Token);
            Assert.Equal(ControlServerMessage.PayloadOneofCase.HeartbeatPing, queuedPing.PayloadCase);
        }

        // Pause again, issue confirmation + immediate spectrum disconnect before writer drains -> coalesced monotonic GateUpdate preserves confirmed op + revocation.
        controlWriter.PauseWrites();
        var secondWriteEntered = controlWriter.WaitForNextPausedWriteAsync();
        await coordinator.EnqueueNormalControlPingAsync("ping-barrier-2", cts.Token);
        await secondWriteEntered.WaitAsync(cts.Token);

        var op2 = Guid.NewGuid();
        var conf2 = Guid.NewGuid();
        Assert.False(coordinator.SynchronizeRecoveryAcceptance(coordinator.GetSessionSnapshot(), 7,
            new TechnicalConfirmationSummary(conf2, "inst-phoenix-1", "op-user", "verified-2", 3, 4, DateTimeOffset.UtcNow, [op2])));

        spectrumReader.Complete();
        await spectrumTask;
        await WaitUntilAsync(() => !coordinator.GetSessionSnapshot().SpectrumStreamConnected);

        controlWriter.ResumeWrites();
        var barrierPing = await controlWriter.WaitNextWrittenAsync(cts.Token);
        Assert.Equal(ControlServerMessage.PayloadOneofCase.HeartbeatPing, barrierPing.PayloadCase);

        var coalescedNotice = await controlWriter.WaitNextWrittenAsync(cts.Token);
        Assert.Equal(ControlServerMessage.PayloadOneofCase.GateUpdate, coalescedNotice.PayloadCase);
        Assert.False(coalescedNotice.GateUpdate.CanAcceptNewOrdinaryWork);
        Assert.True(coalescedNotice.GateUpdate.AuthorityEpoch >= 7L);
        Assert.Contains(op2.ToString("D"), coalescedNotice.GateUpdate.ConfirmedOperationIds);

        controlReader.Complete();
        await controlTask;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(20);
        }
    }

    private sealed class TestAsyncStreamReader<T> : IAsyncStreamReader<T>
    {
        private readonly System.Threading.Channels.Channel<T> _channel = System.Threading.Channels.Channel.CreateUnbounded<T>();

        public T Current { get; private set; } = default!;

        public void Enqueue(T item) => _channel.Writer.TryWrite(item);

        public void Complete() => _channel.Writer.TryComplete();

        public async Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            while (await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_channel.Reader.TryRead(out var item))
                {
                    Current = item;
                    return true;
                }
            }

            return false;
        }
    }

    private sealed class ControllableServerStreamWriter<T> : IServerStreamWriter<T>
    {
        private readonly System.Threading.Channels.Channel<T> _written = System.Threading.Channels.Channel.CreateUnbounded<T>();
        private readonly Lock _pauseLock = new();
        private TaskCompletionSource? _pauseGate;
        private TaskCompletionSource? _writeEntered;

        public WriteOptions? WriteOptions { get; set; }

        public Task WaitForNextPausedWriteAsync()
        {
            lock (_pauseLock)
            {
                _writeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return _writeEntered.Task;
            }
        }

        public void PauseWrites()
        {
            lock (_pauseLock)
            {
                _pauseGate ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public void ResumeWrites()
        {
            TaskCompletionSource? gate;
            lock (_pauseLock)
            {
                gate = _pauseGate;
                _pauseGate = null;
            }

            gate?.TrySetResult();
        }

        public Task WriteAsync(T message, CancellationToken cancellationToken) => WriteAsync(message);

        public async Task WriteAsync(T message)
        {
            Task? waitTask = null;
            TaskCompletionSource? entered = null;
            lock (_pauseLock)
            {
                waitTask = _pauseGate?.Task;
                if (waitTask is not null)
                {
                    entered = _writeEntered;
                    _writeEntered = null;
                }
            }

            entered?.TrySetResult();
            if (waitTask is not null)
            {
                await waitTask.ConfigureAwait(false);
            }

            _written.Writer.TryWrite(message);
        }

        public Task<T> WaitNextWrittenAsync(CancellationToken ct) => _written.Reader.ReadAsync(ct).AsTask();
    }

    [Fact]
    public async Task AutoZeroDispatchesOverControlStreamToSimulatorAndRespectsIdempotency()
    {
        var sim = StartSimulator(out _);
        var autoZeroCalls = 0;
        sim.CommandReceived += id =>
        {
            if (id == PhoenixCommandIds.SetAutoZeroMode)
            {
                Interlocked.Increment(ref autoZeroCalls);
            }
        };

        var session = await StartPhoenixSessionAsync(sim.Port, "grpc-autozero.db");
        var socketPath = Path.Combine(_tempDir, "grpc-autozero.sock");
        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = socketPath },
            new DeviceHostRegistration("host-1"));

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "uds",
                UdsSocketPath = socketPath,
            },
            session);
        _asyncDisposables.Add(client);

        var connect = await client.ConnectAsync();
        Assert.True(connect.ControlAccepted);
        Assert.True(connect.SpectrumAccepted);
        await VerifyCleanSessionAsync(coordinator);

        var opId = Guid.NewGuid().ToString("D");
        var cmdId = $"autozero-{opId}";
        var digest = SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", nameof(Contracts.DeviceAutoZeroMode.Percent100));
        var req = new Contracts.AutoZeroCommandRequest(
            OperationId: opId,
            DeviceCommandId: cmdId,
            ActionType: "AutoZero",
            ActionVersion: "v1",
            SemanticDigest: digest,
            Mode: Contracts.DeviceAutoZeroMode.Percent100);

        var first = await coordinator.DispatchAutoZeroAsync(req);
        Assert.Equal(Contracts.DeviceCommandStatus.Accepted, first.Status);
        Assert.Equal(Contracts.DeviceOperationState.Completed, first.ExecutionState);
        Assert.Equal(opId, first.OperationId);
        Assert.Equal(PhoenixAutoZeroMode.Percent100, sim.State.GetAutoZeroMode());
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));

        // The terminal response can arrive before the snapshot clears the active operation.
        // AutoZero 尚未实现；功能实现时需明确"收到终态后立即重放"的契约，并移除此等待。
        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().ActiveOperationId is null);
        var replay = await coordinator.DispatchAutoZeroAsync(req);
        Assert.Equal(Contracts.DeviceCommandStatus.IdempotentReplay, replay.Status);
        Assert.Equal(Contracts.DeviceOperationState.Completed, replay.ExecutionState);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));

        // AutoZero 尚未实现；功能实现时需明确"收到终态后立即重放"的契约，并移除此等待。
        await WaitUntilAsync(() => coordinator.GetSessionSnapshot().ActiveOperationId is null);
        var conflictDigest = SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", nameof(Contracts.DeviceAutoZeroMode.Percent0));
        var conflict = await coordinator.DispatchAutoZeroAsync(req with
        {
            Mode = Contracts.DeviceAutoZeroMode.Percent0,
            SemanticDigest = conflictDigest,
        });
        Assert.Equal(Contracts.DeviceCommandStatus.SemanticConflict, conflict.Status);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));

        // P2-01: Coordinator rejects unknown AutoZero ActionVersion with NotExecuted and zero physical writes.
        var unknownVersionOpId = Guid.NewGuid().ToString("D");
        var unknownVersion = await coordinator.DispatchAutoZeroAsync(req with
        {
            OperationId = unknownVersionOpId,
            DeviceCommandId = $"autozero-{unknownVersionOpId}",
            ActionVersion = "v2",
            SemanticDigest = SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v2", "inst-1", nameof(Contracts.DeviceAutoZeroMode.Percent100)),
        });
        Assert.Equal(Contracts.DeviceCommandStatus.Rejected, unknownVersion.Status);
        Assert.Equal(Contracts.DeviceOperationState.NotExecuted, unknownVersion.ExecutionState);
        Assert.Equal(1, Volatile.Read(ref autoZeroCalls));
    }

    [Fact]
    public async Task AutoZeroCoordinatorRejectsWhenHostMissingAutoZeroV1Capability()
    {
        var registry = new SingleRegisteredDeviceHostRegistry(new DeviceHostRegistration("host-1"));
        var coordinator = new DeviceHostBridgeCoordinator(registry);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var controlReader = new TestAsyncStreamReader<ControlHostMessage>();
        var spectrumReader = new TestAsyncStreamReader<SpectrumHostMessage>();
        var controlWriter = new ControllableServerStreamWriter<ControlServerMessage>();
        var spectrumWriter = new ControllableServerStreamWriter<SpectrumServerMessage>();

        var controlTask = coordinator.HandleControlStreamAsync(
            controlReader, controlWriter, "conn-ctrl-cap", isTls: false, clientCertificate: null, cts.Token);

        var hello = new ControlHello
        {
            ProtocolVersion = DeviceHostProtocolVersion.Current,
            DeviceHostId = "host-1",
            HostSessionId = "host-sess-cap",
            HostGeneration = 1,
            ConnectionSessionId = "conn-sess-cap",
            ConnectionGeneration = 1,
            HardwareIdentity = new HardwareIdentityInfo
            {
                SerialNumber = "SIM-CAP-1",
                Model = "GA",
                FirmwareVersion = "0.4.5.18",
                HardwareVersion = "1.0",
            },
            HasUnreconciledState = false,
            StatusSnapshot = new HostStatusSnapshot
            {
                HostSessionId = "host-sess-cap",
                HostGeneration = 1,
                ConnectionSessionId = "conn-sess-cap",
                ConnectionGeneration = 1,
                InstrumentLinkState = FlowPilot.DeviceHost.Protocol.V1.InstrumentLinkState.Connected,
                InstrumentState = InstrumentStateCode.Idle,
                CanExecuteNewScan = true,
            },
        };
        // Advertise PassiveScan.v1 ONLY (no AutoZero.v1).
        hello.Capabilities.Add("PassiveScan.v1");

        controlReader.Enqueue(new ControlHostMessage { CorrelationId = "hello-cap", Hello = hello });
        var welcome = await controlWriter.WaitNextWrittenAsync(cts.Token);
        Assert.True(welcome.Welcome.Accepted);

        var spectrumTask = coordinator.HandleRawSpectrumStreamAsync(
            spectrumReader, spectrumWriter, "conn-spec-cap", isTls: false, clientCertificate: null, cts.Token);
        spectrumReader.Enqueue(new SpectrumHostMessage
        {
            CorrelationId = "bind-cap",
            Bind = new SpectrumBindRequest
            {
                ProtocolVersion = DeviceHostProtocolVersion.Current,
                DeviceHostId = "host-1",
                HostSessionId = "host-sess-cap",
                HostGeneration = 1,
                AccessSessionId = welcome.Welcome.BoundAccessSessionId,
                AccessGeneration = welcome.Welcome.BoundAccessGeneration,
            },
        });
        Assert.True((await spectrumWriter.WaitNextWrittenAsync(cts.Token)).BindResponse.Accepted);
        Assert.True(coordinator.TryReopenAcceptanceAfterReconciliation(coordinator.GetSessionSnapshot(), 1));

        var opId = Guid.NewGuid().ToString("D");
        var missingCap = await coordinator.DispatchAutoZeroAsync(new Contracts.AutoZeroCommandRequest(
            OperationId: opId,
            DeviceCommandId: opId,
            ActionType: "AutoZero",
            ActionVersion: "v1",
            SemanticDigest: SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v1", "inst-1", nameof(Contracts.DeviceAutoZeroMode.Percent100)),
            Mode: Contracts.DeviceAutoZeroMode.Percent100), cts.Token);

        Assert.Equal(Contracts.DeviceCommandStatus.Rejected, missingCap.Status);
        Assert.Equal(Contracts.DeviceOperationState.NotExecuted, missingCap.ExecutionState);
        Assert.Contains("AutoZero.v1", missingCap.Detail, StringComparison.Ordinal);

        controlReader.Complete();
        spectrumReader.Complete();
        await Task.WhenAll(controlTask, spectrumTask);
    }

    [Fact]
    public async Task AutoZeroDualStreamClientRejectsUnknownActionVersionWithZeroPhysicalWrites()
    {
        var sim = StartSimulator(out _);
        var autoZeroCalls = 0;
        sim.CommandReceived += id =>
        {
            if (id == PhoenixCommandIds.SetAutoZeroMode)
            {
                Interlocked.Increment(ref autoZeroCalls);
            }
        };

        var session = await StartPhoenixSessionAsync(sim.Port, "grpc-az-v2-client.db");
        var socketPath = Path.Combine(_tempDir, "grpc-az-v2-client.sock");
        var (_, coordinator) = await StartGrpcServerAsync(
            new DeviceHostServerTransportOptions { Transport = "uds", UdsSocketPath = socketPath },
            new DeviceHostRegistration("host-1"));

        var client = new DeviceHostDualStreamClient(
            new DeviceHostClientTransportOptions
            {
                DeviceHostId = "host-1",
                Transport = "uds",
                UdsSocketPath = socketPath,
            },
            session);
        _asyncDisposables.Add(client);

        var connect = await client.ConnectAsync();
        Assert.True(connect.ControlAccepted);
        Assert.True(connect.SpectrumAccepted);
        await VerifyCleanSessionAsync(coordinator);

        var method = typeof(DeviceHostDualStreamClient).GetMethod(
            "HandleDispatchCommandAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);

        var snap = coordinator.GetSessionSnapshot();
        var opId = Guid.NewGuid().ToString("D");
        var rawReq = new DispatchCommandRequest
        {
            OperationId = opId,
            DeviceCommandId = opId,
            ActionType = "AutoZero",
            ActionVersion = "v2",
            SemanticDigest = SemanticDigestCalculator.ComputeAutoZeroDigest("AutoZero", "v2", "inst-1", nameof(Contracts.DeviceAutoZeroMode.Percent100)),
            ExpectedHostSessionId = session.Store.HostSessionId,
            ExpectedConnectionSessionId = session.Store.ConnectionSessionId,
            ExpectedAccessSessionId = snap.AccessSessionId ?? string.Empty,
            AuthorityEpoch = snap.AuthorityEpoch,
            AutoZero = new AutoZeroParameters { Mode = AutoZeroMode.Percent100 },
        };

        await (Task)method!.Invoke(client, ["corr-v2", rawReq, CancellationToken.None])!;
        Assert.Equal(0, Volatile.Read(ref autoZeroCalls));
        Assert.Null(await session.Store.GetOperationAsync(opId));
    }

    private sealed class EnvVarCleanup(string name) : IDisposable
    {
        public void Dispose() => Environment.SetEnvironmentVariable(name, null);
    }
}
