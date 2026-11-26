using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FlowPilot.Integrations.PhoenixProtocol;
using FlowPilot.S0Probe.Reporting;
using FlowPilot.S0Probe.Runner.Windows;
using FlowPilot.S0Probe.Tracing;
using FlowPilot.S0Probe.Transport;

namespace FlowPilot.S0Probe.Runner;

public sealed class S0ProbeRunner
{
    private readonly TimeProvider _timeProvider;

    public S0ProbeRunner(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ProbeRunResult> RunAsync(S0ProbeOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var startedUtc = _timeProvider.GetUtcNow();
        var startTs = _timeProvider.GetTimestamp();

        var targetSlug = options.TargetType == ProbeTargetType.Simulator ? "simulator" : "real-hardware";
        var runId = $"{startedUtc:yyyyMMddTHHmmssfffZ}_{targetSlug}_{Guid.NewGuid().ToString("N")[..6]}";
        var runDir = Path.Combine(options.OutputDirectory, runId);
        Directory.CreateDirectory(runDir);

        var framesPath = Path.Combine(runDir, "frames.jsonl");
        var summaryJsonPath = Path.Combine(runDir, "summary.json");
        var summaryMdPath = Path.Combine(runDir, "summary.md");

        var identity = InstrumentIdentity.Unknown;
        PreFlightReport? preFlight = null;
        var windowResults = new List<ProbeWindowResult>();
        var overallOutcome = ProbeOverallOutcome.Passed;
        string? errorMessage = null;

        await using (var tracer = new ProbeTraceLogger(framesPath, _timeProvider))
        {
            PhoenixProbeClient? client = null;
            try
            {
                client = new PhoenixProbeClient(tracer, "conn-1", "PreFlight", options.CommandTimeout);
                await client.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);

                (identity, preFlight) = await ExecutePreFlightAsync(client, cancellationToken).ConfigureAwait(false);

                if (!preFlight.IsReady)
                {
                    overallOutcome = ProbeOverallOutcome.Failed;
                    foreach (var window in options.Windows)
                    {
                        windowResults.Add(new ProbeWindowResult(
                            window.Trim().ToUpperInvariant(),
                            ProbeWindowVerdict.Skipped,
                            0,
                            null,
                            ["Skipped because Pre-Flight readiness check failed."],
                            preFlight.FailureReason));
                    }
                }
                else
                {
                    var reconnectOrdinal = 0;
                    foreach (var rawWindow in options.Windows)
                    {
                        var windowId = rawWindow.Trim().ToUpperInvariant();
                        cancellationToken.ThrowIfCancellationRequested();

                        // W4 opens its own dedicated TCP connections (w4a-conn-1 / w4b-conn-1); release conn-1 first
                        // because real hardware enforces single-TCP-connection exclusivity even before UserLogin.
                        if (windowId == "W4" && client.IsConnected)
                        {
                            await client.DisconnectGracefullyAsync("w4-release-connection-slot").ConfigureAwait(false);
                        }

                        // If a prior window isolated and disconnected conn-1 (e.g. W3a/W3b unclosed stop or W4),
                        // establish a fresh connection and verify Idle before running another window.
                        if (windowId != "W4" && !client.IsConnected)
                        {
                            await client.DisposeAsync().ConfigureAwait(false);
                            reconnectOrdinal++;
                            client = new PhoenixProbeClient(tracer, $"conn-1-reconnect-{reconnectOrdinal}", windowId, options.CommandTimeout);
                            await client.ConnectAsync(options.Host, options.Port, options.CommandTimeout, cancellationToken).ConfigureAwait(false);
                            var recoveredState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(client, _timeProvider, cancellationToken).ConfigureAwait(false);
                            if (recoveredState != PhoenixSystemState.Idle)
                            {
                                await client.DisconnectGracefullyAsync("recovery-not-idle").ConfigureAwait(false);
                                windowResults.Add(new ProbeWindowResult(
                                    windowId,
                                    ProbeWindowVerdict.Skipped,
                                    0,
                                    null,
                                    [$"Skipped because instrument did not confirm Idle on fresh connection after prior disconnect (observed: {recoveredState?.ToString() ?? "Unknown"})."],
                                    $"Instrument not Idle before {windowId}."));
                                overallOutcome = ProbeOverallOutcome.Failed;
                                continue;
                            }
                        }

                        var windowResult = windowId switch
                        {
                            "W1" => await ExecuteW1BaselineAsync(client, options, cancellationToken).ConfigureAwait(false),
                            "W2" => await W2ExclusivityScenario.ExecuteAsync(client, tracer, options, _timeProvider, cancellationToken).ConfigureAwait(false),
                            "W3" => await W3ActiveAbortScenario.ExecuteAsync(client, tracer, options, _timeProvider, cancellationToken).ConfigureAwait(false),
                            "W4" => await new W4DisconnectReconnectScenario(_timeProvider).ExecuteAsync(tracer, options, cancellationToken).ConfigureAwait(false),
                            "W5" => await W5IdempotencyAndErrorsScenario.ExecuteAsync(client, options, _timeProvider, cancellationToken).ConfigureAwait(false),
                            _ => new ProbeWindowResult(windowId, ProbeWindowVerdict.Skipped, 0, null, [], $"Unsupported window '{windowId}'."),
                        };

                        windowResults.Add(windowResult);
                        if (windowResult.Verdict != ProbeWindowVerdict.Passed)
                        {
                            overallOutcome = windowResult.Verdict == ProbeWindowVerdict.Aborted
                                ? ProbeOverallOutcome.Aborted
                                : ProbeOverallOutcome.Failed;
                        }

                        // Real hardware closes the TCP socket after UserLogin(Logout); release conn-1 so any subsequent window opens a fresh connection.
                        if (options.TargetType == ProbeTargetType.RealHardware && client.IsConnected)
                        {
                            await client.DisconnectGracefullyAsync($"{windowId.ToLowerInvariant()}-post-logout-close").ConfigureAwait(false);
                        }
                    }
                }

                if (client.IsConnected)
                {
                    await client.DisconnectGracefullyAsync("run-complete").ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                overallOutcome = ProbeOverallOutcome.Aborted;
                errorMessage = "Probe run was interrupted by cancellation signal.";
                tracer.RecordError("Session", client?.ConnectionLabel ?? "conn-1", errorMessage);
            }
            catch (Exception ex)
            {
                overallOutcome = ProbeOverallOutcome.Failed;
                errorMessage = $"{ex.GetType().Name}: {ex.Message}";
                tracer.RecordError("Session", client?.ConnectionLabel ?? "conn-1", errorMessage);
            }
            finally
            {
                if (client is not null)
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                }

                tracer.Flush();
            }
        }

        var completedUtc = _timeProvider.GetUtcNow();
        var durationMs = Math.Round(_timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3);

        var limitations = new List<string>();
        if (options.TargetType == ProbeTargetType.Simulator)
        {
            limitations.Add("Executed against virtual simulator; does not prove real Lambda 35 Peak physical exclusivity, stop timing, or disconnect buffer retention.");
        }

        if (preFlight is { PowerOnCalibrated: false })
        {
            limitations.Add("Optical Self-Check (PowerOnCalibrationState) was reported as false during Pre-Flight.");
        }

        var summary = new S0EvidenceSummary(
            RunId: runId,
            TargetType: options.TargetType,
            OverallOutcome: overallOutcome,
            Operator: options.OperatorName,
            Endpoint: $"{options.Host}:{options.Port}",
            OsDescription: RuntimeInformation.OSDescription,
            RuntimeVersion: RuntimeInformation.FrameworkDescription,
            StartedAtUtc: startedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            CompletedAtUtc: completedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            DurationMs: durationMs,
            InstrumentIdentity: identity,
            PreFlight: preFlight,
            Windows: windowResults,
            Limitations: limitations,
            ErrorMessage: errorMessage);

        S0EvidenceReportWriter.WriteAll(summaryJsonPath, summaryMdPath, summary);

        return new ProbeRunResult(
            overallOutcome,
            runDir,
            framesPath,
            summaryJsonPath,
            summaryMdPath,
            summary);
    }

