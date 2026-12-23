import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Chip, { type ChipProps } from '@mui/material/Chip';
import LinearProgress from '@mui/material/LinearProgress';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import { useTranslation } from 'react-i18next';
import { getActiveLocale } from '../../shared/i18n';
import {
  isActiveAcquisitionState,
  type AcquisitionRecord,
  type ArtifactInfo,
} from './acquisitionTypes';

const stateColor: Partial<Record<AcquisitionRecord['state'], ChipProps['color']>> = {
  Completed: 'success',
  Armed: 'info',
  Accepted: 'info',
  Running: 'info',
  Completing: 'info',
  Interrupted: 'warning',
  Unknown: 'warning',
  Failed: 'error',
  Rejected: 'error',
};

const STAGE_KEYS = {
  ReadinessCheck: 'detail.stages.ReadinessCheck',
  SlitSetup: 'detail.stages.SlitSetup',
  LampSetup: 'detail.stages.LampSetup',
  LampSwitchSetup: 'detail.stages.LampSwitchSetup',
  SpeedSetup: 'detail.stages.SpeedSetup',
  ReadbackVerification: 'detail.stages.ReadbackVerification',
  BaselineVerification: 'detail.stages.BaselineVerification',
  ScanExecution: 'detail.stages.ScanExecution',
  Completed: 'detail.stages.Completed',
} as const;

const UNVERIFIED_FIELD_KEYS = {
  slitPositionIndex: 'detail.unverifiedFields.slitPositionIndex',
  slitBandwidthNm: 'detail.unverifiedFields.slitBandwidthNm',
  uvLampEnabled: 'detail.unverifiedFields.uvLampEnabled',
  visibleLampEnabled: 'detail.unverifiedFields.visibleLampEnabled',
  lampSwitchWavelengthNm: 'detail.unverifiedFields.lampSwitchWavelengthNm',
  scanSpeedCode: 'detail.unverifiedFields.scanSpeedCode',
} as const;

function resolveDisplayResultUnit(mode?: string | null, unit?: string | null): string | null {
  if (unit) return unit;
  if (mode === 'Absorbance') return 'A';
  if (mode === 'PercentTransmittance') return '%T';
  return mode ?? null;
}

export interface MethodRevisionLinkRef {
  revisionId: string;
  methodName: string;
  revisionNumber: number;
}

export interface AcquisitionDetailPanelProps {
  acquisition: AcquisitionRecord | null;
  artifactInfo: ArtifactInfo | null;
  instrumentLabel?: string;
  onOpenMethodRevision?: (ref: MethodRevisionLinkRef) => void;
  onOpenRecovery?: () => void;
}

