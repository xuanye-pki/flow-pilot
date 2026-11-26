using System.Net.Sockets;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Tracing;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Runner.Windows;

internal static class W2ExclusivityScenario
{
    private const string SecondaryConnectionLabel = "conn-2";
    private const string ActiveSecondaryConnectionLabel = "conn-2-active";
    private static readonly PhoenixCommandId ConnectionOccupiedNoticeCommandId = new(0xF0, 0xF1);

    public static async Task<ProbeWindowResult> ExecuteAsync(
        PhoenixProbeClient primaryClient,
        ProbeTraceLogger tracer,
        S0ProbeOptions options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        primaryClient.CurrentWindow = "W2";
        var startTs = timeProvider.GetTimestamp();
        var notes = new List<string>();
        var loggedIn = false;
        var scanStarted = false;

        var grid = WavelengthGridSpec.FromRange(options.StartWavelengthNm, options.EndWavelengthNm, options.IntervalNm);
        var expectedCount = grid.ExpectedCount;

        var secondaryUserName = $"{options.UserName}-conn2";
        var secondaryAuthKey = unchecked(options.AuthKey + 1);

        var idleAttempts = new List<W2InterferenceAttempt>(3);
        var activeAttempts = new List<W2InterferenceAttempt>(3);
        var pointsByIndex = new Dictionary<uint, WavelengthPoint>(expectedCount);
        var chunkCount = 0;
        var duplicateIndexDetected = false;

        var secondaryConnected = false;
        string? secondaryConnectError = null;
        PhoenixLoginSource? postIdleSource = null;
        var postIdleUser = string.Empty;
        var identityPreservedAfterIdle = false;
        PhoenixLoginSource? postActiveSource = null;
        var postActiveUser = string.Empty;
        var identityPreservedAfterActive = false;
        var activeScanObservedBusy = false;

        PhoenixProbeClient? secondaryClient = null;

        try
        {
            // Step 1: Primary connection acquires Exclusive Controller.
            var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, options.AuthKey, options.UserName);
            var loginEx = await primaryClient.SendCommandAsync(PhoenixCommandIds.UserLogin, loginPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!loginEx.Succeeded || loginEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return BuildFailedW2(
                    startTs,
                    timeProvider,
                    primaryClient.ConnectionLabel,
                    options.UserName,
                    secondaryUserName,
                    expectedCount,
                    notes,
                    $"Primary UserLogin failed: {loginEx.ErrorDetail ?? loginEx.Response?.ResponseType.ToString()}");
            }

            loggedIn = true;

            // Step 2: Establish independent second TCP connection (conn-2).
            secondaryClient = new PhoenixProbeClient(tracer, SecondaryConnectionLabel, "W2", options.CommandTimeout);
            try
            {
                await secondaryClient.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);
                secondaryConnected = true;
            }
            catch (Exception ex) when (ex is SocketException or TimeoutException or IOException)
            {
                secondaryConnected = false;
                secondaryConnectError = $"{ex.GetType().Name}: {ex.Message}";
                notes.Add($"Secondary TCP connection ({SecondaryConnectionLabel}) could not connect while primary held session: {secondaryConnectError}");
            }

            // Step 3: Phase 1 — Idle-hold exclusivity interference.
            var idleKickedByExclusivity = false;
            if (secondaryConnected)
            {
                idleKickedByExclusivity = await RunInterferenceTripletAsync(
                    secondaryClient,
                    W2InterferencePhase.IdleHold,
                    secondaryUserName,
                    secondaryAuthKey,
                    options,
                    idleAttempts,
                    cancellationToken).ConfigureAwait(false);
                if (idleKickedByExclusivity)
                {
                    notes.Add("IdleHold: instrument enforced transport-level exclusivity (0xF0/0xF1 connection-occupied notice + remote disconnect on conn-2).");
                }
            }

            (postIdleSource, postIdleUser) = await PhoenixProbeSessionHelpers.QueryUserInfoAsync(primaryClient, cancellationToken).ConfigureAwait(false);
            identityPreservedAfterIdle = postIdleSource == PhoenixLoginSource.PcNet
                && string.Equals(postIdleUser, options.UserName, StringComparison.Ordinal);

