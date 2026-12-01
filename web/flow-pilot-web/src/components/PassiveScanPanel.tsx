import { useState, type FormEvent } from 'react';
import type { AcquisitionRecord, StartAcquisitionPayload } from '../types/api';

export interface PassiveScanPanelProps {
  instrumentId: string;
  instrumentLabel?: string;
  canAcceptNewWork: boolean;
  activeAcquisition: AcquisitionRecord | null;
  starting: boolean;
  stopping: boolean;
  actionError: string | null;
  actionNotice: string | null;
  onStartScan: (payload: StartAcquisitionPayload) => Promise<void>;
  onStopScan: (acquisitionId: string) => Promise<void>;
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
  stopping,
  actionError,
  actionNotice,
  onStartScan,
  onStopScan,
}: PassiveScanPanelProps) {
  const [startWavelength, setStartWavelength] = useState('600');
  const [endWavelength, setEndWavelength] = useState('400');
  const [intervalNm, setIntervalNm] = useState('1');
  const [scanSpeedCode, setScanSpeedCode] = useState('7');
  const [sampleLabel, setSampleLabel] = useState('');
  const [localError, setLocalError] = useState<string | null>(null);

  async function handleStart(e: FormEvent<HTMLFormElement>) {
    e.preventDefault();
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
    await onStartScan({
      idempotencyKey:
        typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
          ? crypto.randomUUID()
          : `scan-${Date.now()}-${Math.random().toString(16).slice(2)}`,
      instrumentId,
      startWavelengthNm: startVal,
      endWavelengthNm: endVal,
      intervalNm: stepVal,
      scanSpeedCode: speedVal,
      sampleLabel: sampleLabel.trim() || undefined,
    });
  }

  return (
    <section className="panel" aria-labelledby="passive-scan-heading">
      <div className="panel-header">
        <h2 id="passive-scan-heading">Independent Wavelength Passive Scan</h2>
        <span className="panel-subtitle">{instrumentLabel ?? `Instrument: ${instrumentId}`}</span>
      </div>

      <form className="scan-form" onSubmit={handleStart}>
        <div className="scan-grid">
          <label className="field">
            <span>Start Wavelength (nm)</span>
            <input
              type="number"
              step="0.1"
              value={startWavelength}
              onChange={(e) => setStartWavelength(e.target.value)}
              disabled={starting}
              required
            />
          </label>

          <label className="field">
            <span>End Wavelength (nm)</span>
            <input
              type="number"
              step="0.1"
              value={endWavelength}
              onChange={(e) => setEndWavelength(e.target.value)}
              disabled={starting}
              required
            />
          </label>

          <label className="field">
            <span>Step (nm)</span>
            <input
              type="number"
              step="0.1"
              min="0.1"
              value={intervalNm}
              onChange={(e) => setIntervalNm(e.target.value)}
              disabled={starting}
              required
            />
          </label>

          <label className="field">
            <span>Scan Speed</span>
            <select
              value={scanSpeedCode}
              onChange={(e) => setScanSpeedCode(e.target.value)}
              disabled={starting}
            >
              {SCAN_SPEED_OPTIONS.map((opt) => (
                <option key={opt.code} value={String(opt.code)}>
                  {opt.label}
                </option>
              ))}
            </select>
          </label>

          <label className="field field-span-2">
            <span>Sample Label (optional)</span>
            <input
              type="text"
              value={sampleLabel}
              onChange={(e) => setSampleLabel(e.target.value)}
              placeholder="e.g. Cabernet-Ref-01"
              disabled={starting}
            />
          </label>
        </div>

        <div className="scan-actions">
          <button
            type="submit"
            className="btn btn-primary"
            disabled={!canAcceptNewWork || starting || activeAcquisition !== null}
          >
            {starting ? 'Starting Scan…' : 'Start Scan'}
          </button>

          <button
            type="button"
            className="btn btn-danger"
            disabled={!activeAcquisition || stopping}
            onClick={() => {
              if (activeAcquisition) {
                void onStopScan(activeAcquisition.acquisitionId);
              }
            }}
          >
            {stopping ? 'Stopping…' : 'Stop'}
          </button>

          {activeAcquisition && (
            <span className="active-scan-hint">
              Active: {activeAcquisition.sampleLabel || activeAcquisition.acquisitionId.slice(0, 8)} (
              {activeAcquisition.state} · {activeAcquisition.receivedPointCount}/
              {activeAcquisition.expectedPointCount} pts)
            </span>
          )}
        </div>

        {(localError ?? actionError) && (
          <p className="form-error" role="alert">
            {localError ?? actionError}
          </p>
        )}

        {actionNotice && !localError && !actionError && (
          <p className="form-notice" role="status">
            {actionNotice}
          </p>
        )}
      </form>
    </section>
  );
}
