import {
  isActiveAcquisitionState,
  type AcquisitionRecord,
  type AcquisitionSpectrumResult,
  type ArtifactInfo,
} from '../types/api';
import { SpectrumChart } from './SpectrumChart';

export interface AcquisitionDetailPanelProps {
  acquisition: AcquisitionRecord | null;
  spectrum: AcquisitionSpectrumResult | null;
  artifactInfo: ArtifactInfo | null;
  isLivePreview: boolean;
  instrumentLabel?: string;
}

export function AcquisitionDetailPanel({
  acquisition,
  spectrum,
  artifactInfo,
  isLivePreview,
  instrumentLabel,
}: AcquisitionDetailPanelProps) {
  if (!acquisition) {
    return (
      <section className="panel detail-panel" aria-labelledby="detail-heading">
        <div className="panel-header">
          <h2 id="detail-heading">Acquisition Detail</h2>
        </div>
        <p className="empty-hint">Select an acquisition from the history list or start a new scan.</p>
      </section>
    );
  }

  const progressPct =
    acquisition.expectedPointCount > 0
      ? Math.min(100, Math.round((acquisition.receivedPointCount / acquisition.expectedPointCount) * 100))
      : 0;

  const isActive = isActiveAcquisitionState(acquisition.state);
  const points = spectrum?.points ?? [];
  const xUnit = spectrum?.xUnit ?? 'nm';
  const yUnit = spectrum?.yUnit ?? 'A';
  const isPartial = spectrum?.isPartial ?? acquisition.coverageState !== 'Full';

  return (
    <section className="panel detail-panel" aria-labelledby="detail-heading">
      <div className="panel-header">
        <div>
          <h2 id="detail-heading">
            {acquisition.sampleLabel || `Acquisition ${acquisition.acquisitionId.slice(0, 8)}`}
          </h2>
          <span className="mono-id">{acquisition.acquisitionId}</span>
        </div>
        <div className="detail-badges">
          <span className={`state-badge state-${acquisition.state.toLowerCase()}`}>
            {acquisition.state}
          </span>
          <span className="badge badge-coverage">
            {acquisition.coverageState} ({acquisition.receivedPointCount}/{acquisition.expectedPointCount} pts)
          </span>
        </div>
      </div>

      {isActive && (
        <div className="progress-row" aria-label="Acquisition Progress">
          <div className="progress-track">
            <div className="progress-fill" style={{ width: `${progressPct}%` }} />
          </div>
          <span className="progress-label">{progressPct}%</span>
        </div>
      )}

      {acquisition.state === 'Unknown' && (
        <div
          className="gate-notice gate-notice-critical unknown-evidence-banner"
          role="note"
          aria-label="Historical Unknown Evidence"
        >
          <strong>历史 Unknown 状态说明：</strong>{' '}
          该采集因调用窗口或通信异常进入终态 <code>Unknown</code>，缺失数据点如实保留且未自动续扫或重扫；已保存部分谱与历史结果永久保持原样。
          {acquisition.recoveryConfirmation ? (
            <div className="unknown-confirmation-meta">
              <strong>关联人工恢复确认：</strong>
              {acquisition.recoveryConfirmation.operatorName} ·{' '}
              {new Date(acquisition.recoveryConfirmation.confirmedAtUtc).toLocaleString()} (
              {acquisition.recoveryConfirmation.confirmedAtUtc}) · 原因：
              {acquisition.recoveryConfirmation.reason}
            </div>
          ) : (
            <div className="unknown-confirmation-meta">
              尚未关联人工恢复确认（PreSecurityTechnicalConfirmation）。
            </div>
          )}
        </div>
      )}

      {acquisition.failureReason && (
        <div className="gate-notice gate-notice-warn" role="status">
          <strong>Outcome Detail:</strong> {acquisition.failureReason}
        </div>
      )}

      <SpectrumChart
        points={points}
        xUnit={xUnit}
        yUnit={yUnit}
        isLivePreview={isLivePreview}
        isPartial={isPartial}
      />

      <div className="detail-cards">
        <div className="subcard">
          <h3>Frozen MethodSnapshot</h3>
          <dl className="kv-grid">
            {instrumentLabel && (
              <>
                <dt>Instrument</dt>
                <dd>{instrumentLabel}</dd>
              </>
            )}
            <dt>Instrument ID</dt>
            <dd className="mono-id">{acquisition.instrumentId}</dd>
            <dt>Range</dt>
            <dd>
              {acquisition.methodSnapshot.startWavelengthNm} → {acquisition.methodSnapshot.endWavelengthNm} nm
            </dd>
            <dt>Step Interval</dt>
            <dd>{acquisition.methodSnapshot.intervalNm} nm</dd>
            <dt>Scan Speed Code</dt>
            <dd>{acquisition.methodSnapshot.scanSpeedCode}</dd>
            <dt>Expected Points</dt>
            <dd>{acquisition.methodSnapshot.expectedPointCount}</dd>
            <dt>Action</dt>
            <dd>
              {acquisition.methodSnapshot.actionType} v{acquisition.methodSnapshot.actionVersion}
            </dd>
            <dt>Semantic Digest</dt>
            <dd className="mono-break">{acquisition.methodSnapshot.semanticDigest}</dd>
          </dl>
        </div>

        <div className="subcard">
          <h3>Immutable Artifact (.sp)</h3>
          {acquisition.artifactId ? (
            <>
              <dl className="kv-grid">
                <dt>Artifact ID</dt>
                <dd className="mono-break">{acquisition.artifactId}</dd>
                <dt>Format</dt>
                <dd>{artifactInfo?.formatId ?? 'Pki.Matchar.DSet.IDSet2D'}</dd>
                <dt>SHA-256</dt>
                <dd className="mono-break">{artifactInfo?.contentSha256 ?? 'Loading checksum…'}</dd>
                <dt>Size</dt>
                <dd>
                  {artifactInfo ? `${artifactInfo.byteLength.toLocaleString()} bytes` : '—'}
                </dd>
                <dt>Coverage</dt>
                <dd>{acquisition.coverageState}</dd>
              </dl>
              <div className="artifact-actions">
                <a
                  className="btn btn-secondary"
                  href={artifactInfo?.downloadUrl ?? `/api/acquisitions/${acquisition.acquisitionId}/sp`}
                  download={artifactInfo?.fileName ?? `${acquisition.artifactId}.sp`}
                >
                  Download .sp
                </a>
              </div>
            </>
          ) : (
            <p className="empty-hint">No formal immutable .sp artifact published yet.</p>
          )}
        </div>
      </div>
    </section>
  );
}
