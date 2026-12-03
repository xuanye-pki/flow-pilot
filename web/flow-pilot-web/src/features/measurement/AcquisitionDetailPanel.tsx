import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Chip, { type ChipProps } from '@mui/material/Chip';
import LinearProgress from '@mui/material/LinearProgress';
import Paper from '@mui/material/Paper';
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

export interface AcquisitionDetailPanelProps {
  acquisition: AcquisitionRecord | null;
  artifactInfo: ArtifactInfo | null;
  instrumentLabel?: string;
}

export function AcquisitionDetailPanel({
  acquisition,
  artifactInfo,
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
          <Chip size="small" label={acquisition.state} color={stateColor[acquisition.state]} />
          <Chip size="small" variant="outlined"
            label={`${acquisition.coverageState} (${acquisition.receivedPointCount}/${acquisition.expectedPointCount} pts)`} />
        </div>
      </div>

      {isActive && (
        <div className="progress-row">
          <LinearProgress variant="determinate" value={progressPct} aria-label="Acquisition Progress" sx={{ flex: 1 }} />
          <span className="progress-label">{progressPct}%</span>
        </div>
      )}

      {acquisition.state === 'Unknown' && (
        <Alert
          severity="warning"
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
        </Alert>
      )}

      {acquisition.failureReason && (
        <Alert severity="warning" role="status">
          <strong>Outcome Detail:</strong> {acquisition.failureReason}
        </Alert>
      )}

      <div className="detail-cards">
        <Paper variant="outlined" className="subcard">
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
        </Paper>

        <Paper variant="outlined" className="subcard">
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
                <Button
                  component="a" variant="outlined"
                  href={artifactInfo?.downloadUrl ?? `/api/acquisitions/${acquisition.acquisitionId}/sp`}
                  download={artifactInfo?.fileName ?? `${acquisition.artifactId}.sp`}
                >
                  Download .sp
                </Button>
              </div>
            </>
          ) : (
            <p className="empty-hint">No formal immutable .sp artifact published yet.</p>
          )}
        </Paper>
      </div>
    </section>
  );
}
