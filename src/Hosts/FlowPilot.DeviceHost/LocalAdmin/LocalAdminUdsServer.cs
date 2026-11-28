using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.HostRuntime;

namespace FlowPilot.DeviceHost.LocalAdmin;

/// <summary>
/// Local-only Unix Domain Socket endpoint hosted inside DeviceHost's controlled runtime directory.
/// Exposes ONLY read-only session/operation query and safe Stop bound to stable StopOperationId/TargetOperationId.
/// Never exposes TCP, never allows starting scans, never clears Unknown, and never bypasses recovery gates.
/// </summary>
public sealed class LocalAdminUdsServer : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly PhoenixResidentSession _session;
    private readonly Socket _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;

    private LocalAdminUdsServer(string socketPath, PhoenixResidentSession session, Socket listener)
    {
        SocketPath = socketPath;
        _session = session;
        _listener = listener;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);
    }

    public string SocketPath { get; }

    public static LocalAdminUdsServer Start(
        ISingleInstanceLock heldLock,
        string socketPath,
        PhoenixResidentSession session)
    {
        ArgumentNullException.ThrowIfNull(heldLock);
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);
        ArgumentNullException.ThrowIfNull(session);

        if (!SingleInstanceLockIdentity.IsDeviceHostLockName(heldLock.LockName))
        {
            throw new InvalidOperationException(
                $"Cannot start LocalAdminUdsServer without a valid DeviceHost single-instance lock (got '{heldLock.LockName}').");
        }

        var fullPath = Path.GetFullPath(socketPath);
        LocalDirectoryPermissionGuard.EnsureSecureDirectory(fullPath);

        // Safely clean up DeviceHost's OWN stale admin UDS socket (never touching Server's UDS socket)
        // ONLY after verifying held single-instance lock and ensuring target is not a regular file/dir/symlink.
        CleanupOwnStaleAdminSocket(fullPath);

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(fullPath));
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                File.SetUnixFileMode(fullPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            listener.Listen(backlog: 8);
            return new LocalAdminUdsServer(fullPath, session, listener);
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            _listener.Close();
            _listener.Dispose();
        }
        catch
        {
            // Ignore shutdown errors.
        }

        try
        {
            await _acceptLoop.ConfigureAwait(false);
        }
        catch
        {
            // Ignore shutdown errors.
        }

        try
        {
            if (File.Exists(SocketPath))
            {
                File.Delete(SocketPath);
            }
        }
        catch
        {
            // Best-effort cleanup of own socket file on clean shutdown.
        }

        _cts.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(Socket client, CancellationToken ct)
    {
        using (client)
        await using (var stream = new NetworkStream(client, ownsSocket: false))
        using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true))
        await using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true))
        {
            try
            {
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(TimeSpan.FromSeconds(10));

                var line = await reader.ReadLineAsync(reqCts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(line))
                {
                    return;
                }

                LocalAdminRequest? request;
                try
                {
                    request = JsonSerializer.Deserialize<LocalAdminRequest>(line, JsonOptions);
                }
                catch (JsonException ex)
                {
                    await WriteResponseAsync(writer, new LocalAdminResponse(false, "INVALID_JSON", ex.Message), reqCts.Token).ConfigureAwait(false);
                    return;
                }

                if (request is null || string.IsNullOrWhiteSpace(request.Action))
                {
                    await WriteResponseAsync(writer, new LocalAdminResponse(false, "INVALID_REQUEST", "Action is required ('query' or 'stop')."), reqCts.Token).ConfigureAwait(false);
                    return;
                }

                var response = request.Action.ToLowerInvariant() switch
                {
                    "query" => await HandleQueryAsync(request, reqCts.Token).ConfigureAwait(false),
                    "stop" => await HandleStopAsync(request, reqCts.Token).ConfigureAwait(false),
                    _ => new LocalAdminResponse(
                        false,
                        "UNSUPPORTED_ACTION",
                        $"Action '{request.Action}' is forbidden on the local UDS admin endpoint. Only 'query' and 'stop' are permitted."),
                };

                await WriteResponseAsync(writer, response, reqCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort client handling.
            }
        }
    }

    private async Task<LocalAdminResponse> HandleQueryAsync(LocalAdminRequest request, CancellationToken ct)
    {
        var sessionInfo = await BuildSessionInfoAsync(ct).ConfigureAwait(false);
        var queryOpId = !string.IsNullOrWhiteSpace(request.OperationId)
            ? request.OperationId.Trim()
            : _session.ActiveOperationId;

        LocalAdminOperationInfo? opInfo = null;
        if (!string.IsNullOrWhiteSpace(queryOpId))
        {
            var record = await _session.Journal.GetOperationAsync(queryOpId, ct).ConfigureAwait(false);
            var unacked = await _session.Spool.CountUnackedSpoolChunksForOperationAsync(queryOpId, ct).ConfigureAwait(false);
            opInfo = record is not null
                ? new LocalAdminOperationInfo(
                    record.OperationId,
                    Found: true,
                    record.DeviceCommandId,
                    record.HostGeneration,
                    record.ConnectionGeneration,
                    record.State.ToString(),
                    record.ObservedPoints,
                    unacked,
                    record.EvidenceGap,
                    record.Detail)
                : new LocalAdminOperationInfo(
                    queryOpId,
                    Found: false,
                    null,
                    _session.Journal.HostGeneration,
                    _session.Journal.ConnectionGeneration,
                    "NotFound",
                    0,
                    0,
                    false,
                    $"Operation '{queryOpId}' not found in DeviceHost journal.");
        }

        return new LocalAdminResponse(
            Succeeded: true,
            Session: sessionInfo,
            Operation: opInfo);
    }

    private async Task<LocalAdminResponse> HandleStopAsync(LocalAdminRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.TargetOperationId))
        {
            return new LocalAdminResponse(false, "MISSING_TARGET_OPERATION_ID", "targetOperationId is required for stop.");
        }

        if (string.IsNullOrWhiteSpace(request.StopOperationId))
        {
            return new LocalAdminResponse(false, "MISSING_STOP_OPERATION_ID", "stopOperationId is required for stop.");
        }

        var origin = request.TechnicalOrigin ?? new LocalAdminTechnicalOrigin(
            LocalUser: Environment.UserName,
            CallerPid: 0,
            MachineName: Environment.MachineName,
            CliCommand: "cli stop",
            TimestampUtc: DateTimeOffset.UtcNow);

        var reason = string.IsNullOrWhiteSpace(request.Reason)
            ? "Local CLI safe stop"
            : request.Reason.Trim();

        var stopResult = await _session.DispatchStopAsync(
            stopOperationId: request.StopOperationId.Trim(),
            targetOperationId: request.TargetOperationId.Trim(),
            reason: reason,
            targetHostSessionId: request.TargetHostSessionId,
            technicalOriginSummary: origin.ToSummaryString(),
            cancellationToken: ct).ConfigureAwait(false);

        if (stopResult.Status == StopExecutionStatus.TargetNotFound)
        {
            var sessionInfo = await BuildSessionInfoAsync(ct).ConfigureAwait(false);
            return new LocalAdminResponse(
                Succeeded: false,
                ErrorCode: "TARGET_NOT_VERIFIED",
                ErrorMessage: stopResult.Detail ?? "Target operation or session could not be verified.",
                Session: sessionInfo,
                StopResult: new LocalAdminStopInfo(
                    stopResult.StopOperationId,
                    stopResult.TargetOperationId,
                    stopResult.Status.ToString(),
                    stopResult.EvidenceGap,
                    stopResult.ObservedPoints,
                    RecoveryGateTriggered: false,
                    stopResult.Detail));
        }

        // Best-effort record technical origin (explicitly NOT product Audit Trail / e-signature).
        try
        {
            await _session.Journal.RecordLocalCliInterventionAsync(
                new LocalCliInterventionRecord(
                    InterventionId: 0,
                    StopOperationId: stopResult.StopOperationId,
                    TargetOperationId: stopResult.TargetOperationId,
                    Action: "LocalCliStop",
                    Reason: reason,
                    LocalUser: origin.LocalUser,
                    CallerPid: origin.CallerPid,
                    MachineName: origin.MachineName,
                    RecordedUtc: origin.TimestampUtc),
                ct).ConfigureAwait(false);
        }
        catch
        {
            // Technical origin recording is best-effort.
        }

        // Trigger measurement recovery confirmation gate on both DeviceHost (durable) and Server (live/on-reconnect).
        var gateReason = $"Local CLI stop '{stopResult.StopOperationId}' targeted '{stopResult.TargetOperationId}' ({origin.ToSummaryString()}).";
        try
        {
            await _session.Journal.MarkRequiresRecoveryConfirmationAsync(gateReason, ct).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort under degraded storage.
        }

        _session.SetCanAcceptNewOrdinaryWork(false);
        _session.NotifyLocalCliStopExecuted(stopResult.TargetOperationId, stopResult.ObservedPoints, gateReason);

        var updatedSession = await BuildSessionInfoAsync(ct).ConfigureAwait(false);
        return new LocalAdminResponse(
            Succeeded: stopResult.Status is StopExecutionStatus.Stopped or StopExecutionStatus.StopLogDegradedStopped or StopExecutionStatus.AlreadyCompleted or StopExecutionStatus.TimedOutIsolated,
            ErrorCode: stopResult.Status == StopExecutionStatus.Failed ? "STOP_FAILED" : null,
            ErrorMessage: stopResult.Status == StopExecutionStatus.Failed ? stopResult.Detail : null,
            Session: updatedSession,
            StopResult: new LocalAdminStopInfo(
                stopResult.StopOperationId,
                stopResult.TargetOperationId,
                stopResult.Status.ToString(),
                stopResult.EvidenceGap,
                stopResult.ObservedPoints,
                RecoveryGateTriggered: true,
                stopResult.Detail));
    }

    private async Task<LocalAdminSessionInfo> BuildSessionInfoAsync(CancellationToken ct)
    {
        var (eligibility, pendingChunks) = await _session.EvaluateStatusAndSpoolAsync(1, ct).ConfigureAwait(false);
        var reasons = eligibility.BlockingReasons
            .Select(r => new LocalAdminBlockingReason(
                HostExecutionEligibility.FormatBlockingReasonCode(r.Code),
                r.Summary,
                r.NextStep))
            .ToArray();

        return new LocalAdminSessionInfo(
            HostSessionId: _session.Journal.HostSessionId,
            HostGeneration: _session.Journal.HostGeneration,
            ConnectionSessionId: _session.Journal.ConnectionSessionId,
            ConnectionGeneration: _session.Journal.ConnectionGeneration,
            InstrumentConnected: _session.IsConnected,
            InstrumentLinkState: HostExecutionEligibility.FormatLinkStateCode(eligibility.InstrumentLinkState),
            InstrumentState: _session.IsConnected ? _session.LastObservedSystemState.ToString() : "Disconnected",
            CanAcceptNewOrdinaryWork: _session.CanAcceptNewOrdinaryWork,
            CanExecuteNewScan: eligibility.CanExecuteNewScan,
            HasUnreconciledState: _session.Journal.HasUnreconciledState,
            ActiveOperationId: _session.ActiveOperationId,
            PendingSpoolChunks: pendingChunks,
            BlockingReasons: reasons);
    }

    private static async Task WriteResponseAsync(StreamWriter writer, LocalAdminResponse response, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(response, JsonOptions);
        await writer.WriteLineAsync(json.AsMemory(), ct).ConfigureAwait(false);
        await writer.FlushAsync(ct).ConfigureAwait(false);
    }

    private static void CleanupOwnStaleAdminSocket(string fullPath)
    {
        if (Directory.Exists(fullPath))
        {
            throw new InvalidOperationException($"Local admin UDS path '{fullPath}' is a directory.");
        }

        if (!File.Exists(fullPath))
        {
            return;
        }

        var info = new FileInfo(fullPath);
        if (info.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Refusing to unlink symlink at local admin UDS path '{fullPath}'.");
        }

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            // Only remove if zero-length stale socket node (regular non-empty files are never deleted).
            if (info.Length > 0)
            {
                throw new InvalidOperationException($"Refusing to unlink non-socket regular file at '{fullPath}'.");
            }
        }

        File.Delete(fullPath);
    }
}
