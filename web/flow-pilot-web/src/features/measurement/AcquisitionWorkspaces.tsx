import { lazy, Suspense, useEffect, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Typography from '@mui/material/Typography';
import useMediaQuery from '@mui/material/useMediaQuery';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import StopOutlinedIcon from '@mui/icons-material/StopOutlined';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Group, Panel, Separator, useDefaultLayout, usePanelRef } from 'react-resizable-panels';
import { ApiError } from '../../infrastructure/http/apiError';
import { spacing } from '../../shared/tokens/designTokens';
import { AcquisitionDetailPanel, type MethodRevisionLinkRef } from './AcquisitionDetailPanel';
import { PassiveScanPanel, type ScanParameterSource } from './PassiveScanPanel';
import { StatusGateBar } from './StatusGateBar';
import { acquisitionQueryKeys, createAcquisitionQueries } from './acquisitionQueries';
import type {
  AcquisitionRecord,
  AcquisitionSpectrumResult,
  MethodCheckTargetInstrument,
  PublishedMethodRevisionSummary,
  SpectrumPoint,
} from './acquisitionTypes';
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
export const measurementMethodRevisionsKey = ['measurement', 'method-revisions'] as const;

function InstrumentLabel(runtime: AcquisitionConsole) {
  const current = runtime.systemStatus?.currentInstrument;
  return current ? `${current.displayName ?? current.serialNumber} · ${current.serialNumber}` : undefined;
}

export interface MeasurementWorkspaceProps {
  runtime: AcquisitionConsole;
  listMethodRevisions?: () => Promise<PublishedMethodRevisionSummary[]>;
  onOpenMethodRevision?: (revision: MethodRevisionLinkRef) => void;
  onOpenRecovery?: () => void;
}

function buildFallbackTargetInstrument(runtime: AcquisitionConsole): MethodCheckTargetInstrument | null {
  const status = runtime.systemStatus;
  if (!status) return null;
  const reg = Array.isArray(runtime.registeredInstruments)
    ? runtime.registeredInstruments.find((item) => item.instrumentId === status.instrumentId)
    : undefined;
  return {
    instrumentId: status.instrumentId,
    displayName: status.currentInstrument?.displayName ?? reg?.displayName ?? status.instrumentId,
    model: reg?.model ?? null,
    protocolModel: reg?.protocolModel ?? status.deviceHostReadiness.hardwareIdentity?.model ?? null,
    serialNumber: status.currentInstrument?.serialNumber ?? reg?.serialNumber ?? status.deviceHostReadiness.hardwareIdentity?.serialNumber ?? null,
    isEnabled: reg?.isEnabled ?? true,
    isVerified: Boolean(reg?.verifiedAtUtc ?? status.deviceHostReadiness.hardwareIdentity),
    instrumentLinkState: status.deviceHostReadiness.instrumentLinkState,
    instrumentState: status.deviceHostReadiness.instrumentState,
    canAcceptNewWork: Boolean(status.canAcceptNewWork && runtime.serverReachable),
  };
}

