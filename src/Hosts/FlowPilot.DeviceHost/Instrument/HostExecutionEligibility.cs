using FlowPilot.DeviceHost.Protocol.V1;
using FlowPilot.DeviceHost.Storage;
using FlowPilot.Integrations.PhoenixProtocol;

namespace FlowPilot.DeviceHost.Instrument;

public sealed record HostEligibilityInputs(
    bool ShuttingDown,
    bool InstrumentConnected,
    InstrumentLinkState LinkState,
    PhoenixSystemState InstrumentState,
    string? ActiveOperationId,
    uint PendingSpoolChunks,
    bool HasBlockingSpoolBacklog,
    IReadOnlyList<string> UnconfirmedUnknownOperationIds,
    bool RequiresRecoveryConfirmation,
    bool ServerGateConfirmed,
    StorageCapacityCheckResult? StorageCapacity);

public sealed record HostExecutionEligibilityResult(
    bool CanExecuteNewScan,
    InstrumentLinkState InstrumentLinkState,
    IReadOnlyList<HostBlockingReason> BlockingReasons);

/// <summary>
/// Single unified DeviceHost execution eligibility deriver (ADR-0003 §4 / ADR-0005).
/// Computes CanExecuteNewScan, InstrumentLinkState, and structured HostBlockingReason entries
/// used identically for status snapshots, local CLI query, and pre-dispatch verification.
/// </summary>
public static class HostExecutionEligibility
{
    public static HostExecutionEligibilityResult Evaluate(HostEligibilityInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        var reasons = new List<HostBlockingReason>();
        var linkState = ResolveEffectiveLinkState(inputs);

        if (inputs.ShuttingDown)
        {
            reasons.Add(new HostBlockingReason
            {
                Code = HostBlockingReasonCode.ShuttingDown,
                Summary = "DeviceHost is shutting down.",
                NextStep = "Wait for DeviceHost shutdown and service restart to complete.",
            });
        }

        switch (linkState)
        {
            case InstrumentLinkState.HardwareIdentityMismatch:
                reasons.Add(new HostBlockingReason
                {
                    Code = HostBlockingReasonCode.HardwareIdentityMismatch,
                    Summary = "Connected instrument hardware identity does not match expected serial/model.",
                    NextStep = "Verify the connected Phoenix Mainboard and DeviceHost configuration, then restart DeviceHost.",
                });
                break;

            case InstrumentLinkState.ReconnectingFast:
                reasons.Add(new HostBlockingReason
                {
                    Code = HostBlockingReasonCode.InstrumentReconnecting,
                    Summary = "Instrument TCP link dropped; DeviceHost is attempting fast reconnect.",
                    NextStep = "Wait for the 5-second fast reconnect window to finish or verify instrument power and network.",
                });
                break;

            case InstrumentLinkState.OfflineRetrying:
                reasons.Add(new HostBlockingReason
                {
                    Code = HostBlockingReasonCode.InstrumentOffline,
                    Summary = "Instrument is offline; DeviceHost is retrying connection.",
                    NextStep = "Check Phoenix Mainboard power and Ethernet/TCP connectivity; DeviceHost will retry automatically.",
                });
                break;

            case InstrumentLinkState.PollingTimeoutHold:
                reasons.Add(new HostBlockingReason
                {
                    Code = HostBlockingReasonCode.InstrumentPollingTimeoutHold,
                    Summary = "Instrument polling timed out while TCP connection remained open; execution is held.",
                    NextStep = "Inspect the active or interrupted scan evidence and rebuild the instrument session if needed.",
                });
                break;
        }

        if (inputs.InstrumentConnected &&
            linkState == InstrumentLinkState.Connected &&
            inputs.InstrumentState != PhoenixSystemState.Idle)
        {
            reasons.Add(new HostBlockingReason
            {
                Code = HostBlockingReasonCode.InstrumentNotIdle,
                Summary = $"Instrument state is '{inputs.InstrumentState}' instead of Idle.",
                NextStep = "Wait for the instrument to return to Idle or resolve the instrument error state.",
            });
        }

        if (!string.IsNullOrWhiteSpace(inputs.ActiveOperationId))
        {
            reasons.Add(new HostBlockingReason
            {
                Code = HostBlockingReasonCode.ActiveOperationInProgress,
                Summary = $"Active operation '{inputs.ActiveOperationId}' is currently in progress.",
                NextStep = "Wait for the active operation to settle or issue a controlled Stop.",
            });
        }

        if (inputs.HasBlockingSpoolBacklog && inputs.PendingSpoolChunks > 0)
        {
            reasons.Add(new HostBlockingReason
            {
                Code = HostBlockingReasonCode.PendingSpoolBacklog,
                Summary = $"{inputs.PendingSpoolChunks} un-ACKed raw spectrum spool chunk(s) remain pending handoff.",
                NextStep = "Keep Server–DeviceHost RawSpectrumStream connected until Durable ACK completes.",
            });
        }

        var confirmationSyncPendingAdded = false;
        if (inputs.UnconfirmedUnknownOperationIds.Count > 0)
        {
            var ids = string.Join(", ", inputs.UnconfirmedUnknownOperationIds);
            if (inputs.ServerGateConfirmed)
            {
                reasons.Add(new HostBlockingReason
                {
                    Code = HostBlockingReasonCode.ConfirmationSyncPending,
                    Summary = $"Server confirmed recovery, but DeviceHost still has {inputs.UnconfirmedUnknownOperationIds.Count} local Unknown operation(s) pending confirmation sync ({ids}).",
                    NextStep = "Keep Server–DeviceHost ControlStream connected to complete confirmation synchronization.",
                });
                confirmationSyncPendingAdded = true;
            }
            else
            {
                reasons.Add(new HostBlockingReason
                {
                    Code = HostBlockingReasonCode.UnconfirmedUnknownOperation,
                    Summary = $"{inputs.UnconfirmedUnknownOperationIds.Count} unconfirmed Unknown operation(s) require reconciliation and confirmation ({ids}).",
                    NextStep = "Verify physical chamber safety and Spool Durable ACK completion, then submit PreSecurityTechnicalConfirmation.",
                });
            }
        }

        if (inputs.RequiresRecoveryConfirmation)
        {
            reasons.Add(new HostBlockingReason
            {
                Code = HostBlockingReasonCode.RecoveryConfirmationRequired,
                Summary = "DeviceHost recovery confirmation is required before executing new scans.",
                NextStep = "Complete reconciliation and submit PreSecurityTechnicalConfirmation on the Web Console.",
            });
        }

        if (inputs.StorageCapacity is { Sufficient: false })
        {
            reasons.Add(new HostBlockingReason
            {
                Code = HostBlockingReasonCode.InsufficientStorageSpace,
                Summary = inputs.StorageCapacity.DiagnosticMessage ?? "Insufficient local storage space on DeviceHost.",
                NextStep = "Free disk space on the DeviceHost journal/spool volume or allow pending Spool chunks to drain.",
            });
        }

        if (!inputs.ServerGateConfirmed && !inputs.RequiresRecoveryConfirmation && !confirmationSyncPendingAdded)
        {
            reasons.Add(new HostBlockingReason
            {
                Code = HostBlockingReasonCode.ConfirmationSyncPending,
                Summary = "DeviceHost has not received an open Server acceptance gate synchronization.",
                NextStep = "Verify Server–DeviceHost ControlStream is connected and wait for gate synchronization (or confirm on Server if required).",
            });
        }

        return new HostExecutionEligibilityResult(
            CanExecuteNewScan: reasons.Count == 0,
            InstrumentLinkState: linkState,
            BlockingReasons: reasons);
    }

