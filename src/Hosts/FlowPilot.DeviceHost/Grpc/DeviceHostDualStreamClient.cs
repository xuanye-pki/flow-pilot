using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Channels;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.DeviceHost.Protocol.V1;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.Integrations.PhoenixProtocol;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;

namespace FlowPilot.DeviceHost.Grpc;

public sealed record DualStreamConnectResult(
    bool ControlAccepted,
    RejectCode ControlRejectCode,
    string? ControlRejectReason,
    bool SpectrumAccepted,
    RejectCode SpectrumRejectCode,
    string? SpectrumRejectReason,
    long BoundAccessGeneration,
    string BoundAccessSessionId = "",
    long BoundAuthorityEpoch = 0);

public sealed record DeviceHostReconnectOptions
{
    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(5);
}

public sealed class DeviceHostPermanentRejectionException(RejectCode rejectCode, string message)
    : InvalidOperationException(message)
{
    public RejectCode RejectCode { get; } = rejectCode;
}

/// <summary>
/// DeviceHost-side dual bidirectional gRPC client that actively dials FlowPilot.Server.
/// Uses TWO completely independent SocketsHttpHandler + GrpcChannel instances (one for ControlStream,
/// one for RawSpectrumStream) so the two streams never share a handler, connection pool, or socket (ADR-0002).
/// </summary>
public sealed class DeviceHostDualStreamClient : IAsyncDisposable
{
    private static readonly JsonSerializerOptions EvidenceJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly DeviceHostClientTransportOptions _transportOptions;
    private readonly PhoenixResidentSession _session;

    private SocketsHttpHandler? _controlHandler;
    private GrpcChannel? _controlChannel;
    private AsyncDuplexStreamingCall<ControlHostMessage, ControlServerMessage>? _controlCall;
    private CancellationTokenSource? _controlCts;
    private Task? _controlReadTask;
    private Task? _controlWriteTask;
    private Task? _controlStatusPushTask;
    private Task? _controlTelemetryPushTask;
    private Channel<ControlHostMessage>? _controlUrgentOutbound;
    private Channel<ControlHostMessage>? _controlNormalOutbound;
    private Channel<byte>? _statusPushSignal;
    private Channel<byte>? _telemetryPushSignal;

    private SocketsHttpHandler? _spectrumHandler;
    private GrpcChannel? _spectrumChannel;
    private AsyncDuplexStreamingCall<SpectrumHostMessage, SpectrumServerMessage>? _spectrumCall;
    private CancellationTokenSource? _spectrumCts;
    private Task? _spectrumReadTask;
    private Task? _spectrumWriteTask;
    private Channel<SpectrumHostMessage>? _spectrumOutbound;

    public DeviceHostDualStreamClient(
        DeviceHostClientTransportOptions transportOptions,
        PhoenixResidentSession session)
    {
        _transportOptions = transportOptions ?? throw new ArgumentNullException(nameof(transportOptions));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _transportOptions.ValidateOrThrow();
        _session.SetCurrentTransportPermit(false);
    }

    private readonly Lock _bindingLock = new();
    private ActivePermitBinding _permitBinding = new(string.Empty, 0);
    private string? _spectrumBindCorrelationId;
    private bool _spectrumBound;
    private bool _spectrumGateConfirmed;

    public long BoundAccessGeneration { get; private set; }
    public string BoundAccessSessionId => Volatile.Read(ref _permitBinding).AccessSessionId;
    public long BoundAuthorityEpoch => Volatile.Read(ref _permitBinding).AuthorityEpoch;

    private void SetPermitBinding(string accessSessionId, long authorityEpoch)
    {
        var normalizedAccess = accessSessionId ?? string.Empty;
        var normalizedEpoch = authorityEpoch > 0 ? authorityEpoch : 0;
        lock (_bindingLock)
        {
            Volatile.Write(ref _permitBinding, new ActivePermitBinding(normalizedAccess, normalizedEpoch));
        }

        _session.UpdateActivePermitBinding(normalizedAccess, normalizedEpoch);
    }

    private void UpdateBoundAuthorityEpoch(long authorityEpoch)
    {
        var normalizedEpoch = authorityEpoch > 0 ? authorityEpoch : 0;
        string currentAccess;
        lock (_bindingLock)
        {
            currentAccess = _permitBinding.AccessSessionId;
            Volatile.Write(ref _permitBinding, new ActivePermitBinding(currentAccess, normalizedEpoch));
        }

        _session.UpdateActivePermitBinding(currentAccess, normalizedEpoch);
    }

    private void ClearPermitBinding()
    {
        lock (_bindingLock)
        {
            Volatile.Write(ref _permitBinding, new ActivePermitBinding(string.Empty, 0));
        }

        _session.UpdateActivePermitBinding(string.Empty, 0);
    }
    public bool IsControlConnected =>
        _controlCall is not null &&
        _controlCts is { IsCancellationRequested: false } &&
        (_controlReadTask is null || !_controlReadTask.IsCompleted);
    public bool IsSpectrumConnected =>
        _spectrumCall is not null &&
        _spectrumCts is { IsCancellationRequested: false } &&
        (_spectrumReadTask is null || !_spectrumReadTask.IsCompleted);

    public static bool IsPermanentRejection(RejectCode code) => code is
        RejectCode.UnknownHost or
        RejectCode.UnauthenticatedCert or
        RejectCode.CertIdentityMismatch or
        RejectCode.ExtraHostNotAllowed or
        RejectCode.ProtocolIncompatible;

