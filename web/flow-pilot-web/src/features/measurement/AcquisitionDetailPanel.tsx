import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Chip, { type ChipProps } from '@mui/material/Chip';
import LinearProgress from '@mui/material/LinearProgress';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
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

const STAGE_LABELS: Record<string, string> = {
  ReadinessCheck: '仪器就绪检查',
  SlitSetup: '狭缝设置',
  LampSetup: '光源设置',
  LampSwitchSetup: '灯切换波长设置',
  SpeedSetup: '扫描速度设置',
  ReadbackVerification: '回读核验',
  BaselineVerification: '参比与基线核验',
  ScanExecution: '扫描执行',
  Completed: '已完成',
};

const UNVERIFIED_FIELD_LABELS: Record<string, string> = {
  slitPositionIndex: '狭缝位置索引',
  slitBandwidthNm: '狭缝带宽',
  uvLampEnabled: 'UV 灯（氘灯）',
  visibleLampEnabled: '可见光灯（钨灯）',
  lampSwitchWavelengthNm: '灯切换波长',
  scanSpeedCode: '扫描速度',
};

function formatStage(stage: string): string {
  const label = STAGE_LABELS[stage];
  return label ? `${label} (${stage})` : stage;
}

function resolveDisplayResultUnit(mode?: string | null, unit?: string | null): string | null {
  if (unit) return unit;
  if (mode === 'Absorbance') return 'A';
  if (mode === 'PercentTransmittance') return '%T';
  return mode ?? null;
}