    public static string FormatLinkStateCode(InstrumentLinkState state) => state switch
    {
        InstrumentLinkState.Connected => "CONNECTED",
        InstrumentLinkState.ReconnectingFast => "RECONNECTING_FAST",
        InstrumentLinkState.OfflineRetrying => "OFFLINE_RETRYING",
        InstrumentLinkState.PollingTimeoutHold => "POLLING_TIMEOUT_HOLD",
        InstrumentLinkState.HardwareIdentityMismatch => "HARDWARE_IDENTITY_MISMATCH",
        _ => "UNSPECIFIED",
    };

    public static string FormatBlockingReasonCode(HostBlockingReasonCode code) => code switch
    {
        HostBlockingReasonCode.InstrumentReconnecting => "INSTRUMENT_RECONNECTING",
        HostBlockingReasonCode.InstrumentOffline => "INSTRUMENT_OFFLINE",
        HostBlockingReasonCode.InstrumentPollingTimeoutHold => "INSTRUMENT_POLLING_TIMEOUT_HOLD",
        HostBlockingReasonCode.InstrumentNotIdle => "INSTRUMENT_NOT_IDLE",
        HostBlockingReasonCode.HardwareIdentityMismatch => "HARDWARE_IDENTITY_MISMATCH",
        HostBlockingReasonCode.ActiveOperationInProgress => "ACTIVE_OPERATION_IN_PROGRESS",
        HostBlockingReasonCode.PendingSpoolBacklog => "PENDING_SPOOL_BACKLOG",
        HostBlockingReasonCode.UnconfirmedUnknownOperation => "UNCONFIRMED_UNKNOWN_OPERATION",
        HostBlockingReasonCode.RecoveryConfirmationRequired => "RECOVERY_CONFIRMATION_REQUIRED",
        HostBlockingReasonCode.InsufficientStorageSpace => "INSUFFICIENT_STORAGE_SPACE",
        HostBlockingReasonCode.ConfirmationSyncPending => "CONFIRMATION_SYNC_PENDING",
        HostBlockingReasonCode.ShuttingDown => "SHUTTING_DOWN",
        _ => "UNSPECIFIED",
    };

    private static InstrumentLinkState ResolveEffectiveLinkState(HostEligibilityInputs inputs)
    {
        if (inputs.LinkState == InstrumentLinkState.HardwareIdentityMismatch)
        {
            return InstrumentLinkState.HardwareIdentityMismatch;
        }

        if (!inputs.InstrumentConnected)
        {
            return inputs.LinkState == InstrumentLinkState.ReconnectingFast
                ? InstrumentLinkState.ReconnectingFast
                : InstrumentLinkState.OfflineRetrying;
        }

        if (inputs.LinkState == InstrumentLinkState.PollingTimeoutHold)
        {
            return InstrumentLinkState.PollingTimeoutHold;
        }

        return InstrumentLinkState.Connected;
    }
}