    /// <summary>
    /// Continuously maintains the dual-stream connection to FlowPilot.Server with bounded exponential backoff.
    /// Automatically reconnects after Server disconnect or Server restart so offline-finished scans hand off
    /// remaining spool chunks without restarting DeviceHost. Fails fast on invalid transport configuration or
    /// permanent auth/registration/protocol rejection.
    /// </summary>
    public async Task RunReconnectLoopAsync(
        DeviceHostReconnectOptions? options = null,
        Action<DualStreamConnectResult>? onConnected = null,
        CancellationToken cancellationToken = default)
    {
        var opts = options ?? new DeviceHostReconnectOptions();
        var initialBackoff = opts.InitialBackoff >= TimeSpan.FromMilliseconds(10)
            ? opts.InitialBackoff
            : TimeSpan.FromMilliseconds(10);
        var maxBackoff = opts.MaxBackoff >= initialBackoff
            ? opts.MaxBackoff
            : initialBackoff;
        var currentBackoff = initialBackoff;

        // Always validate transport configuration upfront (never silently downgrade).
        _transportOptions.ValidateOrThrow();

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await ConnectAsync(cancellationToken).ConfigureAwait(false);
                if (result.ControlAccepted && result.SpectrumAccepted)
                {
                    currentBackoff = initialBackoff;
                    onConnected?.Invoke(result);

                    // Stay connected until either stream drops or cancellation is requested.
                    var controlTask = _controlReadTask ?? Task.CompletedTask;
                    var spectrumTask = _spectrumReadTask ?? Task.CompletedTask;
                    var cancelTask = Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    await Task.WhenAny(controlTask, spectrumTask, cancelTask).ConfigureAwait(false);

                    await DisconnectAllAsync().ConfigureAwait(false);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                }
                else
                {
                    await DisconnectAllAsync().ConfigureAwait(false);
                    var failingCode = !result.ControlAccepted ? result.ControlRejectCode : result.SpectrumRejectCode;
                    var failingReason = !result.ControlAccepted
                        ? result.ControlRejectReason ?? $"ControlStream rejected ({failingCode})."
                        : result.SpectrumRejectReason ?? $"RawSpectrumStream rejected ({failingCode}).";

                    if (IsPermanentRejection(failingCode))
                    {
                        throw new DeviceHostPermanentRejectionException(failingCode, failingReason);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await DisconnectAllAsync().ConfigureAwait(false);
                break;
            }
            catch (DeviceHostConfigurationException)
            {
                await DisconnectAllAsync().ConfigureAwait(false);
                throw;
            }
            catch (DeviceHostPermanentRejectionException)
            {
                await DisconnectAllAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception)
            {
                // Transient transport/Server restart error: clean up and retry with bounded exponential backoff.
                await DisconnectAllAsync().ConfigureAwait(false);
            }

            try
            {
                await Task.Delay(currentBackoff, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var nextMs = Math.Min(maxBackoff.TotalMilliseconds, currentBackoff.TotalMilliseconds * 2);
            currentBackoff = TimeSpan.FromMilliseconds(nextMs);
        }
    }

    public static (SocketsHttpHandler Handler, GrpcChannel Channel) CreateIndependentChannel(
        DeviceHostClientTransportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var mode = options.ValidateOrThrow();

        if (mode == DeviceHostTransportMode.Uds)
        {
            var socketPath = Path.GetFullPath(options.UdsSocketPath!);
            var handler = new SocketsHttpHandler
            {
                EnableMultipleHttp2Connections = false,
                PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
                KeepAlivePingDelay = DeviceHostProtocolLimits.HeartbeatInterval,
                KeepAlivePingTimeout = DeviceHostProtocolLimits.HeartbeatLostTimeout,
                ConnectCallback = async (_, cancellationToken) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
            };

            var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
            {
                HttpHandler = handler,
                MaxReceiveMessageSize = DeviceHostProtocolLimits.MaxMessageBytes,
                MaxSendMessageSize = DeviceHostProtocolLimits.MaxMessageBytes,
            });
            return (handler, channel);
        }

        // TCP mTLS mode: mandatory client cert + strict Server CA chain validation.
        if (!File.Exists(options.ClientCertificatePath))
        {
            throw new DeviceHostConfigurationException(
                $"Client certificate file not found: '{options.ClientCertificatePath}'.");
        }

        if (!File.Exists(options.ServerCaCertificatePath))
        {
            throw new DeviceHostConfigurationException(
                $"Server CA certificate file not found: '{options.ServerCaCertificatePath}'.");
        }

        var clientCert = DeviceHostTlsCertificateHelper.LoadCertificateWithKey(
            options.ClientCertificatePath!,
            options.ResolveClientCertificatePassword());
        var serverCaCert = X509CertificateLoader.LoadCertificateFromFile(options.ServerCaCertificatePath!);

        var tlsHandler = new SocketsHttpHandler
        {
            EnableMultipleHttp2Connections = false,
            PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
            KeepAlivePingDelay = DeviceHostProtocolLimits.HeartbeatInterval,
            KeepAlivePingTimeout = DeviceHostProtocolLimits.HeartbeatLostTimeout,
            SslOptions = new SslClientAuthenticationOptions
            {
                ClientCertificates = [clientCert],
                TargetHost = options.ExpectedServerTargetHost ?? options.TcpHost,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    DeviceHostTlsCertificateHelper.ValidateCertificateAgainstCa(
                        cert as X509Certificate2 ?? (cert is not null ? new X509Certificate2(cert) : null),
                        serverCaCert),
            },
        };

        var address = $"https://{options.TcpHost}:{options.TcpPort}";
        var tlsChannel = GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            HttpHandler = tlsHandler,
            MaxReceiveMessageSize = DeviceHostProtocolLimits.MaxMessageBytes,
            MaxSendMessageSize = DeviceHostProtocolLimits.MaxMessageBytes,
        });
        return (tlsHandler, tlsChannel);
    }

    public async Task<DualStreamConnectResult> ConnectAsync(CancellationToken cancellationToken = default)
    {
        await DisconnectAllAsync().ConfigureAwait(false);

        // 1. Establish ControlStream on its own independent handler + channel.
        (_controlHandler, _controlChannel) = CreateIndependentChannel(_transportOptions);
        var controlClient = new DeviceHostBridge.DeviceHostBridgeClient(_controlChannel);
        _controlCts = new CancellationTokenSource();
        _controlCall = controlClient.ControlStream(cancellationToken: _controlCts.Token);

        var hw = _session.HardwareIdentity;
        var initialStatusSnapshot = await BuildProtoStatusSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var hello = new ControlHello
        {
            ProtocolVersion = DeviceHostProtocolVersion.Current,
            DeviceHostId = _transportOptions.DeviceHostId,
            HostSessionId = _session.Store.HostSessionId,
            HostGeneration = _session.Store.HostGeneration,
            ConnectionSessionId = _session.Store.ConnectionSessionId,
            ConnectionGeneration = _session.Store.ConnectionGeneration,
            HardwareIdentity = hw is not null
                ? new HardwareIdentityInfo
                {
                    SerialNumber = hw.SerialNumber,
                    Model = hw.Model,
                    FirmwareVersion = hw.FirmwareVersion,
                    HardwareVersion = hw.HardwareVersion,
                }
                : null,
            HasUnreconciledState = _session.Journal.HasUnreconciledState || _session.RequiresLocalOperatorConfirmation,
            InstrumentConnected = _session.IsConnected,
            StatusSnapshot = initialStatusSnapshot,
        };
        hello.Capabilities.Add("PassiveScan.v1");
        hello.Capabilities.Add("AutoZero.v1");
        foreach (var opId in _session.Store.RecoveredUnknownOperationIds)
        {
            hello.PendingOperationIds.Add(opId);
            hello.LocalUnknownOperationIds.Add(opId);
        }

        await _controlCall.RequestStream.WriteAsync(new ControlHostMessage
        {
            CorrelationId = Guid.NewGuid().ToString("N"),
            Hello = hello,
        }, cancellationToken).ConfigureAwait(false);

        if (!await _controlCall.ResponseStream.MoveNext(cancellationToken).ConfigureAwait(false))
        {
            await DisconnectAllAsync().ConfigureAwait(false);
            return new DualStreamConnectResult(false, RejectCode.Unspecified, "ControlStream closed before Welcome.", false, RejectCode.Unspecified, null, 0);
        }

        var welcomeMsg = _controlCall.ResponseStream.Current;
        if (welcomeMsg.PayloadCase != ControlServerMessage.PayloadOneofCase.Welcome || !welcomeMsg.Welcome.Accepted)
        {
            var code = welcomeMsg.PayloadCase == ControlServerMessage.PayloadOneofCase.Welcome
                ? welcomeMsg.Welcome.RejectCode
                : RejectCode.ProtocolIncompatible;
            var reason = welcomeMsg.PayloadCase == ControlServerMessage.PayloadOneofCase.Welcome && welcomeMsg.Welcome.HasRejectReason
                ? welcomeMsg.Welcome.RejectReason
                : "ControlWelcome rejected.";
            await DisconnectAllAsync().ConfigureAwait(false);
            return new DualStreamConnectResult(false, code, reason, false, RejectCode.Unspecified, null, 0);
        }

        BoundAccessGeneration = welcomeMsg.Welcome.BoundAccessGeneration;
        SetPermitBinding(welcomeMsg.Welcome.BoundAccessSessionId, welcomeMsg.Welcome.AuthorityEpoch);

        var backfilled = false;
        if (welcomeMsg.Welcome.ConfirmedOperationIds.Count > 0)
        {
            DateTimeOffset? welcomeConfirmedAt = welcomeMsg.Welcome.HasLastConfirmedAtUtc &&
                DateTimeOffset.TryParse(welcomeMsg.Welcome.LastConfirmedAtUtc, out var parsedWelcomeTs)
                ? parsedWelcomeTs
                : null;
            await _session.ApplyServerConfirmationBackfillAsync(
                welcomeMsg.Welcome.ConfirmedOperationIds,
                welcomeMsg.Welcome.HasLastConfirmationId ? welcomeMsg.Welcome.LastConfirmationId : null,
                welcomeConfirmedAt,
                cancellationToken).ConfigureAwait(false);
            backfilled = true;
        }

        _controlUrgentOutbound = Channel.CreateBounded<ControlHostMessage>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });
        _controlNormalOutbound = Channel.CreateBounded<ControlHostMessage>(new BoundedChannelOptions(DeviceHostProtocolLimits.PerStreamQueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });
        _statusPushSignal = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
        });
        _telemetryPushSignal = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
        });

        _controlWriteTask = RunControlWriterLoopAsync(_controlCall.RequestStream, _controlUrgentOutbound.Reader, _controlNormalOutbound.Reader, _controlCts.Token);
        _controlReadTask = RunControlReaderLoopAsync(_controlCall.ResponseStream, _controlCts.Token);
        _controlStatusPushTask = RunControlStatusPushLoopAsync(_statusPushSignal.Reader, _controlCts.Token);
        _controlTelemetryPushTask = RunControlTelemetryPushLoopAsync(_telemetryPushSignal.Reader, _controlCts.Token);
        _session.HostEventEmitted += OnSessionHostEventEmitted;
        _session.StatusSnapshotChanged += RequestStatusSnapshotPush;
        _session.TelemetryChanged += RequestTelemetryPush;

        // 2. Establish RawSpectrumStream on its own COMPLETELY INDEPENDENT handler + channel.
        var spectrumResult = await ConnectRawSpectrumStreamInternalAsync(cancellationToken).ConfigureAwait(false);
        if (backfilled)
        {
            RequestStatusSnapshotPush();
        }
        return new DualStreamConnectResult(
            ControlAccepted: true,
            ControlRejectCode: RejectCode.Unspecified,
            ControlRejectReason: null,
            SpectrumAccepted: spectrumResult.Accepted,
            SpectrumRejectCode: spectrumResult.RejectCode,
            SpectrumRejectReason: spectrumResult.RejectReason,
            BoundAccessGeneration: BoundAccessGeneration,
            BoundAccessSessionId: BoundAccessSessionId,
            BoundAuthorityEpoch: BoundAuthorityEpoch);
    }

    public async Task<(bool Accepted, RejectCode RejectCode, string? RejectReason)> ReconnectRawSpectrumStreamOnlyAsync(
        CancellationToken cancellationToken = default)
    {
        await DisconnectSpectrumStreamAsync().ConfigureAwait(false);
        return await ConnectRawSpectrumStreamInternalAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DisconnectSpectrumStreamAsync()
    {
        CloseSpectrumPermit();
        var cts = _spectrumCts;
        _spectrumCts = null;
        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        _spectrumOutbound?.Writer.TryComplete();
        try
        {
            if (_spectrumCall is not null)
            {
                await _spectrumCall.RequestStream.CompleteAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // Ignore shutdown errors.
        }

        if (_spectrumWriteTask is not null)
        {
            try { await _spectrumWriteTask.ConfigureAwait(false); } catch { }
            _spectrumWriteTask = null;
        }

        if (_spectrumReadTask is not null)
        {
            try { await _spectrumReadTask.ConfigureAwait(false); } catch { }
            _spectrumReadTask = null;
        }

        _spectrumCall?.Dispose();
        _spectrumCall = null;
        _spectrumChannel?.Dispose();
        _spectrumChannel = null;
        _spectrumHandler?.Dispose();
        _spectrumHandler = null;
        cts?.Dispose();
    }

    public async Task DisconnectControlStreamAsync()
    {
        CloseSpectrumPermit();
        _session.HostEventEmitted -= OnSessionHostEventEmitted;
        _session.StatusSnapshotChanged -= RequestStatusSnapshotPush;
        _session.TelemetryChanged -= RequestTelemetryPush;
        if (_controlCall is not null)
        {
            _session.SetCanAcceptNewOrdinaryWork(false);
        }

        ClearPermitBinding();
        BoundAccessGeneration = 0;

        var cts = _controlCts;
        _controlCts = null;
        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        _statusPushSignal?.Writer.TryComplete();
        _telemetryPushSignal?.Writer.TryComplete();
        _controlUrgentOutbound?.Writer.TryComplete();
        _controlNormalOutbound?.Writer.TryComplete();
        try
        {
            if (_controlCall is not null)
            {
                await _controlCall.RequestStream.CompleteAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // Ignore shutdown errors.
        }

        if (_controlStatusPushTask is not null)
        {
            try { await _controlStatusPushTask.ConfigureAwait(false); } catch { }
            _controlStatusPushTask = null;
        }

        if (_controlTelemetryPushTask is not null)
        {
            try { await _controlTelemetryPushTask.ConfigureAwait(false); } catch { }
            _controlTelemetryPushTask = null;
        }

        if (_controlWriteTask is not null)
        {
            try { await _controlWriteTask.ConfigureAwait(false); } catch { }
            _controlWriteTask = null;
        }

        if (_controlReadTask is not null)
        {
            try { await _controlReadTask.ConfigureAwait(false); } catch { }
            _controlReadTask = null;
        }

        _controlCall?.Dispose();
        _controlCall = null;
        _controlChannel?.Dispose();
        _controlChannel = null;
        _controlHandler?.Dispose();
        _controlHandler = null;
        cts?.Dispose();
    }

    public async Task DisconnectAllAsync()
    {
        await DisconnectSpectrumStreamAsync().ConfigureAwait(false);
        await DisconnectControlStreamAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAllAsync().ConfigureAwait(false);
    }

    private async Task<(bool Accepted, RejectCode RejectCode, string? RejectReason)> ConnectRawSpectrumStreamInternalAsync(
        CancellationToken cancellationToken)
    {
        (_spectrumHandler, _spectrumChannel) = CreateIndependentChannel(_transportOptions);
        var spectrumClient = new DeviceHostBridge.DeviceHostBridgeClient(_spectrumChannel);
        _spectrumCts = new CancellationTokenSource();
        _spectrumCall = spectrumClient.RawSpectrumStream(cancellationToken: _spectrumCts.Token);
        var bindCorrelationId = Guid.NewGuid().ToString("N");
        lock (_bindingLock)
        {
            _spectrumBindCorrelationId = bindCorrelationId;
        }

        await _spectrumCall.RequestStream.WriteAsync(new SpectrumHostMessage
        {
            CorrelationId = bindCorrelationId,
            Bind = new SpectrumBindRequest
            {
                ProtocolVersion = DeviceHostProtocolVersion.Current,
                DeviceHostId = _transportOptions.DeviceHostId,
                HostSessionId = _session.Store.HostSessionId,
                HostGeneration = _session.Store.HostGeneration,
                AccessGeneration = BoundAccessGeneration,
                AccessSessionId = BoundAccessSessionId,
            },
        }, cancellationToken).ConfigureAwait(false);

        if (!await _spectrumCall.ResponseStream.MoveNext(cancellationToken).ConfigureAwait(false))
        {
            await DisconnectSpectrumStreamAsync().ConfigureAwait(false);
            return (false, RejectCode.Unspecified, "RawSpectrumStream closed before BindResponse.");
        }

        var bindReply = _spectrumCall.ResponseStream.Current;
        if (bindReply.PayloadCase != SpectrumServerMessage.PayloadOneofCase.BindResponse ||
            !bindReply.BindResponse.Accepted)
        {
            var code = bindReply.PayloadCase == SpectrumServerMessage.PayloadOneofCase.BindResponse
                ? bindReply.BindResponse.RejectCode
                : RejectCode.ProtocolIncompatible;
            var reason = bindReply.PayloadCase == SpectrumServerMessage.PayloadOneofCase.BindResponse && bindReply.BindResponse.HasRejectReason
                ? bindReply.BindResponse.RejectReason
                : "SpectrumBindResponse rejected.";
            await DisconnectSpectrumStreamAsync().ConfigureAwait(false);
            return (false, code, reason);
        }

        lock (_bindingLock)
        {
            if (_spectrumBindCorrelationId == bindCorrelationId)
            {
                _spectrumBound = true;
                _session.SetCurrentTransportPermit(_spectrumGateConfirmed);
            }
        }

        _spectrumOutbound = Channel.CreateBounded<SpectrumHostMessage>(new BoundedChannelOptions(DeviceHostProtocolLimits.PerStreamQueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });

        _spectrumWriteTask = RunSpectrumWriterLoopAsync(_spectrumCall.RequestStream, _spectrumOutbound.Reader, _spectrumCts.Token);
        _spectrumReadTask = RunSpectrumReaderLoopAsync(_spectrumCall.ResponseStream, _spectrumCts.Token);
        return (true, RejectCode.Unspecified, null);
    }

    private async Task RunControlReaderLoopAsync(
        IAsyncStreamReader<ControlServerMessage> reader,
        CancellationToken ct)
    {
        var lastTargetChange = Task.CompletedTask;
        try
        {
            while (await reader.MoveNext(ct).ConfigureAwait(false))
            {
                var msg = reader.Current;
                switch (msg.PayloadCase)
                {
                    case ControlServerMessage.PayloadOneofCase.DispatchStop:
                        // Strictly prioritized: run Stop immediately on thread pool without waiting for normal commands.
                        _ = Task.Run(() => HandleDispatchStopAsync(msg.CorrelationId, msg.DispatchStop, ct), ct);
                        break;

                    case ControlServerMessage.PayloadOneofCase.DispatchCommand:
                        _ = Task.Run(() => HandleDispatchCommandAsync(msg.CorrelationId, msg.DispatchCommand, ct), ct);
                        break;

                    case ControlServerMessage.PayloadOneofCase.QueryOperation:
                        _ = Task.Run(() => HandleQueryOperationAsync(msg.CorrelationId, msg.QueryOperation, ct), ct);
                        break;

                    case ControlServerMessage.PayloadOneofCase.GetSessionState:
                        _ = Task.Run(() => HandleGetSessionStateAsync(msg.CorrelationId, ct), ct);
                        break;

                    case ControlServerMessage.PayloadOneofCase.RebuildInstrument:
                        if (msg.RebuildInstrument.Target is not null || msg.RebuildInstrument.ReleaseTarget ||
                            msg.RebuildInstrument.ProbeEndpoint is not null)
                        {
                            lastTargetChange = HandleTargetChangeInOrderAsync(lastTargetChange, msg, ct);
                        }
                        else
                        {
                            _ = Task.Run(() => HandleRebuildInstrumentAsync(msg.CorrelationId, msg.RebuildInstrument, ct), ct);
                        }
                        break;

                    case ControlServerMessage.PayloadOneofCase.GateUpdate:
                        await ApplyGateUpdateAsync(msg.GateUpdate, ct).ConfigureAwait(false);
                        break;

                    case ControlServerMessage.PayloadOneofCase.HeartbeatPing:
                        if (_controlNormalOutbound is not null)
                        {
                            _controlNormalOutbound.Writer.TryWrite(new ControlHostMessage
                            {
                                CorrelationId = msg.CorrelationId,
                                HeartbeatPong = new HeartbeatPong
                                {
                                    Nonce = msg.HeartbeatPing.Nonce,
                                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                                },
                            });
                        }

                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (RpcException)
        {
        }
        finally
        {
            // Server-Host gRPC disconnected: refuse any new ordinary scan while letting an already-authorized
            // active finite-wavelength scan finish locally into SQLite Spool.
            CloseSpectrumPermit();
            ClearPermitBinding();
            _session.SetCanAcceptNewOrdinaryWork(false);
        }
    }

    private async Task ApplyGateUpdateAsync(GateUpdateNotice update, CancellationToken cancellationToken)
    {
        if (update.ConnectionSessionId.Length > 0 &&
            update.ConnectionSessionId != _session.Store.ConnectionSessionId)
        {
            return;
        }

        lock (_bindingLock)
        {
            if (update.CanAcceptNewOrdinaryWork && _spectrumBindCorrelationId != update.SpectrumBindCorrelationId)
            {
                return;
            }

            if (!update.CanAcceptNewOrdinaryWork)
            {
                _spectrumGateConfirmed = false;
                _session.SetCurrentTransportPermit(false);
            }
        }

        UpdateBoundAuthorityEpoch(update.AuthorityEpoch);
        DateTimeOffset? confirmedAt = update.HasConfirmedAtUtc && DateTimeOffset.TryParse(update.ConfirmedAtUtc, out var parsed)
            ? parsed
            : null;
        await _session.ApplyServerGateUpdateAsync(update.CanAcceptNewOrdinaryWork,
            update.HasReason ? update.Reason : null,
            update.ConfirmedOperationIds,
            update.HasConfirmationId ? update.ConfirmationId : null,
            confirmedAt,
            cancellationToken).ConfigureAwait(false);

        lock (_bindingLock)
        {
            if (update.CanAcceptNewOrdinaryWork && _spectrumBindCorrelationId == update.SpectrumBindCorrelationId)
            {
                _spectrumGateConfirmed = true;
                _session.SetCurrentTransportPermit(_spectrumBound);
            }
        }
    }

    private void CloseSpectrumPermit()
    {
        lock (_bindingLock)
        {
            _spectrumBindCorrelationId = null;
            _spectrumBound = false;
            _spectrumGateConfirmed = false;
            _session.SetCurrentTransportPermit(false);
        }
    }

    private void OnSessionHostEventEmitted(string eventType, string operationId, uint observedPoints, string? detail)
    {
        if (eventType is not ("LocalCliStopExecuted" or "LocalControlledStop" or "InstrumentDisconnected"))
        {
            return;
        }

        var notice = new HostEventNotice
        {
            EventType = eventType,
            OperationId = operationId,
            ObservedPoints = observedPoints,
        };
        if (detail is not null)
        {
            notice.Detail = detail;
        }

        _controlUrgentOutbound?.Writer.TryWrite(new ControlHostMessage
        {
            CorrelationId = Guid.NewGuid().ToString("N"),
            EventNotice = notice,
        });
    }

    private async Task HandleDispatchStopAsync(string correlationId, DispatchStopRequest req, CancellationToken ct)
    {
        var result = await _session.DispatchStopAsync(
            req.StopOperationId,
            req.TargetOperationId,
            req.Reason,
            targetHostSessionId: req.HasTargetHostSessionId ? req.TargetHostSessionId : null,
            targetHostGeneration: req.HasTargetHostGeneration ? req.TargetHostGeneration : null,
            cancellationToken: ct).ConfigureAwait(false);
        if (_controlUrgentOutbound is not null)
        {
            var resp = new StopDispatchResponse
            {
                StopOperationId = result.StopOperationId,
                TargetOperationId = result.TargetOperationId,
                Status = (StopDispatchStatus)result.Status,
                EvidenceGap = result.EvidenceGap,
                ObservedPoints = result.ObservedPoints,
            };
            if (result.Detail is not null)
            {
                resp.Detail = result.Detail;
            }

            await _controlUrgentOutbound.Writer.WriteAsync(new ControlHostMessage
            {
                CorrelationId = correlationId,
                StopResponse = resp,
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleDispatchCommandAsync(string correlationId, DispatchCommandRequest req, CancellationToken ct)
    {
        CommandDispatchStatus status;
        OperationExecutionState execState = OperationExecutionState.NotExecuted;
        uint observedPoints = 0;
        string? detail = null;

        var binding = Volatile.Read(ref _permitBinding);
        if (!string.Equals(req.ExpectedHostSessionId, _session.Store.HostSessionId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(binding.AccessSessionId) ||
            !string.Equals(req.ExpectedAccessSessionId, binding.AccessSessionId, StringComparison.Ordinal) ||
            !string.Equals(req.ExpectedConnectionSessionId, _session.Store.ConnectionSessionId, StringComparison.Ordinal) ||
            binding.AuthorityEpoch <= 0 ||
            req.AuthorityEpoch != binding.AuthorityEpoch)
        {
            status = CommandDispatchStatus.StalePermit;
            execState = OperationExecutionState.NotExecuted;
            detail = "Stale scan permit: HostSessionId, ConnectionSessionId, AccessSessionId, or AuthorityEpoch does not match active binding.";
        }
        else if (req.AutoZero is not null && req.PassiveScan is not null)
        {
            status = CommandDispatchStatus.Rejected;
            detail = "DispatchCommandRequest cannot contain both AutoZero and PassiveScan parameters.";
        }
        else if (req.AutoZero is not null)
        {
            if (!string.Equals(req.ActionType, "AutoZero", StringComparison.Ordinal))
            {
                status = CommandDispatchStatus.Rejected;
                detail = $"ActionType '{req.ActionType}' does not match AutoZero payload.";
            }
            else if (TryMapAutoZeroMode(req.AutoZero.Mode) is not { } autoZeroMode)
            {
                status = CommandDispatchStatus.Rejected;
                detail = $"Unsupported AutoZeroMode '{req.AutoZero.Mode}'.";
            }
            else
            {
                var frozenPermit = new FrozenScanPermit(
                    req.ExpectedHostSessionId,
                    req.ExpectedConnectionSessionId,
                    req.ExpectedAccessSessionId,
                    req.AuthorityEpoch);
                var outcome = await _session.DispatchAutoZeroAsync(
                    new AutoZeroDispatchCommand(
                        req.OperationId,
                        req.DeviceCommandId,
                        req.ActionType,
                        req.ActionVersion,
                        req.SemanticDigest,
                        autoZeroMode,
                        ExpectedConnectionSessionId: req.ExpectedConnectionSessionId,
                        FrozenPermit: frozenPermit),
                    ct).ConfigureAwait(false);

                detail = outcome.Detail;
                observedPoints = outcome.Record?.ObservedPoints ?? 0;
                execState = outcome.Record is not null
                    ? (OperationExecutionState)outcome.Record.State
                    : OperationExecutionState.NotExecuted;

                if (outcome.StalePermit)
                {
                    status = CommandDispatchStatus.StalePermit;
                    execState = OperationExecutionState.NotExecuted;
                }
                else if (outcome.InstrumentDisconnected && execState != OperationExecutionState.Unknown)
                {
                    status = CommandDispatchStatus.InstrumentDisconnected;
                }
                else if (outcome.GateRejected)
                {
                    status = CommandDispatchStatus.Rejected;
                    execState = OperationExecutionState.NotExecuted;
                }
                else if (outcome.InstrumentBusy)
                {
                    status = CommandDispatchStatus.InstrumentBusy;
                }
                else
                {
                    status = outcome.JournalOutcome switch
                    {
                        PreInvokeJournalOutcome.Journaled => CommandDispatchStatus.Accepted,
                        PreInvokeJournalOutcome.IdempotentReplay => CommandDispatchStatus.IdempotentReplay,
                        PreInvokeJournalOutcome.SemanticConflict => CommandDispatchStatus.SemanticConflict,
                        PreInvokeJournalOutcome.StaleGeneration => CommandDispatchStatus.StaleGeneration,
                        PreInvokeJournalOutcome.JournalWriteFailed => CommandDispatchStatus.JournalWriteFailed,
                        _ => CommandDispatchStatus.Rejected,
                    };
                }
            }
        }
        else if (req.PassiveScan is null)
        {
            status = CommandDispatchStatus.Rejected;
            detail = "Missing PassiveScan parameters.";
        }
        else
        {
            var frozenPermit = new FrozenScanPermit(
                req.ExpectedHostSessionId,
                req.ExpectedConnectionSessionId,
                req.ExpectedAccessSessionId,
                req.AuthorityEpoch);
            var opticalSetup = req.PassiveScan.OpticalSetup is { } opt
                ? new OpticalSetupOptions(
                    opt.SlitPositionIndex,
                    opt.SlitBandwidthNm,
                    opt.UvLampEnabled,
                    opt.VisibleLampEnabled,
                    opt.HasLampSwitchWavelengthNm ? opt.LampSwitchWavelengthNm : null,
                    opt.MeasurementMode)
                : null;
            var outcome = await _session.DispatchPassiveScanAsync(
                new PassiveScanDispatchCommand(
                    req.OperationId,
                    req.DeviceCommandId,
                    req.ActionType,
                    req.ActionVersion,
                    req.SemanticDigest,
                    ExpectedHostGeneration: null,
                    req.PassiveScan.StartWavelengthNm,
                    req.PassiveScan.EndWavelengthNm,
                    req.PassiveScan.IntervalNm,
                    (PhoenixScanSpeed)req.PassiveScan.ScanSpeedCode,
                    ExpectedConnectionSessionId: req.ExpectedConnectionSessionId,
                    FrozenPermit: frozenPermit,
                    OpticalSetup: opticalSetup,
                    SampleLabel: req.PassiveScan.HasSampleLabel ? req.PassiveScan.SampleLabel : null),
                ct).ConfigureAwait(false);

            detail = outcome.Detail;
            observedPoints = outcome.Record?.ObservedPoints ?? 0;
            execState = outcome.Record is not null
                ? (OperationExecutionState)outcome.Record.State
                : OperationExecutionState.NotExecuted;

            if (outcome.StalePermit)
            {
                status = CommandDispatchStatus.StalePermit;
                execState = OperationExecutionState.NotExecuted;
            }
            else if (outcome.InstrumentDisconnected)
            {
                status = CommandDispatchStatus.InstrumentDisconnected;
            }
            else if (outcome.InsufficientDiskSpace || outcome.GateRejected)
            {
                status = CommandDispatchStatus.Rejected;
                execState = OperationExecutionState.NotExecuted;
            }
            else if (outcome.InstrumentBusy)
            {
                status = CommandDispatchStatus.InstrumentBusy;
            }
            else
            {
                status = outcome.JournalOutcome switch
                {
                    PreInvokeJournalOutcome.Journaled => CommandDispatchStatus.Accepted,
                    PreInvokeJournalOutcome.IdempotentReplay => CommandDispatchStatus.IdempotentReplay,
                    PreInvokeJournalOutcome.SemanticConflict => CommandDispatchStatus.SemanticConflict,
                    PreInvokeJournalOutcome.StaleGeneration => CommandDispatchStatus.StaleGeneration,
                    PreInvokeJournalOutcome.JournalWriteFailed => CommandDispatchStatus.JournalWriteFailed,
                    _ => CommandDispatchStatus.Rejected,
                };
            }
        }

        if (_controlNormalOutbound is not null)
        {
            var resp = new CommandDispatchResponse
            {
                OperationId = req.OperationId,
                DeviceCommandId = req.DeviceCommandId,
                Status = status,
                HostGeneration = _session.Store.HostGeneration,
                ConnectionGeneration = _session.Store.ConnectionGeneration,
                ExecutionState = execState,
                ObservedPoints = observedPoints,
            };
            if (detail is not null)
            {
                resp.Detail = detail;
            }

            await _controlNormalOutbound.Writer.WriteAsync(new ControlHostMessage
            {
                CorrelationId = correlationId,
                CommandResponse = resp,
            }, ct).ConfigureAwait(false);
        }
    }

    private static PhoenixAutoZeroMode? TryMapAutoZeroMode(AutoZeroMode mode) => mode switch
    {
        AutoZeroMode.Sample => PhoenixAutoZeroMode.Sample,
        AutoZeroMode.Percent100 => PhoenixAutoZeroMode.Percent100,
        AutoZeroMode.Percent0 => PhoenixAutoZeroMode.Percent0,
        _ => null,
    };

    private async Task HandleQueryOperationAsync(string correlationId, QueryOperationRequest req, CancellationToken ct)
    {
        var record = await _session.Store.GetOperationAsync(req.OperationId, ct).ConfigureAwait(false);
        var unacked = await _session.Store.CountUnackedSpoolChunksForOperationAsync(req.OperationId, ct).ConfigureAwait(false);

        var resp = new OperationQueryResponse
        {
            OperationId = req.OperationId,
            Found = record is not null,
            HostGeneration = record?.HostGeneration ?? _session.Store.HostGeneration,
            ConnectionGeneration = record?.ConnectionGeneration ?? _session.Store.ConnectionGeneration,
            ExecutionState = record is not null ? (OperationExecutionState)record.State : OperationExecutionState.Unspecified,
            ObservedPoints = record?.ObservedPoints ?? 0,
            UnackedChunkCount = unacked,
            EvidenceGap = record?.EvidenceGap ?? false,
            RequiresRecoveryConfirmation = record is not null &&
                (record.State == JournalExecutionState.Unknown || record.RequiresRecoveryConfirmation),
        };
        if (record is not null)
        {
            resp.DeviceCommandId = record.DeviceCommandId;
            resp.SemanticDigest = record.SemanticDigest;
            if (record.Detail is not null)
            {
                resp.Detail = record.Detail;
            }

            if (!string.IsNullOrWhiteSpace(record.OpticalEvidenceJson))
            {
                var ev = JsonSerializer.Deserialize<OpticalVerificationEvidenceSnapshot>(record.OpticalEvidenceJson, EvidenceJsonOptions);
                if (ev is not null)
                {
                    var protoEv = new OpticalVerificationEvidence
                    {
                        Stage = ev.Stage,
                        SlitApplied = ev.SlitApplied,
                        LampsApplied = ev.LampsApplied,
                        LampSwitchApplied = ev.LampSwitchApplied,
                        SpeedApplied = ev.SpeedApplied,
                        ReadinessVerified = ev.ReadinessVerified,
                        BaselineOrReferenceVerified = ev.BaselineOrReferenceVerified,
                    };
                    if (ev.BlockingReason is not null) protoEv.BlockingReason = ev.BlockingReason;
                    if (ev.VerifiedSlitPositionIndex.HasValue) protoEv.VerifiedSlitPositionIndex = ev.VerifiedSlitPositionIndex.Value;
                    if (ev.VerifiedSlitBandwidthNm.HasValue) protoEv.VerifiedSlitBandwidthNm = ev.VerifiedSlitBandwidthNm.Value;
                    if (ev.VerifiedUvLampEnabled.HasValue) protoEv.VerifiedUvLampEnabled = ev.VerifiedUvLampEnabled.Value;
                    if (ev.VerifiedVisibleLampEnabled.HasValue) protoEv.VerifiedVisibleLampEnabled = ev.VerifiedVisibleLampEnabled.Value;
                    if (ev.VerifiedLampSwitchWavelengthNm.HasValue) protoEv.VerifiedLampSwitchWavelengthNm = ev.VerifiedLampSwitchWavelengthNm.Value;
                    if (ev.VerifiedScanSpeedCode.HasValue) protoEv.VerifiedScanSpeedCode = ev.VerifiedScanSpeedCode.Value;
                    if (ev.ObservedAtUtc.HasValue) protoEv.ObservedAtUtc = ev.ObservedAtUtc.Value.ToString("O", CultureInfo.InvariantCulture);
                    if (ev.UnverifiedFields is { Count: > 0 }) protoEv.UnverifiedFields.AddRange(ev.UnverifiedFields);
                    resp.OpticalEvidence = protoEv;
                }
            }
        }

        if (_controlNormalOutbound is not null)
        {
            await _controlNormalOutbound.Writer.WriteAsync(new ControlHostMessage
            {
                CorrelationId = correlationId,
                QueryResponse = resp,
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleGetSessionStateAsync(string correlationId, CancellationToken ct)
    {
        if (_session.ActiveOperationId is null && _session.IsConnected)
        {
            await _session.ObserveIdleSystemStateAsync(ct).ConfigureAwait(false);
        }

        var snapshot = await BuildProtoStatusSnapshotAsync(ct).ConfigureAwait(false);
        var report = new SessionStateReport
        {
            HostSessionId = _session.Store.HostSessionId,
            HostGeneration = _session.Store.HostGeneration,
            ConnectionSessionId = _session.Store.ConnectionSessionId,
            ConnectionGeneration = _session.Store.ConnectionGeneration,
            AccessGeneration = BoundAccessGeneration,
            AccessSessionId = BoundAccessSessionId,
            InstrumentConnected = _session.IsConnected,
            InstrumentState = snapshot.InstrumentState,
            InstrumentErrorCode = _session.LastObservedErrorCode,
            PendingSpoolChunks = snapshot.PendingSpoolChunks,
            StatusSnapshot = snapshot,
        };
        report.LocalRecoveryOperationIds.AddRange(
            await _session.Store.GetPendingRecoveryOperationIdsAsync(ct).ConfigureAwait(false));
        if (_session.ActiveOperationId is not null)
        {
            report.ActiveOperationId = _session.ActiveOperationId;
        }

        if (_controlNormalOutbound is not null)
        {
            await _controlNormalOutbound.Writer.WriteAsync(new ControlHostMessage
            {
                CorrelationId = correlationId,
                SessionReport = report,
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleTargetChangeInOrderAsync(Task previous, ControlServerMessage message, CancellationToken ct)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        ct.ThrowIfCancellationRequested();
        await HandleRebuildInstrumentAsync(message.CorrelationId, message.RebuildInstrument, ct).ConfigureAwait(false);
    }

    private async Task HandleRebuildInstrumentAsync(
        string correlationId,
        RebuildInstrumentSessionRequest req,
        CancellationToken ct)
    {
        var (outcome, identity) = req.ProbeEndpoint is { } endpoint
            ? await _session.TestConnectionAsync(endpoint, ct).ConfigureAwait(false)
            : (req.Target is not null || req.ReleaseTarget
                ? await _session.ChangeInstrumentTargetAsync(req.Target, req.RecoverTarget, ct).ConfigureAwait(false)
                : await _session.RebuildInstrumentSessionAsync(req.Reason, ct).ConfigureAwait(false), null);
        var snapshot = await BuildProtoStatusSnapshotAsync(ct).ConfigureAwait(false);

        var resp = new RebuildInstrumentSessionResponse
        {
            Accepted = outcome.Accepted,
            Succeeded = outcome.Succeeded,
            ConnectionSessionId = outcome.ConnectionSessionId,
            ConnectionGeneration = outcome.ConnectionGeneration,
            InstrumentLinkState = outcome.InstrumentLinkState,
            StatusSnapshot = snapshot,
        };
        if (outcome.Detail is not null)
        {
            resp.Detail = outcome.Detail;
        }

        if (identity is not null)
        {
            resp.ProbedIdentity = new HardwareIdentityInfo
            {
                Model = identity.Model, SerialNumber = identity.SerialNumber,
                FirmwareVersion = identity.FirmwareVersion, HardwareVersion = identity.HardwareVersion,
            };
        }

        if (_controlNormalOutbound is not null)
        {
            await _controlNormalOutbound.Writer.WriteAsync(new ControlHostMessage
            {
                CorrelationId = correlationId,
                RebuildInstrumentResponse = resp,
            }, ct).ConfigureAwait(false);
        }
    }

    private void RequestStatusSnapshotPush()
    {
        _statusPushSignal?.Writer.TryWrite(1);
    }

    private void RequestTelemetryPush()
    {
        _telemetryPushSignal?.Writer.TryWrite(1);
    }

    private async Task RunControlTelemetryPushLoopAsync(ChannelReader<byte> signalReader, CancellationToken ct)
    {
        try
        {
            await foreach (var _ in signalReader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (_controlNormalOutbound is null)
                {
                    continue;
                }

                var telemetry = _session.LastTelemetry;
                var statusSnapshot = new HostStatusSnapshot
                {
                    HostSessionId = _session.Store.HostSessionId,
                    HostGeneration = _session.Store.HostGeneration,
                    ConnectionSessionId = _session.Store.ConnectionSessionId,
                    ConnectionGeneration = _session.Store.ConnectionGeneration,
                };
                if (_session.SelectedInstrumentId is { } instrumentId)
                {
                    statusSnapshot.SelectedInstrumentId = instrumentId;
                }
                if (_session.IsConnected && telemetry is not null)
                {
                    statusSnapshot.Telemetry = ToProtoTelemetry(telemetry);
                }

                await _controlNormalOutbound.Writer.WriteAsync(new ControlHostMessage
                {
                    CorrelationId = Guid.NewGuid().ToString("N"),
                    EventNotice = new HostEventNotice
                    {
                        EventType = "InstrumentTelemetryUpdated",
                        ObservedPoints = 0,
                        StatusSnapshot = statusSnapshot,
                    },
                }, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ChannelClosedException)
        {
        }
        catch (RpcException)
        {
        }
    }

    private static InstrumentTelemetrySnapshot ToProtoTelemetry(PhoenixInstrumentTelemetrySnapshot telemetry)
    {
        var proto = new InstrumentTelemetrySnapshot
        {
            ObservedAtUtc = telemetry.ObservedAtUtc.ToString("O"),
        };
        if (telemetry.WavelengthNm is { } wl)
        {
            proto.WavelengthNm = wl;
        }
        if (telemetry.SampleAdc is { } sAdc)
        {
            proto.SampleAdc = sAdc;
        }
        if (telemetry.ReferenceAdc is { } rAdc)
        {
            proto.ReferenceAdc = rAdc;
        }
        if (telemetry.SlitWidthNm is { } slit)
        {
            proto.SlitWidthNm = slit;
        }
        if (telemetry.UvLampOn is { } uv)
        {
            proto.UvLampOn = uv;
        }
        if (telemetry.VisibleLampOn is { } vis)
        {
            proto.VisibleLampOn = vis;
        }
        if (telemetry.CellChangerPosition is { } cellPos)
        {
            proto.CellChangerPosition = cellPos;
        }
        if (!string.IsNullOrWhiteSpace(telemetry.CellChangerModel))
        {
            proto.CellChangerModel = telemetry.CellChangerModel;
        }
        if (!string.IsNullOrWhiteSpace(telemetry.MeasurementMode))
        {
            proto.MeasurementMode = telemetry.MeasurementMode;
        }
        return proto;
    }

    private async Task RunControlStatusPushLoopAsync(ChannelReader<byte> signalReader, CancellationToken ct)
    {
        try
        {
            await foreach (var _ in signalReader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (_controlNormalOutbound is null)
                {
                    continue;
                }

                var snapshot = await BuildProtoStatusSnapshotAsync(ct).ConfigureAwait(false);
                var notice = new HostEventNotice
                {
                    EventType = "HostStatusSnapshotChanged",
                    ObservedPoints = 0,
                    StatusSnapshot = snapshot,
                };
                if (snapshot.HasActiveOperationId)
                {
                    notice.OperationId = snapshot.ActiveOperationId;
                }

                await _controlNormalOutbound.Writer.WriteAsync(new ControlHostMessage
                {
                    CorrelationId = Guid.NewGuid().ToString("N"),
                    EventNotice = notice,
                }, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ChannelClosedException)
        {
        }
        catch (RpcException)
        {
        }
    }

    private async Task<HostStatusSnapshot> BuildProtoStatusSnapshotAsync(CancellationToken ct)
    {
        var (eligibility, pendingSpool) = await _session.EvaluateStatusAndSpoolAsync(1, ct).ConfigureAwait(false);
        var hw = _session.HardwareIdentity;
        var snapshot = new HostStatusSnapshot
        {
            HostSessionId = _session.Store.HostSessionId,
            HostGeneration = _session.Store.HostGeneration,
            ConnectionSessionId = _session.Store.ConnectionSessionId,
            ConnectionGeneration = _session.Store.ConnectionGeneration,
            HardwareIdentity = hw is not null
                ? new HardwareIdentityInfo
                {
                    SerialNumber = hw.SerialNumber,
                    Model = hw.Model,
                    FirmwareVersion = hw.FirmwareVersion,
                    HardwareVersion = hw.HardwareVersion,
                }
                : null,
            InstrumentLinkState = eligibility.InstrumentLinkState,
            InstrumentState = _session.IsConnected
                ? (InstrumentStateCode)((int)_session.LastObservedSystemState + 1)
                : InstrumentStateCode.Disconnected,
            CanExecuteNewScan = eligibility.CanExecuteNewScan,
            PendingSpoolChunks = pendingSpool,
        };
        if (_session.IsConnected)
        {
            snapshot.InstrumentErrorCode = _session.LastObservedErrorCode;
        }

        if (_session.ActiveOperationId is { } activeOp)
        {
            snapshot.ActiveOperationId = activeOp;
        }
        if (_session.SelectedInstrumentId is { } instrumentId)
        {
            snapshot.SelectedInstrumentId = instrumentId;
        }
        if (_session.IsConnected && _session.LastTelemetry is { } telemetry)
        {
            snapshot.Telemetry = ToProtoTelemetry(telemetry);
        }

        snapshot.BlockingReasons.AddRange(eligibility.BlockingReasons);
        return snapshot;
    }

    private async Task RunSpectrumReaderLoopAsync(
        IAsyncStreamReader<SpectrumServerMessage> reader,
        CancellationToken ct)
    {
        try
        {
            while (await reader.MoveNext(ct).ConfigureAwait(false))
            {
                var msg = reader.Current;
                switch (msg.PayloadCase)
                {
                    case SpectrumServerMessage.PayloadOneofCase.FetchChunks:
                        await HandleFetchChunksAsync(msg.CorrelationId, msg.FetchChunks, ct).ConfigureAwait(false);
                        break;

                    case SpectrumServerMessage.PayloadOneofCase.AckRange:
                        await HandleAckRangeAsync(msg.CorrelationId, msg.AckRange, ct).ConfigureAwait(false);
                        break;

                    case SpectrumServerMessage.PayloadOneofCase.HeartbeatPing:
                        if (_spectrumOutbound is not null)
                        {
                            _spectrumOutbound.Writer.TryWrite(new SpectrumHostMessage
                            {
                                CorrelationId = msg.CorrelationId,
                                HeartbeatPong = new HeartbeatPong
                                {
                                    Nonce = msg.HeartbeatPing.Nonce,
                                    UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                                },
                            });
                        }

                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (RpcException)
        {
        }
        finally
        {
            CloseSpectrumPermit();
        }
    }

    private async Task HandleFetchChunksAsync(string correlationId, FetchSpoolChunksRequest req, CancellationToken ct)
    {
        var batch = await _session.Store.FetchSpoolChunksAsync(
            req.OperationId,
            req.StreamId,
            req.FromChunkIndex,
            (int)req.MaxChunks,
            (int)req.MaxBytes,
            ct).ConfigureAwait(false);

        var resp = new SpoolChunksResponse
        {
            OperationId = req.OperationId,
            StreamId = req.StreamId,
            HasMore = batch.HasMore,
            TotalUnackedRemaining = batch.TotalUnackedRemaining,
        };
        foreach (var c in batch.Chunks)
        {
            resp.Chunks.Add(new SpoolChunkData
            {
                OperationId = c.OperationId,
                StreamId = c.StreamId,
                ChunkIndex = c.ChunkIndex,
                StartPointIndex = c.StartPointIndex,
                PointCount = c.PointCount,
                Payload = ByteString.CopyFrom(c.Payload),
                ChunkDigest = c.ChunkDigest,
                IsFinalChunk = c.IsFinalChunk,
            });
        }

        if (_spectrumOutbound is not null)
        {
            await _spectrumOutbound.Writer.WriteAsync(new SpectrumHostMessage
            {
                CorrelationId = correlationId,
                ChunksResponse = resp,
            }, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleAckRangeAsync(string correlationId, AckSpoolRangeRequest req, CancellationToken ct)
    {
        var deleted = await _session.Store.AckSpoolRangeAsync(
            req.OperationId,
            req.StreamId,
            req.FromChunkIndex,
            req.ToChunkIndexInclusive,
            ct).ConfigureAwait(false);

        if (_spectrumOutbound is not null)
        {
            await _spectrumOutbound.Writer.WriteAsync(new SpectrumHostMessage
            {
                CorrelationId = correlationId,
                AckResponse = new AckSpoolRangeResponse
                {
                    OperationId = req.OperationId,
                    StreamId = req.StreamId,
                    Accepted = true,
                    DeletedCount = deleted,
                },
            }, ct).ConfigureAwait(false);
        }

        RequestStatusSnapshotPush();
    }

    private static async Task RunControlWriterLoopAsync(
        IClientStreamWriter<ControlHostMessage> writer,
        ChannelReader<ControlHostMessage> urgentReader,
        ChannelReader<ControlHostMessage> normalReader,
        CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                while (urgentReader.TryRead(out var urgent))
                {
                    await writer.WriteAsync(urgent, ct).ConfigureAwait(false);
                }

                if (normalReader.TryRead(out var normal))
                {
                    await writer.WriteAsync(normal, ct).ConfigureAwait(false);
                    continue;
                }

                var uWait = urgentReader.WaitToReadAsync(ct).AsTask();
                var nWait = normalReader.WaitToReadAsync(ct).AsTask();
                var done = await Task.WhenAny(uWait, nWait).ConfigureAwait(false);
                if (done == uWait && !await uWait.ConfigureAwait(false) && normalReader.Completion.IsCompleted)
                {
                    break;
                }

                if (done == nWait && !await nWait.ConfigureAwait(false) && urgentReader.Completion.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (RpcException)
        {
        }
    }

    private async Task RunSpectrumWriterLoopAsync(
        IClientStreamWriter<SpectrumHostMessage> writer,
        ChannelReader<SpectrumHostMessage> reader,
        CancellationToken ct)
    {
        try
        {
            await foreach (var msg in reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await writer.WriteAsync(msg, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (RpcException)
        {
        }
        finally
        {
            CloseSpectrumPermit();
        }
    }
}
