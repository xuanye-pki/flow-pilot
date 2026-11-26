using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Runner.Windows;

internal static class W5IdempotencyAndErrorsScenario
{
    private const uint SkipAheadOffsetPoints = 10;

    public static async Task<ProbeWindowResult> ExecuteAsync(
        PhoenixProbeClient client,
        S0ProbeOptions options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        client.CurrentWindow = "W5";
        var startTs = timeProvider.GetTimestamp();
        var notes = new List<string>();
        var loggedIn = false;
        var logoutSucceeded = false;
        var scanStarted = false;

        var grid = WavelengthGridSpec.FromRange(options.StartWavelengthNm, options.EndWavelengthNm, options.IntervalNm);
        var expectedCount = grid.ExpectedCount;

        var pointsByIndex = new Dictionary<uint, WavelengthPoint>(expectedCount);
        var chunkCount = 0;

        PhoenixResponseType? unauthenticatedScanResponse = null;
        PhoenixResponseType? busyScanResponse = null;

        uint repeatReadStartIndex = 0;
        PhoenixResponseType? repeatReadResponse = null;
        var repeatReadReturnedCount = 0;
        var deduplicatedCount = 0;

        var integrityConflictDetected = false;
        var acquisitionIsolated = false;
        W5IntegrityConflictDetail? integrityConflict = null;

        uint? rewindCursorBefore = null;
        uint? rewindRequestedIndex = null;
        PhoenixResponseType? rewindReadResponse = null;

        uint? skipAheadRequestedIndex = null;
        PhoenixResponseType? skipAheadResponse = null;
        int? skipAheadReturnedCount = null;

        PhoenixSystemState? postScanState = null;

        var scanPayload = PhoenixPayloadCodec.EncodeScanRangeRequest(
            options.StartWavelengthNm,
            options.EndWavelengthNm,
            options.IntervalNm);

        try
        {
            // (e) Unauthenticated ScanPassive probe (expected: NotLogin)
            var unauthEx = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassive,
                scanPayload,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!unauthEx.Succeeded || unauthEx.Response is null)
            {
                return BuildResult(
                    startTs,
                    timeProvider,
                    ProbeWindowVerdict.Failed,
                    BuildMetrics(),
                    notes,
                    $"Unauthenticated ScanPassive transport failure: {unauthEx.ErrorDetail}");
            }

            unauthenticatedScanResponse = unauthEx.Response.ResponseType;
            notes.Add($"(e) Unauthenticated ScanPassive returned {unauthenticatedScanResponse}.");

            // Login for authenticated W5 probes
            var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(
                PhoenixLoginType.Login,
                options.AuthKey,
                options.UserName);
            var loginEx = await client.SendCommandAsync(
                PhoenixCommandIds.UserLogin,
                loginPayload,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!loginEx.Succeeded || loginEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return BuildResult(
                    startTs,
                    timeProvider,
                    ProbeWindowVerdict.Failed,
                    BuildMetrics(),
                    notes,
                    $"UserLogin failed: {loginEx.ErrorDetail ?? loginEx.Response?.ResponseType.ToString()}");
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
                    return BuildResult(
                        startTs,
                        timeProvider,
                        ProbeWindowVerdict.Failed,
                        BuildMetrics(),
                        notes,
                        $"SetScanSpeed({targetSpeed}) failed: {speedEx.ErrorDetail ?? speedEx.Response?.ResponseType.ToString()}");
                }
            }

