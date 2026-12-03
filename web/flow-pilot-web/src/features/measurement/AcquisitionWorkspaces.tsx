import { lazy, Suspense, useEffect, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import useMediaQuery from '@mui/material/useMediaQuery';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import StopOutlinedIcon from '@mui/icons-material/StopOutlined';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Group, Panel, Separator, useDefaultLayout, useGroupRef, usePanelRef } from 'react-resizable-panels';
import { AcquisitionDetailPanel } from '../../components/AcquisitionDetailPanel';
import { PassiveScanPanel } from '../../components/PassiveScanPanel';
import { InstrumentManagementPanel } from '../../components/InstrumentManagementPanel';
import { StatusGateBar } from '../../components/StatusGateBar';
import type { AcquisitionRecord, AcquisitionSpectrumResult, SpectrumPoint } from '../../types/api';
import type { useAcquisitionConsole } from './useAcquisitionConsole';
import type { SpectrumViewport } from './SpectrumPlot';

const SpectrumPlot = lazy(async () => ({ default: (await import('./SpectrumPlot')).SpectrumPlot }));
const emptySpectrum: readonly SpectrumPoint[] = [];
export const acquisitionTitle = (row: AcquisitionRecord) => row.sampleLabel || row.acquisitionId.slice(0, 8);

export const stateLabels = {
  Accepted: '已受理', Armed: '待执行', Running: '采集中', Completing: '收尾中', Completed: '已完成',
  Interrupted: '已中断', Failed: '失败', Unknown: '结果未知', Rejected: '已拒绝',
};

export const coverageLabels = { Full: '完整', Partial: '部分', None: '未采集' };

export type AcquisitionConsole = ReturnType<typeof useAcquisitionConsole>;

function InstrumentLabel(runtime: AcquisitionConsole) {
  const current = runtime.systemStatus?.currentInstrument;
  return current ? `${current.displayName ?? current.serialNumber} · ${current.serialNumber}` : undefined;
}

export function MeasurementWorkspace({ runtime }: { runtime: AcquisitionConsole }) {
  const { activeAcquisition, selectedDetail, spectrum, systemStatus, serverReachable } = runtime;
  const displayed = activeAcquisition ?? selectedDetail;
  const shownSpectrum = spectrum?.acquisitionId === displayed?.acquisitionId ? spectrum : null;
  const permitted = Boolean(systemStatus?.canAcceptNewWork && serverReachable);

  return <div className="wb-workspace">
    <header className="wb-workspace-heading">
      <div><h1>独立测量</h1><p>波长扫描 <span aria-hidden="true">/</span> Passive Scan</p></div>
      <div className="wb-command-bar" role="group" aria-label="测量命令">
        <Button variant="contained" type="submit" form="workbench-scan" startIcon={<PlayArrowIcon />}
          disabled={!permitted || runtime.starting || Boolean(activeAcquisition)}>
          {runtime.starting ? '正在受理' : '开始扫描'}
        </Button>
        <Button variant="outlined" color="error" startIcon={<StopOutlinedIcon />}
          disabled={!activeAcquisition || runtime.stopping}
          onClick={() => { if (activeAcquisition) void runtime.handleStopScan(activeAcquisition.acquisitionId); }}>
          {runtime.stopping ? '正在停止' : '停止扫描'}
        </Button>
      </div>
    </header>
    <SpectrumWorkspace layoutId="measurement" acquisition={displayed} spectrum={shownSpectrum}
      live={Boolean(shownSpectrum && runtime.isLivePreview)}
      inspector={<div className="wb-controls wb-scan-fields"><PassiveScanPanel
        formId="workbench-scan" instrumentId={systemStatus?.instrumentId ?? 'inst-phoenix-1'}
        instrumentLabel={InstrumentLabel(runtime)} canAcceptNewWork={permitted}
        activeAcquisition={activeAcquisition} starting={runtime.starting}
        actionError={runtime.actionError} actionNotice={runtime.actionNotice}
        onStartScan={runtime.handleStartScan} />
        {displayed && <AcquisitionDetailPanel acquisition={displayed}
          artifactInfo={runtime.artifactInfo?.artifactId === displayed.artifactId ? runtime.artifactInfo : null} />}
      </div>} />
  </div>;
}

