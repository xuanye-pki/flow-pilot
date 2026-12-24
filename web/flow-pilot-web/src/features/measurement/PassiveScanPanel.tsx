import { FormTextField } from '../../shared/ui/form';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Chip from '@mui/material/Chip';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import ToggleButton from '@mui/material/ToggleButton';
import ToggleButtonGroup from '@mui/material/ToggleButtonGroup';
import Typography from '@mui/material/Typography';
import RefreshIcon from '@mui/icons-material/Refresh';
import OpenInNewIcon from '@mui/icons-material/OpenInNew';
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type {
  AcquisitionMethodCheckResult,
  AcquisitionRecord,
  MethodCheckTargetInstrument,
  PublishedMethodRevisionSummary,
  StartAcquisitionPayload,
} from './acquisitionTypes';
import type { PendingScanSubmission } from './useAcquisitionConsole';

export type StartScanOutcome = 'accepted' | 'rejected' | 'reconciled' | 'unknown' | void;
export type ScanParameterSource = 'manual' | 'method';

export interface PassiveScanPanelProps {
  instrumentId: string;
  instrumentLabel?: string;
  canAcceptNewWork: boolean;
  activeAcquisition: AcquisitionRecord | null;
  starting: boolean;
  pendingUnknownScan?: PendingScanSubmission | null;
  reconcilingPendingScan?: boolean;
  onReconcilePendingScan?: () => Promise<void>;
  onRetryPendingScan?: () => Promise<void>;
  actionError: string | null;
  actionNotice: string | null;
  onStartScan: (payload: StartAcquisitionPayload) => Promise<StartScanOutcome>;
  formId: string;
  parameterSource?: ScanParameterSource;
  onParameterSourceChange?: (source: ScanParameterSource) => void;
  methodRevisions?: PublishedMethodRevisionSummary[];
  loadingMethodRevisions?: boolean;
  methodRevisionsError?: string | null;
  selectedRevisionId?: string;
  selectedRevision?: PublishedMethodRevisionSummary | null;
  newerRevisionNumber?: number | null;
  methodCheckResult?: AcquisitionMethodCheckResult | null;
  checkingMethod?: boolean;
  methodCheckError?: string | null;
  fallbackTargetInstrument?: MethodCheckTargetInstrument | null;
  onSelectRevision?: (revisionId: string) => void;
  onRefreshMethodRevisions?: () => void;
  onOpenMethodRevision?: (revision: PublishedMethodRevisionSummary) => void;
  canStartInMethodMode?: boolean;
}

const SCAN_SPEED_OPTIONS = [
  { code: 1, label: '1 · 7.5 nm/min (Ultra Fine)' },
  { code: 3, label: '3 · 30 nm/min (Fine)' },
  { code: 5, label: '5 · 120 nm/min (Standard)' },
  { code: 6, label: '6 · 240 nm/min (Fast)' },
  { code: 7, label: '7 · 480 nm/min (Default)' },
  { code: 8, label: '8 · 960 nm/min (Rapid)' },
] as const;