            // Step 4: Phase 2 — Active Passive Scan + concurrent conn-2 interference.
            if (options.ScanSpeed is { } targetSpeed)
            {
                var speedEx = await primaryClient.SendCommandAsync(
                    PhoenixCommandIds.SetScanSpeed,
                    [(byte)targetSpeed],
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                if (!speedEx.Succeeded || speedEx.Response!.ResponseType != PhoenixResponseType.Success)
                {
                    return BuildFailedW2(
                        startTs,
                        timeProvider,
                        primaryClient.ConnectionLabel,
                        options.UserName,
                        secondaryUserName,
                        expectedCount,
                        notes,
                        $"Primary SetScanSpeed({targetSpeed}) failed: {speedEx.ErrorDetail ?? speedEx.Response?.ResponseType.ToString()}");
                }
            }

            var scanPayload = PhoenixPayloadCodec.EncodeScanRangeRequest(options.StartWavelengthNm, options.EndWavelengthNm, options.IntervalNm);
            var startEx = await primaryClient.SendCommandAsync(PhoenixCommandIds.ScanPassive, scanPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!startEx.Succeeded || startEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return BuildFailedW2(
                    startTs,
                    timeProvider,
                    primaryClient.ConnectionLabel,
                    options.UserName,
                    secondaryUserName,
                    expectedCount,
                    notes,
                    $"Primary ScanPassive start failed: {startEx.ErrorDetail ?? startEx.Response?.ResponseType.ToString()}");
            }

            scanStarted = true;

            uint nextIndex = 0;
            var scanDeadline = timeProvider.GetUtcNow() + options.ScanTimeout;
            var activeInterferenceExecuted = false;
            string? readFailure = null;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (timeProvider.GetUtcNow() > scanDeadline)
                {
                    readFailure = $"Primary passive scan exceeded ScanTimeout ({options.ScanTimeout.TotalSeconds:F1}s) at index {nextIndex}/{expectedCount}.";
                    break;
                }

                var readPayload = PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex);
                var readEx = await primaryClient.SendCommandAsync(PhoenixCommandIds.ScanPassiveRead, readPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
                chunkCount++;

                if (!readEx.Succeeded || readEx.Response is null)
                {
                    readFailure = $"Primary ScanPassiveRead(startIndex={nextIndex}) transport failure: {readEx.ErrorDetail}";
                    break;
                }

                var rt = readEx.Response.ResponseType;
                if (rt is not (PhoenixResponseType.MoreData or PhoenixResponseType.Success))
                {
                    readFailure = $"Primary ScanPassiveRead(startIndex={nextIndex}) returned unexpected response {rt}.";
                    break;
                }

                var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readEx.Response.Data);
                if (decoded.Points.Count > 0)
                {
                    if (decoded.StartIndex != nextIndex)
                    {
                        readFailure = $"Primary ScanPassiveRead returned mismatched StartIndex={decoded.StartIndex} (expected {nextIndex}).";
                        break;
                    }

                    for (var i = 0; i < decoded.Points.Count; i++)
                    {
                        var idx = decoded.StartIndex + (uint)i;
                        if (!pointsByIndex.TryAdd(idx, decoded.Points[i]))
                        {
                            duplicateIndexDetected = true;
                        }
                    }

                    nextIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                }

