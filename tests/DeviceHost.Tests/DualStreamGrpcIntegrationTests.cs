using System.Net;
using System.Net.Sockets;
using FlowPilot.DeviceHost.Grpc;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Protocol.V1;
using FlowPilot.HostRuntime;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.InstrumentSimulator.Configuration;
using FlowPilot.InstrumentSimulator.Faults;
using FlowPilot.InstrumentSimulator.Phoenix;
using Contracts = FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Server.DeviceHostAdapter;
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
        _tempDir = Path.Combine(Path.GetTempPath(), $"fp-grpc-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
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

    private PhoenixVirtualInstrument StartSimulator(out SimulatorFaultController faults)
    {
        var opts = new PhoenixInstrumentOptions
        {
            Port = 0,
            SerialNumber = "SIM-L35-GRPC",
            Model = "GA",
        };
        opts.ApplyHardwareProfile(SimulatorHardwareProfile.Lambda35Peak_0_4_5_18);
        faults = new SimulatorFaultController();
        var sim = new PhoenixVirtualInstrument(opts, faults: faults);
        sim.Start();
        _asyncDisposables.Add(sim);
        return sim;
    }

    private async Task<PhoenixResidentSession> StartPhoenixSessionAsync(int simPort, string dbName)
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
            });
        _asyncDisposables.Add(session);
        return session;
    }

    private async Task<(WebApplication App, DeviceHostBridgeCoordinator Coordinator)> StartGrpcServerAsync(
        DeviceHostServerTransportOptions serverOptions,
        DeviceHostRegistration preRegisteredHost,
        IDeviceHostGateObserver? gateObserver = null)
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
                },
            });
            Assert.True(await badSessionCall.ResponseStream.MoveNext(CancellationToken.None));
            Assert.False(badSessionCall.ResponseStream.Current.BindResponse.Accepted);
            Assert.Equal(RejectCode.SessionMismatch, badSessionCall.ResponseStream.Current.BindResponse.RejectCode);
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
    public async Task StreamDisconnectClosesAcceptanceImmediatelyAndReconnectRequiresReconciliationAndConfirmation()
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
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-pre-drop", "cmd-pre-drop", "PassiveScan", "v1", digest, 200, 210, 1, (uint)PhoenixScanSpeed.Speed480));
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
        Assert.True(snapAfterDrop.RequiresOperatorConfirmation);

        var rejectedWhileClosed = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-blocked", "cmd-blocked", "PassiveScan", "v1", digest, 200, 210, 1, (uint)PhoenixScanSpeed.Speed480));
        Assert.Equal(DeviceCommandStatus.Rejected, rejectedWhileClosed.Status);

        // Reconnect RawSpectrumStream:
        // - Does NOT increment HostGeneration or ConnectionGeneration
        // - Evidence handoff (FetchSpoolChunks + AckSpoolRange) resumes immediately
        // - New ordinary acceptance STILL stays closed until reconciliation + operator confirmation!
        var reconnect = await client.ReconnectRawSpectrumStreamOnlyAsync();
        Assert.True(reconnect.Accepted);
        Assert.Equal(hostGenBefore, session.Store.HostGeneration);
        Assert.Equal(connGenBefore, session.Store.ConnectionGeneration);
        Assert.False(coordinator.GetSessionSnapshot().CanAcceptNewOrdinaryWork);

        var batch = await coordinator.FetchSpoolChunksAsync("op-pre-drop", "primary", 0);
        Assert.NotEmpty(batch.Chunks);
        var ack = await coordinator.AckSpoolRangeAsync("op-pre-drop", "primary", 0, batch.Chunks[^1].ChunkIndex);
        Assert.True(ack.Accepted);
        Assert.Equal((uint)batch.Chunks.Count, ack.DeletedCount);

        // Confirmation before reconciliation fails.
        Assert.False(coordinator.ConfirmRecoveryAndReopenAcceptance("operator-1", "premature"));
        Assert.False(coordinator.GetSessionSnapshot().CanAcceptNewOrdinaryWork);

        // After reconciliation + operator confirmation -> new ordinary acceptance reopens without restart!
        coordinator.MarkReconciliationCompleted();
        Assert.True(coordinator.ConfirmRecoveryAndReopenAcceptance("operator-1", "verified spool handoff"));
        Assert.True(coordinator.GetSessionSnapshot().CanAcceptNewOrdinaryWork);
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
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 260, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-congested", "cmd-congested", "PassiveScan", "v1", digest, 200, 260, 1, (uint)PhoenixScanSpeed.Speed480));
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

        var initialSnap = coordinator.GetSessionSnapshot();
        Assert.Equal(Contracts.InstrumentLinkState.Connected, initialSnap.InstrumentLinkState);
        Assert.True(initialSnap.CanExecuteNewScan);
        Assert.Empty(initialSnap.BlockingReasons ?? []);

        // Start scan paused at barrier -> DeviceHost proactively pushes active-operation snapshot.
        var barrier = faults.ArmPassiveScanBarrier(pauseAtPointIndex: 3);
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest("PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);
        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            "op-push-1", "cmd-push-1", "PassiveScan", "v1", digest, 200, 210, 1, (uint)PhoenixScanSpeed.Speed480));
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

    private sealed class RecordingHostStatusObserver : IDeviceHostGateObserver
    {
        public List<DeviceHostSessionSnapshot> HostStatusChanges { get; } = [];
        public void OnCommunicationDisconnected(string reason) { }
        public void OnCommunicationReconnected(string deviceHostId, bool hasUnreconciledState) { }
        public void OnHostStatusChanged(DeviceHostSessionSnapshot snapshot)
        {
            lock (HostStatusChanges)
            {
                HostStatusChanges.Add(snapshot);
            }
        }
    }

    private static async Task VerifyEndToEndScanFetchAndAckAsync(
        DeviceHostBridgeCoordinator coordinator,
        string operationId,
        string deviceCommandId)
    {
        var digest = SemanticDigestCalculator.ComputePassiveScanDigest(
            "PassiveScan", "v1", 200, 210, 1, (uint)PhoenixScanSpeed.Speed480);

        var dispatch = await coordinator.DispatchPassiveScanAsync(new PassiveScanCommandRequest(
            operationId, deviceCommandId, "PassiveScan", "v1", digest, 200, 210, 1, (uint)PhoenixScanSpeed.Speed480));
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

    private sealed class EnvVarCleanup(string name) : IDisposable
    {
        public void Dispose() => Environment.SetEnvironmentVariable(name, null);
    }
}
