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

            if (window.W3Metrics is { } w3)
            {
                AppendW3Metrics(sb, w3);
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
