import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import { useEffect, useRef, useState, type FormEvent } from 'react';
import type { AcquisitionRecord, StartAcquisitionPayload } from './acquisitionTypes';
import type { PendingScanSubmission } from './useAcquisitionConsole';

export type StartScanOutcome = 'accepted' | 'rejected' | 'reconciled' | 'unknown' | void;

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
    const trimmedSampleLabel = sampleLabel.trim() || undefined;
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

  return (
    <section className="panel" aria-labelledby="passive-scan-heading">
      <div className="panel-header">
        <h2 id="passive-scan-heading">扫描参数</h2>
        <span className="panel-subtitle">{instrumentLabel ?? `Instrument: ${instrumentId}`}</span>
      </div>

      <form id={formId} className="scan-form" onSubmit={handleStart}>
        <Stack spacing={1.5}>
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
