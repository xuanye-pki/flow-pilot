using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Tracing;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Runner.Windows;

internal sealed class W4DisconnectReconnectScenario
{
    private const double WavelengthResidualToleranceNm = 1e-3;
    private static readonly TimeSpan PostCleanupIdlePollBudget = TimeSpan.FromSeconds(3);

    private readonly TimeProvider _timeProvider;

    public W4DisconnectReconnectScenario(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public async Task<ProbeWindowResult> ExecuteAsync(
        ProbeTraceLogger tracer,
        S0ProbeOptions options,
        CancellationToken cancellationToken)
    {
        var startTs = _timeProvider.GetTimestamp();
        var notes = new List<string>();

        try
        {
            var w4a = await ExecuteW4aAsync(tracer, options, notes, cancellationToken).ConfigureAwait(false);
            var w4b = await ExecuteW4bAsync(tracer, options, notes, cancellationToken).ConfigureAwait(false);

            var metrics = new W4DisconnectReconnectMetrics(
                options.ReconnectDelay,
                options.ReconnectLoginMaxAttempts,
                options.ReconnectLoginRetryInterval,
                w4a,
                w4b);

            var failures = new List<string>();
            if (w4a.FailureReason is not null)
            {
                failures.Add($"W4a: {w4a.FailureReason}");
            }

            if (w4b.FailureReason is not null)
            {
                failures.Add($"W4b: {w4b.FailureReason}");
            }

            if (w4b.BranchClassification == W4bBranchClassification.Unknown)
            {
                failures.Add($"W4b classified as Unknown: {w4b.MismatchOrUnknownReason ?? "unable to verify Branch A or Branch B"}.");
            }

            var verdict = failures.Count == 0 ? ProbeWindowVerdict.Passed : ProbeWindowVerdict.Failed;
            return new ProbeWindowResult(
                WindowId: "W4",
                Verdict: verdict,
                ElapsedMs: Math.Round(_timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3),
                W1Metrics: null,
                Notes: notes,
                FailureReason: failures.Count > 0 ? string.Join(" ", failures) : null,
                W4Metrics: metrics);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            notes.Add("W4 disconnect/reconnect window was interrupted by cancellation signal.");
            return new ProbeWindowResult(
                WindowId: "W4",
                Verdict: ProbeWindowVerdict.Aborted,
                ElapsedMs: Math.Round(_timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3),
                W1Metrics: null,
                Notes: notes,
                FailureReason: "W4 window was interrupted by cancellation signal.");
        }
    }

    private async Task<W4aPreResponseDisconnectMetrics> ExecuteW4aAsync(
        ProbeTraceLogger tracer,
        S0ProbeOptions options,
        List<string> notes,
        CancellationToken cancellationToken)
    {
        const string preLabel = "w4a-conn-1";
        const string postLabel = "w4a-conn-2";

        ushort sentSeq = 0;

        await using (var conn1 = new PhoenixProbeClient(tracer, preLabel, "W4a", options.CommandTimeout))
        {
            await conn1.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);

            var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, options.AuthKey, options.UserName);
            var loginEx = await conn1.SendCommandAsync(PhoenixCommandIds.UserLogin, loginPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!loginEx.Succeeded || loginEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return BuildFailedW4a(preLabel, postLabel, sentSeq,
                    $"Pre-disconnect UserLogin failed: {loginEx.ErrorDetail ?? loginEx.Response?.ResponseType.ToString()}");
            }

            if (options.ScanSpeed is { } targetSpeed)
            {
                var speedEx = await conn1.SendCommandAsync(
                    PhoenixCommandIds.SetScanSpeed,
                    [(byte)targetSpeed],
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!speedEx.Succeeded || speedEx.Response!.ResponseType != PhoenixResponseType.Success)
                {
                    return BuildFailedW4a(preLabel, postLabel, sentSeq,
                        $"SetScanSpeed({targetSpeed}) failed: {speedEx.ErrorDetail ?? speedEx.Response?.ResponseType.ToString()}");
                }
            }

            // Send ScanPassive and immediately sever TCP before receiving the command-level Data response.
            var scanPayload = PhoenixPayloadCodec.EncodeScanRangeRequest(
                options.StartWavelengthNm,
                options.EndWavelengthNm,
                options.IntervalNm);
            sentSeq = await conn1.SendCommandWithoutWaitingAsync(
                PhoenixCommandIds.ScanPassive,
                scanPayload,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            await conn1.DisconnectAbruptlyAsync("w4a-pre-response-disconnect").ConfigureAwait(false);
        }

        if (options.ReconnectDelay > TimeSpan.Zero)
        {
            await Task.Delay(options.ReconnectDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
        }

        await using var conn2 = new PhoenixProbeClient(tracer, postLabel, "W4a", options.CommandTimeout);
        await conn2.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);

        var loginObs = await ReconnectAndLoginWithRetriesAsync(conn2, options, cancellationToken).ConfigureAwait(false);
        if (!loginObs.LoginSucceeded)
        {
            return new W4aPreResponseDisconnectMetrics(
                preLabel,
                postLabel,
                sentSeq,
                loginObs,
                PostReconnectSystemState: null,
                PostReconnectReadResponseType: null,
                PostReconnectReadPointCount: 0,
                StartClassification: W4aStartClassification.Unknown,
                CleanupLogoutSucceeded: false,
                FailureReason: $"Post-reconnect UserLogin failed after {loginObs.AttemptCount} attempt(s): {loginObs.LastError}");
        }

        var postState = await QuerySystemStateAsync(conn2, cancellationToken).ConfigureAwait(false);

        PhoenixResponseType? readResponseType = null;
        var readPointCount = 0;
        var readEx = await conn2.SendCommandAsync(
            PhoenixCommandIds.ScanPassiveRead,
            PhoenixPayloadCodec.EncodePassiveReadRequest(0),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (readEx.Succeeded && readEx.Response is not null)
        {
            readResponseType = readEx.Response.ResponseType;
            if (readResponseType is PhoenixResponseType.MoreData or PhoenixResponseType.Success)
            {
                readPointCount = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readEx.Response.Data).Points.Count;
            }
        }

        // If the scan is still active on the instrument, cancel it cleanly before W4b.
        if (postState != PhoenixSystemState.Idle || readResponseType == PhoenixResponseType.MoreData)
        {
            await TryCancelPassiveScanAsync(conn2).ConfigureAwait(false);
            await PollUntilIdleAsync(conn2, cancellationToken).ConfigureAwait(false);
        }

        var logoutSucceeded = await TryLogoutAsync(conn2, options, cancellationToken).ConfigureAwait(false);
        await conn2.DisconnectGracefullyAsync("w4a-complete").ConfigureAwait(false);

        notes.Add(
            $"W4a: pre-response disconnect after ScanPassive(seq={sentSeq}); post-reconnect GetSysState={postState?.ToString() ?? "Unknown"}, " +
            $"ScanPassiveRead(0)={readResponseType?.ToString() ?? "Error"}; start strictly classified as Unknown.");

        string? failureReason = null;
        if (postState is null)
        {
            failureReason = "Post-reconnect GetSysState failed.";
        }
        else if (!logoutSucceeded)
        {
            failureReason = "Post-reconnect UserLogin(Logout) did not return Success.";
        }

        return new W4aPreResponseDisconnectMetrics(
            PreDisconnectConnectionLabel: preLabel,
            PostReconnectConnectionLabel: postLabel,
            SentScanPassiveSequenceNumber: sentSeq,
            ReconnectLogin: loginObs,
            PostReconnectSystemState: postState,
            PostReconnectReadResponseType: readResponseType,
            PostReconnectReadPointCount: readPointCount,
            StartClassification: W4aStartClassification.Unknown,
            CleanupLogoutSucceeded: logoutSucceeded,
            FailureReason: failureReason);
    }