export function SpectrumWorkspace({ layoutId, acquisition, spectrum, live, inspector }: {
  layoutId: string;
  acquisition: AcquisitionRecord | null;
  spectrum: AcquisitionSpectrumResult | null;
  live?: boolean;
  inspector: React.ReactNode;
}) {
  const [viewport, setViewport] = useState<SpectrumViewport>({ start: 0, end: 100 });
  const [showInspector, setShowInspector] = useState(true);
  const narrow = useMediaQuery('(max-width: 740px)');
  const group = useGroupRef();
  const panel = usePanelRef();
  const { defaultLayout, onLayoutChanged } = useDefaultLayout({ id: `flow-pilot-${layoutId}-${narrow ? 'vertical' : 'horizontal'}-v1` });

  return <Group className="wb-spectra-group" groupRef={group} orientation={narrow ? 'vertical' : 'horizontal'}
    defaultLayout={defaultLayout} onLayoutChanged={onLayoutChanged}>
    <Panel id="spectrum" minSize={narrow ? '190px' : '260px'} defaultSize="72%" className="wb-spectrum-panel">
      <div className="wb-section-head">
        <div><h2>光谱图</h2><p>{acquisition ? acquisitionTitle(acquisition) : '等待采集'}</p></div>
        <div className="wb-inline">
          {acquisition && <span className="wb-pill">{live ? '实时预览' : acquisition.methodSnapshot.actionType === 'Mock' ? '模拟谱' : '采集记录'}</span>}
          <Button size="small" onClick={() => setViewport({ start: 0, end: 100 })}>重置缩放</Button>
          <Button size="small" aria-expanded={showInspector} onClick={() => {
            if (panel.current?.isCollapsed()) panel.current.expand();
            else panel.current?.collapse();
          }}>
            {showInspector ? '隐藏检查器' : '显示检查器'}
          </Button>
          <Button size="small" onClick={() => group.current?.setLayout({ spectrum: 72, inspector: 28 })}>重置布局</Button>
        </div>
      </div>
      <Suspense fallback={<div className="wb-plot-frame" aria-busy="true" />}>
        <SpectrumPlot points={spectrum?.points ?? emptySpectrum} xUnit={spectrum?.xUnit} yUnit={spectrum?.yUnit}
          stepNm={acquisition?.methodSnapshot.intervalNm} viewport={viewport} onViewportChange={setViewport} />
      </Suspense>
      <footer className="wb-spectrum-meta">
        <span>采集状态 <strong>{acquisition ? stateLabels[acquisition.state] : '—'}</strong></span>
        <span>数据覆盖 <strong>{acquisition ? coverageLabels[acquisition.coverageState] : '—'}</strong></span>
        <span>采样点 <strong>{acquisition ? `${acquisition.receivedPointCount} / ${acquisition.expectedPointCount}` : '—'}</strong></span>
      </footer>
    </Panel>
    <Separator className="wb-splitter" aria-label="调整谱图和检查器空间" />
    <Panel id="inspector" panelRef={panel} collapsible minSize={narrow ? '145px' : '230px'}
      defaultSize="28%" className="wb-inspector" onResize={(size) => setShowInspector(size.asPercentage > 0)}>
      <div inert={!showInspector}>{inspector}</div>
    </Panel>
  </Group>;
}

export function AcquisitionWorkspace({ acquisitionId, runtime }: { acquisitionId: string; runtime: AcquisitionConsole }) {
  const queryClient = useQueryClient();
  const latestVersion = runtime.acquisitions.find((row) => row.acquisitionId === acquisitionId)?.version;
  const detail = useQuery({ queryKey: ['acquisition', acquisitionId, 'detail'], queryFn: () => runtime.api.getAcquisition(acquisitionId) });
  const spectrum = useQuery({ queryKey: ['acquisition', acquisitionId, 'spectrum'], queryFn: () => runtime.api.getSpectrum(acquisitionId) });
  const artifact = useQuery({ queryKey: ['acquisition', acquisitionId, 'artifact', detail.data?.artifactId],
    enabled: Boolean(detail.data?.artifactId), queryFn: () => runtime.api.getArtifactInfo(acquisitionId) });
  useEffect(() => {
    if (latestVersion !== undefined && runtime.realtimeState === 'connected') {
      void queryClient.invalidateQueries({ queryKey: ['acquisition', acquisitionId] });
    }
  }, [queryClient, acquisitionId, latestVersion, runtime.realtimeState]);
  const record = detail.data ?? null;
  const instrument = runtime.registeredInstruments.find((item) => item.instrumentId === record?.instrumentId);

  return <div className="wb-workspace">
    <header className="wb-workspace-heading"><div><h1>{record ? acquisitionTitle(record) : '采集详情'}</h1>
      <p className="wb-mono">{acquisitionId}</p></div><span className="wb-pill">只读采集</span></header>
    {(detail.error || spectrum.error || artifact.error) && <Alert severity="warning">
      {(detail.error ?? spectrum.error ?? artifact.error)?.message}
    </Alert>}
    <SpectrumWorkspace layoutId="acquisition" acquisition={record} spectrum={spectrum.data ?? null}
      inspector={<div className="wb-controls"><AcquisitionDetailPanel acquisition={record}
        artifactInfo={artifact.data ?? null}
        instrumentLabel={instrument ? `${instrument.displayName ?? instrument.model} · ${instrument.serialNumber}` : undefined} />
      </div>} />
  </div>;
}

export function InstrumentsWorkspace({ runtime }: { runtime: AcquisitionConsole }) {
  return <div className="wb-workspace">
    <header className="wb-workspace-heading"><div><h1>仪器管理</h1><p>仪器登记与工作站当前连接</p></div></header>
    {runtime.api.instruments && runtime.systemStatus?.instrumentSelection ?
      <div className="wb-controls wb-instrument-list"><InstrumentManagementPanel api={runtime.api.instruments}
        selection={runtime.systemStatus.instrumentSelection} instruments={runtime.registeredInstruments}
        onInstrumentsChanged={runtime.setRegisteredInstruments} onSelectionChanged={runtime.resync} /></div> :
      <Alert severity="info">当前仪器管理状态不可用。确认 Server 可达后重试。</Alert>}
  </div>;
}

export function RecoveryWorkspace({ runtime }: { runtime: AcquisitionConsole }) {
  return <div className="wb-workspace">
    <header className="wb-workspace-heading"><div><h1>状态与恢复</h1><p>服务端受理、DeviceHost 就绪与恢复处置</p></div></header>
    <div className="wb-controls wb-recovery"><StatusGateBar serverReachable={runtime.serverReachable}
      realtimeState={runtime.realtimeState} systemStatus={runtime.systemStatus} statusError={runtime.statusError}
      confirming={runtime.confirming} confirmError={runtime.confirmError} hasActiveAcquisition={Boolean(runtime.activeAcquisition)}
      rebuilding={runtime.rebuilding} rebuildError={runtime.rebuildError} onConfirmRecovery={runtime.handleConfirmRecovery}
      onRebuildInstrumentSession={runtime.handleRebuildInstrumentSession} onManualResync={() => void runtime.resync()} /></div>
  </div>;
}