export function PassiveScanPanel({
  instrumentId,
  instrumentLabel,
  canAcceptNewWork,
  activeAcquisition,
  starting,
  pendingUnknownScan = null,
  reconcilingPendingScan = false,
  onReconcilePendingScan,
  onRetryPendingScan,
  actionError,
  actionNotice,
  onStartScan,
  formId,
  parameterSource = 'manual',
  onParameterSourceChange,
  methodRevisions = [],
  loadingMethodRevisions = false,
  methodRevisionsError = null,
  selectedRevisionId = '',
  selectedRevision = null,
  newerRevisionNumber = null,
  methodCheckResult = null,
  checkingMethod = false,
  methodCheckError = null,
  fallbackTargetInstrument = null,
  onSelectRevision,
  onRefreshMethodRevisions,
  onOpenMethodRevision,
  canStartInMethodMode = false,
}: PassiveScanPanelProps) {
  const { t } = useTranslation('measurement');
  const [startWavelength, setStartWavelength] = useState('600');

  function formatMeasurementMode(mode: string, unit: string): string {
    if (mode === 'Absorbance') return t('detail.modeAbsorbance', { unit: unit || 'A' });
    if (mode === 'PercentTransmittance') return t('detail.modeTransmittance', { unit: unit || '%T' });
    return unit ? `${mode} (${unit})` : mode;
  }
  const [endWavelength, setEndWavelength] = useState('400');
  const [intervalNm, setIntervalNm] = useState('1');
  const [scanSpeedCode, setScanSpeedCode] = useState('7');
  const [sampleLabel, setSampleLabel] = useState('');
  const [localError, setLocalError] = useState<string | null>(null);
  const pendingKeyRef = useRef<{ fingerprint: string; key: string } | null>(null);
  const prevPendingKeyRef = useRef<string | null>(null);
  const locked = starting || Boolean(pendingUnknownScan);
  const methodSupported = Boolean(onParameterSourceChange);
  const isMethodMode = methodSupported && parameterSource === 'method';

  useEffect(() => {
    const currentKey = pendingUnknownScan?.idempotencyKey ?? null;
    if (prevPendingKeyRef.current !== null && currentKey === null) {
      pendingKeyRef.current = null;
    }
    prevPendingKeyRef.current = currentKey;
  }, [pendingUnknownScan?.idempotencyKey]);

  async function handleStart(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
    if (!canAcceptNewWork || starting || activeAcquisition || pendingUnknownScan) return;

    const trimmedSampleLabel = sampleLabel.trim() || undefined;

    if (isMethodMode) {
      if (!selectedRevision?.parameters || !canStartInMethodMode) {
        setLocalError(t('scan.methodNotReadyError'));
        return;
      }

      setLocalError(null);
      const p = selectedRevision.parameters;
      const fingerprint = JSON.stringify({
        instrumentId,
        methodRevisionId: selectedRevision.revisionId,
        startWavelengthNm: p.startWavelengthNm,
        endWavelengthNm: p.endWavelengthNm,
        intervalNm: p.intervalNm,
        scanSpeedCode: p.scanSpeedCode,
        sampleLabel: trimmedSampleLabel ?? null,
      });
      const requestKey =
        pendingKeyRef.current?.fingerprint === fingerprint
          ? pendingKeyRef.current.key
          : typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
            ? crypto.randomUUID()
            : `scan-${Date.now()}-${Math.random().toString(16).slice(2)}`;
      pendingKeyRef.current = { fingerprint, key: requestKey };

      const outcome = await onStartScan({
        idempotencyKey: requestKey,
        instrumentId,
        startWavelengthNm: p.startWavelengthNm,
        endWavelengthNm: p.endWavelengthNm,
        intervalNm: p.intervalNm,
        scanSpeedCode: p.scanSpeedCode,
        sampleLabel: trimmedSampleLabel,
        methodRevisionId: selectedRevision.revisionId,
      });
      if (outcome !== 'unknown') {
        pendingKeyRef.current = null;
      }
      return;
    }

    const startVal = Number(startWavelength);
    const endVal = Number(endWavelength);
    const stepVal = Number(intervalNm);
    const speedVal = Number(scanSpeedCode);

    if (!Number.isFinite(startVal) || !Number.isFinite(endVal) || !Number.isFinite(stepVal)) {
      setLocalError(t('scan.invalidWavelengthError'));
      return;
    }

    if (stepVal <= 0) {
      setLocalError(t('scan.invalidStepError'));
      return;
    }

    if (startVal === endVal) {
      setLocalError(t('scan.equalWavelengthError'));
      return;
    }

    setLocalError(null);
    const fingerprint = JSON.stringify({
      instrumentId,
      startWavelengthNm: startVal,
      endWavelengthNm: endVal,
      intervalNm: stepVal,
      scanSpeedCode: speedVal,
      sampleLabel: trimmedSampleLabel ?? null,
    });
    const requestKey =
      pendingKeyRef.current?.fingerprint === fingerprint
        ? pendingKeyRef.current.key
        : typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
          ? crypto.randomUUID()
          : `scan-${Date.now()}-${Math.random().toString(16).slice(2)}`;
    pendingKeyRef.current = { fingerprint, key: requestKey };

    const outcome = await onStartScan({
      idempotencyKey: requestKey,
      instrumentId,
      startWavelengthNm: startVal,
      endWavelengthNm: endVal,
      intervalNm: stepVal,
      scanSpeedCode: speedVal,
      sampleLabel: trimmedSampleLabel,
    });
    if (outcome !== 'unknown') {
      pendingKeyRef.current = null;
    }
  }

  const targetInstrument = methodCheckResult?.targetInstrument ?? fallbackTargetInstrument;
  const displayedRevision = methodCheckResult?.revision ?? selectedRevision;
  const displayedParams = displayedRevision?.parameters ?? null;
  const displayedEffectiveSwitch = displayedRevision?.effectiveLampSwitchWavelengthNm ?? null;

  return (
    <section className="panel" aria-labelledby="passive-scan-heading">
      <div className="panel-header">
        <h2 id="passive-scan-heading">{t('scan.heading')}</h2>
        <span className="panel-subtitle">{instrumentLabel ?? t('scan.instrumentFallback', { id: instrumentId })}</span>
      </div>

      <form id={formId} className="scan-form" onSubmit={handleStart}>
        <Stack spacing={1.5}>
          {methodSupported && (
            <ToggleButtonGroup
              exclusive
              fullWidth
              size="small"
              color="primary"
              aria-label={t('scan.parameterSourceAriaLabel')}
              value={parameterSource}
              onChange={(_, next: ScanParameterSource | null) => {
                if (next && next !== parameterSource) {
                  setLocalError(null);
                  onParameterSourceChange?.(next);
                }
              }}
              disabled={locked}
            >
              <ToggleButton value="manual">{t('scan.sourceManual')}</ToggleButton>
              <ToggleButton value="method">{t('scan.sourceMethod')}</ToggleButton>
            </ToggleButtonGroup>
          )}

          {isMethodMode ? (
            <Stack spacing={1.25}>
              <FormTextField
                label={t('scan.revisionLabel')}
                select
                slotProps={{ select: { native: true }, inputLabel: { shrink: true } }}
                value={selectedRevisionId}
                onChange={(e) => {
                  setLocalError(null);
                  onSelectRevision?.(e.target.value);
                }}
                disabled={locked || loadingMethodRevisions}
              >
                <option value="">
                  {loadingMethodRevisions
                    ? t('scan.loadingRevisions')
                    : methodRevisions.length === 0
                      ? t('scan.noRevisions')
                      : t('scan.selectRevisionPlaceholder')}
                </option>
                {selectedRevision &&
                  !methodRevisions.some((r) => r.revisionId === selectedRevision.revisionId) && (
                    <option value={selectedRevision.revisionId} disabled={selectedRevision.isArchived}>
                      {selectedRevision.methodCode} · {selectedRevision.methodName} · V{selectedRevision.revisionNumber}
                      {selectedRevision.isArchived ? t('scan.archivedPinnedSuffix') : t('scan.pinnedSuffix')}
                    </option>
                  )}
                {methodRevisions.filter(r => r.parameters && !r.isArchived).map((rev) => (
                  <option key={rev.revisionId} value={rev.revisionId}>
                    {rev.methodCode} · {rev.methodName} · V{rev.revisionNumber}
                  </option>
                ))}
              </FormTextField>

              <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>
                <Button
                  type="button"
                  variant="outlined"
                  size="small"
                  startIcon={<RefreshIcon />}
                  disabled={locked || loadingMethodRevisions}
                  onClick={() => onRefreshMethodRevisions?.()}
                >
                  {t('scan.refreshRevisions')}
                </Button>
                <Button
                  type="button"
                  variant="outlined"
                  size="small"
                  startIcon={<OpenInNewIcon />}
                  disabled={!selectedRevision || !onOpenMethodRevision}
                  onClick={() => {
                    if (selectedRevision) {
                      onOpenMethodRevision?.(selectedRevision);
                    }
                  }}
                >
                  {t('scan.viewReadOnlyRevision')}
                </Button>
              </Stack>

              {methodRevisionsError && (
                <Alert
                  severity="error"
                  action={
                    <Button color="inherit" size="small" onClick={() => onRefreshMethodRevisions?.()}>
                      {t('scan.retry')}
                    </Button>
                  }
                >
                  {t('scan.loadRevisionsError', { error: methodRevisionsError })}
                </Alert>
              )}

              {newerRevisionNumber !== null && selectedRevision && (
                <Alert severity="info">
                  {t('scan.newerRevisionNotice', { newer: newerRevisionNumber, current: selectedRevision.revisionNumber })}
                </Alert>
              )}

              {targetInstrument && (
                <Paper variant="outlined" className="subcard">
                  <Typography component="h3" variant="subtitle2" sx={{ mb: 1 }}>
                    {t('scan.targetInstrumentHeading')}
                  </Typography>
                  <dl className="kv-grid">
                    <dt>{t('scan.instrumentName')}</dt>
                    <dd>{targetInstrument.displayName ?? targetInstrument.instrumentId ?? t('scan.instrumentNotSelected')}</dd>
                    <dt>{t('scan.instrumentModel')}</dt>
                    <dd>{targetInstrument.model ?? targetInstrument.protocolModel ?? t('scan.instrumentUnregistered')}</dd>
                    <dt>{t('scan.serialNumber')}</dt>
                    <dd className="mono-id">{targetInstrument.serialNumber ?? t('detail.unverified')}</dd>
                    <dt>{t('scan.linkState')}</dt>
                    <dd>
                      {targetInstrument.instrumentLinkState} · {targetInstrument.instrumentState}
                    </dd>
                  </dl>
                </Paper>
              )}

              {displayedRevision?.resultUnit && displayedParams ? (
                <Paper variant="outlined" className="subcard">
                  <Stack direction="row" spacing={0.75} useFlexGap sx={{ mb: 1, alignItems: 'center', flexWrap: 'wrap' }}>
                    <Typography component="h3" variant="subtitle2" sx={{ mr: 'auto' }}>
                      {t('scan.pinnedParamsHeading')}
                    </Typography>
                    <Chip size="small" label={displayedRevision.methodCode} />
                    <Chip size="small" color="primary" variant="outlined" label={`V${displayedRevision.revisionNumber}`} />
                    <Chip size="small" variant="outlined" label={t('scan.pointCount', { count: displayedRevision.expectedPointCount })} />
                  </Stack>
                  <dl className="kv-grid">
                    <dt>{t('scan.startWavelength')}</dt>
                    <dd className="mono-id">{displayedParams.startWavelengthNm} nm</dd>
                    <dt>{t('scan.endWavelength')}</dt>
                    <dd className="mono-id">{displayedParams.endWavelengthNm} nm</dd>
                    <dt>{t('scan.interval')}</dt>
                    <dd className="mono-id">{displayedParams.intervalNm} nm</dd>
                    <dt>{t('scan.scanSpeed')}</dt>
                    <dd className="mono-id">
                      {displayedParams.scanSpeedCode} · {displayedRevision.scanSpeedNmPerMin} nm/min
                    </dd>
                    <dt>{t('scan.measurementMode')}</dt>
                    <dd>{formatMeasurementMode(displayedParams.measurementMode, displayedRevision.resultUnit)}</dd>
                    <dt>{t('scan.slitBandwidth')}</dt>
                    <dd className="mono-id">{displayedParams.slitBandwidthNm} nm</dd>
                    <dt>{t('scan.uvLamp')}</dt>
                    <dd>{displayedParams.uvLampEnabled ? t('detail.lampOn') : t('detail.lampOff')}</dd>
                    <dt>{t('scan.visibleLamp')}</dt>
                    <dd>{displayedParams.visibleLampEnabled ? t('detail.lampOn') : t('detail.lampOff')}</dd>
                    <dt>{t('scan.lampSwitch')}</dt>
                    <dd className={displayedEffectiveSwitch !== null ? 'mono-id' : undefined}>
                      {displayedEffectiveSwitch !== null ? `${displayedEffectiveSwitch} nm` : t('detail.singleLampInactive')}
                    </dd>
                  </dl>
                </Paper>
              ) : (
                <Box sx={{ p: 1.25, border: '1px solid var(--wb-rule)', borderRadius: 'var(--wb-radius)' }}>
                  <Typography variant="body2" color="text.secondary">
                    {t('scan.selectRevisionHint')}
                  </Typography>
                </Box>
              )}

              {checkingMethod && (
                <Typography variant="body2" color="text.secondary" role="status">
                  {t('scan.checkingMethod')}
                </Typography>
              )}

              {methodCheckError && (
                <Alert severity="error">
                  {t('scan.methodCheckError', { error: methodCheckError })}
                </Alert>
              )}

              {methodCheckResult && !methodCheckResult.isCompatible && methodCheckResult.compatibilityIssues.length > 0 && (
                <Alert severity="error">
                  <strong>{t('scan.incompatibleTitle')}</strong>
                  <ul className="pending-ops-list">
                    {methodCheckResult.compatibilityIssues.map((issue, index) => (
                      <li key={`${issue.code}-${index}`}>{issue.message}</li>
                    ))}
                  </ul>
                </Alert>
              )}

              {methodCheckResult && methodCheckResult.isCompatible && !methodCheckResult.canStartAcquisition && methodCheckResult.readinessBlockingReasons.length > 0 && (
                <Alert severity="warning">
                  <strong>{t('scan.notReadyTitle')}</strong>
                  <ul className="pending-ops-list">
                    {methodCheckResult.readinessBlockingReasons.map((reason, index) => (
                      <li key={`${reason.code}-${index}`}>{reason.message}</li>
                    ))}
                  </ul>
                </Alert>
              )}

              {methodCheckResult && methodCheckResult.isCompatible && methodCheckResult.canStartAcquisition && !checkingMethod && !methodCheckError && (
                <Alert severity="success" role="status">
                  {t('scan.methodCheckReady', { revision: displayedRevision?.revisionNumber })}
                </Alert>
              )}
            </Stack>
          ) : (
            <>
              <FormTextField
                label={t('scan.startWavelengthInput')} type="number" slotProps={{ htmlInput: { step: 0.1 } }}
                value={startWavelength} onChange={(e) => setStartWavelength(e.target.value)}
                disabled={locked} required
              />
              <FormTextField
                label={t('scan.endWavelengthInput')} type="number" slotProps={{ htmlInput: { step: 0.1 } }}
                value={endWavelength} onChange={(e) => setEndWavelength(e.target.value)}
                disabled={locked} required
              />
              <FormTextField
                label={t('scan.stepInput')} type="number" slotProps={{ htmlInput: { step: 0.1, min: 0.1 } }}
                value={intervalNm} onChange={(e) => setIntervalNm(e.target.value)}
                disabled={locked} required
              />
              <FormTextField
                label={t('scan.scanSpeedInput')} select slotProps={{ select: { native: true } }}
                value={scanSpeedCode}
                onChange={(e) => setScanSpeedCode(e.target.value)}
                disabled={locked}
              >
                {SCAN_SPEED_OPTIONS.map((opt) => (
                  <option key={opt.code} value={String(opt.code)}>
                    {opt.label}
                  </option>
                ))}
              </FormTextField>
            </>
          )}

          <FormTextField
            label={t('scan.sampleLabel')} value={sampleLabel} onChange={(e) => setSampleLabel(e.target.value)}
            placeholder={t('scan.samplePlaceholder')} disabled={locked}
          />
          {pendingUnknownScan && (
            <Alert
              severity="warning"
              action={
                (onReconcilePendingScan || (pendingUnknownScan.lastLookupStatus === 'not-found' && onRetryPendingScan)) ? (
                  <Stack direction="row" spacing={1}>
                    {onReconcilePendingScan && (
                      <Button
                        color="inherit"
                        size="small"
                        disabled={reconcilingPendingScan || starting}
                        onClick={() => void onReconcilePendingScan()}
                      >
                        {reconcilingPendingScan ? t('scan.reconciling') : t('scan.reconcileAction')}
                      </Button>
                    )}
                    {pendingUnknownScan.lastLookupStatus === 'not-found' && onRetryPendingScan && (
                      <Button
                        color="inherit"
                        size="small"
                        disabled={reconcilingPendingScan || starting}
                        onClick={() => void onRetryPendingScan()}
                      >
                        {t('scan.retryAction')}
                      </Button>
                    )}
                  </Stack>
                ) : undefined
              }
            >
              {t('scan.pendingUnknownBodyBefore')}<code>{pendingUnknownScan.idempotencyKey}</code>{t('scan.pendingUnknownBodyAfter')}
            </Alert>
          )}
          {(localError ?? actionError) && <Alert severity="error">{localError ?? actionError}</Alert>}
          {actionNotice && !localError && !actionError && <Alert severity="info" role="status">{actionNotice}</Alert>}
        </Stack>
      </form>
    </section>
  );
}
