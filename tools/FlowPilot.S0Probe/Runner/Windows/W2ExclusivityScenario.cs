using System.Net.Sockets;
using System.Text;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Tracing;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Runner.Windows;

internal static class W2ExclusivityScenario
{
    private const double WavelengthResidualToleranceNm = 1e-3;
    private static readonly TimeSpan PostScanIdlePollBudget = TimeSpan.FromSeconds(3);
    private const string SecondaryConnectionLabel = "conn-2";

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

        var startCenti = (int)MathF.Round(options.StartWavelengthNm * PhoenixPayloadCodec.WavelengthScaleFactor);
        var endCenti = (int)MathF.Round(options.EndWavelengthNm * PhoenixPayloadCodec.WavelengthScaleFactor);
        var intervalCenti = (short)MathF.Round(options.IntervalNm * PhoenixPayloadCodec.WavelengthScaleFactor);
        var expectedCount = (Math.Abs(startCenti - endCenti) / intervalCenti) + 1;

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
            if (secondaryConnected)
            {
                await RunInterferenceTripletAsync(
                    secondaryClient,
                    W2InterferencePhase.IdleHold,
                    secondaryUserName,
                    secondaryAuthKey,
                    options,
                    idleAttempts,
                    cancellationToken).ConfigureAwait(false);
            }

            (postIdleSource, postIdleUser) = await QueryUserInfoAsync(primaryClient, cancellationToken).ConfigureAwait(false);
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

                // Trigger conn-2 active-scan interference once primary scan has produced at least one point
                // (or immediately if the entire scan fit into the first chunk).
                if (!activeInterferenceExecuted && (pointsByIndex.Count > 0 || rt == PhoenixResponseType.Success))
                {
                    activeInterferenceExecuted = true;
                    var stateBefore = await QuerySystemStateAsync(primaryClient, cancellationToken).ConfigureAwait(false);
                    if (stateBefore == PhoenixSystemState.Busy)
                    {
                        activeScanObservedBusy = true;
                    }

                    if (secondaryConnected && secondaryClient.IsConnected)
                    {
                        await RunInterferenceTripletAsync(
                            secondaryClient,
                            W2InterferencePhase.ActiveScan,
                            secondaryUserName,
                            secondaryAuthKey,
                            options,
                            activeAttempts,
                            cancellationToken).ConfigureAwait(false);
                    }

                    var stateAfter = await QuerySystemStateAsync(primaryClient, cancellationToken).ConfigureAwait(false);
                    if (stateAfter == PhoenixSystemState.Busy)
                    {
                        activeScanObservedBusy = true;
                    }

                    (postActiveSource, postActiveUser) = await QueryUserInfoAsync(primaryClient, cancellationToken).ConfigureAwait(false);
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
                (postActiveSource, postActiveUser) = await QueryUserInfoAsync(primaryClient, cancellationToken).ConfigureAwait(false);
                identityPreservedAfterActive = postActiveSource == PhoenixLoginSource.PcNet
                    && string.Equals(postActiveUser, options.UserName, StringComparison.Ordinal);
            }

            scanStarted = false;
            var postScanState = await PollPostScanStateAsync(primaryClient, timeProvider, cancellationToken).ConfigureAwait(false);
            var logoutSucceeded = await TryLogoutAsync(primaryClient, options, cancellationToken).ConfigureAwait(false);
            loggedIn = false;

            if (secondaryClient is not null)
            {
                await secondaryClient.DisconnectGracefullyAsync("w2-complete").ConfigureAwait(false);
                await secondaryClient.DisposeAsync().ConfigureAwait(false);
                secondaryClient = null;
            }

            var scanStats = EvaluateScanIntegrity(startCenti, intervalCenti, expectedCount, pointsByIndex, duplicateIndexDetected);
            var primaryScanIntact = readFailure is null
                && scanStats.ObservedCount == expectedCount
                && scanStats.IsContiguousFromZero
                && scanStats.IsDescendingMonotonic
                && scanStats.AllValuesFinite
                && scanStats.MaxResidualNm <= WavelengthResidualToleranceNm;

