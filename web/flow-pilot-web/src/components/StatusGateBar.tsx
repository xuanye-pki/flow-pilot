import { useState, type FormEvent } from 'react';
import type {
  ConfirmRecoveryPayload,
  SignalRConnectionState,
  SystemStatusResponse,
} from '../types/api';

export interface StatusGateBarProps {
  serverReachable: boolean;
  realtimeState: SignalRConnectionState;
  systemStatus: SystemStatusResponse | null;
  statusError?: string | null;
  confirming: boolean;
  confirmError: string | null;
  onConfirmRecovery: (payload: ConfirmRecoveryPayload) => Promise<void>;
  onManualResync: () => void;
}

export function StatusGateBar({
  serverReachable,
  realtimeState,
  systemStatus,
  statusError,
  confirming,
  confirmError,
  onConfirmRecovery,
  onManualResync,
}: StatusGateBarProps) {
  const [operatorName, setOperatorName] = useState('');
  const [reason, setReason] = useState('');
  const [validationError, setValidationError] = useState<string | null>(null);

  const runtime = systemStatus?.instrumentRuntime ?? null;
  const processGate = systemStatus?.processGate ?? null;
  const hostSession = systemStatus?.deviceHostSession ?? null;

  const isExclusivityLost = Boolean(
    processGate?.isExclusivityLost ||
      runtime?.isExclusivityLost ||
      runtime?.gateState === 'BlockedExclusivityLost',
  );

  const hasUnknownOperation = Boolean(
    runtime?.hasUnknownOperation || runtime?.gateState === 'BlockedUnknownOperation',
  );

  const isCommunicationDown = Boolean(
    (processGate && !processGate.isCommunicationHealthy) ||
      runtime?.gateState === 'BlockedCommunication',
  );

  const requiresConfirmation = Boolean(
    !isExclusivityLost &&
      !hasUnknownOperation &&
      !isCommunicationDown &&
      runtime &&
      (runtime.requiresOperatorConfirmation ||
        processGate?.requiresOperatorConfirmation ||
        hostSession?.requiresOperatorConfirmation ||
        runtime.gateState === 'BlockedOperatorConfirmation'),
  );

  const canAcceptNewWork = Boolean(systemStatus?.canAcceptNewWork && serverReachable);

  const deviceHostConnected = Boolean(
    hostSession?.controlStreamConnected && hostSession?.spectrumStreamConnected,
  );

  const hardware = hostSession?.hardwareIdentity ?? null;

  const blockingReason =
    statusError ??
    processGate?.exclusivityLossReason ??
    runtime?.gateReason ??
    processGate?.communicationGateReason ??
    hostSession?.lastGateReason ??
    (!serverReachable
      ? 'Server is unreachable.'
      : !systemStatus
        ? 'Authoritative system status is unavailable.'
        : !runtime
          ? 'Acquisition persistence is not configured; configure PostgreSQL on Server.'
          : !deviceHostConnected
            ? 'DeviceHost dual streams are not connected.'
            : runtime.activeOperationId
              ? `Instrument busy with operation ${runtime.activeOperationId}.`
              : null);

  async function handleSubmit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!runtime) {
      return;
    }

    const trimmedName = operatorName.trim();
    const trimmedReason = reason.trim();
    if (!trimmedName || !trimmedReason) {
      setValidationError('Operator name and confirmation reason are both required.');
      return;
    }

    setValidationError(null);
    await onConfirmRecovery({
      instrumentId: systemStatus?.instrumentId ?? runtime.instrumentId,
      operatorName: trimmedName,
      reason: trimmedReason,
      expectedRuntimeVersion: runtime.version,
    });
    setOperatorName('');
    setReason('');
  }

  return (
    <header className="status-gate-bar" aria-label="Connection and Runtime Gate Status">
      <div className="status-top-row">
        <div className="brand-block">
          <span className="brand-eyebrow">FLOW PILOT · S1 WORKSTATION</span>
          <h1 className="brand-title">UV/Vis Independent Acquisition Console</h1>
        </div>
        <button type="button" className="btn btn-secondary" onClick={onManualResync}>
          Resync Authoritative State
        </button>
      </div>

      <div className="status-pills" role="status" aria-live="polite">
        <div className={`status-pill ${serverReachable ? 'pill-ok' : 'pill-error'}`}>
          <span className="pill-label">Server</span>
          <span className="pill-value">{serverReachable ? 'Online' : 'Unreachable'}</span>
        </div>

        <div
          className={`status-pill ${
            realtimeState === 'connected'
              ? 'pill-ok'
              : realtimeState === 'reconnecting' || realtimeState === 'connecting'
                ? 'pill-warn'
                : 'pill-error'
          }`}
        >
          <span className="pill-label">SignalR (WS)</span>
          <span className="pill-value">{realtimeState}</span>
        </div>

        <div className={`status-pill ${deviceHostConnected ? 'pill-ok' : 'pill-warn'}`}>
          <span className="pill-label">DeviceHost</span>
          <span className="pill-value">
            {deviceHostConnected
              ? `${hostSession?.deviceHostId ?? 'Connected'} (Gen ${hostSession?.hostGeneration ?? 0}/${hostSession?.connectionGeneration ?? 0})`
              : systemStatus ? 'Disconnected' : 'Unknown'}
          </span>
        </div>

        <div className={`status-pill ${hardware ? 'pill-ok' : 'pill-neutral'}`}>
          <span className="pill-label">Phoenix Mainboard</span>
          <span className="pill-value">
            {hardware
              ? `${hardware.model} · S/N ${hardware.serialNumber} · FW ${hardware.firmwareVersion}`
              : systemStatus ? 'Not Attached' : 'Unknown'}
          </span>
        </div>

        <div className={`status-pill ${canAcceptNewWork ? 'pill-ok' : 'pill-error'}`}>
          <span className="pill-label">CanAcceptNewWork</span>
          <span className="pill-value">
            {canAcceptNewWork ? 'Open (Ready)' : `Blocked (${runtime?.gateState ?? (systemStatus ? 'Persistence not configured' : 'Unavailable')})`}
          </span>
        </div>
      </div>

      {statusError && (
        <div className="gate-notice gate-notice-critical" role="alert">
          <strong>System Status Unavailable:</strong> {statusError}
        </div>
      )}

      {!canAcceptNewWork && blockingReason && !isExclusivityLost && !hasUnknownOperation && (
        <div className="gate-notice gate-notice-warn" role="status">
          <strong>Acceptance Gate Closed:</strong> {blockingReason}
        </div>
      )}

      {isExclusivityLost && (
        <div className="gate-notice gate-notice-critical" role="alert">
          <strong>Irreversible Exclusivity-Loss Latch Active:</strong>{' '}
          {processGate?.exclusivityLossReason ?? runtime?.gateReason ?? 'Single-instance exclusivity was lost.'}{' '}
          This latch cannot be bypassed by operator confirmation and requires an administrator restart and reconciliation.
        </div>
      )}

      {!isExclusivityLost && hasUnknownOperation && (
        <div className="gate-notice gate-notice-critical" role="alert">
          <strong>Unknown Operation Blocking Gate:</strong>{' '}
          {runtime?.gateReason ?? 'A prior physical operation outcome is Unknown.'}{' '}
          This block cannot be bypassed by PreSecurityTechnicalConfirmation or an instrument Idle report.
        </div>
      )}

      {requiresConfirmation && runtime && (
        <form className="confirm-form" onSubmit={handleSubmit} aria-label="PreSecurityTechnicalConfirmation">
          <div className="confirm-header">
            <div>
              <strong>PreSecurityTechnicalConfirmation Required</strong>
              <span className="confirm-version"> · Runtime Version: {runtime.version}</span>
            </div>
            <p className="confirm-subtitle">
              Verify physical chamber safety and completed reconciliation before reopening scan acceptance.
            </p>
          </div>

          <div className="confirm-fields">
            <label className="field">
              <span>Operator Name</span>
              <input
                type="text"
                value={operatorName}
                onChange={(e) => setOperatorName(e.target.value)}
                placeholder="e.g. Dr. Lin"
                disabled={confirming}
                required
              />
            </label>

            <label className="field field-grow">
              <span>Confirmation Reason</span>
              <input
                type="text"
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                placeholder="Verified instrument chamber and reconciled state"
                disabled={confirming}
                required
              />
            </label>

            <button type="submit" className="btn btn-primary" disabled={confirming}>
              {confirming ? 'Submitting…' : 'Submit Confirmation'}
            </button>
          </div>

          {(validationError ?? confirmError) && (
            <p className="form-error" role="alert">
              {validationError ?? confirmError}
            </p>
          )}
        </form>
      )}
    </header>
  );
}