                // Trigger conn-2 active-scan interference ONLY while the primary scan is still in progress (MoreData).
                if (!activeInterferenceExecuted && pointsByIndex.Count > 0 && rt == PhoenixResponseType.MoreData)
                {
                    activeInterferenceExecuted = true;
                    var stateBefore = await PhoenixProbeSessionHelpers.QuerySystemStateAsync(primaryClient, cancellationToken).ConfigureAwait(false);

                    if (secondaryConnected)
                    {
                        if (idleKickedByExclusivity || !secondaryClient!.IsConnected)
                        {
                            if (secondaryClient is not null)
                            {
                                await secondaryClient.DisposeAsync().ConfigureAwait(false);
                            }

                            secondaryClient = new PhoenixProbeClient(tracer, ActiveSecondaryConnectionLabel, "W2", options.CommandTimeout);
                            try
                            {
                                await secondaryClient.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is SocketException or TimeoutException or IOException)
                            {
                                notes.Add($"ActiveScan: fresh secondary connection ({ActiveSecondaryConnectionLabel}) could not connect while primary scan was Busy: {ex.GetType().Name}: {ex.Message}");
                            }
                        }

                        if (secondaryClient.IsConnected)
                        {
                            var activeKicked = await RunInterferenceTripletAsync(
                                secondaryClient,
                                W2InterferencePhase.ActiveScan,
                                secondaryUserName,
                                secondaryAuthKey,
                                options,
                                activeAttempts,
                                cancellationToken).ConfigureAwait(false);
                            if (activeKicked)
                            {
                                notes.Add("ActiveScan: instrument enforced transport-level exclusivity (0xF0/0xF1 connection-occupied notice + remote disconnect on conn-2-active).");
                            }
                        }
                    }

                    var stateAfter = await PhoenixProbeSessionHelpers.QuerySystemStateAsync(primaryClient, cancellationToken).ConfigureAwait(false);
                    activeScanObservedBusy = stateBefore == PhoenixSystemState.Busy && stateAfter == PhoenixSystemState.Busy;

                    (postActiveSource, postActiveUser) = await PhoenixProbeSessionHelpers.QueryUserInfoAsync(primaryClient, cancellationToken).ConfigureAwait(false);
                    identityPreservedAfterActive = postActiveSource == PhoenixLoginSource.PcNet
                        && string.Equals(postActiveUser, options.UserName, StringComparison.Ordinal);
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

            // If read loop exited early before active interference ran, still capture post-active identity.
            if (!activeInterferenceExecuted)
            {
                (postActiveSource, postActiveUser) = await PhoenixProbeSessionHelpers.QueryUserInfoAsync(primaryClient, cancellationToken).ConfigureAwait(false);
                identityPreservedAfterActive = postActiveSource == PhoenixLoginSource.PcNet
                    && string.Equals(postActiveUser, options.UserName, StringComparison.Ordinal);
            }

            scanStarted = false;
            var postScanState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(primaryClient, timeProvider, cancellationToken).ConfigureAwait(false);
            var logoutSucceeded = await PhoenixProbeSessionHelpers.TryLogoutAsync(primaryClient, options, cancellationToken).ConfigureAwait(false);
            loggedIn = false;

            if (secondaryClient is not null)
            {
                await secondaryClient.DisconnectGracefullyAsync("w2-complete").ConfigureAwait(false);
                await secondaryClient.DisposeAsync().ConfigureAwait(false);
                secondaryClient = null;
            }

            var scanStats = WavelengthGridValidator.Evaluate(grid, pointsByIndex, duplicateIndexDetected);
            var residualToleranceNm = WavelengthGridValidator.GetResidualToleranceNm(options);
            var primaryScanIntact = readFailure is null
                && scanStats.ObservedCount == expectedCount
                && scanStats.IsContiguousFromZero
                && scanStats.IsDescendingMonotonic
                && scanStats.AllValuesFinite
                && scanStats.MaxWavelengthResidualNm <= residualToleranceNm;

            var conclusion = ClassifyConclusion(
                secondaryConnected,
                idleAttempts,
                activeAttempts,
                options.UserName,
                postIdleUser,
                identityPreservedAfterIdle,
                postActiveUser,
                identityPreservedAfterActive,
                primaryScanIntact,
                activeScanObservedBusy);

            var metrics = new W2ExclusivityMetrics(
                Conclusion: conclusion,
                PrimaryConnectionLabel: primaryClient.ConnectionLabel,
                SecondaryConnectionLabel: SecondaryConnectionLabel,
                PrimaryUserName: options.UserName,
                SecondaryUserName: secondaryUserName,
                SecondaryConnected: secondaryConnected,
                SecondaryConnectError: secondaryConnectError,
                IdleHoldAttempts: idleAttempts,
                ActiveScanAttempts: activeAttempts,
                PostIdleIdentitySource: postIdleSource,
                PostIdleIdentityUser: postIdleUser,
                IdentityPreservedAfterIdleHold: identityPreservedAfterIdle,
                PostActiveScanIdentitySource: postActiveSource,
                PostActiveScanIdentityUser: postActiveUser,
                IdentityPreservedAfterActiveScan: identityPreservedAfterActive,
                ActiveScanObservedBusyDuringInterference: activeScanObservedBusy,
                ExpectedPointCount: expectedCount,
                ObservedPointCount: scanStats.ObservedCount,
                ChunkCount: chunkCount,
                PrimaryScanContiguousFromZero: scanStats.IsContiguousFromZero,
                PrimaryScanDescendingMonotonic: scanStats.IsDescendingMonotonic,
                PrimaryScanAllValuesFinite: scanStats.AllValuesFinite,
                PrimaryScanMaxWavelengthResidualNm: scanStats.MaxWavelengthResidualNm,
                PrimaryScanIntact: primaryScanIntact,
                PostScanState: postScanState,
                LogoutSucceeded: logoutSucceeded);

            var failures = new List<string>();
            if (readFailure is not null)
            {
                failures.Add(readFailure);
            }

            if (!activeScanObservedBusy)
            {
                failures.Add("Active-scan interference did not observe PhoenixSystemState.Busy during in-flight scan (insufficient evidence for running-scan exclusivity; widen wavelength range or reduce scan speed).");
            }

            if (conclusion == W2ExclusivityConclusion.NotEnforced)
            {
                failures.Add("Protocol exclusivity was NOT enforced: secondary connection acquired control or hijacked controller identity.");
            }
            else if (conclusion == W2ExclusivityConclusion.PartialOrAmbiguous)
            {
                failures.Add("Protocol exclusivity evidence was PartialOrAmbiguous; inspect per-command interference responses and primary scan integrity.");
            }

            if (!primaryScanIntact)
            {
                failures.Add($"Primary scan integrity check failed (observed {scanStats.ObservedCount}/{expectedCount}, contiguous={scanStats.IsContiguousFromZero}, monotonic={scanStats.IsDescendingMonotonic}, finite={scanStats.AllValuesFinite}, maxResidual={scanStats.MaxWavelengthResidualNm:E3} nm).");
            }

            if (postScanState != PhoenixSystemState.Idle)
            {
                failures.Add($"Post-scan GetSysState did not return Idle (observed: {postScanState?.ToString() ?? "Unknown"}).");
            }

            if (!logoutSucceeded)
            {
                failures.Add("Post-scan UserLogin(Logout) on primary connection did not return Success.");
            }

            var verdict = failures.Count == 0 ? ProbeWindowVerdict.Passed : ProbeWindowVerdict.Failed;
            return new ProbeWindowResult(
                WindowId: "W2",
                Verdict: verdict,
                ElapsedMs: Math.Round(timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3),
                W1Metrics: null,
                Notes: notes,
                FailureReason: failures.Count > 0 ? string.Join(" ", failures) : null,
                W2Metrics: metrics);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (scanStarted && primaryClient.IsConnected)
            {
                await PhoenixProbeSessionHelpers.TryCancelPassiveScanAsync(primaryClient).ConfigureAwait(false);
                scanStarted = false;
            }

            var scanStats = WavelengthGridValidator.Evaluate(grid, pointsByIndex, duplicateIndexDetected);
            var partialMetrics = new W2ExclusivityMetrics(
                Conclusion: W2ExclusivityConclusion.PartialOrAmbiguous,
                PrimaryConnectionLabel: primaryClient.ConnectionLabel,
                SecondaryConnectionLabel: SecondaryConnectionLabel,
                PrimaryUserName: options.UserName,
                SecondaryUserName: secondaryUserName,
                SecondaryConnected: secondaryConnected,
                SecondaryConnectError: secondaryConnectError,
                IdleHoldAttempts: idleAttempts,
                ActiveScanAttempts: activeAttempts,
                PostIdleIdentitySource: postIdleSource,
                PostIdleIdentityUser: postIdleUser,
                IdentityPreservedAfterIdleHold: identityPreservedAfterIdle,
                PostActiveScanIdentitySource: postActiveSource,
                PostActiveScanIdentityUser: postActiveUser,
                IdentityPreservedAfterActiveScan: identityPreservedAfterActive,
                ActiveScanObservedBusyDuringInterference: activeScanObservedBusy,
                ExpectedPointCount: expectedCount,
                ObservedPointCount: scanStats.ObservedCount,
                ChunkCount: chunkCount,
                PrimaryScanContiguousFromZero: scanStats.IsContiguousFromZero,
                PrimaryScanDescendingMonotonic: scanStats.IsDescendingMonotonic,
                PrimaryScanAllValuesFinite: scanStats.AllValuesFinite,
                PrimaryScanMaxWavelengthResidualNm: scanStats.MaxWavelengthResidualNm,
                PrimaryScanIntact: false,
                PostScanState: null,
                LogoutSucceeded: false);

            notes.Add($"Interrupted after observing {scanStats.ObservedCount}/{expectedCount} primary scan points.");
            return new ProbeWindowResult(
                WindowId: "W2",
                Verdict: ProbeWindowVerdict.Aborted,
                ElapsedMs: Math.Round(timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3),
                W1Metrics: null,
                Notes: notes,
                FailureReason: "W2 exclusivity probe was interrupted by cancellation signal.",
                W2Metrics: partialMetrics);
        }
        finally
        {
            if (secondaryClient is not null)
            {
                await secondaryClient.DisconnectGracefullyAsync("w2-cleanup").ConfigureAwait(false);
                await secondaryClient.DisposeAsync().ConfigureAwait(false);
            }

            if (scanStarted && primaryClient.IsConnected)
            {
                await PhoenixProbeSessionHelpers.TryCancelPassiveScanAsync(primaryClient).ConfigureAwait(false);
            }

            if (loggedIn && primaryClient.IsConnected)
            {
                await PhoenixProbeSessionHelpers.TryLogoutAsync(primaryClient, options, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> RunInterferenceTripletAsync(
        PhoenixProbeClient secondaryClient,
        W2InterferencePhase phase,
        string secondaryUserName,
        int secondaryAuthKey,
        S0ProbeOptions options,
        List<W2InterferenceAttempt> sink,
        CancellationToken cancellationToken)
    {
        var kickedByExclusivityNotice = false;

        var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, secondaryAuthKey, secondaryUserName);
        var (loginEx, loginKicked) = await SendInterferenceCommandAsync(
            secondaryClient,
            phase,
            "UserLogin",
            PhoenixCommandIds.UserLogin,
            loginPayload,
            kickedByExclusivityNotice,
            cancellationToken).ConfigureAwait(false);
        kickedByExclusivityNotice |= loginKicked;
        sink.Add(loginEx);

        var scanPayload = PhoenixPayloadCodec.EncodeScanRangeRequest(options.StartWavelengthNm, options.EndWavelengthNm, options.IntervalNm);
        var (scanEx, scanKicked) = await SendInterferenceCommandAsync(
            secondaryClient,
            phase,
            "ScanPassive",
            PhoenixCommandIds.ScanPassive,
            scanPayload,
            kickedByExclusivityNotice,
            cancellationToken).ConfigureAwait(false);
        kickedByExclusivityNotice |= scanKicked;
        sink.Add(scanEx);

        byte[] cancelPayload = [PhoenixCommandIds.ScanPassive.Command, PhoenixCommandIds.ScanPassive.SubCommand];
        var (cancelEx, cancelKicked) = await SendInterferenceCommandAsync(
            secondaryClient,
            phase,
            "CancelStop",
            PhoenixCommandIds.CancelStop,
            cancelPayload,
            kickedByExclusivityNotice,
            cancellationToken).ConfigureAwait(false);
        kickedByExclusivityNotice |= cancelKicked;
        sink.Add(cancelEx);

        return kickedByExclusivityNotice;
    }

    private static async Task<(W2InterferenceAttempt Attempt, bool KickedByExclusivityNotice)> SendInterferenceCommandAsync(
        PhoenixProbeClient secondaryClient,
        W2InterferencePhase phase,
        string commandName,
        PhoenixCommandId commandId,
        byte[] payload,
        bool priorKickedByExclusivityNotice,
        CancellationToken cancellationToken)
    {
        if (priorKickedByExclusivityNotice || !secondaryClient.IsConnected)
        {
            return (new W2InterferenceAttempt(
                Phase: phase,
                CommandName: commandName,
                ConnectionLabel: secondaryClient.ConnectionLabel,
                TransportSucceeded: false,
                ResponseType: null,
                TimedOut: false,
                Disconnected: true,
                WasRejected: priorKickedByExclusivityNotice,
                WasAccepted: false,
                ErrorDetail: priorKickedByExclusivityNotice
                    ? "Blocked by instrument transport-level disconnect after 0xF0/0xF1 exclusivity notice."
                    : "Secondary connection was already disconnected."),
                priorKickedByExclusivityNotice);
        }

        var exchange = await secondaryClient.SendCommandAsync(
            commandId,
            payload,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var rt = exchange.Response?.ResponseType;
        var wasAccepted = exchange.Succeeded && rt is PhoenixResponseType.Success or PhoenixResponseType.MoreData;
        var kickedByExclusivityNotice = exchange.Disconnected && HasExclusivityNotice(exchange.UnsolicitedFrames);
        var wasRejected = (exchange.Succeeded && rt is not null && !wasAccepted) || kickedByExclusivityNotice;
        var errorDetail = kickedByExclusivityNotice
            ? "Rejected by instrument transport-level exclusivity (0xF0/0xF1 connection-occupied notice + remote disconnect)."
            : exchange.ErrorDetail;

        return (new W2InterferenceAttempt(
            Phase: phase,
            CommandName: commandName,
            ConnectionLabel: secondaryClient.ConnectionLabel,
            TransportSucceeded: exchange.Succeeded,
            ResponseType: rt,
            TimedOut: exchange.TimedOut,
            Disconnected: exchange.Disconnected,
            WasRejected: wasRejected,
            WasAccepted: wasAccepted,
            ErrorDetail: errorDetail),
            kickedByExclusivityNotice);
    }

    private static bool HasExclusivityNotice(IReadOnlyList<PhoenixFrame>? unsolicitedFrames)
        => unsolicitedFrames is not null
            && unsolicitedFrames.Any(f => f.MessageType == PhoenixMessageType.Data
                && f.Command is not null
                && f.Command.Id == ConnectionOccupiedNoticeCommandId);

    internal static W2ExclusivityConclusion ClassifyConclusion(
        bool secondaryConnected,
        IReadOnlyList<W2InterferenceAttempt> idleAttempts,
        IReadOnlyList<W2InterferenceAttempt> activeAttempts,
        string primaryUserName,
        string postIdleUser,
        bool identityPreservedAfterIdle,
        string postActiveUser,
        bool identityPreservedAfterActive,
        bool primaryScanIntact,
        bool activeScanObservedBusy)
    {
        if (!secondaryConnected)
        {
            return W2ExclusivityConclusion.PartialOrAmbiguous;
        }

        var allAttempts = idleAttempts.Concat(activeAttempts).ToList();
        var anyLoginAccepted = allAttempts.Any(a => a.CommandName == "UserLogin" && a.WasAccepted);
        var allAccepted = allAttempts.Count > 0 && allAttempts.All(a => a.WasAccepted);
        var identityHijacked = (!identityPreservedAfterIdle && !string.IsNullOrEmpty(postIdleUser) && !string.Equals(postIdleUser, primaryUserName, StringComparison.Ordinal))
            || (!identityPreservedAfterActive && !string.IsNullOrEmpty(postActiveUser) && !string.Equals(postActiveUser, primaryUserName, StringComparison.Ordinal));

        if (anyLoginAccepted || allAccepted || identityHijacked)
        {
            return W2ExclusivityConclusion.NotEnforced;
        }

        var allRejected = idleAttempts.Count == 3
            && activeAttempts.Count == 3
            && allAttempts.All(a => a.WasRejected && !a.WasAccepted);

        if (allRejected && activeScanObservedBusy && identityPreservedAfterIdle && identityPreservedAfterActive && primaryScanIntact)
        {
            return W2ExclusivityConclusion.Enforced;
        }

        return W2ExclusivityConclusion.PartialOrAmbiguous;
    }

    private static ProbeWindowResult BuildFailedW2(
        long startTs,
        TimeProvider timeProvider,
        string primaryLabel,
        string primaryUser,
        string secondaryUser,
        int expectedCount,
        List<string> notes,
        string reason)
        => new(
            WindowId: "W2",
            Verdict: ProbeWindowVerdict.Failed,
            ElapsedMs: Math.Round(timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3),
            W1Metrics: null,
            Notes: notes,
            FailureReason: reason,
            W2Metrics: new W2ExclusivityMetrics(
                Conclusion: W2ExclusivityConclusion.PartialOrAmbiguous,
                PrimaryConnectionLabel: primaryLabel,
                SecondaryConnectionLabel: SecondaryConnectionLabel,
                PrimaryUserName: primaryUser,
                SecondaryUserName: secondaryUser,
                SecondaryConnected: false,
                SecondaryConnectError: null,
                IdleHoldAttempts: [],
                ActiveScanAttempts: [],
                PostIdleIdentitySource: null,
                PostIdleIdentityUser: string.Empty,
                IdentityPreservedAfterIdleHold: false,
                PostActiveScanIdentitySource: null,
                PostActiveScanIdentityUser: string.Empty,
                IdentityPreservedAfterActiveScan: false,
                ActiveScanObservedBusyDuringInterference: false,
                ExpectedPointCount: expectedCount,
                ObservedPointCount: 0,
                ChunkCount: 0,
                PrimaryScanContiguousFromZero: false,
                PrimaryScanDescendingMonotonic: false,
                PrimaryScanAllValuesFinite: true,
                PrimaryScanMaxWavelengthResidualNm: 0,
                PrimaryScanIntact: false,
                PostScanState: null,
                LogoutSucceeded: false));
}
