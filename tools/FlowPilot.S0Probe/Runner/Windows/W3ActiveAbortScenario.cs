using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Tracing;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Runner.Windows;

public static class W3ActiveAbortScenario
{
    private static readonly byte[] CancelScanPassivePayload =
    [
        PhoenixCommandIds.ScanPassive.Command,
        PhoenixCommandIds.ScanPassive.SubCommand,
    ];

    public static async Task<ProbeWindowResult> ExecuteAsync(
        PhoenixProbeClient client,
        ProbeTraceLogger tracer,
        S0ProbeOptions options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var startTs = timeProvider.GetTimestamp();
        var notes = new List<string>();
        var allLogoutsSucceeded = true;

        var (w3aStart, w3aEnd, w3aInterval) = ResolveW3aRange(options);
        var (w3bStart, w3bEnd, w3bInterval) = ResolveW3bRange(options);

        W3aMidScanAbortMetrics w3a;
        var w3aUnclosedStop = false;
        if (options.EnableW3aMidScanAbort)
        {
            (w3a, var w3aLogout) = await ExecuteW3aAsync(
                client,
                options,
                w3aStart,
                w3aEnd,
                w3aInterval,
                timeProvider,
                notes,
                cancellationToken).ConfigureAwait(false);
            allLogoutsSucceeded &= w3aLogout;

            w3aUnclosedStop = !w3a.CancelReceipt.SuccessReceived
                || w3a.DrainClosure is not (W3DrainClosureKind.CompletedWithSuccess or W3DrainClosureKind.ClearedWithInvalidParameter or W3DrainClosureKind.ClearedWithCommandNotExecuted)
                || w3a.PostStopSystemState != PhoenixSystemState.Idle
                || !w3aLogout;
        }
        else
        {
            w3a = W3aMidScanAbortMetrics.CreateSkipped(w3aStart, w3aEnd, w3aInterval);
            notes.Add("W3a (Mid-Scan Active Abort) was disabled by configuration.");
        }

        // If W3a left an unclosed stop (e.g. CancelStop timed out or device stayed Busy),
        // isolate the stale TCP connection and verify Idle on a fresh connection before any further scan.
        PhoenixProbeClient? recoveryClient = null;
        var safeToContinueAfterW3a = true;
        try
        {
            if (w3aUnclosedStop)
            {
                if (client.IsConnected)
                {
                    await client.DisconnectAbruptlyAsync("w3a-unclosed-stop-isolation").ConfigureAwait(false);
                }

                notes.Add("W3a did not close stop cleanly; abruptly disconnected stale connection to isolate late-stop frames before any further scan.");

                if (options.EnableW3bNaturalCompletionRace || options.EnableW3cLateStop)
                {
                    recoveryClient = new PhoenixProbeClient(tracer, "conn-w3-recovery", "W3a", options.CommandTimeout);
                    try
                    {
                        await recoveryClient.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);
                        var recoveryState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(recoveryClient, timeProvider, cancellationToken).ConfigureAwait(false);
                        if (recoveryState == PhoenixSystemState.Idle)
                        {
                            notes.Add("W3a isolation reconnect confirmed GetSysState=Idle on conn-w3-recovery; safe to proceed on fresh connection.");
                        }
                        else
                        {
                            safeToContinueAfterW3a = false;
                            notes.Add($"W3a isolation reconnect did not confirm Idle (observed: {recoveryState?.ToString() ?? "Unknown"}); skipping subsequent W3 sub-scenarios.");
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                    {
                        safeToContinueAfterW3a = false;
                        notes.Add($"W3a isolation reconnect failed ({ex.GetType().Name}: {ex.Message}); skipping subsequent W3 sub-scenarios.");
                    }
                }
            }
            else if (options.TargetType == ProbeTargetType.RealHardware
                && options.EnableW3aMidScanAbort
                && (options.EnableW3bNaturalCompletionRace || options.EnableW3cLateStop))
            {
                // Real hardware closes the TCP connection after UserLogin(Logout); open a fresh connection for W3b/W3c.
                if (client.IsConnected)
                {
                    await client.DisconnectGracefullyAsync("w3a-post-logout-reconnect").ConfigureAwait(false);
                }

                recoveryClient = new PhoenixProbeClient(tracer, "conn-w3b", "W3b", options.CommandTimeout);
                try
                {
                    await recoveryClient.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    safeToContinueAfterW3a = false;
                    notes.Add($"W3b fresh TCP connect after W3a logout failed ({ex.GetType().Name}: {ex.Message}); skipping subsequent W3 sub-scenarios.");
                }
            }

            var w3bClient = recoveryClient ?? client;

            W3bNaturalCompletionRaceMetrics w3b;
            var safeToContinueAfterW3b = safeToContinueAfterW3a;
            if (!options.EnableW3bNaturalCompletionRace)
            {
                w3b = W3bNaturalCompletionRaceMetrics.CreateSkipped(w3bStart, w3bEnd, w3bInterval);
                notes.Add("W3b (Natural Completion Race) was disabled by configuration.");
            }
            else if (!safeToContinueAfterW3a)
            {
                w3b = W3bNaturalCompletionRaceMetrics.CreateSkipped(w3bStart, w3bEnd, w3bInterval);
                notes.Add("W3b skipped because instrument did not confirm Idle after W3a unclosed-stop isolation.");
            }
            else
            {
                (w3b, var w3bLogout) = await ExecuteW3bAsync(
                    w3bClient,
                    options,
                    w3bStart,
                    w3bEnd,
                    w3bInterval,
                    timeProvider,
                    notes,
                    cancellationToken).ConfigureAwait(false);
                allLogoutsSucceeded &= w3bLogout;

                var w3bUnclosedStop = w3b.CancelReceipt.TimedOut
                    || w3b.CancelReceipt.FinalResponseType is null
                    || w3b.DrainClosure is not (W3DrainClosureKind.CompletedWithSuccess or W3DrainClosureKind.ClearedWithInvalidParameter or W3DrainClosureKind.ClearedWithCommandNotExecuted)
                    || w3b.PostStopSystemState != PhoenixSystemState.Idle
                    || !w3bLogout;

                if (w3bUnclosedStop)
                {
                    if (w3bClient.IsConnected)
                    {
                        await w3bClient.DisconnectAbruptlyAsync("w3b-unclosed-stop-isolation").ConfigureAwait(false);
                    }

                    notes.Add("W3b did not close stop cleanly; abruptly disconnected stale connection to isolate late-stop frames before any further scan.");

                    if (options.EnableW3cLateStop)
                    {
                        await using var w3bRecoveryClient = new PhoenixProbeClient(tracer, "conn-w3b-recovery", "W3b", options.CommandTimeout);
                        try
                        {
                            await w3bRecoveryClient.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);
                            var w3bRecoveryState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(w3bRecoveryClient, timeProvider, cancellationToken).ConfigureAwait(false);
                            if (w3bRecoveryState == PhoenixSystemState.Idle)
                            {
                                notes.Add("W3b isolation reconnect confirmed GetSysState=Idle on conn-w3b-recovery.");
                            }
                            else
                            {
                                safeToContinueAfterW3b = false;
                                notes.Add($"W3b isolation reconnect did not confirm Idle (observed: {w3bRecoveryState?.ToString() ?? "Unknown"}); skipping W3c.");
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                        {
                            safeToContinueAfterW3b = false;
                            notes.Add($"W3b isolation reconnect failed ({ex.GetType().Name}: {ex.Message}); skipping W3c.");
                        }
                        finally
                        {
                            if (w3bRecoveryClient.IsConnected)
                            {
                                await w3bRecoveryClient.DisconnectGracefullyAsync("w3b-recovery-complete").ConfigureAwait(false);
                            }
                        }
                    }
                }
            }

            W3cLateStopIsolationMetrics w3c;
            if (!options.EnableW3cLateStop)
            {
                w3c = W3cLateStopIsolationMetrics.CreateSkipped();
                notes.Add("W3c (Late Stop Disconnect Isolation) skipped (optional switch not enabled).");
            }
            else if (!safeToContinueAfterW3b)
            {
                w3c = W3cLateStopIsolationMetrics.CreateSkipped();
                notes.Add("W3c skipped because instrument did not confirm Idle after prior unclosed-stop isolation.");
            }
            else
            {
                (w3c, var w3cLogout) = await ExecuteW3cAsync(
                    tracer,
                    options,
                    w3aStart,
                    w3aEnd,
                    w3aInterval,
                    timeProvider,
                    notes,
                    cancellationToken).ConfigureAwait(false);
                allLogoutsSucceeded &= w3cLogout;
            }

            var metrics = new W3ActiveAbortMetrics(w3a, w3b, w3c, allLogoutsSucceeded);
            var failures = new List<string>();
            if (w3a.Executed && !w3a.Passed)
            {
                failures.Add($"W3a failed: {w3a.FailureReason ?? "Safe stop minimum evidence not satisfied."}");
            }

            if (w3b.Executed && !w3b.Passed)
            {
                failures.Add($"W3b failed: {w3b.FailureReason ?? "Natural completion race verification failed."}");
            }

            if (w3c.Executed && !w3c.Passed)
            {
                failures.Add($"W3c failed: {w3c.FailureReason ?? "Late-stop isolation verification failed."}");
            }

            var verdict = failures.Count == 0 ? ProbeWindowVerdict.Passed : ProbeWindowVerdict.Failed;
            return new ProbeWindowResult(
                WindowId: "W3",
                Verdict: verdict,
                ElapsedMs: Math.Round(timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3),
                W1Metrics: null,
                Notes: notes,
                FailureReason: failures.Count > 0 ? string.Join(" ", failures) : null,
                W3Metrics: metrics);
        }
        finally
        {
            if (recoveryClient is not null)
            {
                if (recoveryClient.IsConnected)
                {
                    await recoveryClient.DisconnectGracefullyAsync("w3-recovery-complete").ConfigureAwait(false);
                }

                await recoveryClient.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    internal static (float StartNm, float EndNm, float IntervalNm) ResolveW3aRange(S0ProbeOptions options)
        => (
            options.W3aStartWavelengthNm ?? options.StartWavelengthNm,
            options.W3aEndWavelengthNm ?? options.EndWavelengthNm,
            options.W3aIntervalNm ?? options.IntervalNm);

    internal static (float StartNm, float EndNm, float IntervalNm) ResolveW3bRange(S0ProbeOptions options)
    {
        var interval = options.W3bIntervalNm ?? options.IntervalNm;
        var start = options.W3bStartWavelengthNm ?? options.StartWavelengthNm;
        var defaultEnd = MathF.Max(options.EndWavelengthNm, start - (interval * 5f));
        var end = options.W3bEndWavelengthNm ?? defaultEnd;
        return (start, end, interval);
    }

    private static async Task<(W3aMidScanAbortMetrics Metrics, bool LogoutSucceeded)> ExecuteW3aAsync(
        PhoenixProbeClient client,
        S0ProbeOptions options,
        float startNm,
        float endNm,
        float intervalNm,
        TimeProvider timeProvider,
        List<string> notes,
        CancellationToken cancellationToken)
    {
        client.CurrentWindow = "W3a";
        var grid = WavelengthGridSpec.FromRange(startNm, endNm, intervalNm);
        var expectedCount = grid.ExpectedCount;
        var pointsByIndex = new Dictionary<uint, WavelengthPoint>(expectedCount);
        var loggedIn = false;
        var logoutSucceeded = false;

        try
        {
            var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, options.AuthKey, options.UserName);
            var loginEx = await client.SendCommandAsync(PhoenixCommandIds.UserLogin, loginPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!loginEx.Succeeded || loginEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return (new W3aMidScanAbortMetrics(
                    Executed: true,
                    Skipped: false,
                    Passed: false,
                    StartWavelengthNm: startNm,
                    EndWavelengthNm: endNm,
                    IntervalNm: intervalNm,
                    ExpectedPointCount: expectedCount,
                    PointsBeforeCancel: 0,
                    TotalObservedPointCount: 0,
                    CancelReceipt: W3CancelReceipt.NotSent,
                    DrainClosure: W3DrainClosureKind.NotAttempted,
                    DrainReadCount: 0,
                    PostStopSystemState: null,
                    SafeStopMinimumEvidenceSatisfied: false,
                    PhysicalOutcome: W3PhysicalOutcome.Unknown,
                    FailureReason: $"UserLogin failed: {loginEx.ErrorDetail ?? loginEx.Response?.ResponseType.ToString()}"), false);
            }

            loggedIn = true;

            if (options.ScanSpeed is { } targetSpeed)
            {
                var speedEx = await client.SendCommandAsync(
                    PhoenixCommandIds.SetScanSpeed,
                    [(byte)targetSpeed],
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!speedEx.Succeeded || speedEx.Response!.ResponseType != PhoenixResponseType.Success)
                {
                    return (new W3aMidScanAbortMetrics(
                        Executed: true,
                        Skipped: false,
                        Passed: false,
                        StartWavelengthNm: startNm,
                        EndWavelengthNm: endNm,
                        IntervalNm: intervalNm,
                        ExpectedPointCount: expectedCount,
                        PointsBeforeCancel: 0,
                        TotalObservedPointCount: 0,
                        CancelReceipt: W3CancelReceipt.NotSent,
                        DrainClosure: W3DrainClosureKind.NotAttempted,
                        DrainReadCount: 0,
                        PostStopSystemState: null,
                        SafeStopMinimumEvidenceSatisfied: false,
                        PhysicalOutcome: W3PhysicalOutcome.Unknown,
                        FailureReason: $"SetScanSpeed({targetSpeed}) failed: {speedEx.ErrorDetail ?? speedEx.Response?.ResponseType.ToString()}"), false);
                }
            }

            var scanPayload = PhoenixPayloadCodec.EncodeScanRangeRequest(startNm, endNm, intervalNm);
            var startEx = await client.SendCommandAsync(PhoenixCommandIds.ScanPassive, scanPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!startEx.Succeeded || startEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return (new W3aMidScanAbortMetrics(
                    Executed: true,
                    Skipped: false,
                    Passed: false,
                    StartWavelengthNm: startNm,
                    EndWavelengthNm: endNm,
                    IntervalNm: intervalNm,
                    ExpectedPointCount: expectedCount,
                    PointsBeforeCancel: 0,
                    TotalObservedPointCount: 0,
                    CancelReceipt: W3CancelReceipt.NotSent,
                    DrainClosure: W3DrainClosureKind.NotAttempted,
                    DrainReadCount: 0,
                    PostStopSystemState: null,
                    SafeStopMinimumEvidenceSatisfied: false,
                    PhysicalOutcome: W3PhysicalOutcome.Unknown,
                    FailureReason: $"ScanPassive start failed: {startEx.ErrorDetail ?? startEx.Response?.ResponseType.ToString()}"), false);
            }

            // 1. Read first valid batch of points before issuing CancelStop
            uint nextIndex = 0;
            var initialReadCompletedScan = false;
            var initialReadDeadline = timeProvider.GetUtcNow() + options.ScanTimeout;
            while (pointsByIndex.Count == 0 && timeProvider.GetUtcNow() < initialReadDeadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var readEx = await client.SendCommandAsync(
                    PhoenixCommandIds.ScanPassiveRead,
                    PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (!readEx.Succeeded || readEx.Response is null)
                {
                    break;
                }

                var rt = readEx.Response.ResponseType;
                if (rt is PhoenixResponseType.MoreData or PhoenixResponseType.Success)
                {
                    var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readEx.Response.Data);
                    for (var i = 0; i < decoded.Points.Count; i++)
                    {
                        pointsByIndex[decoded.StartIndex + (uint)i] = decoded.Points[i];
                    }

                    if (decoded.Points.Count > 0)
                    {
                        nextIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                    }

                    if (rt == PhoenixResponseType.Success)
                    {
                        initialReadCompletedScan = true;
                        break;
                    }

                    if (decoded.Points.Count == 0)
                    {
                        await Task.Delay(options.PollInterval, timeProvider, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    break;
                }
            }

            var pointsBeforeCancel = pointsByIndex.Count;

            // 2. Send CancelStop and capture transport Ack + two-phase MoreData -> Success
            var cancelReceipt = await SendCancelStopAsync(client, options.W3CancelTimeout ?? options.CommandTimeout, timeProvider, cancellationToken).ConfigureAwait(false);

            // 3. Bounded drain of passive scan stream (supporting both Success and InvalidParameter closure)
            W3DrainClosureKind drainClosure;
            var drainReads = 0;
            if (initialReadCompletedScan)
            {
                drainClosure = W3DrainClosureKind.CompletedWithSuccess;
            }
            else
            {
                (drainClosure, drainReads, nextIndex) = await DrainPassiveStreamAsync(
                    client,
                    options,
                    nextIndex,
                    pointsByIndex,
                    timeProvider,
                    cancellationToken).ConfigureAwait(false);
            }

            // 4. Poll GetSysState until Idle
            var postStopState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(client, timeProvider, cancellationToken).ConfigureAwait(false);

            // 5. Logout
            logoutSucceeded = await PhoenixProbeSessionHelpers.TryLogoutAsync(client, options, cancellationToken).ConfigureAwait(false);
            loggedIn = false;

            var safeStopEvidence =
                !initialReadCompletedScan
                && cancelReceipt.SuccessReceived
                && drainClosure is W3DrainClosureKind.CompletedWithSuccess or W3DrainClosureKind.ClearedWithInvalidParameter or W3DrainClosureKind.ClearedWithCommandNotExecuted
                && postStopState == PhoenixSystemState.Idle;

            var residualToleranceNm = WavelengthGridValidator.GetResidualToleranceNm(options);
            var isFullComplete = WavelengthGridValidator.IsFullSpectrumComplete(grid, pointsByIndex, residualToleranceNm)
                && drainClosure == W3DrainClosureKind.CompletedWithSuccess;

            var physicalOutcome = isFullComplete
                ? W3PhysicalOutcome.Completed
                : safeStopEvidence
                    ? W3PhysicalOutcome.Interrupted
                    : W3PhysicalOutcome.Unknown;

            var failures = new List<string>();
            if (initialReadCompletedScan)
            {
                failures.Add("Scan completed naturally before CancelStop could be issued; no mid-scan abort occurred (widen wavelength range or reduce scan speed).");
            }

            if (pointsBeforeCancel <= 0)
            {
                failures.Add("No valid points were observed before issuing CancelStop.");
            }

            if (!cancelReceipt.SuccessReceived)
            {
                failures.Add($"CancelStop did not reach Success (ack={cancelReceipt.AckReceived}, moreData={cancelReceipt.MoreDataReceived}, final={cancelReceipt.FinalResponseType?.ToString() ?? "None"}, timedOut={cancelReceipt.TimedOut}).");
            }

            if (drainClosure is not (W3DrainClosureKind.CompletedWithSuccess or W3DrainClosureKind.ClearedWithInvalidParameter or W3DrainClosureKind.ClearedWithCommandNotExecuted))
            {
                failures.Add($"Bounded passive read drain did not close cleanly (closure={drainClosure}).");
            }

            if (postStopState != PhoenixSystemState.Idle)
            {
                failures.Add($"Post-stop GetSysState did not return Idle (observed={postStopState?.ToString() ?? "Unknown"}).");
            }

            if (!logoutSucceeded)
            {
                failures.Add("Post-W3a UserLogin(Logout) did not return Success.");
            }

            var passed = safeStopEvidence && failures.Count == 0;
            notes.Add($"W3a: observed {pointsBeforeCancel} pts before cancel, {pointsByIndex.Count}/{expectedCount} total; CancelStop(Ack={cancelReceipt.AckReceived}, MoreData={cancelReceipt.MoreDataReceived}, Success={cancelReceipt.SuccessReceived}); Drain={drainClosure}; PostStop={postStopState?.ToString() ?? "Unknown"}.");

            return (new W3aMidScanAbortMetrics(
                Executed: true,
                Skipped: false,
                Passed: passed,
                StartWavelengthNm: startNm,
                EndWavelengthNm: endNm,
                IntervalNm: intervalNm,
                ExpectedPointCount: expectedCount,
                PointsBeforeCancel: pointsBeforeCancel,
                TotalObservedPointCount: pointsByIndex.Count,
                CancelReceipt: cancelReceipt,
                DrainClosure: drainClosure,
                DrainReadCount: drainReads,
                PostStopSystemState: postStopState,
                SafeStopMinimumEvidenceSatisfied: safeStopEvidence,
                PhysicalOutcome: physicalOutcome,
                FailureReason: failures.Count > 0 ? string.Join(" ", failures) : null), logoutSucceeded);
        }
        finally
        {
            if (loggedIn && client.IsConnected)
            {
                await PhoenixProbeSessionHelpers.TryLogoutAsync(client, options, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task<(W3bNaturalCompletionRaceMetrics Metrics, bool LogoutSucceeded)> ExecuteW3bAsync(
        PhoenixProbeClient client,
        S0ProbeOptions options,
        float startNm,
        float endNm,
        float intervalNm,
        TimeProvider timeProvider,
        List<string> notes,
        CancellationToken cancellationToken)
    {
        client.CurrentWindow = "W3b";
        var grid = WavelengthGridSpec.FromRange(startNm, endNm, intervalNm);
        var expectedCount = grid.ExpectedCount;
        var pointsByIndex = new Dictionary<uint, WavelengthPoint>(expectedCount);
        var loggedIn = false;
        var logoutSucceeded = false;

        try
        {
            var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, options.AuthKey, options.UserName);
            var loginEx = await client.SendCommandAsync(PhoenixCommandIds.UserLogin, loginPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!loginEx.Succeeded || loginEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return (new W3bNaturalCompletionRaceMetrics(
                    Executed: true,
                    Skipped: false,
                    Passed: false,
                    StartWavelengthNm: startNm,
                    EndWavelengthNm: endNm,
                    IntervalNm: intervalNm,
                    ExpectedPointCount: expectedCount,
                    ObservedPointCount: 0,
                    IsFullSpectrumComplete: false,
                    CancelReceipt: W3CancelReceipt.NotSent,
                    DrainClosure: W3DrainClosureKind.NotAttempted,
                    PhysicalOutcome: W3PhysicalOutcome.Unknown,
                    PostStopSystemState: null,
                    FailureReason: $"UserLogin failed: {loginEx.ErrorDetail ?? loginEx.Response?.ResponseType.ToString()}"), false);
            }

            loggedIn = true;

            if (options.ScanSpeed is { } targetSpeed)
            {
                var speedEx = await client.SendCommandAsync(
                    PhoenixCommandIds.SetScanSpeed,
                    [(byte)targetSpeed],
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!speedEx.Succeeded || speedEx.Response!.ResponseType != PhoenixResponseType.Success)
                {
                    return (new W3bNaturalCompletionRaceMetrics(
                        Executed: true,
                        Skipped: false,
                        Passed: false,
                        StartWavelengthNm: startNm,
                        EndWavelengthNm: endNm,
                        IntervalNm: intervalNm,
                        ExpectedPointCount: expectedCount,
                        ObservedPointCount: 0,
                        IsFullSpectrumComplete: false,
                        CancelReceipt: W3CancelReceipt.NotSent,
                        DrainClosure: W3DrainClosureKind.NotAttempted,
                        PhysicalOutcome: W3PhysicalOutcome.Unknown,
                        PostStopSystemState: null,
                        FailureReason: $"SetScanSpeed({targetSpeed}) failed: {speedEx.ErrorDetail ?? speedEx.Response?.ResponseType.ToString()}"), false);
                }
            }

            var scanPayload = PhoenixPayloadCodec.EncodeScanRangeRequest(startNm, endNm, intervalNm);
            var startEx = await client.SendCommandAsync(PhoenixCommandIds.ScanPassive, scanPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!startEx.Succeeded || startEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return (new W3bNaturalCompletionRaceMetrics(
                    Executed: true,
                    Skipped: false,
                    Passed: false,
                    StartWavelengthNm: startNm,
                    EndWavelengthNm: endNm,
                    IntervalNm: intervalNm,
                    ExpectedPointCount: expectedCount,
                    ObservedPointCount: 0,
                    IsFullSpectrumComplete: false,
                    CancelReceipt: W3CancelReceipt.NotSent,
                    DrainClosure: W3DrainClosureKind.NotAttempted,
                    PhysicalOutcome: W3PhysicalOutcome.Unknown,
                    PostStopSystemState: null,
                    FailureReason: $"ScanPassive start failed: {startEx.ErrorDetail ?? startEx.Response?.ResponseType.ToString()}"), false);
            }

            // Read up to near-completion window (or natural completion) before racing CancelStop
            uint nextIndex = 0;
            var nearCompleteThreshold = Math.Max(1, expectedCount - 1);
            var completedBeforeCancel = false;
            string? readFailure = null;
            var readDeadline = timeProvider.GetUtcNow() + options.ScanTimeout;

            while (pointsByIndex.Count < nearCompleteThreshold && timeProvider.GetUtcNow() < readDeadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var readEx = await client.SendCommandAsync(
                    PhoenixCommandIds.ScanPassiveRead,
                    PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (!readEx.Succeeded || readEx.Response is null)
                {
                    readFailure = $"ScanPassiveRead transport failure: {readEx.ErrorDetail}";
                    break;
                }

                var rt = readEx.Response.ResponseType;
                if (rt is PhoenixResponseType.MoreData or PhoenixResponseType.Success)
                {
                    var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readEx.Response.Data);
                    for (var i = 0; i < decoded.Points.Count; i++)
                    {
                        pointsByIndex[decoded.StartIndex + (uint)i] = decoded.Points[i];
                    }

                    if (decoded.Points.Count > 0)
                    {
                        nextIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                    }

                    if (rt == PhoenixResponseType.Success)
                    {
                        completedBeforeCancel = true;
                        break;
                    }

                    if (decoded.Points.Count == 0)
                    {
                        await Task.Delay(options.PollInterval, timeProvider, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    readFailure = $"ScanPassiveRead returned unexpected response {rt}.";
                    break;
                }
            }

            // Race CancelStop near natural completion
            var cancelReceipt = await SendCancelStopAsync(client, options.W3CancelTimeout ?? options.CommandTimeout, timeProvider, cancellationToken).ConfigureAwait(false);

            W3DrainClosureKind drainClosure;
            if (completedBeforeCancel)
            {
                drainClosure = W3DrainClosureKind.CompletedWithSuccess;
            }
            else if (readFailure is not null)
            {
                drainClosure = W3DrainClosureKind.UnexpectedResponse;
            }
            else
            {
                (drainClosure, _, nextIndex) = await DrainPassiveStreamAsync(
                    client,
                    options,
                    nextIndex,
                    pointsByIndex,
                    timeProvider,
                    cancellationToken).ConfigureAwait(false);
            }

            var postStopState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(client, timeProvider, cancellationToken).ConfigureAwait(false);
            logoutSucceeded = await PhoenixProbeSessionHelpers.TryLogoutAsync(client, options, cancellationToken).ConfigureAwait(false);
            loggedIn = false;

            var residualToleranceNm = WavelengthGridValidator.GetResidualToleranceNm(options);
            var isFullComplete = readFailure is null
                && drainClosure == W3DrainClosureKind.CompletedWithSuccess
                && WavelengthGridValidator.IsFullSpectrumComplete(grid, pointsByIndex, residualToleranceNm);

            // Preserve Completed physical outcome when full spectrum is complete and error-free
            var physicalOutcome = isFullComplete
                ? W3PhysicalOutcome.Completed
                : cancelReceipt.SuccessReceived
                  && drainClosure is W3DrainClosureKind.CompletedWithSuccess or W3DrainClosureKind.ClearedWithInvalidParameter or W3DrainClosureKind.ClearedWithCommandNotExecuted
                  && postStopState == PhoenixSystemState.Idle
                    ? W3PhysicalOutcome.Interrupted
                    : W3PhysicalOutcome.Unknown;

            var cancelCommandResponded = cancelReceipt.FinalResponseType is not null
                && !cancelReceipt.TimedOut
                && !cancelReceipt.Disconnected
                && cancelReceipt.ErrorDetail is null;

            var failures = new List<string>();
            if (readFailure is not null)
            {
                failures.Add(readFailure);
            }

            if (!isFullComplete)
            {
                failures.Add($"Natural completion race did not yield complete spectrum ({pointsByIndex.Count}/{expectedCount} points, drain={drainClosure}, outcome={physicalOutcome}).");
            }

            if (physicalOutcome == W3PhysicalOutcome.Completed)
            {
                // After natural completion, an instrument may reject a late CancelStop with a non-Success
                // command response (e.g. InvalidParameter / UnknownError); record the receipt without failing
                // as long as a command-level response was received without transport error or timeout.
                if (!cancelCommandResponded)
                {
                    failures.Add($"CancelStop did not receive a command-level response (ack={cancelReceipt.AckReceived}, final={cancelReceipt.FinalResponseType?.ToString() ?? "None"}, timedOut={cancelReceipt.TimedOut}, disconnected={cancelReceipt.Disconnected}, error={cancelReceipt.ErrorDetail ?? "None"}).");
                }
            }
            else if (!cancelReceipt.SuccessReceived)
            {
                failures.Add($"CancelStop receipt did not reach Success (ack={cancelReceipt.AckReceived}, moreData={cancelReceipt.MoreDataReceived}, final={cancelReceipt.FinalResponseType?.ToString() ?? "None"}).");
            }

            if (postStopState != PhoenixSystemState.Idle)
            {
                failures.Add($"Post-W3b GetSysState did not return Idle (observed={postStopState?.ToString() ?? "Unknown"}).");
            }

            if (!logoutSucceeded)
            {
                failures.Add("Post-W3b UserLogin(Logout) did not return Success.");
            }

            var passed = failures.Count == 0 && physicalOutcome == W3PhysicalOutcome.Completed;
            notes.Add($"W3b: observed {pointsByIndex.Count}/{expectedCount} pts, physicalOutcome={physicalOutcome}, CancelStop(Ack={cancelReceipt.AckReceived}, MoreData={cancelReceipt.MoreDataReceived}, Success={cancelReceipt.SuccessReceived}, Final={cancelReceipt.FinalResponseType?.ToString() ?? "None"}), Drain={drainClosure}, PostStop={postStopState?.ToString() ?? "Unknown"}.");

            return (new W3bNaturalCompletionRaceMetrics(
                Executed: true,
                Skipped: false,
                Passed: passed,
                StartWavelengthNm: startNm,
                EndWavelengthNm: endNm,
                IntervalNm: intervalNm,
                ExpectedPointCount: expectedCount,
                ObservedPointCount: pointsByIndex.Count,
                IsFullSpectrumComplete: isFullComplete,
                CancelReceipt: cancelReceipt,
                DrainClosure: drainClosure,
                PhysicalOutcome: physicalOutcome,
                PostStopSystemState: postStopState,
                FailureReason: failures.Count > 0 ? string.Join(" ", failures) : null), logoutSucceeded);
        }
        finally
        {
            if (loggedIn && client.IsConnected)
            {
                await PhoenixProbeSessionHelpers.TryLogoutAsync(client, options, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task<(W3cLateStopIsolationMetrics Metrics, bool LogoutSucceeded)> ExecuteW3cAsync(
        ProbeTraceLogger tracer,
        S0ProbeOptions options,
        float startNm,
        float endNm,
        float intervalNm,
        TimeProvider timeProvider,
        List<string> notes,
        CancellationToken cancellationToken)
    {
        var loggedIn = false;
        await using var staleClient = new PhoenixProbeClient(tracer, "conn-w3c-1", "W3c", options.CommandTimeout);
        try
        {
            await staleClient.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);

            var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, options.AuthKey, options.UserName);
            var loginEx = await staleClient.SendCommandAsync(PhoenixCommandIds.UserLogin, loginPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!loginEx.Succeeded || loginEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return (new W3cLateStopIsolationMetrics(
                    Executed: true,
                    Skipped: false,
                    Passed: false,
                    CancelReceipt: null,
                    CancelTimedOutOrUnclosed: false,
                    IsolatedByDisconnect: false,
                    Reconnected: false,
                    ReconnectedSystemState: null,
                    NoNewScanSentOnStaleConnection: true,
                    FailureReason: $"W3c UserLogin failed: {loginEx.ErrorDetail ?? loginEx.Response?.ResponseType.ToString()}"), false);
            }

            loggedIn = true;

            if (options.ScanSpeed is { } targetSpeed)
            {
                var speedEx = await staleClient.SendCommandAsync(
                    PhoenixCommandIds.SetScanSpeed,
                    [(byte)targetSpeed],
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!speedEx.Succeeded || speedEx.Response!.ResponseType != PhoenixResponseType.Success)
                {
                    return (new W3cLateStopIsolationMetrics(
                        Executed: true,
                        Skipped: false,
                        Passed: false,
                        CancelReceipt: null,
                        CancelTimedOutOrUnclosed: false,
                        IsolatedByDisconnect: false,
                        Reconnected: false,
                        ReconnectedSystemState: null,
                        NoNewScanSentOnStaleConnection: true,
                        FailureReason: $"W3c SetScanSpeed({targetSpeed}) failed: {speedEx.ErrorDetail ?? speedEx.Response?.ResponseType.ToString()}"), false);
                }
            }

            var scanPayload = PhoenixPayloadCodec.EncodeScanRangeRequest(startNm, endNm, intervalNm);
            var startEx = await staleClient.SendCommandAsync(PhoenixCommandIds.ScanPassive, scanPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!startEx.Succeeded || startEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return (new W3cLateStopIsolationMetrics(
                    Executed: true,
                    Skipped: false,
                    Passed: false,
                    CancelReceipt: null,
                    CancelTimedOutOrUnclosed: false,
                    IsolatedByDisconnect: false,
                    Reconnected: false,
                    ReconnectedSystemState: null,
                    NoNewScanSentOnStaleConnection: true,
                    FailureReason: $"W3c ScanPassive start failed: {startEx.ErrorDetail ?? startEx.Response?.ResponseType.ToString()}"), false);
            }

            // Read initial valid batch before issuing CancelStop
            uint nextIndex = 0;
            var pointsObserved = 0;
            var initialDeadline = timeProvider.GetUtcNow() + options.ScanTimeout;
            while (pointsObserved == 0 && timeProvider.GetUtcNow() < initialDeadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var readEx = await staleClient.SendCommandAsync(
                    PhoenixCommandIds.ScanPassiveRead,
                    PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex),
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (!readEx.Succeeded || readEx.Response is null)
                {
                    break;
                }

                var rt = readEx.Response.ResponseType;
                if (rt is PhoenixResponseType.MoreData or PhoenixResponseType.Success)
                {
                    var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readEx.Response.Data);
                    pointsObserved += decoded.Points.Count;
                    if (decoded.Points.Count > 0)
                    {
                        nextIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                    }

                    if (rt == PhoenixResponseType.Success)
                    {
                        break;
                    }

                    if (decoded.Points.Count == 0)
                    {
                        await Task.Delay(options.PollInterval, timeProvider, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    break;
                }
            }

            var cancelReceipt = await SendCancelStopAsync(
                staleClient,
                options.W3CancelTimeout ?? options.CommandTimeout,
                timeProvider,
                cancellationToken).ConfigureAwait(false);

            var cancelTimedOutOrUnclosed = cancelReceipt.TimedOut || !cancelReceipt.SuccessReceived;
            if (!cancelTimedOutOrUnclosed)
            {
                // Clean up cleanly without pretending late-stop isolation was triggered
                var dummyPoints = new Dictionary<uint, WavelengthPoint>();
                await DrainPassiveStreamAsync(staleClient, options, nextIndex, dummyPoints, timeProvider, cancellationToken).ConfigureAwait(false);
                await PhoenixProbeSessionHelpers.PollSystemIdleAsync(staleClient, timeProvider, cancellationToken).ConfigureAwait(false);
                var cleanLogout = await PhoenixProbeSessionHelpers.TryLogoutAsync(staleClient, options, cancellationToken).ConfigureAwait(false);
                loggedIn = false;
                await staleClient.DisconnectGracefullyAsync("w3c-no-timeout").ConfigureAwait(false);

                notes.Add("W3c: CancelStop completed without timeout; late-stop disconnect isolation was not triggered.");
                return (new W3cLateStopIsolationMetrics(
                    Executed: true,
                    Skipped: false,
                    Passed: false,
                    CancelReceipt: cancelReceipt,
                    CancelTimedOutOrUnclosed: false,
                    IsolatedByDisconnect: false,
                    Reconnected: false,
                    ReconnectedSystemState: null,
                    NoNewScanSentOnStaleConnection: true,
                    FailureReason: "CancelStop completed with Success without timing out; late-stop disconnect isolation was not triggered."), cleanLogout);
            }

            // Late-stop isolation: NEVER send a new scan on the stale connection; disconnect TCP immediately
            await staleClient.DisconnectAbruptlyAsync("w3c-late-stop-isolation").ConfigureAwait(false);
            loggedIn = false;

            // Reconnect on a fresh TCP session and verify GetSysState == Idle
            await using var reconnectClient = new PhoenixProbeClient(tracer, "conn-w3c-2", "W3c", options.CommandTimeout);
            await reconnectClient.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);
            var reconnectedState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(reconnectClient, timeProvider, cancellationToken).ConfigureAwait(false);
            await reconnectClient.DisconnectGracefullyAsync("w3c-reconciled").ConfigureAwait(false);

            var passed = reconnectedState == PhoenixSystemState.Idle;
            var failureReason = passed
                ? null
                : $"Reconnected GetSysState did not return Idle after late-stop disconnect isolation (observed={reconnectedState?.ToString() ?? "Unknown"}).";

            notes.Add($"W3c: CancelStop timedOut={cancelReceipt.TimedOut}, isolated via abrupt TCP disconnect, reconnected GetSysState={reconnectedState?.ToString() ?? "Unknown"}.");

            return (new W3cLateStopIsolationMetrics(
                Executed: true,
                Skipped: false,
                Passed: passed,
                CancelReceipt: cancelReceipt,
                CancelTimedOutOrUnclosed: true,
                IsolatedByDisconnect: true,
                Reconnected: true,
                ReconnectedSystemState: reconnectedState,
                NoNewScanSentOnStaleConnection: true,
                FailureReason: failureReason), true);
        }
        finally
        {
            if (loggedIn && staleClient.IsConnected)
            {
                await PhoenixProbeSessionHelpers.TryLogoutAsync(staleClient, options, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task<W3CancelReceipt> SendCancelStopAsync(
        PhoenixProbeClient client,
        TimeSpan timeout,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var startTs = timeProvider.GetTimestamp();
        var exchange = await client.SendCommandMultiResponseAsync(
            PhoenixCommandIds.CancelStop,
            CancelScanPassivePayload,
            timeout: timeout,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var elapsedMs = Math.Round(timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3);

        return new W3CancelReceipt(
            AckReceived: exchange.HasAck,
            MoreDataReceived: exchange.HasMoreData,
            SuccessReceived: exchange.CompletedWithSuccess,
            FinalResponseType: exchange.FinalResponse?.ResponseType,
            TimedOut: exchange.TimedOut,
            Disconnected: exchange.Disconnected,
            ElapsedMs: elapsedMs,
            ResponseFrameCount: exchange.Responses.Count,
            ErrorDetail: exchange.ErrorDetail);
    }

    private static async Task<(W3DrainClosureKind Closure, int ReadCount, uint NextIndex)> DrainPassiveStreamAsync(
        PhoenixProbeClient client,
        S0ProbeOptions options,
        uint nextIndex,
        Dictionary<uint, WavelengthPoint> pointsByIndex,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var deadline = timeProvider.GetUtcNow() + options.W3DrainTimeout;
        var reads = 0;

        while (timeProvider.GetUtcNow() < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = deadline - timeProvider.GetUtcNow();
            var readTimeout = remaining < options.CommandTimeout
                ? (remaining > TimeSpan.FromMilliseconds(50) ? remaining : TimeSpan.FromMilliseconds(50))
                : options.CommandTimeout;

            var readEx = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassiveRead,
                PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex),
                timeout: readTimeout,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            reads++;

            if (readEx.TimedOut)
            {
                return (W3DrainClosureKind.TimedOut, reads, nextIndex);
            }

            if (!readEx.Succeeded || readEx.Response is null)
            {
                return (W3DrainClosureKind.TransportError, reads, nextIndex);
            }

            var rt = readEx.Response.ResponseType;
            if (rt == PhoenixResponseType.InvalidParameter)
            {
                return (W3DrainClosureKind.ClearedWithInvalidParameter, reads, nextIndex);
            }

            if (rt == PhoenixResponseType.CommandNotExecuted)
            {
                return (W3DrainClosureKind.ClearedWithCommandNotExecuted, reads, nextIndex);
            }

            if (rt is PhoenixResponseType.MoreData or PhoenixResponseType.Success)
            {
                var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readEx.Response.Data);
                for (var i = 0; i < decoded.Points.Count; i++)
                {
                    pointsByIndex[decoded.StartIndex + (uint)i] = decoded.Points[i];
                }

                if (decoded.Points.Count > 0)
                {
                    nextIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                }

                if (rt == PhoenixResponseType.Success)
                {
                    return (W3DrainClosureKind.CompletedWithSuccess, reads, nextIndex);
                }

                if (decoded.Points.Count == 0)
                {
                    await Task.Delay(options.PollInterval, timeProvider, cancellationToken).ConfigureAwait(false);
                }

                continue;
            }

            return (W3DrainClosureKind.UnexpectedResponse, reads, nextIndex);
        }

        return (W3DrainClosureKind.TimedOut, reads, nextIndex);
    }
}
