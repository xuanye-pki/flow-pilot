using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlowPilot.S0Probe.Runner;
using FlowPilot.S0Probe.Runner.Windows;

namespace FlowPilot.S0Probe.Reporting;

public static class S0EvidenceReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void WriteAll(string summaryJsonPath, string summaryMarkdownPath, S0EvidenceSummary summary)
    {
        WriteJson(summaryJsonPath, summary);
        WriteMarkdown(summaryMarkdownPath, summary);
    }

    public static void WriteJson(string path, S0EvidenceSummary summary)
    {
        var json = JsonSerializer.Serialize(summary, JsonOptions);
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public static void WriteMarkdown(string path, S0EvidenceSummary summary)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# S0 Verification Evidence Summary — `{summary.RunId}`");
        sb.AppendLine();

        if (summary.TargetType == ProbeTargetType.Simulator)
        {
            sb.AppendLine("> **Target Type: `Simulator`** — Results validate probe framing, capture, and deterministic logic against the virtual instrument only; they do **not** establish real Lambda 35 Peak hardware guarantees.");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("> **Target Type: `RealHardware`** — Evidence captured against a physical instrument TCP endpoint.");
            sb.AppendLine();
        }

        sb.AppendLine("## Run Metadata");
        sb.AppendLine();
        sb.AppendLine("| Field | Value |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| Run ID | `{summary.RunId}` |");
        sb.AppendLine($"| Target Type | `{summary.TargetType}` |");
        sb.AppendLine($"| Overall Outcome | **{summary.OverallOutcome}** |");
        sb.AppendLine($"| Operator | `{summary.Operator}` |");
        sb.AppendLine($"| Endpoint | `{summary.Endpoint}` |");
        sb.AppendLine($"| OS | `{summary.OsDescription}` |");
        sb.AppendLine($"| .NET Runtime | `{summary.RuntimeVersion}` |");
        sb.AppendLine($"| Started (UTC) | `{summary.StartedAtUtc}` |");
        sb.AppendLine($"| Completed (UTC) | `{summary.CompletedAtUtc}` |");
        sb.AppendLine(FormattableString.Invariant($"| Duration | {summary.DurationMs:F1} ms |"));
        sb.AppendLine();

        sb.AppendLine("## Instrument Identity");
        sb.AppendLine();
        sb.AppendLine("| Field | Value |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| Model | `{summary.InstrumentIdentity.Model}` |");
        sb.AppendLine($"| Serial Number | `{summary.InstrumentIdentity.SerialNumber}` |");
        sb.AppendLine($"| Firmware Version | `{summary.InstrumentIdentity.FirmwareVersion}` |");
        sb.AppendLine($"| Hardware Version | `{summary.InstrumentIdentity.HardwareVersion}` |");
        sb.AppendLine();

        sb.AppendLine("## Pre-Flight Readiness");
        sb.AppendLine();
        if (summary.PreFlight is null)
        {
            sb.AppendLine("_Pre-Flight did not complete._");
        }
        else
        {
            var pf = summary.PreFlight;
            sb.AppendLine("| Check | Observed |");
            sb.AppendLine("| --- | --- |");
            sb.AppendLine($"| Ready | `{(pf.IsReady ? "Yes" : "No")}` |");
            sb.AppendLine($"| System State | `{pf.SystemState?.ToString() ?? "Unknown"}` (ErrorCode={pf.ErrorCode?.ToString(CultureInfo.InvariantCulture) ?? "N/A"}) |");
            sb.AppendLine($"| Active Controller | `{pf.LoginSource?.ToString() ?? "Unknown"}` (`{(string.IsNullOrEmpty(pf.ActiveUser) ? "<none>" : pf.ActiveUser)}`) |");
            sb.AppendLine($"| Optical Self-Check (PowerOnCalibrationState) | `{pf.PowerOnCalibrated?.ToString() ?? "Unknown"}` |");
            sb.AppendLine($"| Initial Scan Speed | `{pf.InitialScanSpeed?.ToString() ?? "Unknown"}` |");

            if (pf.Warnings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("**Pre-Flight Warnings:**");
                foreach (var warning in pf.Warnings)
                {
                    sb.AppendLine($"- {warning}");
                }
            }

            if (!string.IsNullOrWhiteSpace(pf.FailureReason))
            {
                sb.AppendLine();
                sb.AppendLine($"**Pre-Flight Failure:** {pf.FailureReason}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Window Results");
        sb.AppendLine();

        foreach (var window in summary.Windows)
        {
            sb.AppendLine($"### {window.WindowId} — **{window.Verdict}** ({window.ElapsedMs.ToString("F1", CultureInfo.InvariantCulture)} ms)");
            sb.AppendLine();

            if (!string.IsNullOrWhiteSpace(window.FailureReason))
            {
                sb.AppendLine($"- **Failure Reason:** {window.FailureReason}");
            }

            if (window.W1Metrics is { } m)
            {
                AppendW1Metrics(sb, m);
            }

            if (window.W2Metrics is { } w2)
            {
                AppendW2Metrics(sb, w2);
            }

            if (window.W3Metrics is { } w3)
            {
                AppendW3Metrics(sb, w3);
            }

            if (window.W4Metrics is { } w4)
            {
                AppendW4Metrics(sb, w4);
            }

            if (window.W5Metrics is { } w5)
            {
                AppendW5Metrics(sb, w5);
            }

            if (window.Notes.Count > 0)
            {
                sb.AppendLine();
                foreach (var note in window.Notes)
                {
                    sb.AppendLine($"- {note}");
                }
            }

            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(summary.ErrorMessage))
        {
            sb.AppendLine("## Execution Error");
            sb.AppendLine();
            sb.AppendLine($"- {summary.ErrorMessage}");
            sb.AppendLine();
        }

        if (summary.Limitations.Count > 0)
        {
            sb.AppendLine("## Scope & Limitations");
            sb.AppendLine();
            foreach (var limitation in summary.Limitations)
            {
                sb.AppendLine($"- {limitation}");
            }
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void AppendW1Metrics(StringBuilder sb, W1BaselineMetrics m)
    {
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine(FormattableString.Invariant($"| Configured Range | {m.StartWavelengthNm:F2} nm → {m.EndWavelengthNm:F2} nm (step {m.IntervalNm:F2} nm) |"));
        sb.AppendLine($"| Configured Scan Speed | `{m.ConfiguredScanSpeed?.ToString() ?? "<unchanged>"}` |");
        sb.AppendLine($"| Coverage (Observed / Expected) | `{m.ObservedPointCount} / {m.ExpectedPointCount}` ({m.ChunkCount} chunks) |");
        sb.AppendLine($"| Contiguous `0..ExpectedCount-1` | `{m.IsContiguousFromZero}` |");
        sb.AppendLine($"| Strictly Descending Monotonic | `{m.IsDescendingMonotonic}` |");
        sb.AppendLine($"| All Values Finite | `{m.AllValuesFinite}` |");
        sb.AppendLine(FormattableString.Invariant($"| Observed Endpoints | {FormatNullableFloat(m.ObservedStartWavelengthNm)} nm → {FormatNullableFloat(m.ObservedEndWavelengthNm)} nm |"));
        sb.AppendLine(FormattableString.Invariant($"| Step Delta Range | min={FormatNullableDouble(m.MinStepDeltaNm)} nm, max={FormatNullableDouble(m.MaxStepDeltaNm)} nm |"));
        sb.AppendLine(FormattableString.Invariant($"| Float32 Wavelength Residual | max={m.MaxWavelengthResidualNm:E3} nm, rms={m.RmsWavelengthResidualNm:E3} nm |"));
        sb.AppendLine($"| SampleAdc Range | `{m.MinSampleAdc?.ToString(CultureInfo.InvariantCulture) ?? "N/A"}` .. `{m.MaxSampleAdc?.ToString(CultureInfo.InvariantCulture) ?? "N/A"}` |");
        sb.AppendLine($"| ReferenceAdc Range | `{m.MinReferenceAdc?.ToString(CultureInfo.InvariantCulture) ?? "N/A"}` .. `{m.MaxReferenceAdc?.ToString(CultureInfo.InvariantCulture) ?? "N/A"}` |");
        sb.AppendLine($"| Post-Scan System State | `{m.PostScanState?.ToString() ?? "Unknown"}` |");
        sb.AppendLine($"| Controller Logout | `{m.LogoutSucceeded}` |");
    }

    private static void AppendW4Metrics(StringBuilder sb, W4DisconnectReconnectMetrics m)
    {
        sb.AppendLine("#### W4a — Pre-Response Disconnect");
        sb.AppendLine();
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| Connections | `{m.W4a.PreDisconnectConnectionLabel}` → `{m.W4a.PostReconnectConnectionLabel}` |");
        sb.AppendLine($"| Sent `ScanPassive` Sequence | `{m.W4a.SentScanPassiveSequenceNumber}` |");
        sb.AppendLine($"| Reconnect Login | `{(m.W4a.ReconnectLogin.LoginSucceeded ? "Succeeded" : "Failed")}` (attempts={m.W4a.ReconnectLogin.AttemptCount}, LoginFailed={m.W4a.ReconnectLogin.LoginFailedCount}) |");
        sb.AppendLine($"| Post-Reconnect `GetSysState` | `{m.W4a.PostReconnectSystemState?.ToString() ?? "Unknown"}` |");
        sb.AppendLine($"| Post-Reconnect `ScanPassiveRead(0)` | `{m.W4a.PostReconnectReadResponseType?.ToString() ?? "Error"}` ({m.W4a.PostReconnectReadPointCount} points) |");
        sb.AppendLine($"| Start Classification | **`{m.W4a.StartClassification}`** |");
        sb.AppendLine($"| Cleanup Logout | `{m.W4a.CleanupLogoutSucceeded}` |");
        sb.AppendLine();

        sb.AppendLine("#### W4b — Mid-Read Disconnect & Reconnect (Branch A/B)");
        sb.AppendLine();
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| Connections | `{m.W4b.PreDisconnectConnectionLabel}` → `{m.W4b.PostReconnectConnectionLabel}` |");
        sb.AppendLine(FormattableString.Invariant($"| Reconnect Config | delay={m.ReconnectDelay.TotalMilliseconds:F0} ms, maxLoginAttempts={m.ReconnectLoginMaxAttempts}, retryInterval={m.ReconnectLoginRetryInterval.TotalMilliseconds:F0} ms |"));
        sb.AppendLine($"| Pre-Disconnect Confirmed | `{m.W4b.PreDisconnectConfirmedPointCount} / {m.W4b.ExpectedPointCount}` (nextIndex={m.W4b.LastConfirmedNextIndex}) |");
        sb.AppendLine($"| Reconnect Login | `{(m.W4b.ReconnectLogin.LoginSucceeded ? "Succeeded" : "Failed")}` (attempts={m.W4b.ReconnectLogin.AttemptCount}, LoginFailed={m.W4b.ReconnectLogin.LoginFailedCount}) |");
        sb.AppendLine($"| `GetUserInfo` Before Login | `{m.W4b.ReconnectLogin.ObservedLoginSourceBeforeLogin?.ToString() ?? "Unknown"}` (`{(string.IsNullOrEmpty(m.W4b.ReconnectLogin.ObservedActiveUserBeforeLogin) ? "<none>" : m.W4b.ReconnectLogin.ObservedActiveUserBeforeLogin)}`) |");
        sb.AppendLine($"| `GetUserInfo` After Login | `{m.W4b.ReconnectLogin.ObservedLoginSourceAfterLogin?.ToString() ?? "Unknown"}` (`{(string.IsNullOrEmpty(m.W4b.ReconnectLogin.ObservedActiveUserAfterLogin) ? "<none>" : m.W4b.ReconnectLogin.ObservedActiveUserAfterLogin)}`) |");
        sb.AppendLine($"| Post-Reconnect `GetSysState` | `{m.W4b.PostReconnectSystemState?.ToString() ?? "Unknown"}` |");
        sb.AppendLine($"| First Post-Reconnect `ScanPassiveRead` | `{m.W4b.FirstPostReconnectReadResponseType?.ToString() ?? "Error"}` |");
        sb.AppendLine($"| Ownership Verified | `{m.W4b.OwnershipVerified}` |");
        sb.AppendLine($"| Resumed Grid Matched | `{m.W4b.ResumedGridMatched}` |");
        sb.AppendLine($"| Branch Classification | **`{m.W4b.BranchClassification}`** |");
        sb.AppendLine($"| Settlement Outcome | **`{m.W4b.SettlementOutcome}`** |");
        sb.AppendLine($"| Preserved Points (Pre + Resumed / Expected) | `{m.W4b.PreDisconnectConfirmedPointCount} + {m.W4b.PostReconnectResumedPointCount} = {m.W4b.TotalPreservedPointCount} / {m.W4b.ExpectedPointCount}` |");
        if (!string.IsNullOrWhiteSpace(m.W4b.MismatchOrUnknownReason))
        {
            sb.AppendLine($"| Mismatch / Unknown Reason | {m.W4b.MismatchOrUnknownReason} |");
        }

        sb.AppendLine($"| Cleanup Logout | `{m.W4b.CleanupLogoutSucceeded}` |");
    }

    private static void AppendW2Metrics(StringBuilder sb, W2ExclusivityMetrics m)
    {
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| Physical Exclusivity Conclusion | **{m.Conclusion}** |");
        sb.AppendLine($"| Connections | Primary=`{m.PrimaryConnectionLabel}` (`{m.PrimaryUserName}`), Secondary=`{m.SecondaryConnectionLabel}` (`{m.SecondaryUserName}`) |");
        sb.AppendLine($"| Secondary TCP Connected | `{m.SecondaryConnected}`{(string.IsNullOrWhiteSpace(m.SecondaryConnectError) ? string.Empty : $" ({m.SecondaryConnectError})")} |");
        sb.AppendLine($"| Identity Preserved (Post-IdleHold) | `{m.IdentityPreservedAfterIdleHold}` (`{m.PostIdleIdentitySource?.ToString() ?? "Unknown"}` / `{(string.IsNullOrEmpty(m.PostIdleIdentityUser) ? "<none>" : m.PostIdleIdentityUser)}`) |");
        sb.AppendLine($"| Identity Preserved (Post-ActiveScan) | `{m.IdentityPreservedAfterActiveScan}` (`{m.PostActiveScanIdentitySource?.ToString() ?? "Unknown"}` / `{(string.IsNullOrEmpty(m.PostActiveScanIdentityUser) ? "<none>" : m.PostActiveScanIdentityUser)}`) |");
        sb.AppendLine($"| Active Scan Observed Busy During Interference | `{m.ActiveScanObservedBusyDuringInterference}` |");
        sb.AppendLine($"| Primary Scan Coverage (Observed / Expected) | `{m.ObservedPointCount} / {m.ExpectedPointCount}` ({m.ChunkCount} chunks) |");
        sb.AppendLine($"| Primary Scan Integrity | Intact=`{m.PrimaryScanIntact}`, Contiguous=`{m.PrimaryScanContiguousFromZero}`, Monotonic=`{m.PrimaryScanDescendingMonotonic}`, Finite=`{m.PrimaryScanAllValuesFinite}`, MaxResidual={m.PrimaryScanMaxWavelengthResidualNm.ToString("E3", CultureInfo.InvariantCulture)} nm |");
        sb.AppendLine($"| Post-Scan System State | `{m.PostScanState?.ToString() ?? "Unknown"}` |");
        sb.AppendLine($"| Primary Controller Logout | `{m.LogoutSucceeded}` |");

        var attempts = m.IdleHoldAttempts.Concat(m.ActiveScanAttempts).ToList();
        if (attempts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("| Phase | Command | Connection | Response | Rejected | Detail |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (var attempt in attempts)
            {
                var responseText = attempt.ResponseType?.ToString()
                    ?? (attempt.TimedOut ? "TIMEOUT" : attempt.Disconnected ? "DISCONNECTED" : "ERROR");
                var detail = string.IsNullOrWhiteSpace(attempt.ErrorDetail) ? "-" : attempt.ErrorDetail;
                sb.AppendLine($"| `{attempt.Phase}` | `{attempt.CommandName}` | `{attempt.ConnectionLabel}` | `{responseText}` | `{attempt.WasRejected}` | {detail} |");
            }
        }
    }

    private static void AppendW5Metrics(StringBuilder sb, W5IdempotencyAndErrorsMetrics m)
    {
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine(FormattableString.Invariant($"| Configured Range | {m.StartWavelengthNm:F2} nm → {m.EndWavelengthNm:F2} nm (step {m.IntervalNm:F2} nm) |"));
        sb.AppendLine($"| Configured Scan Speed | `{m.ConfiguredScanSpeed?.ToString() ?? "<unchanged>"}` |");
        sb.AppendLine($"| Coverage (Observed / Expected) | `{m.ObservedPointCount} / {m.ExpectedPointCount}` ({m.ChunkCount} chunks, contiguous={m.IsContiguousFromZero}) |");
        sb.AppendLine($"| (a) Same-StartIndex Repeat Read | StartIndex=`{m.RepeatReadStartIndex}`, Response=`{m.RepeatReadResponse?.ToString() ?? "N/A"}`, Returned=`{m.RepeatReadReturnedPointCount}`, Deduplicated=`{m.IdempotentDuplicatePointsDeduplicated}` |");
        sb.AppendLine($"| (b) Integrity Conflict Isolation | ConflictDetected=`{m.IntegrityConflictDetected}`, AcquisitionIsolated=`{m.AcquisitionIsolated}` |");
        if (m.IntegrityConflict is { } c)
        {
            sb.AppendLine(FormattableString.Invariant(
                $"| Integrity Conflict Detail | Index=`{c.PointIndex}`, Fields=`{string.Join(", ", c.ConflictingFields)}`, OriginalValuePreserved=`{c.OriginalValuePreserved}`, Existing=({c.ExistingWavelengthNm:F4} nm, S={c.ExistingSampleAdc}, R={c.ExistingReferenceAdc}), Incoming=({c.IncomingWavelengthNm:F4} nm, S={c.IncomingSampleAdc}, R={c.IncomingReferenceAdc}) |"));
        }

        sb.AppendLine($"| (c) Cursor Rewind Read | CursorBefore=`{m.RewindCursorBefore?.ToString(CultureInfo.InvariantCulture) ?? "N/A"}`, Requested=`{m.RewindRequestedIndex?.ToString(CultureInfo.InvariantCulture) ?? "N/A"}`, Response=`{m.RewindReadResponse?.ToString() ?? "N/A"}` |");
        sb.AppendLine($"| (d) Skip-Ahead Read | Requested=`{m.SkipAheadRequestedIndex?.ToString(CultureInfo.InvariantCulture) ?? "N/A"}`, Response=`{m.SkipAheadResponse?.ToString() ?? "N/A"}`, Returned=`{m.SkipAheadReturnedPointCount?.ToString(CultureInfo.InvariantCulture) ?? "N/A"}` |");
        sb.AppendLine($"| (e) Unauthenticated ScanPassive | `{m.UnauthenticatedScanResponse?.ToString() ?? "N/A"}` |");
        sb.AppendLine($"| (f) Conflicting ScanPassive While Busy | `{m.BusyScanResponse?.ToString() ?? "N/A"}` |");
        sb.AppendLine($"| Post-Scan System State | `{m.PostScanState?.ToString() ?? "Unknown"}` |");
        sb.AppendLine($"| Controller Logout | `{m.LogoutSucceeded}` |");
    }

    private static void AppendW3Metrics(StringBuilder sb, W3ActiveAbortMetrics w3)
    {
        sb.AppendLine("#### W3a — Mid-Scan Active Abort & Safe Stop Evidence");
        sb.AppendLine();
        if (w3.W3a.Skipped)
        {
            sb.AppendLine("_Skipped._");
        }
        else
        {
            var a = w3.W3a;
            sb.AppendLine("| Metric | Value |");
            sb.AppendLine("| --- | --- |");
            sb.AppendLine($"| Passed | `{a.Passed}` |");
            sb.AppendLine(FormattableString.Invariant($"| Configured Range | {a.StartWavelengthNm:F2} nm → {a.EndWavelengthNm:F2} nm (step {a.IntervalNm:F2} nm) |"));
            sb.AppendLine($"| Points Before Cancel / Total / Expected | `{a.PointsBeforeCancel} / {a.TotalObservedPointCount} / {a.ExpectedPointCount}` |");
            sb.AppendLine($"| CancelStop Evidence (Ack / MoreData / Success) | `Ack={a.CancelReceipt.AckReceived}`, `MoreData={a.CancelReceipt.MoreDataReceived}`, `Success={a.CancelReceipt.SuccessReceived}` (final=`{a.CancelReceipt.FinalResponseType?.ToString() ?? "None"}`, {a.CancelReceipt.ElapsedMs.ToString("F1", CultureInfo.InvariantCulture)} ms) |");
            sb.AppendLine($"| Drain Closure | `{a.DrainClosure}` ({a.DrainReadCount} reads) |");
            sb.AppendLine($"| Post-Stop System State | `{a.PostStopSystemState?.ToString() ?? "Unknown"}` |");
            sb.AppendLine($"| Safe Stop Minimum Evidence | `{a.SafeStopMinimumEvidenceSatisfied}` |");
            sb.AppendLine($"| Physical Outcome | `{a.PhysicalOutcome}` |");
            if (!string.IsNullOrWhiteSpace(a.FailureReason))
            {
                sb.AppendLine($"| Failure Reason | {a.FailureReason} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("#### W3b — Natural Completion Race Protection");
        sb.AppendLine();
        if (w3.W3b.Skipped)
        {
            sb.AppendLine("_Skipped._");
        }
        else
        {
            var b = w3.W3b;
            sb.AppendLine("| Metric | Value |");
            sb.AppendLine("| --- | --- |");
            sb.AppendLine($"| Passed | `{b.Passed}` |");
            sb.AppendLine(FormattableString.Invariant($"| Configured Range | {b.StartWavelengthNm:F2} nm → {b.EndWavelengthNm:F2} nm (step {b.IntervalNm:F2} nm) |"));
            sb.AppendLine($"| Coverage (Observed / Expected) | `{b.ObservedPointCount} / {b.ExpectedPointCount}` (fullSpectrumComplete=`{b.IsFullSpectrumComplete}`) |");
            sb.AppendLine($"| CancelStop Receipt (Ack / MoreData / Success) | `Ack={b.CancelReceipt.AckReceived}`, `MoreData={b.CancelReceipt.MoreDataReceived}`, `Success={b.CancelReceipt.SuccessReceived}` (final=`{b.CancelReceipt.FinalResponseType?.ToString() ?? "None"}`) |");
            sb.AppendLine($"| Drain Closure | `{b.DrainClosure}` |");
            sb.AppendLine($"| Physical Outcome | `{b.PhysicalOutcome}` |");
            sb.AppendLine($"| Post-Stop System State | `{b.PostStopSystemState?.ToString() ?? "Unknown"}` |");
            if (!string.IsNullOrWhiteSpace(b.FailureReason))
            {
                sb.AppendLine($"| Failure Reason | {b.FailureReason} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("#### W3c — Late Stop Disconnect Isolation");
        sb.AppendLine();
        if (w3.W3c.Skipped)
        {
            sb.AppendLine("_Skipped (optional switch not enabled)._");
        }
        else
        {
            var c = w3.W3c;
            sb.AppendLine("| Metric | Value |");
            sb.AppendLine("| --- | --- |");
            sb.AppendLine($"| Passed | `{c.Passed}` |");
            sb.AppendLine($"| CancelStop Timed Out / Unclosed | `{c.CancelTimedOutOrUnclosed}` |");
            sb.AppendLine($"| Isolated By Abrupt Disconnect | `{c.IsolatedByDisconnect}` |");
            sb.AppendLine($"| No New Scan On Stale Connection | `{c.NoNewScanSentOnStaleConnection}` |");
            sb.AppendLine($"| Reconnected | `{c.Reconnected}` |");
            sb.AppendLine($"| Reconnected System State | `{c.ReconnectedSystemState?.ToString() ?? "Unknown"}` |");
            if (!string.IsNullOrWhiteSpace(c.FailureReason))
            {
                sb.AppendLine($"| Failure Reason | {c.FailureReason} |");
            }
        }
    }

    private static string FormatNullableFloat(float? value)
        => value.HasValue ? value.Value.ToString("F4", CultureInfo.InvariantCulture) : "N/A";

    private static string FormatNullableDouble(double? value)
        => value.HasValue ? value.Value.ToString("F6", CultureInfo.InvariantCulture) : "N/A";
}