    private static async Task<(InstrumentIdentity Identity, PreFlightReport Report)> ExecutePreFlightAsync(
        PhoenixProbeClient client,
        CancellationToken cancellationToken)
    {
        client.CurrentWindow = "PreFlight";
        var warnings = new List<string>();
        var identity = InstrumentIdentity.Unknown;
        PhoenixSystemState? sysState = null;
        uint? errorCode = null;
        PhoenixLoginSource? loginSource = null;
        var activeUser = string.Empty;
        bool? powerOnCalibrated = null;
        PhoenixScanSpeed? initialScanSpeed = null;

        var sysInfoEx = await client.SendCommandAsync(PhoenixCommandIds.GetSysInfo, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!sysInfoEx.Succeeded || sysInfoEx.Response!.ResponseType != PhoenixResponseType.Success)
        {
            return (identity, new PreFlightReport(
                false, sysState, errorCode, loginSource, activeUser, powerOnCalibrated, initialScanSpeed, warnings,
                $"GetSysInfo failed: {sysInfoEx.ErrorDetail ?? sysInfoEx.Response?.ResponseType.ToString()}"));
        }

        var decodedInfo = PhoenixPayloadCodec.DecodeSystemInfo(sysInfoEx.Response.Data);
        identity = new InstrumentIdentity(
            decodedInfo.Model,
            decodedInfo.SerialNumber,
            decodedInfo.FirmwareVersion,
            decodedInfo.HardwareVersion);

        var sysStateEx = await client.SendCommandAsync(PhoenixCommandIds.GetSysState, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!sysStateEx.Succeeded || sysStateEx.Response!.ResponseType != PhoenixResponseType.Success || sysStateEx.Response.Data.Length < 5)
        {
            return (identity, new PreFlightReport(
                false, sysState, errorCode, loginSource, activeUser, powerOnCalibrated, initialScanSpeed, warnings,
                $"GetSysState failed: {sysStateEx.ErrorDetail ?? sysStateEx.Response?.ResponseType.ToString()}"));
        }

        sysState = (PhoenixSystemState)sysStateEx.Response.Data[0];
        errorCode = BinaryPrimitives.ReadUInt32LittleEndian(sysStateEx.Response.Data.AsSpan(1, 4));

        var userInfoEx = await client.SendCommandAsync(PhoenixCommandIds.GetUserInfo, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!userInfoEx.Succeeded || userInfoEx.Response!.ResponseType != PhoenixResponseType.Success || userInfoEx.Response.Data.Length < 1)
        {
            return (identity, new PreFlightReport(
                false, sysState, errorCode, loginSource, activeUser, powerOnCalibrated, initialScanSpeed, warnings,
                $"GetUserInfo failed: {userInfoEx.ErrorDetail ?? userInfoEx.Response?.ResponseType.ToString()}"));
        }

        loginSource = (PhoenixLoginSource)userInfoEx.Response.Data[0];
        activeUser = userInfoEx.Response.Data.Length > 1
            ? Encoding.UTF8.GetString(userInfoEx.Response.Data.AsSpan(1)).TrimEnd('\0')
            : string.Empty;

        var calEx = await client.SendCommandAsync(PhoenixCommandIds.GetPowerOnCalibrationState, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!calEx.Succeeded || calEx.Response!.ResponseType != PhoenixResponseType.Success || calEx.Response.Data.Length < 1)
        {
            return (identity, new PreFlightReport(
                false, sysState, errorCode, loginSource, activeUser, powerOnCalibrated, initialScanSpeed, warnings,
                $"GetPowerOnCalibrationState failed: {calEx.ErrorDetail ?? calEx.Response?.ResponseType.ToString()}"));
        }

        powerOnCalibrated = calEx.Response.Data[0] != 0;
        if (powerOnCalibrated == false)
        {
            warnings.Add("Optical Self-Check (PowerOnCalibrationState) is false; instrument has not completed power-on calibration.");
        }

        var speedEx = await client.SendCommandAsync(PhoenixCommandIds.GetScanSpeed, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (speedEx.Succeeded && speedEx.Response!.ResponseType == PhoenixResponseType.Success && speedEx.Response.Data.Length >= 1)
        {
            initialScanSpeed = (PhoenixScanSpeed)speedEx.Response.Data[0];
        }
        else
        {
            warnings.Add($"GetScanSpeed returned {speedEx.ErrorDetail ?? speedEx.Response?.ResponseType.ToString()}.");
        }

        string? failureReason = null;
        if (sysState != PhoenixSystemState.Idle)
        {
            failureReason = $"Instrument is not Idle (observed state={sysState}, errorCode={errorCode}).";
        }
        else if (loginSource != PhoenixLoginSource.Idle)
        {
            failureReason = $"Instrument is already occupied by active controller '{activeUser}' (source={loginSource}).";
        }

        var isReady = failureReason is null;
        return (identity, new PreFlightReport(
            isReady,
            sysState,
            errorCode,
            loginSource,
            activeUser,
            powerOnCalibrated,
            initialScanSpeed,
            warnings,
            failureReason));
    }

    private async Task<ProbeWindowResult> ExecuteW1BaselineAsync(
        PhoenixProbeClient client,
        S0ProbeOptions options,
        CancellationToken cancellationToken)
    {
        client.CurrentWindow = "W1";
        var startTs = _timeProvider.GetTimestamp();
        var notes = new List<string>();
        var loggedIn = false;
        var logoutSucceeded = false;

        var grid = WavelengthGridSpec.FromRange(options.StartWavelengthNm, options.EndWavelengthNm, options.IntervalNm);
        var expectedCount = grid.ExpectedCount;
        var pointsByIndex = new Dictionary<uint, WavelengthPoint>(expectedCount);
        var chunkCount = 0;
        var scanStarted = false;

        try
        {
            var loginPayload = PhoenixPayloadCodec.EncodeLoginRequest(PhoenixLoginType.Login, options.AuthKey, options.UserName);
            var loginEx = await client.SendCommandAsync(PhoenixCommandIds.UserLogin, loginPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!loginEx.Succeeded || loginEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return BuildFailedW1(startTs, options, expectedCount, notes,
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
                    return BuildFailedW1(startTs, options, expectedCount, notes,
                        $"SetScanSpeed({targetSpeed}) failed: {speedEx.ErrorDetail ?? speedEx.Response?.ResponseType.ToString()}");
                }
            }

            var scanPayload = PhoenixPayloadCodec.EncodeScanRangeRequest(options.StartWavelengthNm, options.EndWavelengthNm, options.IntervalNm);
            var startEx = await client.SendCommandAsync(PhoenixCommandIds.ScanPassive, scanPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!startEx.Succeeded || startEx.Response!.ResponseType != PhoenixResponseType.Success)
            {
                return BuildFailedW1(startTs, options, expectedCount, notes,
                    $"ScanPassive start failed: {startEx.ErrorDetail ?? startEx.Response?.ResponseType.ToString()}");
            }

            scanStarted = true;

            uint nextIndex = 0;
            var scanDeadline = _timeProvider.GetUtcNow() + options.ScanTimeout;
            var duplicateIndexDetected = false;
            string? readFailure = null;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_timeProvider.GetUtcNow() > scanDeadline)
                {
                    readFailure = $"Passive scan exceeded ScanTimeout ({options.ScanTimeout.TotalSeconds:F1}s) at index {nextIndex}/{expectedCount}.";
                    break;
                }

                var readPayload = PhoenixPayloadCodec.EncodePassiveReadRequest(nextIndex);
                var readEx = await client.SendCommandAsync(PhoenixCommandIds.ScanPassiveRead, readPayload, cancellationToken: cancellationToken).ConfigureAwait(false);
                chunkCount++;

                if (!readEx.Succeeded || readEx.Response is null)
                {
                    readFailure = $"ScanPassiveRead(startIndex={nextIndex}) transport failure: {readEx.ErrorDetail}";
                    break;
                }

                var rt = readEx.Response.ResponseType;
                if (rt is not (PhoenixResponseType.MoreData or PhoenixResponseType.Success))
                {
                    readFailure = $"ScanPassiveRead(startIndex={nextIndex}) returned unexpected response {rt}.";
                    break;
                }

                var decoded = PhoenixPayloadCodec.DecodePassiveScanReadResponse(readEx.Response.Data);
                if (decoded.Points.Count > 0)
                {
                    if (decoded.StartIndex != nextIndex)
                    {
                        readFailure = $"ScanPassiveRead returned mismatched StartIndex={decoded.StartIndex} (expected {nextIndex}).";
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

                if (rt == PhoenixResponseType.Success)
                {
                    break;
                }

                if (decoded.Points.Count == 0)
                {
                    await Task.Delay(options.PollInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
                }
            }

            scanStarted = false;
            var postScanState = await PhoenixProbeSessionHelpers.PollSystemIdleAsync(client, _timeProvider, cancellationToken).ConfigureAwait(false);

            // Release exclusive controller before computing final verdict
            logoutSucceeded = await PhoenixProbeSessionHelpers.TryLogoutAsync(client, options, cancellationToken).ConfigureAwait(false);
            loggedIn = false;

            var metrics = ComputeW1Metrics(
                options,
                grid,
                chunkCount,
                pointsByIndex,
                duplicateIndexDetected,
                postScanState,
                logoutSucceeded);

            var failures = new List<string>();
            if (readFailure is not null)
            {
                failures.Add(readFailure);
            }

            if (metrics.ObservedPointCount != metrics.ExpectedPointCount)
            {
                failures.Add($"Point count mismatch: observed {metrics.ObservedPointCount}, expected {metrics.ExpectedPointCount}.");
            }

            if (!metrics.IsContiguousFromZero)
            {
                failures.Add($"Indices are not contiguous across 0..{expectedCount - 1}.");
            }

            if (!metrics.IsDescendingMonotonic)
            {
                failures.Add("Wavelength progression is not strictly descending monotonic.");
            }

            if (!metrics.AllValuesFinite)
            {
                failures.Add("Non-finite wavelength value detected.");
            }

            var residualToleranceNm = WavelengthGridValidator.GetResidualToleranceNm(options);
            if (metrics.MaxWavelengthResidualNm > residualToleranceNm)
            {
                failures.Add(FormattableString.Invariant(
                    $"Max float32 wavelength residual {metrics.MaxWavelengthResidualNm:E3} nm exceeded tolerance {residualToleranceNm:E3} nm."));
            }

            if (metrics.PostScanState != PhoenixSystemState.Idle)
            {
                failures.Add($"Post-scan GetSysState did not return Idle (observed: {metrics.PostScanState?.ToString() ?? "Unknown"}).");
            }

            if (!logoutSucceeded)
            {
                failures.Add("Post-scan UserLogin(Logout) did not return Success.");
            }

            var verdict = failures.Count == 0 ? ProbeWindowVerdict.Passed : ProbeWindowVerdict.Failed;
            return new ProbeWindowResult(
                "W1",
                verdict,
                Math.Round(_timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3),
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

            var partialMetrics = ComputeW1Metrics(
                options,
                grid,
                chunkCount,
                pointsByIndex,
                duplicateIndexDetected: false,
                postScanState: null,
                logoutSucceeded: false);

            notes.Add($"Interrupted after observing {partialMetrics.ObservedPointCount}/{expectedCount} points.");
            return new ProbeWindowResult(
                "W1",
                ProbeWindowVerdict.Aborted,
                Math.Round(_timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3),
                partialMetrics,
                notes,
                "W1 scan was interrupted by cancellation signal.");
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
    }

    private static W1BaselineMetrics ComputeW1Metrics(
        S0ProbeOptions options,
        WavelengthGridSpec grid,
        int chunkCount,
        Dictionary<uint, WavelengthPoint> pointsByIndex,
        bool duplicateIndexDetected,
        PhoenixSystemState? postScanState,
        bool logoutSucceeded)
    {
        var eval = WavelengthGridValidator.Evaluate(grid, pointsByIndex, duplicateIndexDetected);

        return new W1BaselineMetrics(
            StartWavelengthNm: options.StartWavelengthNm,
            EndWavelengthNm: options.EndWavelengthNm,
            IntervalNm: options.IntervalNm,
            ConfiguredScanSpeed: options.ScanSpeed,
            ExpectedPointCount: grid.ExpectedCount,
            ObservedPointCount: eval.ObservedCount,
            ChunkCount: chunkCount,
            IsContiguousFromZero: eval.IsContiguousFromZero,
            IsDescendingMonotonic: eval.IsDescendingMonotonic,
            AllValuesFinite: eval.AllValuesFinite,
            ObservedStartWavelengthNm: eval.ObservedStartWavelengthNm,
            ObservedEndWavelengthNm: eval.ObservedEndWavelengthNm,
            MinStepDeltaNm: eval.MinStepDeltaNm,
            MaxStepDeltaNm: eval.MaxStepDeltaNm,
            MaxWavelengthResidualNm: eval.MaxWavelengthResidualNm,
            RmsWavelengthResidualNm: eval.RmsWavelengthResidualNm,
            MinSampleAdc: eval.MinSampleAdc,
            MaxSampleAdc: eval.MaxSampleAdc,
            MinReferenceAdc: eval.MinReferenceAdc,
            MaxReferenceAdc: eval.MaxReferenceAdc,
            PostScanState: postScanState,
            LogoutSucceeded: logoutSucceeded);
    }

    private ProbeWindowResult BuildFailedW1(
        long startTs,
        S0ProbeOptions options,
        int expectedCount,
        List<string> notes,
        string reason)
        => new(
            "W1",
            ProbeWindowVerdict.Failed,
            Math.Round(_timeProvider.GetElapsedTime(startTs).TotalMilliseconds, 3),
            new W1BaselineMetrics(
                StartWavelengthNm: options.StartWavelengthNm,
                EndWavelengthNm: options.EndWavelengthNm,
                IntervalNm: options.IntervalNm,
                ConfiguredScanSpeed: options.ScanSpeed,
                ExpectedPointCount: expectedCount,
                ObservedPointCount: 0,
                ChunkCount: 0,
                IsContiguousFromZero: false,
                IsDescendingMonotonic: false,
                AllValuesFinite: true,
                ObservedStartWavelengthNm: null,
                ObservedEndWavelengthNm: null,
                MinStepDeltaNm: null,
                MaxStepDeltaNm: null,
                MaxWavelengthResidualNm: 0,
                RmsWavelengthResidualNm: 0,
                MinSampleAdc: null,
                MaxSampleAdc: null,
                MinReferenceAdc: null,
                MaxReferenceAdc: null,
                PostScanState: null,
                LogoutSucceeded: false),
            notes,
            reason);
}