            // Start dual-beam wavelength Passive Scan
            var startEx = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassive,
                scanPayload,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!startEx.Succeeded || startEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return BuildResult(
                    startTs,
                    timeProvider,
                    ProbeWindowVerdict.Failed,
                    BuildMetrics(),
                    notes,
                    $"ScanPassive start failed: {startEx.ErrorDetail ?? startEx.Response?.ResponseType.ToString()}");
            }

            scanStarted = true;

            // (f) Conflicting ScanPassive while scan is active (expected: SystemBusy)
            var busyEx = await client.SendCommandAsync(
                PhoenixCommandIds.ScanPassive,
                scanPayload,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!busyEx.Succeeded || busyEx.Response is null)
            {
                return BuildResult(
                    startTs,
                    timeProvider,
                    ProbeWindowVerdict.Failed,
                    BuildMetrics(),
                    notes,
                    $"Busy ScanPassive probe transport failure: {busyEx.ErrorDetail}");
            }

            busyScanResponse = busyEx.Response.ResponseType;
            notes.Add($"(f) Conflicting ScanPassive while busy returned {busyScanResponse}.");

            // Read first non-empty chunk at StartIndex=0
            uint nextIndex = 0;
            var scanDeadline = timeProvider.GetUtcNow() + options.ScanTimeout;
            var scanCompleted = false;
            string? readFailure = null;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (timeProvider.GetUtcNow() > scanDeadline)
                {
                    readFailure = $"Passive scan exceeded ScanTimeout ({options.ScanTimeout.TotalSeconds:F1}s) awaiting initial chunk.";
                    break;
                }

                var firstReadEx = await client.SendCommandAsync(
                    PhoenixCommandIds.ScanPassiveRead,
                    PhoenixPayloadCodec.EncodePassiveReadRequest(0),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                chunkCount++;

                if (!firstReadEx.Succeeded || firstReadEx.Response is null)
                {
                    readFailure = $"Initial ScanPassiveRead(0) transport failure: {firstReadEx.ErrorDetail}";
                    break;
                }

                var rt = firstReadEx.Response.ResponseType;
                if (rt is not (PhoenixResponseType.MoreData or PhoenixResponseType.Success))
                {
                    readFailure = $"Initial ScanPassiveRead(0) returned unexpected response {rt}.";
                    break;
                }

                var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(firstReadEx.Response.Data);
                if (decoded.Points.Count > 0)
                {
                    if (decoded.StartIndex != 0)
                    {
                        readFailure = $"Initial ScanPassiveRead(0) returned mismatched StartIndex={decoded.StartIndex}.";
                        break;
                    }

                    MergeBatchStrict(decoded.StartIndex, decoded.Points);
                    nextIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                    scanCompleted = rt == PhoenixResponseType.Success;
                    break;
                }

                if (rt == PhoenixResponseType.Success)
                {
                    scanCompleted = true;
                    break;
                }

                await Task.Delay(options.PollInterval, timeProvider, cancellationToken).ConfigureAwait(false);
            }

            // (a) & (b) Same-StartIndex idempotent repeat read + strict integrity conflict isolation
            if (readFailure is null && nextIndex > 0)
            {
                repeatReadStartIndex = 0;
                var repeatEx = await client.SendCommandAsync(
                    PhoenixCommandIds.ScanPassiveRead,
                    PhoenixPayloadCodec.EncodePassiveReadRequest(repeatReadStartIndex),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                chunkCount++;

                if (!repeatEx.Succeeded || repeatEx.Response is null)
                {
                    readFailure = $"Repeat ScanPassiveRead({repeatReadStartIndex}) transport failure: {repeatEx.ErrorDetail}";
                }
                else
                {
                    repeatReadResponse = repeatEx.Response.ResponseType;
                    if (repeatReadResponse is not (PhoenixResponseType.MoreData or PhoenixResponseType.Success))
                    {
                        readFailure = $"Repeat ScanPassiveRead({repeatReadStartIndex}) returned unexpected response {repeatReadResponse}.";
                    }
                    else
                    {
                        var repeatDecoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(repeatEx.Response.Data);
                        repeatReadReturnedCount = repeatDecoded.Points.Count;
                        if (repeatDecoded.Points.Count > 0 && repeatDecoded.StartIndex != repeatReadStartIndex)
                        {
                            readFailure = $"Repeat ScanPassiveRead({repeatReadStartIndex}) returned mismatched StartIndex={repeatDecoded.StartIndex}.";
                        }
                        else
                        {
                            var conflict = MergeBatchStrict(repeatDecoded.StartIndex, repeatDecoded.Points);
                            if (conflict is not null)
                            {
                                integrityConflictDetected = true;
                                acquisitionIsolated = true;
                                integrityConflict = conflict;
                                notes.Add(
                                    $"(b) Integrity conflict detected at index {conflict.PointIndex} on fields [{string.Join(", ", conflict.ConflictingFields)}]; original value preserved and acquisition isolated.");
                            }
                            else
                            {
                                var repeatEnd = repeatDecoded.StartIndex + (uint)repeatDecoded.Points.Count;
                                if (repeatEnd > nextIndex)
                                {
                                    nextIndex = repeatEnd;
                                }

                                if (repeatReadResponse == PhoenixResponseType.Success)
                                {
                                    scanCompleted = true;
                                }

                                notes.Add(
                                    $"(a) Repeat ScanPassiveRead({repeatReadStartIndex}) returned {repeatReadResponse} with {repeatReadReturnedCount} points; deduplicated {deduplicatedCount} identical points.");
                            }
                        }
                    }
                }
            }

            // If integrity conflict was detected, immediately terminate normal merging, cancel active scan, and isolate!
            if (integrityConflictDetected)
            {
                if (scanStarted && client.IsConnected)
                {
                    await PhoenixProbeSessionHelpers.TryCancelPassiveScanAsync(client).ConfigureAwait(false);
                    scanStarted = false;
                }

                postScanState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(client, timeProvider, cancellationToken).ConfigureAwait(false);
                logoutSucceeded = await PhoenixProbeSessionHelpers.TryLogoutAsync(client, options, cancellationToken).ConfigureAwait(false);
                loggedIn = false;

                var conflictReason =
                    $"Integrity conflict isolated at index {integrityConflict!.PointIndex} " +
                    $"(fields: {string.Join(", ", integrityConflict.ConflictingFields)}; last-write-wins prohibited, original value preserved).";

                return BuildResult(
                    startTs,
                    timeProvider,
                    ProbeWindowVerdict.Failed,
                    BuildMetrics(),
                    notes,
                    conflictReason);
            }

            // Advance cursor by reading at nextIndex (> 0) so the instrument evicts [0..nextIndex-1], then probe (c) rewind
            var rewindProbed = false;
            if (readFailure is null && nextIndex > 0)
            {
                // Always issue at least one read at nextIndex to advance DeletedBeforeIndex to nextIndex
                var advanceEx = await client.SendCommandAsync(
                    PhoenixCommandIds.ScanPassiveRead,
                    PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                chunkCount++;

                if (!advanceEx.Succeeded || advanceEx.Response is null)
                {
                    readFailure = $"ScanPassiveRead({nextIndex}) transport failure: {advanceEx.ErrorDetail}";
                }
                else
                {
                    var rt = advanceEx.Response.ResponseType;
                    if (rt is not (PhoenixResponseType.MoreData or PhoenixResponseType.Success))
                    {
                        readFailure = $"ScanPassiveRead({nextIndex}) returned unexpected response {rt}.";
                    }
                    else
                    {
                        var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(advanceEx.Response.Data);
                        if (decoded.Points.Count > 0)
                        {
                            if (decoded.StartIndex != nextIndex)
                            {
                                readFailure = $"ScanPassiveRead({nextIndex}) returned mismatched StartIndex={decoded.StartIndex}.";
                            }
                            else
                            {
                                var conflict = MergeBatchStrict(decoded.StartIndex, decoded.Points);
                                if (conflict is not null)
                                {
                                    integrityConflictDetected = true;
                                    acquisitionIsolated = true;
                                    integrityConflict = conflict;
                                }
                                else
                                {
                                    nextIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                                }
                            }
                        }

                        if (rt == PhoenixResponseType.Success)
                        {
                            scanCompleted = true;
                        }
                    }
                }

                if (integrityConflictDetected)
                {
                    if (scanStarted && client.IsConnected)
                    {
                        await PhoenixProbeSessionHelpers.TryCancelPassiveScanAsync(client).ConfigureAwait(false);
                        scanStarted = false;
                    }

                    postScanState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(client, timeProvider, cancellationToken).ConfigureAwait(false);
                    logoutSucceeded = await PhoenixProbeSessionHelpers.TryLogoutAsync(client, options, cancellationToken).ConfigureAwait(false);
                    loggedIn = false;

                    var conflictReason =
                        $"Integrity conflict isolated at index {integrityConflict!.PointIndex} " +
                        $"(fields: {string.Join(", ", integrityConflict.ConflictingFields)}; last-write-wins prohibited, original value preserved).";

                    return BuildResult(
                        startTs,
                        timeProvider,
                        ProbeWindowVerdict.Failed,
                        BuildMetrics(),
                        notes,
                        conflictReason);
                }

                // (c) Rewind behind advanced cursor (expected: InvalidParameter)
                if (readFailure is null)
                {
                    rewindCursorBefore = nextIndex;
                    rewindRequestedIndex = 0;
                    var rewindEx = await client.SendCommandAsync(
                        PhoenixCommandIds.ScanPassiveRead,
                        PhoenixPayloadCodec.EncodePassiveReadRequest(rewindRequestedIndex.Value),
                        cancellationToken: cancellationToken).ConfigureAwait(false);

                    if (!rewindEx.Succeeded || rewindEx.Response is null)
                    {
                        readFailure = $"Rewind ScanPassiveRead(0) transport failure: {rewindEx.ErrorDetail}";
                    }
                    else
                    {
                        rewindReadResponse = rewindEx.Response.ResponseType;
                        rewindProbed = true;
                        notes.Add($"(c) Rewind ScanPassiveRead(0) after cursor={rewindCursorBefore} returned {rewindReadResponse}.");
                    }
                }
            }

            // Drain any remaining chunks of Scan 1 until Success
            while (readFailure is null && !scanCompleted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (timeProvider.GetUtcNow() > scanDeadline)
                {
                    readFailure = $"Passive scan exceeded ScanTimeout ({options.ScanTimeout.TotalSeconds:F1}s) at index {nextIndex}/{expectedCount}.";
                    break;
                }

                var readEx = await client.SendCommandAsync(
                    PhoenixCommandIds.ScanPassiveRead,
                    PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                chunkCount++;

                if (!readEx.Succeeded || readEx.Response is null)
                {
                    readFailure = $"ScanPassiveRead({nextIndex}) transport failure: {readEx.ErrorDetail}";
                    break;
                }

                var rt = readEx.Response.ResponseType;
                if (rt is not (PhoenixResponseType.MoreData or PhoenixResponseType.Success))
                {
                    readFailure = $"ScanPassiveRead({nextIndex}) returned unexpected response {rt}.";
                    break;
                }

                var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readEx.Response.Data);
                if (decoded.Points.Count > 0)
                {
                    if (decoded.StartIndex != nextIndex)
                    {
                        readFailure = $"ScanPassiveRead({nextIndex}) returned mismatched StartIndex={decoded.StartIndex}.";
                        break;
                    }

                    var conflict = MergeBatchStrict(decoded.StartIndex, decoded.Points);
                    if (conflict is not null)
                    {
                        integrityConflictDetected = true;
                        acquisitionIsolated = true;
                        integrityConflict = conflict;
                        break;
                    }

                    nextIndex = decoded.StartIndex + (uint)decoded.Points.Count;
                }

                if (rt == PhoenixResponseType.Success)
                {
                    scanCompleted = true;
                    break;
                }

                if (decoded.Points.Count == 0)
                {
                    await Task.Delay(options.PollInterval, timeProvider, cancellationToken).ConfigureAwait(false);
                }
            }

            if (integrityConflictDetected)
            {
                if (scanStarted && client.IsConnected)
                {
                    await PhoenixProbeSessionHelpers.TryCancelPassiveScanAsync(client).ConfigureAwait(false);
                    scanStarted = false;
                }

                postScanState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(client, timeProvider, cancellationToken).ConfigureAwait(false);
                logoutSucceeded = await PhoenixProbeSessionHelpers.TryLogoutAsync(client, options, cancellationToken).ConfigureAwait(false);
                loggedIn = false;

                var conflictReason =
                    $"Integrity conflict isolated at index {integrityConflict!.PointIndex} " +
                    $"(fields: {string.Join(", ", integrityConflict.ConflictingFields)}; last-write-wins prohibited, original value preserved).";

                return BuildResult(
                    startTs,
                    timeProvider,
                    ProbeWindowVerdict.Failed,
                    BuildMetrics(),
                    notes,
                    conflictReason);
            }

            scanStarted = false;

            // (d) Dedicated mid-scan skip-ahead probe beyond currently buffered indices
            // Executed on a separate scan after Scan 1 completes so buffer eviction (p.Index < skipIndex)
            // cannot corrupt Scan 1's contiguous coverage check.
            if (readFailure is null)
            {
                var preSkipState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(client, timeProvider, cancellationToken).ConfigureAwait(false);
                if (preSkipState != PhoenixSystemState.Idle)
                {
                    readFailure = $"Instrument did not reach Idle before W5 (d) mid-scan skip-ahead probe (observed: {preSkipState?.ToString() ?? "Unknown"}).";
                }
                else
                {
                    var skipScanStartEx = await client.SendCommandAsync(
                        PhoenixCommandIds.ScanPassive,
                        scanPayload,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    if (!skipScanStartEx.Succeeded || skipScanStartEx.Response!.ResponseType != PhoenixResponseType.Success)
                    {
                        readFailure = $"W5 (d) skip-ahead ScanPassive start failed: {skipScanStartEx.ErrorDetail ?? skipScanStartEx.Response?.ResponseType.ToString()}";
                    }
                    else
                    {
                        scanStarted = true;
                        uint skipBufferedNextIndex = 0;
                        var skipScanCompletedBeforeProbe = false;
                        var skipDeadline = timeProvider.GetUtcNow() + options.ScanTimeout;

                        while (readFailure is null)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (timeProvider.GetUtcNow() > skipDeadline)
                            {
                                readFailure = $"W5 (d) skip-ahead scan exceeded ScanTimeout ({options.ScanTimeout.TotalSeconds:F1}s) awaiting initial buffered points.";
                                break;
                            }

                            var seedReadEx = await client.SendCommandAsync(
                                PhoenixCommandIds.ScanPassiveRead,
                                PhoenixPayloadCodec.EncodePassiveReadRequest(0),
                                cancellationToken: cancellationToken).ConfigureAwait(false);

                            if (!seedReadEx.Succeeded || seedReadEx.Response is null)
                            {
                                readFailure = $"W5 (d) initial ScanPassiveRead(0) transport failure: {seedReadEx.ErrorDetail}";
                                break;
                            }

                            var rt = seedReadEx.Response.ResponseType;
                            if (rt is not (PhoenixResponseType.MoreData or PhoenixResponseType.Success))
                            {
                                readFailure = $"W5 (d) initial ScanPassiveRead(0) returned unexpected response {rt}.";
                                break;
                            }

                            var seedDecoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(seedReadEx.Response.Data);
                            if (seedDecoded.Points.Count > 0)
                            {
                                skipBufferedNextIndex = seedDecoded.StartIndex + (uint)seedDecoded.Points.Count;
                                skipScanCompletedBeforeProbe = rt == PhoenixResponseType.Success;
                                break;
                            }

                            if (rt == PhoenixResponseType.Success)
                            {
                                skipScanCompletedBeforeProbe = true;
                                break;
                            }

                            await Task.Delay(options.PollInterval, timeProvider, cancellationToken).ConfigureAwait(false);
                        }

                        if (readFailure is null)
                        {
                            skipAheadRequestedIndex = skipScanCompletedBeforeProbe
                                ? Math.Max(skipBufferedNextIndex, (uint)expectedCount) + SkipAheadOffsetPoints
                                : skipBufferedNextIndex + SkipAheadOffsetPoints;

                            var skipEx = await client.SendCommandAsync(
                                PhoenixCommandIds.ScanPassiveRead,
                                PhoenixPayloadCodec.EncodePassiveReadRequest(skipAheadRequestedIndex.Value),
                                cancellationToken: cancellationToken).ConfigureAwait(false);

                            if (!skipEx.Succeeded || skipEx.Response is null)
                            {
                                readFailure = $"Skip-ahead ScanPassiveRead({skipAheadRequestedIndex}) transport failure: {skipEx.ErrorDetail}";
                            }
                            else
                            {
                                skipAheadResponse = skipEx.Response.ResponseType;
                                if (skipAheadResponse is PhoenixResponseType.MoreData or PhoenixResponseType.Success)
                                {
                                    var skipDecoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(skipEx.Response.Data);
                                    skipAheadReturnedCount = skipDecoded.Points.Count;
                                }
                                else
                                {
                                    skipAheadReturnedCount = 0;
                                }

                                var phaseDesc = skipScanCompletedBeforeProbe
                                    ? "post-completion (scan finished before probe)"
                                    : $"mid-scan (buffered={skipBufferedNextIndex}/{expectedCount})";
                                notes.Add(
                                    $"(d) Skip-ahead ScanPassiveRead({skipAheadRequestedIndex}) {phaseDesc} returned {skipAheadResponse} with {skipAheadReturnedCount} points.");
                            }
                        }

                        if (!skipScanCompletedBeforeProbe && client.IsConnected)
                        {
                            await PhoenixProbeSessionHelpers.TryCancelPassiveScanAsync(client).ConfigureAwait(false);
                        }

                        scanStarted = false;
                    }
                }
            }

            postScanState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(client, timeProvider, cancellationToken).ConfigureAwait(false);
            logoutSucceeded = await PhoenixProbeSessionHelpers.TryLogoutAsync(client, options, cancellationToken).ConfigureAwait(false);
            loggedIn = false;

            var metrics = BuildMetrics();
            var failures = new List<string>();
            if (readFailure is not null)
            {
                failures.Add(readFailure);
            }

            if (metrics.UnauthenticatedScanResponse != PhoenixResponseType.NotLogin)
            {
                failures.Add($"Unauthenticated ScanPassive expected NotLogin, observed {metrics.UnauthenticatedScanResponse?.ToString() ?? "None"}.");
            }

            if (metrics.BusyScanResponse != PhoenixResponseType.SystemBusy)
            {
                failures.Add($"Conflicting ScanPassive while busy expected SystemBusy, observed {metrics.BusyScanResponse?.ToString() ?? "None"}.");
            }

            if (metrics.IdempotentDuplicatePointsDeduplicated <= 0)
            {
                failures.Add("Same-StartIndex repeat read did not deduplicate any identical points.");
            }

            if (metrics.ObservedPointCount != metrics.ExpectedPointCount || !metrics.IsContiguousFromZero)
            {
                failures.Add($"Coverage mismatch after idempotent deduplication: observed {metrics.ObservedPointCount}/{metrics.ExpectedPointCount}, contiguous={metrics.IsContiguousFromZero}.");
            }

            if (!rewindProbed || metrics.RewindReadResponse != PhoenixResponseType.InvalidParameter)
            {
                failures.Add($"Rewind ScanPassiveRead(0) expected InvalidParameter, observed {metrics.RewindReadResponse?.ToString() ?? "None"}.");
            }

            if (metrics.SkipAheadResponse is null)
            {
                failures.Add("Skip-ahead ScanPassiveRead probe did not complete.");
            }

            if (metrics.PostScanState != PhoenixSystemState.Idle)
            {
                failures.Add($"Post-scan GetSysState did not return Idle (observed: {metrics.PostScanState?.ToString() ?? "Unknown"}).");
            }

            if (!metrics.LogoutSucceeded)
            {
                failures.Add("Post-scan UserLogin(Logout) did not return Success.");
            }

            var verdict = failures.Count == 0 ? ProbeWindowVerdict.Passed : ProbeWindowVerdict.Failed;
            return BuildResult(
                startTs,
                timeProvider,
                verdict,
                metrics,
                notes,
                failures.Count > 0 ? string.Join(" ", failures) : null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (scanStarted && client.IsConnected)
            {
                await PhoenixProbeSessionHelpers.TryCancelPassiveScanAsync(client).ConfigureAwait(false);
                scanStarted = false;
            }

            notes.Add($"Interrupted after observing {pointsByIndex.Count}/{expectedCount} points.");
            return BuildResult(
                startTs,
                timeProvider,
                ProbeWindowVerdict.Aborted,
                BuildMetrics(),
                notes,
                "W5 window was interrupted by cancellation signal.");
        }
        finally
        {
            if (scanStarted && client.IsConnected)
            {
                await PhoenixProbeSessionHelpers.TryCancelPassiveScanAsync(client).ConfigureAwait(false);
            }

            if (loggedIn && client.IsConnected)
            {
                await PhoenixProbeSessionHelpers.TryLogoutAsync(client, options, CancellationToken.None).ConfigureAwait(false);
            }
        }

        W5IntegrityConflictDetail? MergeBatchStrict(uint batchStartIndex, IReadOnlyList<WavelengthPoint> batchPoints)
        {
            for (var i = 0; i < batchPoints.Count; i++)
            {
                var idx = batchStartIndex + (uint)i;
                var incoming = batchPoints[i];
                if (!pointsByIndex.TryGetValue(idx, out var existing))
                {
                    pointsByIndex.Add(idx, incoming);
                    continue;
                }

                var conflictingFields = ComparePointFields(existing, incoming);
                if (conflictingFields.Count == 0)
                {
                    deduplicatedCount++;
                    continue;
                }

                // Prohibit last-write-wins: preserve original stored value and stop merging immediately.
                var originalPreserved = pointsByIndex[idx].Equals(existing);
                return new W5IntegrityConflictDetail(
                    PointIndex: idx,
                    ExistingWavelengthNm: existing.WavelengthNm,
                    IncomingWavelengthNm: incoming.WavelengthNm,
                    ExistingSampleAdc: existing.SampleAdc,
                    IncomingSampleAdc: incoming.SampleAdc,
                    ExistingReferenceAdc: existing.ReferenceAdc,
                    IncomingReferenceAdc: incoming.ReferenceAdc,
                    ConflictingFields: conflictingFields,
                    OriginalValuePreserved: originalPreserved);
            }

            return null;
        }

        W5IdempotencyAndErrorsMetrics BuildMetrics()
        {
            var observedCount = pointsByIndex.Count;
            var isContiguous = WavelengthGridValidator.IsContiguousFromZero(expectedCount, pointsByIndex);

            return new W5IdempotencyAndErrorsMetrics(
                StartWavelengthNm: options.StartWavelengthNm,
                EndWavelengthNm: options.EndWavelengthNm,
                IntervalNm: options.IntervalNm,
                ConfiguredScanSpeed: options.ScanSpeed,
                ExpectedPointCount: expectedCount,
                ObservedPointCount: observedCount,
                ChunkCount: chunkCount,
                IsContiguousFromZero: isContiguous,
                RepeatReadStartIndex: repeatReadStartIndex,
                RepeatReadResponse: repeatReadResponse,
                RepeatReadReturnedPointCount: repeatReadReturnedCount,
                IdempotentDuplicatePointsDeduplicated: deduplicatedCount,
                IntegrityConflictDetected: integrityConflictDetected,
                AcquisitionIsolated: acquisitionIsolated,
                IntegrityConflict: integrityConflict,
                RewindCursorBefore: rewindCursorBefore,
                RewindRequestedIndex: rewindRequestedIndex,
                RewindReadResponse: rewindReadResponse,
                SkipAheadRequestedIndex: skipAheadRequestedIndex,
                SkipAheadResponse: skipAheadResponse,
                SkipAheadReturnedPointCount: skipAheadReturnedCount,
                UnauthenticatedScanResponse: unauthenticatedScanResponse,
                BusyScanResponse: busyScanResponse,
                PostScanState: postScanState,
                LogoutSucceeded: logoutSucceeded);
        }
    }

    private static List<string> ComparePointFields(WavelengthPoint existing, WavelengthPoint incoming)
    {
        var conflicts = new List<string>(3);
        if (BitConverter.SingleToInt32Bits(existing.WavelengthNm) != BitConverter.SingleToInt32Bits(incoming.WavelengthNm))
        {
            conflicts.Add("WavelengthNm");
        }

        if (existing.SampleAdc != incoming.SampleAdc)
        {
            conflicts.Add("SampleAdc");
        }

        if (existing.ReferenceAdc != incoming.ReferenceAdc)
        {
            conflicts.Add("ReferenceAdc");
        }

        return conflicts;
    }

    private static ProbeWindowResult BuildResult(
        long startTs,
        TimeProvider timeProvider,
        ProbeWindowVerdict verdict,
        W5IdempotencyAndErrorsMetrics metrics,
        IReadOnlyList<string> notes,
        string? failureReason)
        => new(
            WindowId: "W5",
            Verdict: verdict,
            ElapsedMs: Math.Round(timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3),
            W1Metrics: null,
            Notes: notes,
            FailureReason: failureReason,
            W5Metrics: metrics);
}