export function AcquisitionDetailPanel({
  acquisition,
  artifactInfo,
  instrumentLabel,
  onOpenMethodRevision,
  onOpenRecovery,
}: AcquisitionDetailPanelProps) {
  const { t, i18n: activeI18n } = useTranslation('measurement');
  const locale = activeI18n.resolvedLanguage ?? getActiveLocale();

  function formatStage(stage: string): string {
    const key = STAGE_KEYS[stage as keyof typeof STAGE_KEYS];
    return key ? `${t(key)} (${stage})` : stage;
  }

  function formatMeasurementMode(mode?: string | null, unit?: string | null): string {
    if (!mode && !unit) return '—';
    const effectiveUnit = resolveDisplayResultUnit(mode, unit);
    if (mode === 'Absorbance') return t('detail.modeAbsorbance', { unit: effectiveUnit ?? 'A' });
    if (mode === 'PercentTransmittance') return t('detail.modeTransmittance', { unit: effectiveUnit ?? '%T' });
    if (mode && unit && unit !== mode) return `${mode} (${unit})`;
    return mode ?? unit ?? '—';
  }

  if (!acquisition) {
    return (
      <section className="panel detail-panel" aria-labelledby="detail-heading">
        <div className="panel-header">
          <h2 id="detail-heading">{t('detail.heading')}</h2>
        </div>
        <p className="empty-hint">{t('detail.empty')}</p>
      </section>
    );
  }

  const progressPct =
    acquisition.expectedPointCount > 0
      ? Math.min(100, Math.round((acquisition.receivedPointCount / acquisition.expectedPointCount) * 100))
      : 0;

  const isActive = isActiveAcquisitionState(acquisition.state);
  const snap = acquisition.methodSnapshot;
  const methodRevisionId = acquisition.methodRevisionId ?? snap.methodRevisionId ?? null;
  const methodRevisionNumber = acquisition.methodRevisionNumber ?? snap.methodRevisionNumber ?? null;
  const methodCode = acquisition.methodCode ?? snap.methodCode ?? null;
  const methodName = acquisition.methodName ?? snap.methodName ?? null;
  const isPublishedMethod = Boolean(methodRevisionId) || snap.sourceKind === 'PublishedMethod';
  const measurementMode = acquisition.measurementMode ?? snap.measurementMode ?? null;
  const resultUnit = resolveDisplayResultUnit(measurementMode, acquisition.resultUnit ?? snap.resultUnit ?? null);
  const ev = acquisition.deviceEvidence ?? null;
  const unverifiedSet = new Set(ev?.unverifiedFields ?? []);
  const isSingleLamp =
    snap.uvLampEnabled !== null &&
    snap.uvLampEnabled !== undefined &&
    snap.visibleLampEnabled !== null &&
    snap.visibleLampEnabled !== undefined &&
    !(snap.uvLampEnabled && snap.visibleLampEnabled);

  return (
    <section className="panel detail-panel" aria-labelledby="detail-heading">
      <div className="panel-header">
        <div>
          <h2 id="detail-heading">
            {acquisition.sampleLabel || t('detail.fallbackTitle', { shortId: acquisition.acquisitionId.slice(0, 8) })}
          </h2>
          <span className="mono-id">{acquisition.acquisitionId}</span>
        </div>
        <div className="detail-badges">
          <Chip size="small" label={acquisition.state} color={stateColor[acquisition.state]} />
          <Chip size="small" variant="outlined"
            label={`${acquisition.coverageState} (${acquisition.receivedPointCount}/${acquisition.expectedPointCount} pts)`} />
          <Chip size="small" variant="outlined" label={t('detail.unitBadge', { unit: resultUnit ?? '—' })} />
        </div>
      </div>

      {isActive && (
        <div className="progress-row">
          <LinearProgress variant="determinate" value={progressPct} aria-label={t('detail.progressAriaLabel')} sx={{ flex: 1 }} />
          <span className="progress-label">{progressPct}%</span>
        </div>
      )}

      {acquisition.state === 'Unknown' && (
        <Alert
          severity="warning"
          role="note"
          aria-label={t('detail.unknownNoteAriaLabel')}
        >
          <strong>{t('detail.unknownNoteTitle')}</strong>{' '}
          {t('detail.unknownNoteBodyBefore')}<code>Unknown</code>{t('detail.unknownNoteBodyAfter')}
          {acquisition.recoveryConfirmation ? (
            <div className="unknown-confirmation-meta">
              <strong>{t('detail.unknownConfirmedLabel')}</strong>{' '}
              {acquisition.recoveryConfirmation.operatorName} ·{' '}
              {new Date(acquisition.recoveryConfirmation.confirmedAtUtc).toLocaleString(locale)} (
              {acquisition.recoveryConfirmation.confirmedAtUtc}) · {t('detail.unknownReasonPrefix')}
              {acquisition.recoveryConfirmation.reason}
            </div>
          ) : (
            <div className="unknown-confirmation-meta">
              {t('detail.unknownUnconfirmed')}
            </div>
          )}
        </Alert>
      )}

      {(acquisition.failureReason || ev?.blockingReason || acquisition.state === 'Failed' || acquisition.state === 'Unknown') && (
        <Alert
          severity={acquisition.state === 'Failed' ? 'error' : 'warning'}
          role="status"
          action={
            onOpenRecovery && (acquisition.state === 'Unknown' || acquisition.state === 'Failed') ? (
              <Button color="inherit" size="small" onClick={onOpenRecovery}>
                {t('detail.goToRecovery')}
              </Button>
            ) : undefined
          }
        >
          <Stack spacing={0.5}>
            {ev && (
              <div>
                <strong>{t('detail.stageLabel')}</strong> {formatStage(ev.stage)}
              </div>
            )}
            {(ev?.blockingReason || acquisition.failureReason) && (
              <div>
                <strong>{t('detail.outcomeLabel')}</strong> {ev?.blockingReason ?? acquisition.failureReason}
              </div>
            )}
            {acquisition.operationId && (
              <div>
                <strong>{t('detail.preservedOperationLabel')}</strong> <span className="mono-id">{acquisition.operationId}</span>
              </div>
            )}
          </Stack>
        </Alert>
      )}

      <div className="detail-cards">
        <Paper variant="outlined" className="subcard">
          <h3>{t('detail.snapshotHeading')}</h3>
          <dl className="kv-grid">
            <dt>{t('detail.parameterSource')}</dt>
            <dd>{isPublishedMethod ? t('detail.sourcePublished') : t('detail.sourceManual')}</dd>
            {isPublishedMethod && (
              <>
                <dt>{t('detail.method')}</dt>
                <dd>
                  {methodCode ? `${methodCode} · ` : ''}
                  {methodName ?? t('detail.sourcePublished')}
                </dd>
                <dt>{t('detail.sourceRevision')}</dt>
                <dd>
                  {methodRevisionId && methodRevisionNumber !== null && onOpenMethodRevision ? (
                    <Button
                      type="button"
                      size="small"
                      variant="text"
                      sx={{ p: 0, minWidth: 0, textTransform: 'none' }}
                      onClick={() =>
                        onOpenMethodRevision({
                          revisionId: methodRevisionId,
                          methodName: methodName ?? t('detail.defaultMethodRevisionTitle'),
                          revisionNumber: methodRevisionNumber,
                        })
                      }
                    >
                      {t('detail.viewRevision', { revision: methodRevisionNumber })}
                    </Button>
                  ) : (
                    methodRevisionNumber !== null ? `V${methodRevisionNumber}` : '—'
                  )}
                </dd>
              </>
            )}
            {instrumentLabel && (
              <>
                <dt>{t('detail.instrument')}</dt>
                <dd>{instrumentLabel}</dd>
              </>
            )}
            <dt>{t('detail.instrumentId')}</dt>
            <dd className="mono-id">{acquisition.instrumentId}</dd>
            <dt>{t('detail.wavelengthRange')}</dt>
            <dd className="mono-id">
              {snap.startWavelengthNm} → {snap.endWavelengthNm} nm
            </dd>
            <dt>{t('detail.interval')}</dt>
            <dd className="mono-id">{snap.intervalNm} nm</dd>
            <dt>{t('detail.scanSpeed')}</dt>
            <dd className="mono-id">
              {snap.scanSpeedNmPerMin
                ? `${snap.scanSpeedCode} · ${snap.scanSpeedNmPerMin} nm/min`
                : `${snap.scanSpeedCode}`}
            </dd>
            <dt>{t('detail.measurementModeUnit')}</dt>
            <dd>{formatMeasurementMode(measurementMode, resultUnit)}</dd>
            <dt>{t('detail.slitBandwidth')}</dt>
            <dd className="mono-id">
              {snap.slitBandwidthNm !== null && snap.slitBandwidthNm !== undefined
                ? `${snap.slitBandwidthNm} nm`
                : t('detail.unspecified')}
            </dd>
            <dt>{t('detail.uvLamp')}</dt>
            <dd>
              {snap.uvLampEnabled === true ? t('detail.lampOn') : snap.uvLampEnabled === false ? t('detail.lampOff') : t('detail.unspecified')}
            </dd>
            <dt>{t('detail.visibleLamp')}</dt>
            <dd>
              {snap.visibleLampEnabled === true ? t('detail.lampOn') : snap.visibleLampEnabled === false ? t('detail.lampOff') : t('detail.unspecified')}
            </dd>
            <dt>{t('detail.lampSwitch')}</dt>
            <dd className={snap.effectiveLampSwitchWavelengthNm ? 'mono-id' : undefined}>
              {snap.effectiveLampSwitchWavelengthNm !== null && snap.effectiveLampSwitchWavelengthNm !== undefined
                ? `${snap.effectiveLampSwitchWavelengthNm} nm`
                : isSingleLamp
                  ? t('detail.singleLampInactive')
                  : t('detail.unspecified')}
            </dd>
            <dt>{t('detail.expectedPoints')}</dt>
            <dd>{snap.expectedPointCount}</dd>
            <dt>{t('detail.action')}</dt>
            <dd>
              {snap.actionType} v{snap.actionVersion}
            </dd>
            <dt>{t('detail.semanticDigest')}</dt>
            <dd className="mono-break">{snap.semanticDigest}</dd>
          </dl>
        </Paper>

        <Paper variant="outlined" className="subcard">
          <h3>{t('detail.evidenceHeading')}</h3>
          {ev ? (
            <Stack spacing={1}>
              <dl className="kv-grid">
                <dt>{t('detail.stageLabel').replace(/:$/, '')}</dt>
                <dd>{formatStage(ev.stage)}</dd>
                <dt>{t('detail.readinessVerification')}</dt>
                <dd>{ev.readinessVerified ? t('detail.verified') : t('detail.unverified')}</dd>
                <dt>{t('detail.baselineVerification')}</dt>
                <dd>{ev.baselineOrReferenceVerified ? t('detail.verified') : t('detail.unverified')}</dd>
                <dt>{t('detail.verifiedSlit')}</dt>
                <dd className={ev.verifiedSlitBandwidthNm ? 'mono-id' : undefined}>
                  {ev.verifiedSlitBandwidthNm !== null && ev.verifiedSlitBandwidthNm !== undefined
                    ? `${ev.verifiedSlitBandwidthNm} nm`
                    : t('detail.unverified')}
                </dd>
                <dt>{t('detail.verifiedUvLamp')}</dt>
                <dd>
                  {ev.verifiedUvLampEnabled === true
                    ? t('detail.lampOn')
                    : ev.verifiedUvLampEnabled === false
                      ? t('detail.lampOff')
                      : t('detail.unverified')}
                </dd>
                <dt>{t('detail.verifiedVisibleLamp')}</dt>
                <dd>
                  {ev.verifiedVisibleLampEnabled === true
                    ? t('detail.lampOn')
                    : ev.verifiedVisibleLampEnabled === false
                      ? t('detail.lampOff')
                      : t('detail.unverified')}
                </dd>
                <dt>{t('detail.verifiedLampSwitch')}</dt>
                <dd className={ev.verifiedLampSwitchWavelengthNm ? 'mono-id' : undefined}>
                  {ev.verifiedLampSwitchWavelengthNm !== null && ev.verifiedLampSwitchWavelengthNm !== undefined
                    ? `${ev.verifiedLampSwitchWavelengthNm} nm`
                    : isSingleLamp && !unverifiedSet.has('lampSwitchWavelengthNm')
                      ? t('detail.singleLampInactive')
                      : t('detail.unverified')}
                </dd>
                <dt>{t('detail.verifiedSpeedCode')}</dt>
                <dd className={ev.verifiedScanSpeedCode !== null && ev.verifiedScanSpeedCode !== undefined ? 'mono-id' : undefined}>
                  {ev.verifiedScanSpeedCode !== null && ev.verifiedScanSpeedCode !== undefined
                    ? String(ev.verifiedScanSpeedCode)
                    : t('detail.unverified')}
                </dd>
                <dt>{t('detail.observedAt')}</dt>
                <dd>{ev.observedAtUtc ? new Date(ev.observedAtUtc).toLocaleString(locale) : '—'}</dd>
              </dl>
              {ev.unverifiedFields.length > 0 && (
                <Alert severity="warning">
                  <strong>{t('detail.unverifiedFieldsLabel')}</strong>{' '}
                  {ev.unverifiedFields
                    .map((field) => {
                      const key = UNVERIFIED_FIELD_KEYS[field as keyof typeof UNVERIFIED_FIELD_KEYS];
                      return key ? t(key) : field;
                    })
                    .join(', ')}
                </Alert>
              )}
            </Stack>
          ) : (
            <p className="empty-hint">{t('detail.noEvidence')}</p>
          )}
        </Paper>

        <Paper variant="outlined" className="subcard">
          <h3>{t('detail.artifactHeading')}</h3>
          {acquisition.artifactId ? (
            <>
              <dl className="kv-grid">
                <dt>{t('detail.artifactId')}</dt>
                <dd className="mono-break">{acquisition.artifactId}</dd>
                <dt>{t('detail.artifactFormat')}</dt>
                <dd>{artifactInfo?.formatId ?? 'Pki.Matchar.DSet.IDSet2D'}</dd>
                <dt>{t('detail.artifactSha')}</dt>
                <dd className="mono-break">{artifactInfo?.contentSha256 ?? t('detail.loadingChecksum')}</dd>
                <dt>{t('detail.artifactSize')}</dt>
                <dd>
                  {artifactInfo ? t('detail.artifactBytes', { size: artifactInfo.byteLength.toLocaleString(locale) }) : '—'}
                </dd>
                <dt>{t('detail.artifactCoverage')}</dt>
                <dd>{acquisition.coverageState}</dd>
                <dt>{t('detail.artifactUnit')}</dt>
                <dd>{resultUnit}</dd>
              </dl>
              <div className="artifact-actions">
                <Button
                  component="a" variant="outlined"
                  href={artifactInfo?.downloadUrl ?? `/api/acquisitions/${acquisition.acquisitionId}/sp`}
                  download={artifactInfo?.fileName ?? `${acquisition.artifactId}.sp`}
                >
                  {t('detail.downloadSp')}
                </Button>
              </div>
            </>
          ) : (
            <p className="empty-hint">{t('detail.noArtifact')}</p>
          )}
        </Paper>
      </div>
    </section>
  );
}