            var conclusion = ClassifyConclusion(
                secondaryConnected,
                idleAttempts,
                activeAttempts,
                options.UserName,
                postIdleUser,
                identityPreservedAfterIdle,
                postActiveUser,
                identityPreservedAfterActive,
                primaryScanIntact);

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
                PrimaryScanMaxWavelengthResidualNm: scanStats.MaxResidualNm,
                PrimaryScanIntact: primaryScanIntact,
                PostScanState: postScanState,
                LogoutSucceeded: logoutSucceeded);

            var failures = new List<string>();
            if (readFailure is not null)
            {
                failures.Add(readFailure);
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
                failures.Add($"Primary scan integrity check failed (observed {scanStats.ObservedCount}/{expectedCount}, contiguous={scanStats.IsContiguousFromZero}, monotonic={scanStats.IsDescendingMonotonic}, finite={scanStats.AllValuesFinite}, maxResidual={scanStats.MaxResidualNm:E3} nm).");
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
                await TryCancelActiveScanAsync(primaryClient).ConfigureAwait(false);
                scanStarted = false;
            }

            var scanStats = EvaluateScanIntegrity(startCenti, intervalCenti, expectedCount, pointsByIndex, duplicateIndexDetected);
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
                PrimaryScanMaxWavelengthResidualNm: scanStats.MaxResidualNm,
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
                await TryCancelActiveScanAsync(primaryClient).ConfigureAwait(false);
            }

            if (loggedIn && primaryClient.IsConnected)
            {
                await TryLogoutAsync(primaryClient, options, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task RunInterferenceTripletAsync(
        PhoenixProbeClient secondaryClient,
        W2InterferencePhase phase,
        string secondaryUserName,
        int secondaryAuthKey,
        S0ProbeOptions options,
        List<W2InterferenceAttempt> sink,
        CancellationToken cancellationToken)
    {
        var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, secondaryAuthKey, secondaryUserName);
        var loginEx = await SendInterferenceCommandAsync(
            secondaryClient,
            phase,
            "UserLogin",
            PhoenixCommandIds.UserLogin,
            loginPayload,
            cancellationToken).ConfigureAwait(false);
        sink.Add(loginEx);

        var scanPayload = PhoenixPayloadCodec.EncodeScanRangeRequest(options.StartWavelengthNm, options.EndWavelengthNm, options.IntervalNm);
        var scanEx = await SendInterferenceCommandAsync(
            secondaryClient,
            phase,
            "ScanPassive",
            PhoenixCommandIds.ScanPassive,
            scanPayload,
            cancellationToken).ConfigureAwait(false);
        sink.Add(scanEx);

        byte[] cancelPayload = [PhoenixCommandIds.ScanPassive.Command, PhoenixCommandIds.ScanPassive.SubCommand];
        var cancelEx = await SendInterferenceCommandAsync(
            secondaryClient,
            phase,
            "CancelStop",
            PhoenixCommandIds.CancelStop,
            cancelPayload,
            cancellationToken).ConfigureAwait(false);
        sink.Add(cancelEx);
    }

    private static async Task<W2InterferenceAttempt> SendInterferenceCommandAsync(
        PhoenixProbeClient secondaryClient,
        W2InterferencePhase phase,
        string commandName,
        PhoenixCommandId commandId,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        if (!secondaryClient.IsConnected)
        {
            return new W2InterferenceAttempt(
                Phase: phase,
                CommandName: commandName,
                ConnectionLabel: secondaryClient.ConnectionLabel,
                TransportSucceeded: false,
                ResponseType: null,
                TimedOut: false,
                Disconnected: true,
                WasRejected: false,
                WasAccepted: false,
                ErrorDetail: "Secondary connection was already disconnected.");
        }

        var exchange = await secondaryClient.SendCommandAsync(
            commandId,
            payload,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var rt = exchange.Response?.ResponseType;
        var wasAccepted = exchange.Succeeded && rt is PhoenixResponseType.Success or PhoenixResponseType.MoreData;
        var wasRejected = exchange.Succeeded && rt is not null && !wasAccepted;

        return new W2InterferenceAttempt(
            Phase: phase,
            CommandName: commandName,
            ConnectionLabel: secondaryClient.ConnectionLabel,
            TransportSucceeded: exchange.Succeeded,
            ResponseType: rt,
            TimedOut: exchange.TimedOut,
            Disconnected: exchange.Disconnected,
            WasRejected: wasRejected,
            WasAccepted: wasAccepted,
            ErrorDetail: exchange.ErrorDetail);
    }

    internal static W2ExclusivityConclusion ClassifyConclusion(
        bool secondaryConnected,
        IReadOnlyList<W2InterferenceAttempt> idleAttempts,
        IReadOnlyList<W2InterferenceAttempt> activeAttempts,
        string primaryUserName,
        string postIdleUser,
        bool identityPreservedAfterIdle,
        string postActiveUser,
        bool identityPreservedAfterActive,
        bool primaryScanIntact)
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

        if (allRejected && identityPreservedAfterIdle && identityPreservedAfterActive && primaryScanIntact)
        {
            return W2ExclusivityConclusion.Enforced;
        }

        return W2ExclusivityConclusion.PartialOrAmbiguous;
    }

    private static async Task<(PhoenixLoginSource? Source, string ActiveUser)> QueryUserInfoAsync(
        PhoenixProbeClient client,
        CancellationToken cancellationToken)
    {
        var ex = await client.SendCommandAsync(PhoenixCommandIds.GetUserInfo, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!ex.Succeeded || ex.Response!.ResponseType != PhoenixResponseType.Success || ex.Response.Data.Length < 1)
        {
            return (null, string.Empty);
        }

        var source = (PhoenixLoginSource)ex.Response.Data[0];
        var user = ex.Response.Data.Length > 1
            ? Encoding.UTF8.GetString(ex.Response.Data.AsSpan(1)).TrimEnd('\0')
            : string.Empty;
        return (source, user);
    }

    private static async Task<PhoenixSystemState?> QuerySystemStateAsync(
        PhoenixProbeClient client,
        CancellationToken cancellationToken)
    {
        var ex = await client.SendCommandAsync(PhoenixCommandIds.GetSysState, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!ex.Succeeded || ex.Response!.ResponseType != PhoenixResponseType.Success || ex.Response.Data.Length < 5)
        {
            return null;
        }

        return (PhoenixSystemState)ex.Response.Data[0];
    }

    private static async Task<PhoenixSystemState?> PollPostScanStateAsync(
        PhoenixProbeClient client,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var deadline = timeProvider.GetUtcNow() + PostScanIdlePollBudget;
        PhoenixSystemState? lastState = null;

        while (true)
        {
            var state = await QuerySystemStateAsync(client, cancellationToken).ConfigureAwait(false);
            if (state.HasValue)
            {
                lastState = state.Value;
                if (lastState == PhoenixSystemState.Idle)
                {
                    return lastState;
                }
            }

            if (timeProvider.GetUtcNow() >= deadline)
            {
                return lastState;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(25), timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task TryCancelActiveScanAsync(PhoenixProbeClient client)
    {
        try
        {
            byte[] cancelPayload = [PhoenixCommandIds.ScanPassive.Command, PhoenixCommandIds.ScanPassive.SubCommand];
            await client.SendCommandAsync(
                PhoenixCommandIds.CancelStop,
                cancelPayload,
                timeout: TimeSpan.FromMilliseconds(1500),
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private static async Task<bool> TryLogoutAsync(PhoenixProbeClient client, S0ProbeOptions options, CancellationToken cancellationToken)
    {
        try
        {
            var logoutPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Logout, options.AuthKey, options.UserName);
            var logoutEx = await client.SendCommandAsync(
                PhoenixCommandIds.UserLogin,
                logoutPayload,
                timeout: TimeSpan.FromSeconds(2),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return logoutEx.Succeeded && logoutEx.Response!.ResponseType == PhoenixResponseType.Success;
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }

    private static ScanIntegrityStats EvaluateScanIntegrity(
        int startCenti,
        short intervalCenti,
        int expectedCount,
        Dictionary<uint, WavelengthPoint> pointsByIndex,
        bool duplicateIndexDetected)
    {
        var observedCount = pointsByIndex.Count;
        var isContiguous = !duplicateIndexDetected && observedCount == expectedCount;
        for (uint i = 0; isContiguous && i < (uint)expectedCount; i++)
        {
            if (!pointsByIndex.ContainsKey(i))
            {
                isContiguous = false;
            }
        }

        var ordered = pointsByIndex.OrderBy(kv => kv.Key).ToList();
        var allFinite = true;
        var isDescending = ordered.Count > 0;
        double maxResidual = 0;

        for (var i = 0; i < ordered.Count; i++)
        {
            var (idx, pt) = ordered[i];
            if (!float.IsFinite(pt.WavelengthNm))
            {
                allFinite = false;
            }

            var expectedWl = (startCenti - ((long)idx * intervalCenti)) / (double)PhoenixPayloadCodec.WavelengthScaleFactor;
            var residual = Math.Abs(pt.WavelengthNm - expectedWl);
            if (residual > maxResidual)
            {
                maxResidual = residual;
            }

            if (i > 0 && !(pt.WavelengthNm < ordered[i - 1].Value.WavelengthNm))
            {
                isDescending = false;
            }
        }

        return new ScanIntegrityStats(observedCount, isContiguous, isDescending, allFinite, maxResidual);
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

    private readonly record struct ScanIntegrityStats(
        int ObservedCount,
        bool IsContiguousFromZero,
        bool IsDescendingMonotonic,
        bool AllValuesFinite,
        double MaxResidualNm);
}