function formatMeasurementMode(mode?: string | null, unit?: string | null): string {
  if (!mode && !unit) return '—';
  const effectiveUnit = resolveDisplayResultUnit(mode, unit);
  if (mode === 'Absorbance') return `吸光度 (${effectiveUnit ?? 'A'})`;
  if (mode === 'PercentTransmittance') return `透射率 (${effectiveUnit ?? '%T'})`;
  if (mode && unit && unit !== mode) return `${mode} (${unit})`;
  return mode ?? unit ?? '—';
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
  if (!acquisition) {
    return (
      <section className="panel detail-panel" aria-labelledby="detail-heading">
        <div className="panel-header">
          <h2 id="detail-heading">采集详情</h2>
        </div>
        <p className="empty-hint">请从历史记录中选择一次采集，或开始新的扫描。</p>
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
            {acquisition.sampleLabel || `采集 ${acquisition.acquisitionId.slice(0, 8)}`}
          </h2>
          <span className="mono-id">{acquisition.acquisitionId}</span>
        </div>
        <div className="detail-badges">
          <Chip size="small" label={acquisition.state} color={stateColor[acquisition.state]} />
          <Chip size="small" variant="outlined"
            label={`${acquisition.coverageState} (${acquisition.receivedPointCount}/${acquisition.expectedPointCount} pts)`} />
          <Chip size="small" variant="outlined" label={`单位 ${resultUnit ?? '—'}`} />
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

      {(acquisition.failureReason || ev?.blockingReason || acquisition.state === 'Failed' || acquisition.state === 'Unknown') && (
        <Alert
          severity={acquisition.state === 'Failed' ? 'error' : 'warning'}
          role="status"
          action={
            onOpenRecovery && (acquisition.state === 'Unknown' || acquisition.state === 'Failed') ? (
              <Button color="inherit" size="small" onClick={onOpenRecovery}>
                前往状态与恢复
              </Button>
            ) : undefined
          }
        >
          <Stack spacing={0.5}>
            {ev && (
              <div>
                <strong>执行阶段：</strong> {formatStage(ev.stage)}
              </div>
            )}
            {(ev?.blockingReason || acquisition.failureReason) && (
              <div>
                <strong>结果说明：</strong> {ev?.blockingReason ?? acquisition.failureReason}
              </div>
            )}
            {acquisition.operationId && (
              <div>
                <strong>保留操作标识：</strong> <span className="mono-id">{acquisition.operationId}</span>
              </div>
            )}
          </Stack>
        </Alert>
      )}

      <div className="detail-cards">
        <Paper variant="outlined" className="subcard">
          <h3>方法来源与冻结参数</h3>
          <dl className="kv-grid">
            <dt>参数来源</dt>
            <dd>{isPublishedMethod ? '已发布方法' : '手动输入'}</dd>
            {isPublishedMethod && (
              <>
                <dt>方法</dt>
                <dd>
                  {methodCode ? `${methodCode} · ` : ''}
                  {methodName ?? '已发布方法'}
                </dd>
                <dt>来源修订</dt>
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
                          methodName: methodName ?? '方法修订',
                          revisionNumber: methodRevisionNumber,
                        })
                      }
                    >
                      查看修订 V{methodRevisionNumber}
                    </Button>
                  ) : (
                    methodRevisionNumber !== null ? `V${methodRevisionNumber}` : '—'
                  )}
                </dd>
              </>
            )}
            {instrumentLabel && (
              <>
                <dt>仪器</dt>
                <dd>{instrumentLabel}</dd>
              </>
            )}
            <dt>仪器 ID</dt>
            <dd className="mono-id">{acquisition.instrumentId}</dd>
            <dt>波长范围</dt>
            <dd className="mono-id">
              {snap.startWavelengthNm} → {snap.endWavelengthNm} nm
            </dd>
            <dt>采点间隔</dt>
            <dd className="mono-id">{snap.intervalNm} nm</dd>
            <dt>扫描速度</dt>
            <dd className="mono-id">
              {snap.scanSpeedNmPerMin
                ? `${snap.scanSpeedCode} · ${snap.scanSpeedNmPerMin} nm/min`
                : `${snap.scanSpeedCode}`}
            </dd>
            <dt>测量模式与单位</dt>
            <dd>{formatMeasurementMode(measurementMode, resultUnit)}</dd>
            <dt>狭缝带宽</dt>
            <dd className="mono-id">
              {snap.slitBandwidthNm !== null && snap.slitBandwidthNm !== undefined
                ? `${snap.slitBandwidthNm} nm`
                : '未指定'}
            </dd>
            <dt>UV 灯（氘灯）</dt>
            <dd>
              {snap.uvLampEnabled === true ? '启用' : snap.uvLampEnabled === false ? '关闭' : '未指定'}
            </dd>
            <dt>可见光灯（钨灯）</dt>
            <dd>
              {snap.visibleLampEnabled === true ? '启用' : snap.visibleLampEnabled === false ? '关闭' : '未指定'}
            </dd>
            <dt>灯切换波长</dt>
            <dd className={snap.effectiveLampSwitchWavelengthNm ? 'mono-id' : undefined}>
              {snap.effectiveLampSwitchWavelengthNm !== null && snap.effectiveLampSwitchWavelengthNm !== undefined
                ? `${snap.effectiveLampSwitchWavelengthNm} nm`
                : isSingleLamp
                  ? '单灯模式下当前不生效'
                  : '未指定'}
            </dd>
            <dt>预计采点</dt>
            <dd>{snap.expectedPointCount}</dd>
            <dt>动作</dt>
            <dd>
              {snap.actionType} v{snap.actionVersion}
            </dd>
            <dt>语义摘要</dt>
            <dd className="mono-break">{snap.semanticDigest}</dd>
          </dl>
        </Paper>

        <Paper variant="outlined" className="subcard">
          <h3>实际设备核验与执行证据</h3>
          {ev ? (
            <Stack spacing={1}>
              <dl className="kv-grid">
                <dt>执行阶段</dt>
                <dd>{formatStage(ev.stage)}</dd>
                <dt>仪器就绪核验</dt>
                <dd>{ev.readinessVerified ? '已核实' : '未核实'}</dd>
                <dt>参比 / 基线核验</dt>
                <dd>{ev.baselineOrReferenceVerified ? '已核实' : '未核实'}</dd>
                <dt>实测狭缝带宽</dt>
                <dd className={ev.verifiedSlitBandwidthNm ? 'mono-id' : undefined}>
                  {ev.verifiedSlitBandwidthNm !== null && ev.verifiedSlitBandwidthNm !== undefined
                    ? `${ev.verifiedSlitBandwidthNm} nm`
                    : '未核实'}
                </dd>
                <dt>实测 UV 灯</dt>
                <dd>
                  {ev.verifiedUvLampEnabled === true
                    ? '启用'
                    : ev.verifiedUvLampEnabled === false
                      ? '关闭'
                      : '未核实'}
                </dd>
                <dt>实测可见光灯</dt>
                <dd>
                  {ev.verifiedVisibleLampEnabled === true
                    ? '启用'
                    : ev.verifiedVisibleLampEnabled === false
                      ? '关闭'
                      : '未核实'}
                </dd>
                <dt>实测灯切换波长</dt>
                <dd className={ev.verifiedLampSwitchWavelengthNm ? 'mono-id' : undefined}>
                  {ev.verifiedLampSwitchWavelengthNm !== null && ev.verifiedLampSwitchWavelengthNm !== undefined
                    ? `${ev.verifiedLampSwitchWavelengthNm} nm`
                    : isSingleLamp && !unverifiedSet.has('lampSwitchWavelengthNm')
                      ? '单灯模式下当前不生效'
                      : '未核实'}
                </dd>
                <dt>实测速度码</dt>
                <dd className={ev.verifiedScanSpeedCode !== null && ev.verifiedScanSpeedCode !== undefined ? 'mono-id' : undefined}>
                  {ev.verifiedScanSpeedCode !== null && ev.verifiedScanSpeedCode !== undefined
                    ? String(ev.verifiedScanSpeedCode)
                    : '未核实'}
                </dd>
                <dt>核验时间</dt>
                <dd>{ev.observedAtUtc ? new Date(ev.observedAtUtc).toLocaleString() : '—'}</dd>
              </dl>
              {ev.unverifiedFields.length > 0 && (
                <Alert severity="warning">
                  <strong>未核实字段：</strong>
                  {ev.unverifiedFields.map((field) => UNVERIFIED_FIELD_LABELS[field] ?? field).join('、')}
                </Alert>
              )}
            </Stack>
          ) : (
            <p className="empty-hint">未执行方法光学前置核验（手动或历史采集记录）。</p>
          )}
        </Paper>

        <Paper variant="outlined" className="subcard">
          <h3>不可变原谱文件 (.sp)</h3>
          {acquisition.artifactId ? (
            <>
              <dl className="kv-grid">
                <dt>Artifact ID</dt>
                <dd className="mono-break">{acquisition.artifactId}</dd>
                <dt>格式</dt>
                <dd>{artifactInfo?.formatId ?? 'Pki.Matchar.DSet.IDSet2D'}</dd>
                <dt>SHA-256</dt>
                <dd className="mono-break">{artifactInfo?.contentSha256 ?? 'Loading checksum…'}</dd>
                <dt>大小</dt>
                <dd>
                  {artifactInfo ? `${artifactInfo.byteLength.toLocaleString()} bytes` : '—'}
                </dd>
                <dt>数据覆盖</dt>
                <dd>{acquisition.coverageState}</dd>
                <dt>结果单位</dt>
                <dd>{resultUnit}</dd>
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
            <p className="empty-hint">尚未发布不可变 .sp 原谱文件。</p>
          )}
        </Paper>
      </div>
    </section>
  );
}
