import { FormTextField } from '../../shared/ui/form';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Chip from '@mui/material/Chip';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogContentText from '@mui/material/DialogContentText';
import DialogTitle from '@mui/material/DialogTitle';
import Paper from '@mui/material/Paper';
import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { SignalRConnectionState } from '../../infrastructure/realtime/signalRConnection';
import type {
  ConfirmRecoveryPayload,
  PendingConfirmationOperation,
  SystemStatusResponse,
} from './recoveryTypes';

function renderPendingConfirmationOperationsList(
  operations: PendingConfirmationOperation[],
  emphasizeState = false,
) {
  return (
    <ul className="pending-ops-list">
      {operations.map((op) => (
        <li key={op.operationId}>
          <code>{op.operationId}</code> · {emphasizeState ? <strong>{op.state}</strong> : op.state}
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
  );
}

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
  const { t } = useTranslation('measurement');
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
    ? t('gate.summaryOpen')
    : !systemStatus
      ? t('gate.summaryUnavailable')
      : serverPermit && !serverPermit.persistenceConfigured
        ? t('gate.summaryNoPersistence')
        : serverPermit && !serverPermit.canAcceptNewWork
          ? t('gate.summaryBlocked', { state: serverPermit.gateState })
          : t('gate.summaryBlocked', { state: hostReadiness?.instrumentLinkState ?? 'DeviceHostNotReady' });

  const serverBlockingReason =
    statusError ??
    serverPermit?.gateReason ??
    (!serverReachable
      ? t('gate.serverUnreachableReason')
      : !systemStatus
        ? t('gate.statusUnavailableReason')
        : serverPermit && !serverPermit.persistenceConfigured
          ? t('gate.noPersistenceReason')
          : serverPermit?.activeOperationId
            ? t('gate.instrumentBusyReason', { operationId: serverPermit.activeOperationId })
            : null);

  async function handleSubmit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!serverPermit || serverPermit.runtimeVersion === null) {
      return;
    }

    const trimmedName = operatorName.trim();
    const trimmedReason = reason.trim();
    if (!trimmedName || !trimmedReason) {
      setValidationError(t('gate.validationRequired'));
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
    <header className="status-gate-bar" aria-label={t('gate.regionAriaLabel')}>
      <div className="status-top-row">
        <h2>{t('gate.heading')}</h2>
        <Button variant="outlined" onClick={onManualResync}>
          {t('gate.resync')}
        </Button>
      </div>

      <div className="status-pills" role="status" aria-live="polite">
        <Paper variant="outlined" className="status-pill"
          sx={{ borderColor: serverReachable ? 'success.main' : 'error.main' }}>
          <span className="pill-label">{t('gate.serverLabel')}</span>
          <span className="pill-value">{serverReachable ? t('gate.serverOnline') : t('gate.serverUnreachable')}</span>
        </Paper>

        <Paper variant="outlined" className="status-pill" sx={{
          borderColor: realtimeState === 'connected' ? 'success.main'
            : realtimeState === 'disconnected' ? 'error.main' : 'warning.main',
        }}>
          <span className="pill-label">{t('gate.signalRLabel')}</span>
          <span className="pill-value">{realtimeState}</span>
        </Paper>

        <Paper variant="outlined" className="status-pill"
          sx={{ borderColor: deviceHostConnected ? 'success.main' : 'warning.main' }}>
          <span className="pill-label">{t('gate.deviceHostLabel')}</span>
          <span className="pill-value">
            {deviceHostConnected
              ? `${hostReadiness?.deviceHostId ?? t('gate.connected')} (Gen ${hostReadiness?.hostGeneration ?? 0}/${hostReadiness?.connectionGeneration ?? 0})`
              : systemStatus
                ? t('gate.disconnected')
                : t('gate.unknown')}
          </span>
        </Paper>

        <Paper variant="outlined" className="status-pill"
          sx={{ borderColor: hardware ? 'success.main' : 'divider' }}>
          <span className="pill-label">{t('gate.hardwareLabel')}</span>
          <span className="pill-value">
            {hardware
              ? `${hardware.model} · S/N ${hardware.serialNumber} · FW ${hardware.firmwareVersion}`
              : systemStatus
                ? t('gate.notAttached')
                : t('gate.unknown')}
          </span>
        </Paper>

        <Paper variant="outlined" className="status-pill"
          sx={{ borderColor: canAcceptNewWork ? 'success.main' : 'error.main' }}>
          <span className="pill-label">{t('gate.canAcceptLabel')}</span>
          <span className="pill-value">{overallGateSummary}</span>
        </Paper>
      </div>

      {statusError && (
        <Alert severity="error">
          <strong>{t('gate.statusUnavailableTitle')}</strong> {statusError}
        </Alert>
      )}

      {serverConfirmedHostBlocked && (
        <Alert severity="warning" role="status">
          <strong>{t('gate.serverConfirmedHostBlockedTitle')}</strong> {t('gate.serverConfirmedHostBlockedBody')}
        </Alert>
      )}

      {systemStatus && serverPermit && hostReadiness && (
        <div className="gate-zones-grid">
          <Paper component="section" variant="outlined" className="gate-zone" aria-label={t('gate.serverPermitHeading')}>
            <div className="gate-zone-header">
              <h2>{t('gate.serverPermitHeading')}</h2>
              <Chip size="small" color={serverPermit.canAcceptNewWork ? 'success' : 'error'}
                label={serverPermit.canAcceptNewWork ? t('gate.open') : t('gate.summaryBlocked', { state: serverPermit.gateState })} />
            </div>

            <dl className="gate-zone-kv">
              <dt>{t('gate.gateState')}</dt>
              <dd>{serverPermit.gateState}</dd>
              <dt>{t('gate.runtimeVersion')}</dt>
              <dd>{serverPermit.runtimeVersion ?? '—'}</dd>
              <dt>{t('gate.authorityEpoch')}</dt>
              <dd>{serverPermit.authorityEpoch}</dd>
              <dt>{t('gate.confirmationNeeded')}</dt>
              <dd>{serverPermit.requiresOperatorConfirmation ? t('gate.yes') : t('gate.no')}</dd>
            </dl>

            {!serverPermit.canAcceptNewWork && serverBlockingReason && !hasUnknownOperation && (
              <Alert severity="warning" role="status">
                <strong>{t('gate.gateClosedTitle')}</strong> {serverBlockingReason}
              </Alert>
            )}

            {hasUnknownOperation && (
              <Alert severity="warning">
                <strong>{t('gate.unknownGateTitle')}</strong>{' '}
                {serverPermit.gateReason ?? t('gate.unknownGateDefaultReason')}{' '}
                {canSubmitConfirmation ? t('gate.unknownGateCanConfirm') : t('gate.unknownGateWaiting')}
              </Alert>
            )}

            {serverPermit.pendingConfirmationOperations.length > 0 && (
              <div className="pending-ops-box">
                <strong>{t('gate.pendingOpsHeading', { count: serverPermit.pendingConfirmationOperations.length })}</strong>
                {renderPendingConfirmationOperationsList(serverPermit.pendingConfirmationOperations)}
              </div>
            )}

            {serverPermit.latestConfirmation && (
              <div className="confirmation-summary">
                <strong>{t('gate.latestConfirmationLabel')}</strong>{' '}
                <span>
                  {serverPermit.latestConfirmation.operatorName} ({serverPermit.latestConfirmation.reason}) · v
                  {serverPermit.latestConfirmation.resultingRuntimeVersion}
                </span>
              </div>
            )}
          </Paper>

          <Paper component="section" variant="outlined" className="gate-zone" aria-label={t('gate.deviceHostHeading')}>
            <div className="gate-zone-header">
              <h2>{t('gate.deviceHostHeading')}</h2>
              <Chip size="small" color={hostReadiness.canExecuteNewScan ? 'success' : 'error'}
                label={hostReadiness.canExecuteNewScan ? t('gate.ready') : t('gate.blocked')} />
            </div>

            <dl className="gate-zone-kv">
              <dt>{t('gate.linkState')}</dt>
              <dd className="mono-id">{hostReadiness.instrumentLinkState}</dd>
              <dt>{t('gate.instrumentState')}</dt>
              <dd>{hostReadiness.instrumentState}</dd>
              <dt>{t('gate.grpcStreams')}</dt>
              <dd>
                {t('gate.streamStatus', {
                  control: hostReadiness.controlStreamConnected ? t('gate.connected') : t('gate.streamDown'),
                  spectrum: hostReadiness.spectrumStreamConnected ? t('gate.connected') : t('gate.streamDown'),
                })}
              </dd>
              <dt>{t('gate.pendingSpoolChunks')}</dt>
              <dd>{hostReadiness.pendingSpoolChunks}</dd>
              <dt>{t('gate.activeOperation')}</dt>
              <dd>{hostReadiness.activeOperationId ?? t('gate.none')}</dd>
            </dl>

            {hostReadiness.blockingReasons.length > 0 ? (
              <ul className="blocking-reasons-list" aria-label={t('gate.blockingReasonsAriaLabel')}>
                {hostReadiness.blockingReasons.map((item) => (
                  <li key={item.code}>
                    <Alert severity="warning" role="note">
                      <code>{item.code}</code>
                      <p>{item.summary}</p>
                      <p><strong>{t('gate.nextStepLabel')}</strong> {item.nextStep}</p>
                    </Alert>
                  </li>
                ))}
              </ul>
            ) : (
              <p className="empty-hint">{t('gate.noBlockingReasons')}</p>
            )}

            {canRebuildInstrumentSession && (
              <div className="rebuild-actions">
                <Button
                  variant="outlined"
                  disabled={rebuilding}
                  onClick={() => setConfirmRebuildOpen(true)}
                >
                  {t('gate.rebuildSession')}
                </Button>
                {confirmRebuildOpen && (
                  <Dialog open aria-labelledby="rebuild-instrument-title" onClose={() => setConfirmRebuildOpen(false)}>
                    <DialogTitle id="rebuild-instrument-title">{t('gate.rebuildTitle')}</DialogTitle>
                    <DialogContent>
                      <DialogContentText>{t('gate.rebuildBody')}</DialogContentText>
                    </DialogContent>
                    <DialogActions>
                      <Button
                        variant="contained"
                        disabled={rebuilding}
                        onClick={async () => {
                          setConfirmRebuildOpen(false);
                          await onRebuildInstrumentSession?.('Operator confirmed instrument session rebuild');
                        }}
                      >
                        {rebuilding ? t('gate.rebuilding') : t('gate.confirmRebuild')}
                      </Button>
                      <Button
                        autoFocus
                        variant="outlined"
                        disabled={rebuilding}
                        onClick={() => setConfirmRebuildOpen(false)}
                      >
                        {t('gate.cancel')}
                      </Button>
                    </DialogActions>
                  </Dialog>
                )}

                {rebuildError && (
                  <Alert severity="error">{rebuildError}</Alert>
                )}
              </div>
            )}
          </Paper>
        </div>
      )}

      {canSubmitConfirmation && serverPermit && (
        <Paper component="form" variant="outlined" className="confirm-form"
          onSubmit={handleSubmit} aria-label="PreSecurityTechnicalConfirmation" sx={{ borderColor: 'warning.main' }}>
          <div className="confirm-header">
            <div>
              <strong>{t('gate.confirmRequired')}</strong>
              <span className="confirm-version">{t('gate.confirmVersion', { version: serverPermit.runtimeVersion })}</span>
            </div>
            <p className="confirm-subtitle">{t('gate.confirmSubtitle')}</p>
            <p className="confirm-disclaimer">{t('gate.confirmDisclaimer')}</p>
          </div>

          {serverPermit.pendingConfirmationOperations.length > 0 && (
            <div className="confirm-ops-preview">
              <strong>{t('gate.confirmOpsPreview', { count: serverPermit.pendingConfirmationOperations.length })}</strong>
              {renderPendingConfirmationOperationsList(serverPermit.pendingConfirmationOperations, true)}
            </div>
          )}

          <div className="confirm-fields">
              <FormTextField
                label={t('gate.operatorName')}
                value={operatorName}
                onChange={(e) => setOperatorName(e.target.value)}
                placeholder={t('gate.operatorPlaceholder')}
                disabled={confirming}
                required
              />
              <FormTextField
                label={t('gate.confirmReason')}
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                placeholder={t('gate.confirmReasonPlaceholder')}
                disabled={confirming}
                required
                sx={{ flex: '1 1 240px' }}
              />

            <Button type="submit" variant="contained" disabled={confirming}>
              {confirming ? t('gate.submitting') : t('gate.submitConfirmation')}
            </Button>
          </div>

          {(validationError ?? confirmError) && (
            <Alert severity="error">{validationError ?? confirmError}</Alert>
          )}
        </Paper>
      )}
    </header>
  );
}
