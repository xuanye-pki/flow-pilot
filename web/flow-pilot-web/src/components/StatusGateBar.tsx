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
  hasActiveAcquisition?: boolean;
  rebuilding?: boolean;
  rebuildError?: string | null;
  onConfirmRecovery: (payload: ConfirmRecoveryPayload) => Promise<void>;
  onRebuildInstrumentSession?: (reason?: string) => Promise<void>;
  onManualResync: () => void;
}

export function StatusGateBar({
  serverReachable,
  realtimeState,
  systemStatus,
  statusError,
  confirming,
  confirmError,
  hasActiveAcquisition = false,
  rebuilding = false,
  rebuildError = null,
  onConfirmRecovery,
  onRebuildInstrumentSession,
  onManualResync,
}: StatusGateBarProps) {
  const [operatorName, setOperatorName] = useState('');
  const [reason, setReason] = useState('');
  const [validationError, setValidationError] = useState<string | null>(null);
  const [confirmRebuildOpen, setConfirmRebuildOpen] = useState(false);

  const serverPermit = systemStatus?.serverPermit ?? null;
  const hostReadiness = systemStatus?.deviceHostReadiness ?? null;

  const hasUnknownOperation = Boolean(
    serverPermit?.hasUnknownOperation || serverPermit?.gateState === 'BlockedUnknownOperation',
  );

  const canSubmitConfirmation = Boolean(
    serverPermit &&
      serverPermit.canSubmitConfirmation &&
      serverPermit.runtimeVersion !== null,
  );

  const canAcceptNewWork = Boolean(systemStatus?.canAcceptNewWork && serverReachable);

  const deviceHostConnected = Boolean(
    hostReadiness?.controlStreamConnected && hostReadiness?.spectrumStreamConnected,
  );

  const hasActiveScan = Boolean(
    hasActiveAcquisition ||
      hostReadiness?.activeOperationId ||
      serverPermit?.activeOperationId ||
      hostReadiness?.blockingReasons.some((r) => r.code === 'ACTIVE_OPERATION_IN_PROGRESS'),
  );

  const canRebuildInstrumentSession = Boolean(
    onRebuildInstrumentSession &&
      serverReachable &&
      hostReadiness?.controlStreamConnected &&
      !hasActiveScan &&
      (hostReadiness.instrumentLinkState === 'POLLING_TIMEOUT_HOLD' ||
        hostReadiness.instrumentLinkState === 'OFFLINE_RETRYING' ||
        hostReadiness.blockingReasons.some((r) => r.code === 'INSTRUMENT_NOT_IDLE')),
  );

  const hardware = hostReadiness?.hardwareIdentity ?? null;

  const serverConfirmedHostBlocked = Boolean(
    serverReachable &&
      serverPermit &&
      hostReadiness &&
      serverPermit.canAcceptNewWork &&
      !hostReadiness.canExecuteNewScan,
  );

  const overallGateSummary = canAcceptNewWork
    ? 'Open (Ready)'
    : !systemStatus
      ? 'Blocked (Unavailable)'
      : serverPermit && !serverPermit.persistenceConfigured
        ? 'Blocked (Persistence not configured)'
        : serverPermit && !serverPermit.canAcceptNewWork
          ? `Blocked (${serverPermit.gateState})`
          : `Blocked (${hostReadiness?.instrumentLinkState ?? 'DeviceHostNotReady'})`;

  const serverBlockingReason =
    statusError ??
    serverPermit?.gateReason ??
    (!serverReachable
      ? 'Server is unreachable.'
      : !systemStatus
        ? 'Authoritative system status is unavailable.'
        : serverPermit && !serverPermit.persistenceConfigured
          ? 'Acquisition persistence is not configured; configure PostgreSQL on Server.'
          : serverPermit?.activeOperationId
            ? `Instrument busy with operation ${serverPermit.activeOperationId}.`
            : null);

  async function handleSubmit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!serverPermit || serverPermit.runtimeVersion === null) {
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
      instrumentId: systemStatus?.instrumentId ?? 'inst-phoenix-1',
      operatorName: trimmedName,
      reason: trimmedReason,
      expectedRuntimeVersion: serverPermit.runtimeVersion,
      confirmedOperationIds: serverPermit.pendingConfirmationOperations.map((op) => op.operationId),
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
              ? `${hostReadiness?.deviceHostId ?? 'Connected'} (Gen ${hostReadiness?.hostGeneration ?? 0}/${hostReadiness?.connectionGeneration ?? 0})`
              : systemStatus
                ? 'Disconnected'
                : 'Unknown'}
          </span>
        </div>

        <div className={`status-pill ${hardware ? 'pill-ok' : 'pill-neutral'}`}>
          <span className="pill-label">Phoenix Mainboard</span>
          <span className="pill-value">
            {hardware
              ? `${hardware.model} · S/N ${hardware.serialNumber} · FW ${hardware.firmwareVersion}`
              : systemStatus
                ? 'Not Attached'
                : 'Unknown'}
          </span>
        </div>

        <div className={`status-pill ${canAcceptNewWork ? 'pill-ok' : 'pill-error'}`}>
          <span className="pill-label">CanAcceptNewWork</span>
          <span className="pill-value">{overallGateSummary}</span>
        </div>
      </div>

      {statusError && (
        <div className="gate-notice gate-notice-critical" role="alert">
          <strong>System Status Unavailable:</strong> {statusError}
        </div>
      )}

      {serverConfirmedHostBlocked && (
        <div className="gate-notice gate-notice-warn" role="status">
          <strong>提示：</strong> Server 确认已记录，无需重复提交；请按 DeviceHost 下一步处理
        </div>
      )}

      {systemStatus && serverPermit && hostReadiness && (
        <div className="gate-zones-grid">
          <section className="gate-zone" aria-label="Server 业务许可">
            <div className="gate-zone-header">
              <h2>Server 业务许可</h2>
              <span className={`zone-badge ${serverPermit.canAcceptNewWork ? 'zone-ok' : 'zone-blocked'}`}>
                {serverPermit.canAcceptNewWork ? 'Open' : `Blocked (${serverPermit.gateState})`}
              </span>
            </div>

            <dl className="gate-zone-kv">
              <dt>Gate State</dt>
              <dd>{serverPermit.gateState}</dd>
              <dt>Runtime Version</dt>
              <dd>{serverPermit.runtimeVersion ?? '—'}</dd>
              <dt>Authority Epoch</dt>
              <dd>{serverPermit.authorityEpoch}</dd>
              <dt>Confirmation Needed</dt>
              <dd>{serverPermit.requiresOperatorConfirmation ? 'Yes' : 'No'}</dd>
            </dl>

            {!serverPermit.canAcceptNewWork && serverBlockingReason && !hasUnknownOperation && (
              <div className="gate-notice gate-notice-warn" role="status">
                <strong>Acceptance Gate Closed:</strong> {serverBlockingReason}
              </div>
            )}

            {hasUnknownOperation && (
              <div className="gate-notice gate-notice-critical" role="alert">
                <strong>Unknown Operation Blocking Gate:</strong>{' '}
                {serverPermit.gateReason ?? 'A prior physical operation outcome is Unknown.'}{' '}
                {canSubmitConfirmation
                  ? 'Instrument Idle alone never clears Unknown; review the affected operations below and submit PreSecurityTechnicalConfirmation.'
                  : 'Waiting for reconciliation, Durable ACK, and Connected & Idle verification before confirmation can be submitted.'}
              </div>
            )}

            {serverPermit.pendingConfirmationOperations.length > 0 && (
              <div className="pending-ops-box">
                <strong>待核对原操作 ({serverPermit.pendingConfirmationOperations.length})</strong>
                <ul className="pending-ops-list">
                  {serverPermit.pendingConfirmationOperations.map((op) => (
                    <li key={op.operationId}>
                      <code>{op.operationId}</code> · {op.state}
                      {op.coverageState
                        ? ` · ${op.coverageState}${
                            op.receivedPointCount != null && op.expectedPointCount != null
                              ? ` (${op.receivedPointCount}/${op.expectedPointCount} pts)`
                              : ''
                          }`
                        : ''}
                      {op.statusDetail ? ` — ${op.statusDetail}` : ''}
                    </li>
                  ))}
                </ul>
              </div>
            )}

            {serverPermit.latestConfirmation && (
              <div className="confirmation-summary">
                <strong>最近确认摘要：</strong>
                <span>
                  {serverPermit.latestConfirmation.operatorName} ({serverPermit.latestConfirmation.reason}) · v
                  {serverPermit.latestConfirmation.resultingRuntimeVersion}
                </span>
              </div>
            )}
          </section>

          <section className="gate-zone" aria-label="DeviceHost 执行就绪">
            <div className="gate-zone-header">
              <h2>DeviceHost 执行就绪</h2>
              <span className={`zone-badge ${hostReadiness.canExecuteNewScan ? 'zone-ok' : 'zone-blocked'}`}>
                {hostReadiness.canExecuteNewScan ? 'Ready' : 'Blocked'}
              </span>
            </div>

            <dl className="gate-zone-kv">
              <dt>Link State</dt>
              <dd className="mono-id">{hostReadiness.instrumentLinkState}</dd>
              <dt>Instrument State</dt>
              <dd>{hostReadiness.instrumentState}</dd>
              <dt>gRPC Streams</dt>
              <dd>
                Control: {hostReadiness.controlStreamConnected ? 'Connected' : 'Down'} / Spectrum:{' '}
                {hostReadiness.spectrumStreamConnected ? 'Connected' : 'Down'}
              </dd>
              <dt>Pending Spool Chunks</dt>
              <dd>{hostReadiness.pendingSpoolChunks}</dd>
              <dt>Active Operation</dt>
              <dd>{hostReadiness.activeOperationId ?? 'None'}</dd>
            </dl>

            {hostReadiness.blockingReasons.length > 0 ? (
              <ul className="blocking-reasons-list" aria-label="DeviceHost Blocking Reasons">
                {hostReadiness.blockingReasons.map((item) => (
                  <li key={item.code} className="blocking-reason-item">
                    <span className="blocking-reason-code">{item.code}</span>
                    <p className="blocking-reason-summary">{item.summary}</p>
                    <p className="blocking-reason-next">
                      <strong>下一步：</strong> {item.nextStep}
                    </p>
                  </li>
                ))}
              </ul>
            ) : (
              <p className="empty-hint">No active DeviceHost blocking reasons.</p>
            )}

            {canRebuildInstrumentSession && (
              <div className="rebuild-actions">
                {!confirmRebuildOpen ? (
                  <button
                    type="button"
                    className="btn btn-secondary"
                    disabled={rebuilding}
                    onClick={() => setConfirmRebuildOpen(true)}
                  >
                    重建仪器会话
                  </button>
                ) : (
                  <div className="rebuild-confirm-dialog" role="dialog" aria-label="确认重建仪器会话">
                    <p className="rebuild-confirm-text">
                      将受控关闭当前仪器 TCP 连接并重新执行排他登录、硬件身份核验与 Idle 检查；旧连接会话许可将立即失效，且不会跳过任何待完成的人工恢复确认门禁。
                    </p>
                    <div className="rebuild-confirm-buttons">
                      <button
                        type="button"
                        className="btn btn-primary"
                        disabled={rebuilding}
                        onClick={async () => {
                          setConfirmRebuildOpen(false);
                          await onRebuildInstrumentSession?.('Operator confirmed instrument session rebuild');
                        }}
                      >
                        {rebuilding ? '重建中…' : '确认重建'}
                      </button>
                      <button
                        type="button"
                        className="btn btn-secondary"
                        disabled={rebuilding}
                        onClick={() => setConfirmRebuildOpen(false)}
                      >
                        取消
                      </button>
                    </div>
                  </div>
                )}

                {rebuildError && (
                  <p className="form-error" role="alert">
                    {rebuildError}
                  </p>
                )}
              </div>
            )}
          </section>
        </div>
      )}

      {canSubmitConfirmation && serverPermit && (
        <form className="confirm-form" onSubmit={handleSubmit} aria-label="PreSecurityTechnicalConfirmation">
          <div className="confirm-header">
            <div>
              <strong>PreSecurityTechnicalConfirmation Required</strong>
              <span className="confirm-version"> · Runtime Version: {serverPermit.runtimeVersion}</span>
            </div>
            <p className="confirm-subtitle">
              Verify physical chamber safety, completed reconciliation, and all affected operations below before reopening independent scan acceptance.
            </p>
            <p className="confirm-disclaimer">
              提示：历史 Unknown 状态与已保存部分谱保持不变（不改写历史结果），确认后不会自动续扫或重扫（no auto-resume）。
            </p>
          </div>

          {serverPermit.pendingConfirmationOperations.length > 0 && (
            <div className="confirm-ops-preview">
              <strong>本次确认将关联以下待核对原操作 ({serverPermit.pendingConfirmationOperations.length})：</strong>
              <ul className="pending-ops-list">
                {serverPermit.pendingConfirmationOperations.map((op) => (
                  <li key={op.operationId}>
                    <code>{op.operationId}</code> · <strong>{op.state}</strong>
                    {op.coverageState
                      ? ` · ${op.coverageState}${
                          op.receivedPointCount != null && op.expectedPointCount != null
                            ? ` (${op.receivedPointCount}/${op.expectedPointCount} pts)`
                            : ''
                        }`
                      : ''}
                    {op.statusDetail ? ` — ${op.statusDetail}` : ''}
                  </li>
                ))}
              </ul>
            </div>
          )}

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