    private async Task<W4bMidReadDisconnectMetrics> ExecuteW4bAsync(
        ProbeTraceLogger tracer,
        S0ProbeOptions options,
        List<string> notes,
        CancellationToken cancellationToken)
    {
        const string preLabel = "w4b-conn-1";
        const string postLabel = "w4b-conn-2";

        var startCenti = (int)MathF.Round(options.StartWavelengthNm * PhoenixPayloadCodec.WavelengthScaleFactor);
        var endCenti = (int)MathF.Round(options.EndWavelengthNm * PhoenixPayloadCodec.WavelengthScaleFactor);
        var intervalCenti = (short)MathF.Round(options.IntervalNm * PhoenixPayloadCodec.WavelengthScaleFactor);
        var expectedCount = (Math.Abs(startCenti - endCenti) / intervalCenti) + 1;

        var preservedPoints = new Dictionary<uint, WavelengthPoint>(expectedCount);
        uint lastConfirmedNextIndex = 0;

        await using (var conn1 = new PhoenixProbeClient(tracer, preLabel, "W4b", options.CommandTimeout))
        {
            await conn1.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);

            var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, options.AuthKey, options.UserName);
            var loginEx = await conn1.SendCommandAsync(PhoenixCommandIds.UserLogin, loginPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!loginEx.Succeeded || loginEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return BuildFailedW4b(preLabel, postLabel, expectedCount, 0, 0,
                    $"Pre-disconnect UserLogin failed: {loginEx.ErrorDetail ?? loginEx.Response?.ResponseType.ToString()}");
            }