export function MeasurementWorkspace({
  runtime,
  listMethodRevisions,
  onOpenMethodRevision,
  onOpenRecovery,
}: MeasurementWorkspaceProps) {
  const { activeAcquisition, selectedDetail, spectrum, systemStatus, serverReachable } = runtime;
  const displayed = activeAcquisition ?? selectedDetail;
  const shownSpectrum = spectrum?.acquisitionId === displayed?.acquisitionId ? spectrum : null;
  const permitted = Boolean(systemStatus?.canAcceptNewWork && serverReachable);

  const [parameterSource, setParameterSource] = useState<ScanParameterSource>('manual');
  const [selectedRevisionId, setSelectedRevisionId] = useState<string>('');
  const [pinnedRevision, setPinnedRevision] = useState<PublishedMethodRevisionSummary | null>(null);

  const revisionsQuery = useQuery({
    queryKey: measurementMethodRevisionsKey,
    queryFn: () => listMethodRevisions!(),
    enabled: Boolean(listMethodRevisions) && parameterSource === 'method',
    refetchOnWindowFocus: true,
    retry: false,
  });

  const revisionCatalog = revisionsQuery.data ?? [];
  const revisions = revisionCatalog.filter((revision) => !revision.isArchived);
  const selectedRevision =
    (selectedRevisionId ? revisionCatalog.find((r) => r.revisionId === selectedRevisionId) : undefined) ??
    (pinnedRevision?.revisionId === selectedRevisionId ? pinnedRevision : null);

  const newerRevision = selectedRevision
    ? revisions
        .filter((r) => r.methodId === selectedRevision.methodId && r.revisionNumber > selectedRevision.revisionNumber)
        .sort((a, b) => b.revisionNumber - a.revisionNumber)[0] ?? null
    : null;

  const targetInstrumentId = systemStatus?.instrumentId;
  const hasServerCheck = Boolean(runtime.api.checkMethodRevision);
  const readinessKey = systemStatus
    ? [
        serverReachable ? '1' : '0',
        systemStatus.canAcceptNewWork ? '1' : '0',
        systemStatus.instrumentId,
        systemStatus.currentInstrument?.serialNumber ?? '',
        systemStatus.serverPermit.gateState,
        systemStatus.serverPermit.requiresOperatorConfirmation ? '1' : '0',
        systemStatus.serverPermit.hasUnknownOperation ? '1' : '0',
        systemStatus.deviceHostReadiness.instrumentLinkState,
        systemStatus.deviceHostReadiness.instrumentState,
        systemStatus.deviceHostReadiness.canExecuteNewScan ? '1' : '0',
        systemStatus.deviceHostReadiness.controlStreamConnected ? '1' : '0',
        systemStatus.deviceHostReadiness.spectrumStreamConnected ? '1' : '0',
        systemStatus.deviceHostReadiness.blockingReasons.map((r) => r.code).join(','),
      ].join('|')
    : `offline|${serverReachable ? '1' : '0'}`;
  const methodCheckQuery = useQuery({
    queryKey: ['measurement', 'method-check', selectedRevisionId, targetInstrumentId ?? '', readinessKey],
    queryFn: () => runtime.api.checkMethodRevision!(selectedRevisionId, targetInstrumentId),
    enabled: hasServerCheck && parameterSource === 'method' && selectedRevisionId.length > 0 && !selectedRevision?.isArchived,
    staleTime: 0,
    retry: false,
  });

  const methodCheckResult = methodCheckQuery.data ?? null;
  const methodCheckError = methodCheckQuery.error
    ? methodCheckQuery.error instanceof ApiError
      ? `${methodCheckQuery.error.code}: ${methodCheckQuery.error.message}`
      : methodCheckQuery.error.message
    : null;

  const canStartInMethodMode = Boolean(
    selectedRevision &&
      !selectedRevision.isArchived &&
      permitted &&
      !revisionsQuery.isFetching &&
      !methodCheckQuery.isFetching &&
      !methodCheckError &&
      (hasServerCheck ? methodCheckResult?.isCompatible && methodCheckResult?.canStartAcquisition : true),
  );

  const startDisabled =
    !permitted ||
    runtime.starting ||
    Boolean(activeAcquisition) ||
    Boolean(runtime.pendingUnknownScan) ||
    (parameterSource === 'method' && !canStartInMethodMode);

  let startBlockedReason: string | null = null;
  if (startDisabled && !runtime.starting && !activeAcquisition) {
    if (runtime.pendingUnknownScan) {
      startBlockedReason = '存在待核对的扫描请求，请先核对原请求状态。';
    } else if (parameterSource === 'method') {
      if (!selectedRevisionId || !selectedRevision) {
        startBlockedReason = '请先选择一个已发布的方法修订。';
      } else if (selectedRevision.isArchived) {
        startBlockedReason = '该方法已归档。可查看固定修订；开始新扫描前请选择其他方法。';
      } else if (methodCheckQuery.isFetching) {
        startBlockedReason = '正在核对方法修订兼容性与仪器状态…';
      } else if (methodCheckError) {
        startBlockedReason = methodCheckError;
      } else if (methodCheckResult && !methodCheckResult.isCompatible) {
        startBlockedReason = methodCheckResult.compatibilityIssues[0]?.message ?? '所选方法修订与当前仪器不兼容。';
      } else if (methodCheckResult && !methodCheckResult.canStartAcquisition) {
        startBlockedReason = methodCheckResult.readinessBlockingReasons[0]?.message ?? '当前仪器或门禁尚未就绪。';
      } else if (!permitted) {
        startBlockedReason = systemStatus?.serverPermit.gateReason ?? '当前仪器或服务端准入未就绪。';
      }
    } else if (!permitted) {
      startBlockedReason =
        systemStatus?.deviceHostReadiness.blockingReasons[0]?.summary ??
        systemStatus?.serverPermit.gateReason ??
        (serverReachable ? '当前仪器或服务端准入未就绪。' : 'Server 连接不可用。');
    }
  }

  return <div className="wb-workspace">
    <header className="wb-workspace-heading">
      <div><h1>独立测量</h1><p>波长扫描 <span aria-hidden="true">/</span> Passive Scan</p></div>
      <div className="wb-command-group">
        <div className="wb-command-bar" role="group" aria-label="测量命令">
          <Button variant="contained" type="submit" form="workbench-scan" startIcon={<PlayArrowIcon />}
            disabled={startDisabled}>
            {runtime.starting ? '正在受理' : '开始扫描'}
          </Button>
          <Button variant="outlined" color="error" startIcon={<StopOutlinedIcon />}
            disabled={!activeAcquisition || runtime.stopping}
            onClick={() => { if (activeAcquisition) void runtime.handleStopScan(activeAcquisition.acquisitionId); }}>
            {runtime.stopping ? '正在停止' : '停止扫描'}
          </Button>
        </div>
        {startBlockedReason && (
          <Typography variant="caption" color="warning.main" className="wb-command-blocked">
            开始受阻：{startBlockedReason}
          </Typography>
        )}
      </div>
    </header>
    <SpectrumWorkspace layoutId="measurement" acquisition={displayed} spectrum={shownSpectrum}
      live={Boolean(shownSpectrum && runtime.isLivePreview)}
      inspector={<div className="wb-controls wb-scan-fields"><PassiveScanPanel
        formId="workbench-scan" instrumentId={systemStatus?.instrumentId ?? 'inst-phoenix-1'}
        instrumentLabel={InstrumentLabel(runtime)} canAcceptNewWork={permitted}
        activeAcquisition={activeAcquisition} starting={runtime.starting}
        pendingUnknownScan={runtime.pendingUnknownScan}
        reconcilingPendingScan={runtime.reconcilingPendingScan}
        onReconcilePendingScan={runtime.handleReconcilePendingScan}
        onRetryPendingScan={runtime.handleRetryPendingScan}
        actionError={runtime.actionError} actionNotice={runtime.actionNotice}
        onStartScan={runtime.handleStartScan}
        parameterSource={parameterSource}
        onParameterSourceChange={listMethodRevisions ? setParameterSource : undefined}
        methodRevisions={revisions}
        loadingMethodRevisions={revisionsQuery.isFetching}
        methodRevisionsError={revisionsQuery.error instanceof Error ? revisionsQuery.error.message : null}
        selectedRevisionId={selectedRevisionId}
        selectedRevision={selectedRevision}
        newerRevisionNumber={newerRevision?.revisionNumber ?? null}
        methodCheckResult={methodCheckResult}
        checkingMethod={methodCheckQuery.isFetching}
        methodCheckError={methodCheckError}
        fallbackTargetInstrument={buildFallbackTargetInstrument(runtime)}
        onSelectRevision={(nextId) => {
          setSelectedRevisionId(nextId);
          setPinnedRevision(revisions.find((r) => r.revisionId === nextId) ?? null);
        }}
        onRefreshMethodRevisions={() => {
          void revisionsQuery.refetch();
          if (selectedRevisionId && hasServerCheck && !selectedRevision?.isArchived) {
            void methodCheckQuery.refetch();
          }
        }}
        onOpenMethodRevision={onOpenMethodRevision}
        canStartInMethodMode={canStartInMethodMode} />
        {displayed && <AcquisitionDetailPanel acquisition={displayed}
          artifactInfo={runtime.artifactInfo?.artifactId === displayed.artifactId ? runtime.artifactInfo : null}
          onOpenMethodRevision={onOpenMethodRevision}
          onOpenRecovery={onOpenRecovery} />}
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
  const inspectorSize = narrow ? '28%' : spacing.shell.inspectorWidth;
  const panel = usePanelRef();
  const { defaultLayout, onLayoutChanged } = useDefaultLayout({ id: `flow-pilot-${layoutId}-${narrow ? 'vertical' : 'horizontal'}-v1` });

  return <Group className="wb-spectra-group" orientation={narrow ? 'vertical' : 'horizontal'}
    defaultLayout={defaultLayout} onLayoutChanged={onLayoutChanged}>
    <Panel id="spectrum" minSize={narrow ? 190 : 260} className="wb-primary-panel">
      <section className="wb-spectrum-panel" aria-label="光谱">
        <div className="wb-section-head">
          <div><h2>光谱图</h2><p>{acquisition ? acquisitionTitle(acquisition) : '等待采集'}</p></div>
          <div className="wb-inline">
            {acquisition && <span className="wb-pill">{live ? '实时预览' : '采集记录'}</span>}
            <Button size="small" onClick={() => setViewport({ start: 0, end: 100 })}>重置缩放</Button>
            <Button size="small" aria-expanded={showInspector} onClick={() => {
              if (panel.current?.isCollapsed()) panel.current.expand();
              else panel.current?.collapse();
            }}>
              {showInspector ? '隐藏检查器' : '显示检查器'}
            </Button>
            <Button size="small" onClick={() => panel.current?.resize(inspectorSize)}>重置布局</Button>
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
          <span>结果单位 <strong>{spectrum?.yUnit ?? acquisition?.resultUnit ?? acquisition?.methodSnapshot.resultUnit ?? '—'}</strong></span>
        </footer>
      </section>
    </Panel>
    <Separator className="wb-splitter" aria-label="调整谱图和检查器空间" />
    <Panel id="inspector" panelRef={panel} collapsible minSize={narrow ? '145px' : '230px'}
      defaultSize={inspectorSize} className="wb-inspector" onResize={(size) => setShowInspector(size.asPercentage > 0)}>
      <aside aria-label="检查器" inert={!showInspector}>{inspector}</aside>
    </Panel>
  </Group>;
}

export function AcquisitionWorkspace({
  acquisitionId,
  runtime,
  onOpenMethodRevision,
  onOpenRecovery,
}: {
  acquisitionId: string;
  runtime: AcquisitionConsole;
  onOpenMethodRevision?: (revision: MethodRevisionLinkRef) => void;
  onOpenRecovery?: () => void;
}) {
  const queryClient = useQueryClient();
  const latestVersion = runtime.acquisitions.find((row) => row.acquisitionId === acquisitionId)?.version;
  const queries = createAcquisitionQueries(runtime.api);
  const detail = useQuery(queries.detail(acquisitionId));
  const spectrum = useQuery(queries.spectrum(acquisitionId));
  const artifact = useQuery(queries.artifact(acquisitionId, detail.data?.artifactId));
  useEffect(() => {
    if (latestVersion !== undefined && runtime.realtimeState === 'connected') {
      void queryClient.invalidateQueries({ queryKey: acquisitionQueryKeys.all(acquisitionId) });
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
        instrumentLabel={instrument ? `${instrument.displayName ?? instrument.model} · ${instrument.serialNumber}` : undefined}
        onOpenMethodRevision={onOpenMethodRevision}
        onOpenRecovery={onOpenRecovery} />
      </div>} />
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
