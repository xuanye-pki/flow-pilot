import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Chip from '@mui/material/Chip';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import ToggleButton from '@mui/material/ToggleButton';
import ToggleButtonGroup from '@mui/material/ToggleButtonGroup';
import Typography from '@mui/material/Typography';
import RefreshIcon from '@mui/icons-material/Refresh';
import OpenInNewIcon from '@mui/icons-material/OpenInNew';
import { useEffect, useRef, useState, type FormEvent } from 'react';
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

function formatMeasurementMode(mode: string, unit: string): string {
  if (mode === 'Absorbance') return `吸光度 (${unit || 'A'})`;
  if (mode === 'PercentTransmittance') return `透射率 (${unit || '%T'})`;
  return unit ? `${mode} (${unit})` : mode;
}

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
  const [startWavelength, setStartWavelength] = useState('600');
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
      if (!selectedRevision || !canStartInMethodMode) {
        setLocalError('请先选定并核对兼容的已发布方法修订，且确保仪器与门禁就绪。');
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
      setLocalError('Wavelength parameters must be valid numbers.');
      return;
    }

    if (stepVal <= 0) {
      setLocalError('Step interval must be greater than 0 nm.');
      return;
    }

    if (startVal === endVal) {
      setLocalError('Start and end wavelength must differ.');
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
        <h2 id="passive-scan-heading">扫描参数</h2>
        <span className="panel-subtitle">{instrumentLabel ?? `Instrument: ${instrumentId}`}</span>
      </div>

      <form id={formId} className="scan-form" onSubmit={handleStart}>
        <Stack spacing={1.5}>
          {methodSupported && (
            <ToggleButtonGroup
              exclusive
              fullWidth
              size="small"
              color="primary"
              aria-label="参数来源"
              value={parameterSource}
              onChange={(_, next: ScanParameterSource | null) => {
                if (next && next !== parameterSource) {
                  setLocalError(null);
                  onParameterSourceChange?.(next);
                }
              }}
              disabled={locked}
            >
              <ToggleButton value="manual">手动输入参数</ToggleButton>
              <ToggleButton value="method">使用已发布方法</ToggleButton>
            </ToggleButtonGroup>
          )}

          {isMethodMode ? (
            <Stack spacing={1.25}>
              <TextField
                label="已发布方法修订"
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
                    ? '正在加载已发布方法修订…'
                    : methodRevisions.length === 0
                      ? '暂无已发布方法修订'
                      : '请选择已发布方法修订'}
                </option>
                {selectedRevision &&
                  !methodRevisions.some((r) => r.revisionId === selectedRevision.revisionId) && (
                    <option value={selectedRevision.revisionId} disabled={selectedRevision.isArchived}>
                      {selectedRevision.methodCode} · {selectedRevision.methodName} · V{selectedRevision.revisionNumber}
                      {selectedRevision.isArchived ? '（已归档，固定修订）' : '（已固定）'}
                    </option>
                  )}
                {methodRevisions.map((rev) => (
                  <option key={rev.revisionId} value={rev.revisionId}>
                    {rev.methodCode} · {rev.methodName} · V{rev.revisionNumber}
                  </option>
                ))}
              </TextField>

              <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>
                <Button
                  type="button"
                  variant="outlined"
                  size="small"
                  startIcon={<RefreshIcon />}
                  disabled={locked || loadingMethodRevisions}
                  onClick={() => onRefreshMethodRevisions?.()}
                >
                  刷新修订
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
                  查看只读修订
                </Button>
              </Stack>

              {methodRevisionsError && (
                <Alert
                  severity="error"
                  action={
                    <Button color="inherit" size="small" onClick={() => onRefreshMethodRevisions?.()}>
                      重试
                    </Button>
                  }
                >
                  读取已发布方法列表失败：{methodRevisionsError}
                </Alert>
              )}

              {newerRevisionNumber !== null && selectedRevision && (
                <Alert severity="info">
                  该方法已发布更新版本 V{newerRevisionNumber}；当前仍固定使用已选的 V{selectedRevision.revisionNumber}。如需采用新版本，请在上方下拉框显式重新选择。
                </Alert>
              )}

              {targetInstrument && (
                <Paper variant="outlined" className="subcard">
                  <Typography component="h3" variant="subtitle2" sx={{ mb: 1 }}>
                    目标仪器核对
                  </Typography>
                  <dl className="kv-grid">
                    <dt>仪器名称</dt>
                    <dd>{targetInstrument.displayName ?? targetInstrument.instrumentId ?? '未选定'}</dd>
                    <dt>仪器型号</dt>
                    <dd>{targetInstrument.model ?? targetInstrument.protocolModel ?? '未登记'}</dd>
                    <dt>序列号</dt>
                    <dd className="mono-id">{targetInstrument.serialNumber ?? '未核验'}</dd>
                    <dt>连接 / 状态</dt>
                    <dd>
                      {targetInstrument.instrumentLinkState} · {targetInstrument.instrumentState}
                    </dd>
                  </dl>
                </Paper>
              )}

              {displayedRevision && displayedParams ? (
                <Paper variant="outlined" className="subcard">
                  <Stack direction="row" spacing={0.75} useFlexGap sx={{ mb: 1, alignItems: 'center', flexWrap: 'wrap' }}>
                    <Typography component="h3" variant="subtitle2" sx={{ mr: 'auto' }}>
                      固定修订参数
                    </Typography>
                    <Chip size="small" label={displayedRevision.methodCode} />
                    <Chip size="small" color="primary" variant="outlined" label={`V${displayedRevision.revisionNumber}`} />
                    <Chip size="small" variant="outlined" label={`${displayedRevision.expectedPointCount} 点`} />
                  </Stack>
                  <dl className="kv-grid">
                    <dt>起始波长</dt>
                    <dd className="mono-id">{displayedParams.startWavelengthNm} nm</dd>
                    <dt>结束波长</dt>
                    <dd className="mono-id">{displayedParams.endWavelengthNm} nm</dd>
                    <dt>采点间隔</dt>
                    <dd className="mono-id">{displayedParams.intervalNm} nm</dd>
                    <dt>扫描速度</dt>
                    <dd className="mono-id">
                      {displayedParams.scanSpeedCode} · {displayedRevision.scanSpeedNmPerMin} nm/min
                    </dd>
                    <dt>测量模式</dt>
                    <dd>{formatMeasurementMode(displayedParams.measurementMode, displayedRevision.resultUnit)}</dd>
                    <dt>狭缝带宽</dt>
                    <dd className="mono-id">{displayedParams.slitBandwidthNm} nm</dd>
                    <dt>UV 灯（氘灯）</dt>
                    <dd>{displayedParams.uvLampEnabled ? '启用' : '关闭'}</dd>
                    <dt>可见光灯（钨灯）</dt>
                    <dd>{displayedParams.visibleLampEnabled ? '启用' : '关闭'}</dd>
                    <dt>灯切换波长</dt>
                    <dd className={displayedEffectiveSwitch !== null ? 'mono-id' : undefined}>
                      {displayedEffectiveSwitch !== null ? `${displayedEffectiveSwitch} nm` : '单灯模式下当前不生效'}
                    </dd>
                  </dl>
                </Paper>
              ) : (
                <Box sx={{ p: 1.25, border: '1px solid var(--wb-rule)', borderRadius: 'var(--wb-radius)' }}>
                  <Typography variant="body2" color="text.secondary">
                    请选择一个已发布的方法修订，以核对目标仪器、固定版本和全部 9 项扫描/光学配置。
                  </Typography>
                </Box>
              )}

              {checkingMethod && (
                <Typography variant="body2" color="text.secondary" role="status">
                  正在向 Server 核对修订兼容性与仪器就绪状态…
                </Typography>
              )}

              {methodCheckError && (
                <Alert severity="error">
                  修订核对未通过：{methodCheckError}
                </Alert>
              )}

              {methodCheckResult && !methodCheckResult.isCompatible && methodCheckResult.compatibilityIssues.length > 0 && (
                <Alert severity="error">
                  <strong>设备或配置不兼容：</strong>
                  <ul className="pending-ops-list">
                    {methodCheckResult.compatibilityIssues.map((issue, index) => (
                      <li key={`${issue.code}-${index}`}>{issue.message}</li>
                    ))}
                  </ul>
                </Alert>
              )}

              {methodCheckResult && methodCheckResult.isCompatible && !methodCheckResult.canStartAcquisition && methodCheckResult.readinessBlockingReasons.length > 0 && (
                <Alert severity="warning">
                  <strong>开始条件未就绪：</strong>
                  <ul className="pending-ops-list">
                    {methodCheckResult.readinessBlockingReasons.map((reason, index) => (
                      <li key={`${reason.code}-${index}`}>{reason.message}</li>
                    ))}
                  </ul>
                </Alert>
              )}

              {methodCheckResult && methodCheckResult.isCompatible && methodCheckResult.canStartAcquisition && !checkingMethod && !methodCheckError && (
                <Alert severity="success" role="status">
                  已核对固定修订 V{displayedRevision?.revisionNumber}，当前仪器兼容且采集门禁就绪。
                </Alert>
              )}
            </Stack>
          ) : (
            <>
              <TextField
                label="起始波长 (nm)" type="number" slotProps={{ htmlInput: { step: 0.1 } }}
                value={startWavelength} onChange={(e) => setStartWavelength(e.target.value)}
                disabled={locked} required
              />
              <TextField
                label="结束波长 (nm)" type="number" slotProps={{ htmlInput: { step: 0.1 } }}
                value={endWavelength} onChange={(e) => setEndWavelength(e.target.value)}
                disabled={locked} required
              />
              <TextField
                label="步长 (nm)" type="number" slotProps={{ htmlInput: { step: 0.1, min: 0.1 } }}
                value={intervalNm} onChange={(e) => setIntervalNm(e.target.value)}
                disabled={locked} required
              />
              <TextField
                label="扫描速度" select slotProps={{ select: { native: true } }}
                value={scanSpeedCode}
                onChange={(e) => setScanSpeedCode(e.target.value)}
                disabled={locked}
              >
                {SCAN_SPEED_OPTIONS.map((opt) => (
                  <option key={opt.code} value={String(opt.code)}>
                    {opt.label}
                  </option>
                ))}
              </TextField>
            </>
          )}

          <TextField
            label="样品名称（可选）" value={sampleLabel} onChange={(e) => setSampleLabel(e.target.value)}
            placeholder="例如：参考样-01" disabled={locked}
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
                        {reconcilingPendingScan ? '核对中…' : '核对原请求结果'}
                      </Button>
                    )}
                    {pendingUnknownScan.lastLookupStatus === 'not-found' && onRetryPendingScan && (
                      <Button
                        color="inherit"
                        size="small"
                        disabled={reconcilingPendingScan || starting}
                        onClick={() => void onRetryPendingScan()}
                      >
                        按原幂等键重试原请求
                      </Button>
                    )}
                  </Stack>
                ) : undefined
              }
            >
              原扫描请求（<code>{pendingUnknownScan.idempotencyKey}</code>）结果待核对，已锁定新扫描提交。
            </Alert>
          )}
          {(localError ?? actionError) && <Alert severity="error">{localError ?? actionError}</Alert>}
          {actionNotice && !localError && !actionError && <Alert severity="info" role="status">{actionNotice}</Alert>}
        </Stack>
      </form>
    </section>
  );
}