            if (options.ScanSpeed is { } targetSpeed)
            {
                var speedEx = await conn1.SendCommandAsync(
                    PhoenixCommandIds.SetScanSpeed,
                    [(byte)targetSpeed],
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!speedEx.Succeeded || speedEx.Response!.ResponseType != PhoenixResponseType.Success)
                {
                    return BuildFailedW4b(preLabel, postLabel, expectedCount, 0, 0,
                        $"SetScanSpeed({targetSpeed}) failed: {speedEx.ErrorDetail ?? speedEx.Response?.ResponseType.ToString()}");
                }
            }

            var scanPayload = PhoenixPayloadCodec.EncodeScanRangeRequest(
                options.StartWavelengthNm,
                options.EndWavelengthNm,
                options.IntervalNm);
            var startEx = await conn1.SendCommandAsync(PhoenixCommandIds.ScanPassive, scanPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!startEx.Succeeded || startEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return BuildFailedW4b(preLabel, postLabel, expectedCount, 0, 0,
                    $"ScanPassive start failed: {startEx.ErrorDetail ?? startEx.Response?.ResponseType.ToString()}");
            }

            var preDeadline = _timeProvider.GetUtcNow() + options.ScanTimeout;
            while (preservedPoints.Count == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_timeProvider.GetUtcNow() > preDeadline)
                {
                    return BuildFailedW4b(preLabel, postLabel, expectedCount, 0, 0,
                        "Timed out waiting for first non-empty ScanPassiveRead batch before disconnect.");
                }

                var readEx = await conn1.SendCommandAsync(
                    PhoenixCommandIds.ScanPassiveRead,
                    PhoenixPayloadCodec.EncodePassiveReadRequest(lastConfirmedNextIndex),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!readEx.Succeeded || readEx.Response is null)
                {
                    return BuildFailedW4b(preLabel, postLabel, expectedCount, 0, 0,
                        $"Pre-disconnect ScanPassiveRead failed: {readEx.ErrorDetail}");
                }

                if (readEx.Response.ResponseType is not (PhoenixResponseType.MoreData or PhoenixResponseType.Success))
                {
                    return BuildFailedW4b(preLabel, postLabel, expectedCount, 0, 0,
                        $"Pre-disconnect ScanPassiveRead returned unexpected {readEx.Response.ResponseType}.");
                }

                var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readEx.Response.Data);
                if (decoded.Points.Count > 0)
                {
                    if (!TryValidateBatchAgainstFrozenGrid(
                        decoded,
                        lastConfirmedNextIndex,
                        startCenti,
                        intervalCenti,
                        expectedCount,
                        preservedPoints,
                        out var gridError))
                    {
                        return BuildFailedW4b(preLabel, postLabel, expectedCount, preservedPoints.Count, lastConfirmedNextIndex,
                            $"Pre-disconnect batch grid validation failed: {gridError}");
                    }

                    for (var i = 0; i < decoded.Points.Count; i++)
                    {
                        preservedPoints[decoded.StartIndex + (uint)i] = decoded.Points[i];
                    }

                    lastConfirmedNextIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                    break;
                }

                if (readEx.Response.ResponseType == PhoenixResponseType.Success)
                {
                    return BuildFailedW4b(preLabel, postLabel, expectedCount, 0, 0,
                        "Scan completed with 0 points before disconnect.");
                }

                await Task.Delay(options.PollInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
            }

            // Abruptly sever TCP after confirming at least 1 batch.
            await conn1.DisconnectAbruptlyAsync("w4b-mid-read-disconnect").ConfigureAwait(false);
        }

        var preDisconnectCount = preservedPoints.Count;

        if (options.ReconnectDelay > TimeSpan.Zero)
        {
            await Task.Delay(options.ReconnectDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
        }

        await using var conn2 = new PhoenixProbeClient(tracer, postLabel, "W4b", options.CommandTimeout);
        await conn2.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);

        var loginObs = await ReconnectAndLoginWithRetriesAsync(conn2, options, cancellationToken).ConfigureAwait(false);

        // Verify no intervening foreign controller was observed before or after login.
        var ownershipVerified = IsOwnershipClean(loginObs, options.UserName, out var ownershipReason);

        if (!loginObs.LoginSucceeded)
        {
            var reason = ownershipReason ?? $"Post-reconnect UserLogin failed after {loginObs.AttemptCount} attempt(s): {loginObs.LastError}";
            await conn2.DisconnectGracefullyAsync("w4b-login-failed").ConfigureAwait(false);
            notes.Add($"W4b: reconnect login failed ({reason}); downgraded to Unknown.");

            return new W4bMidReadDisconnectMetrics(
                PreDisconnectConnectionLabel: preLabel,
                PostReconnectConnectionLabel: postLabel,
                ExpectedPointCount: expectedCount,
                PreDisconnectConfirmedPointCount: preDisconnectCount,
                LastConfirmedNextIndex: lastConfirmedNextIndex,
                ReconnectLogin: loginObs,
                PostReconnectSystemState: null,
                FirstPostReconnectReadResponseType: null,
                PostReconnectResumedPointCount: 0,
                TotalPreservedPointCount: preDisconnectCount,
                OwnershipVerified: ownershipVerified,
                ResumedGridMatched: false,
                BranchClassification: W4bBranchClassification.Unknown,
                SettlementOutcome: W4bSettlementOutcome.Unknown,
                MismatchOrUnknownReason: reason,
                CleanupLogoutSucceeded: false,
                FailureReason: null);
        }

        var postState = await QuerySystemStateAsync(conn2, cancellationToken).ConfigureAwait(false);
        if (postState is null)
        {
            var logoutAfterErr = await TryLogoutAsync(conn2, options, cancellationToken).ConfigureAwait(false);
            await conn2.DisconnectGracefullyAsync("w4b-state-error").ConfigureAwait(false);
            return new W4bMidReadDisconnectMetrics(
                preLabel, postLabel, expectedCount, preDisconnectCount, lastConfirmedNextIndex,
                loginObs, null, null, 0, preDisconnectCount, ownershipVerified, false,
                W4bBranchClassification.Unknown, W4bSettlementOutcome.Unknown,
                "Post-reconnect GetSysState failed.", logoutAfterErr, "Post-reconnect GetSysState failed.");
        }

        var nextIndex = lastConfirmedNextIndex;
        var firstReadEx = await conn2.SendCommandAsync(
            PhoenixCommandIds.ScanPassiveRead,
            PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!firstReadEx.Succeeded || firstReadEx.Response is null)
        {
            var logoutAfterErr = await TryLogoutAsync(conn2, options, cancellationToken).ConfigureAwait(false);
            await conn2.DisconnectGracefullyAsync("w4b-read-error").ConfigureAwait(false);
            return new W4bMidReadDisconnectMetrics(
                preLabel, postLabel, expectedCount, preDisconnectCount, lastConfirmedNextIndex,
                loginObs, postState, null, 0, preDisconnectCount, ownershipVerified, false,
                W4bBranchClassification.Unknown, W4bSettlementOutcome.Unknown,
                $"Post-reconnect ScanPassiveRead failed: {firstReadEx.ErrorDetail}", logoutAfterErr, null);
        }

        var firstResponseType = firstReadEx.Response.ResponseType;
        var branch = W4bBranchClassification.Unknown;
        var settlement = W4bSettlementOutcome.Unknown;
        var resumedCount = 0;
        var resumedGridMatched = true;
        string? mismatchOrUnknownReason = null;

        if (firstResponseType == PhoenixResponseType.InvalidParameter && postState == PhoenixSystemState.Idle)
        {
            // Branch A: disconnect cleared the passive buffer; settle as Interrupted and preserve pre-disconnect prefix.
            branch = W4bBranchClassification.BranchABufferCleared;
            settlement = W4bSettlementOutcome.Interrupted;
            notes.Add(
                $"W4b: Branch A (buffer cleared on disconnect) — InvalidParameter with GetSysState=Idle; " +
                $"settled Interrupted preserving {preDisconnectCount}/{expectedCount} pre-disconnect points.");
        }
        else if (firstResponseType is PhoenixResponseType.MoreData or PhoenixResponseType.Success)
        {
            // Data path: strictly require clean ownership AND frozen wavelength grid match before merging any resumed points.
            if (!ownershipVerified)
            {
                resumedGridMatched = false;
                branch = W4bBranchClassification.Unknown;
                settlement = W4bSettlementOutcome.Unknown;
                mismatchOrUnknownReason = ownershipReason ?? "Unable to rule out intervening controller ownership during reconnect.";
                notes.Add($"W4b: halted resume and downgraded to Unknown due to ownership check failure ({mismatchOrUnknownReason}).");
            }
            else
            {
                var currentRead = firstReadEx.Response;
                var resumeDeadline = _timeProvider.GetUtcNow() + options.ScanTimeout;

                while (true)
                {
                    var rt = currentRead.ResponseType;
                    if (rt is not (PhoenixResponseType.MoreData or PhoenixResponseType.Success))
                    {
                        branch = W4bBranchClassification.Unknown;
                        settlement = W4bSettlementOutcome.Unknown;
                        resumedGridMatched = false;
                        mismatchOrUnknownReason = $"Unexpected response {rt} while draining resumed buffer at index {nextIndex}.";
                        break;
                    }

                    var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(currentRead.Data);
                    if (decoded.Points.Count > 0)
                    {
                        if (!TryValidateBatchAgainstFrozenGrid(
                            decoded,
                            nextIndex,
                            startCenti,
                            intervalCenti,
                            expectedCount,
                            preservedPoints,
                            out var gridError))
                        {
                            resumedGridMatched = false;
                            branch = W4bBranchClassification.Unknown;
                            settlement = W4bSettlementOutcome.Unknown;
                            mismatchOrUnknownReason = gridError;
                            notes.Add($"W4b: halted resume immediately on grid mismatch and downgraded to Unknown ({gridError}).");
                            break;
                        }

                        for (var i = 0; i < decoded.Points.Count; i++)
                        {
                            var idx = decoded.StartIndex + (uint)i;
                            if (preservedPoints.TryAdd(idx, decoded.Points[i]))
                            {
                                resumedCount++;
                            }
                        }

                        nextIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                    }

                    if (rt == PhoenixResponseType.Success)
                    {
                        branch = W4bBranchClassification.BranchBBufferRetained;
                        settlement = preservedPoints.Count == expectedCount
                            ? W4bSettlementOutcome.Completed
                            : W4bSettlementOutcome.Interrupted;
                        notes.Add(
                            $"W4b: Branch B (buffer retained across disconnect) — ownership & frozen grid verified; " +
                            $"resumed {resumedCount} points, total preserved {preservedPoints.Count}/{expectedCount}, settled {settlement}.");
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    if (_timeProvider.GetUtcNow() > resumeDeadline)
                    {
                        branch = W4bBranchClassification.Unknown;
                        settlement = W4bSettlementOutcome.Unknown;
                        resumedGridMatched = false;
                        mismatchOrUnknownReason = $"Timed out draining resumed passive buffer at index {nextIndex}/{expectedCount}.";
                        break;
                    }

                    if (decoded.Points.Count == 0)
                    {
                        await Task.Delay(options.PollInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
                    }

                    var nextReadEx = await conn2.SendCommandAsync(
                        PhoenixCommandIds.ScanPassiveRead,
                        PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex),
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    if (!nextReadEx.Succeeded || nextReadEx.Response is null)
                    {
                        branch = W4bBranchClassification.Unknown;
                        settlement = W4bSettlementOutcome.Unknown;
                        resumedGridMatched = false;
                        mismatchOrUnknownReason = $"Transport error draining resumed buffer at index {nextIndex}: {nextReadEx.ErrorDetail}";
                        break;
                    }

                    currentRead = nextReadEx.Response;
                }
            }
        }
        else
        {
            resumedGridMatched = false;
            branch = W4bBranchClassification.Unknown;
            settlement = W4bSettlementOutcome.Unknown;
            mismatchOrUnknownReason = $"Post-reconnect ScanPassiveRead returned {firstResponseType} with GetSysState={postState}.";
            notes.Add($"W4b: classified as Unknown ({mismatchOrUnknownReason}).");
        }

        // Ensure instrument is idle before logging out.
        var finalState = await QuerySystemStateAsync(conn2, cancellationToken).ConfigureAwait(false);
        if (finalState is not null && finalState != PhoenixSystemState.Idle)
        {
            await TryCancelPassiveScanAsync(conn2).ConfigureAwait(false);
            await PollUntilIdleAsync(conn2, cancellationToken).ConfigureAwait(false);
        }

        var logoutSucceeded = await TryLogoutAsync(conn2, options, cancellationToken).ConfigureAwait(false);
        await conn2.DisconnectGracefullyAsync("w4b-complete").ConfigureAwait(false);

        return new W4bMidReadDisconnectMetrics(
            PreDisconnectConnectionLabel: preLabel,
            PostReconnectConnectionLabel: postLabel,
            ExpectedPointCount: expectedCount,
            PreDisconnectConfirmedPointCount: preDisconnectCount,
            LastConfirmedNextIndex: lastConfirmedNextIndex,
            ReconnectLogin: loginObs,
            PostReconnectSystemState: postState,
            FirstPostReconnectReadResponseType: firstResponseType,
            PostReconnectResumedPointCount: resumedCount,
            TotalPreservedPointCount: preservedPoints.Count,
            OwnershipVerified: ownershipVerified,
            ResumedGridMatched: resumedGridMatched,
            BranchClassification: branch,
            SettlementOutcome: settlement,
            MismatchOrUnknownReason: mismatchOrUnknownReason,
            CleanupLogoutSucceeded: logoutSucceeded,
            FailureReason: !logoutSucceeded ? "Post-reconnect UserLogin(Logout) did not return Success." : null);
    }

    private async Task<W4ReconnectLoginObservation> ReconnectAndLoginWithRetriesAsync(
        PhoenixProbeClient client,
        S0ProbeOptions options,
        CancellationToken cancellationToken)
    {
        var (sourceBefore, userBefore) = await QueryUserInfoAsync(client, cancellationToken).ConfigureAwait(false);

        var attempts = 0;
        var loginFailedCount = 0;
        var loginSucceeded = false;
        string? lastError = null;
        var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, options.AuthKey, options.UserName);

        for (var attempt = 1; attempt <= options.ReconnectLoginMaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempts = attempt;

            var ex = await client.SendCommandAsync(
                PhoenixCommandIds.UserLogin,
                loginPayload,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (ex.Succeeded && ex.Response!.ResponseType == PhoenixResponseType.Success)
            {
                loginSucceeded = true;
                lastError = null;
                break;
            }

            if (ex.Succeeded && ex.Response!.ResponseType == PhoenixResponseType.LoginFailed)
            {
                loginFailedCount++;
                lastError = "LoginFailed (possible half-open TCP session or active controller).";
            }
            else
            {
                lastError = ex.ErrorDetail ?? ex.Response?.ResponseType.ToString() ?? "Unknown login error";
            }

            if (attempt < options.ReconnectLoginMaxAttempts && options.ReconnectLoginRetryInterval > TimeSpan.Zero)
            {
                await Task.Delay(options.ReconnectLoginRetryInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }

        var (sourceAfter, userAfter) = loginSucceeded
            ? await QueryUserInfoAsync(client, cancellationToken).ConfigureAwait(false)
            : (null, string.Empty);

        return new W4ReconnectLoginObservation(
            AttemptCount: attempts,
            LoginFailedCount: loginFailedCount,
            LoginSucceeded: loginSucceeded,
            LastError: lastError,
            ObservedLoginSourceBeforeLogin: sourceBefore,
            ObservedActiveUserBeforeLogin: userBefore,
            ObservedLoginSourceAfterLogin: sourceAfter,
            ObservedActiveUserAfterLogin: userAfter);
    }

    private static bool IsOwnershipClean(
        W4ReconnectLoginObservation loginObs,
        string expectedUserName,
        out string? reason)
    {
        if (loginObs.ObservedLoginSourceBeforeLogin is null)
        {
            reason = "GetUserInfo before reconnect login failed; cannot rule out foreign controller.";
            return false;
        }

        if (loginObs.ObservedLoginSourceBeforeLogin != PhoenixLoginSource.Idle &&
            !string.Equals(loginObs.ObservedActiveUserBeforeLogin, expectedUserName, StringComparison.Ordinal))
        {
            reason = $"Intervening controller '{loginObs.ObservedActiveUserBeforeLogin}' (source={loginObs.ObservedLoginSourceBeforeLogin}) observed before reconnect login.";
            return false;
        }

        if (!loginObs.LoginSucceeded)
        {
            reason = $"Reconnect UserLogin failed ({loginObs.LastError}).";
            return false;
        }

        if (loginObs.ObservedLoginSourceAfterLogin is null ||
            loginObs.ObservedLoginSourceAfterLogin == PhoenixLoginSource.Idle ||
            !string.Equals(loginObs.ObservedActiveUserAfterLogin, expectedUserName, StringComparison.Ordinal))
        {
            reason = $"Post-login GetUserInfo reported unexpected controller '{loginObs.ObservedActiveUserAfterLogin}' (source={loginObs.ObservedLoginSourceAfterLogin?.ToString() ?? "Unknown"}).";
            return false;
        }

        reason = null;
        return true;
    }

    private static bool TryValidateBatchAgainstFrozenGrid(
        PassiveScanReadPayload decoded,
        uint expectedStartIndex,
        int startCenti,
        short intervalCenti,
        int expectedCount,
        Dictionary<uint, WavelengthPoint> preservedPoints,
        out string? error)
    {
        if (decoded.StartIndex != expectedStartIndex)
        {
            error = $"ScanPassiveRead StartIndex mismatch: observed {decoded.StartIndex}, expected {expectedStartIndex}.";
            return false;
        }

        for (var i = 0; i < decoded.Points.Count; i++)
        {
            var idx = decoded.StartIndex + (uint)i;
            if (idx >= (uint)expectedCount)
            {
                error = $"Resumed point index {idx} exceeds frozen expected point count {expectedCount}.";
                return false;
            }

            var pt = decoded.Points[i];
            if (!float.IsFinite(pt.WavelengthNm))
            {
                error = $"Non-finite wavelength value at index {idx}.";
                return false;
            }

            var expectedWl = (startCenti - ((long)idx * intervalCenti)) / (double)PhoenixPayloadCodec.WavelengthScaleFactor;
            var residual = Math.Abs(pt.WavelengthNm - expectedWl);
            if (residual > WavelengthResidualToleranceNm)
            {
                error = FormattableString.Invariant(
                    $"Wavelength grid mismatch at index {idx}: observed {pt.WavelengthNm:F4} nm, expected {expectedWl:F4} nm (residual {residual:E3} nm > tolerance {WavelengthResidualToleranceNm:E3} nm).");
                return false;
            }

            if (idx > 0 && i == 0 && preservedPoints.TryGetValue(idx - 1, out var prevPreserved) && !(pt.WavelengthNm < prevPreserved.WavelengthNm))
            {
                error = FormattableString.Invariant(
                    $"Resumed wavelength at index {idx} ({pt.WavelengthNm:F4} nm) is not strictly descending from previous confirmed point ({prevPreserved.WavelengthNm:F4} nm).");
                return false;
            }

            if (i > 0 && !(pt.WavelengthNm < decoded.Points[i - 1].WavelengthNm))
            {
                error = FormattableString.Invariant(
                    $"Resumed wavelength at index {idx} ({pt.WavelengthNm:F4} nm) is not strictly descending from index {idx - 1} ({decoded.Points[i - 1].WavelengthNm:F4} nm).");
                return false;
            }
        }

        error = null;
        return true;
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

        _ = BinaryPrimitives.ReadUInt32LittleEndian(ex.Response.Data.AsSpan(1, 4));
        return (PhoenixSystemState)ex.Response.Data[0];
    }

    private async Task PollUntilIdleAsync(PhoenixProbeClient client, CancellationToken cancellationToken)
    {
        var deadline = _timeProvider.GetUtcNow() + PostCleanupIdlePollBudget;
        while (true)
        {
            var state = await QuerySystemStateAsync(client, cancellationToken).ConfigureAwait(false);
            if (state == PhoenixSystemState.Idle || _timeProvider.GetUtcNow() >= deadline)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(25), _timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task TryCancelPassiveScanAsync(PhoenixProbeClient client)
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
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private static async Task<bool> TryLogoutAsync(
        PhoenixProbeClient client,
        S0ProbeOptions options,
        CancellationToken cancellationToken)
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
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or TimeoutException or OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }

    private static W4aPreResponseDisconnectMetrics BuildFailedW4a(
        string preLabel,
        string postLabel,
        ushort sentSeq,
        string reason)
        => new(
            preLabel,
            postLabel,
            sentSeq,
            new W4ReconnectLoginObservation(0, 0, false, reason, null, string.Empty, null, string.Empty),
            null,
            null,
            0,
            W4aStartClassification.Unknown,
            false,
            reason);

    private static W4bMidReadDisconnectMetrics BuildFailedW4b(
        string preLabel,
        string postLabel,
        int expectedCount,
        int preConfirmedCount,
        uint lastConfirmedNextIndex,
        string reason)
        => new(
            preLabel,
            postLabel,
            expectedCount,
            preConfirmedCount,
            lastConfirmedNextIndex,
            new W4ReconnectLoginObservation(0, 0, false, reason, null, string.Empty, null, string.Empty),
            null,
            null,
            0,
            preConfirmedCount,
            OwnershipVerified: false,
            ResumedGridMatched: false,
            BranchClassification: W4bBranchClassification.Unknown,
            SettlementOutcome: W4bSettlementOutcome.Unknown,
            MismatchOrUnknownReason: reason,
            CleanupLogoutSucceeded: false,
            FailureReason: reason);
}
