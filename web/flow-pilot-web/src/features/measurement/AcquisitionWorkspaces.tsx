import { lazy, Suspense, useEffect, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Typography from '@mui/material/Typography';
import useMediaQuery from '@mui/material/useMediaQuery';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import StopOutlinedIcon from '@mui/icons-material/StopOutlined';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Group, Panel, Separator, useDefaultLayout, usePanelRef } from 'react-resizable-panels';
import { ApiError } from '../../infrastructure/http/apiError';
import { i18n } from '../../shared/i18n';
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
  Accepted: i18n.t('measurement:state.Accepted'),
  Armed: i18n.t('measurement:state.Armed'),
  Running: i18n.t('measurement:state.Running'),
  Completing: i18n.t('measurement:state.Completing'),
  Completed: i18n.t('measurement:state.Completed'),
  Interrupted: i18n.t('measurement:state.Interrupted'),
  Failed: i18n.t('measurement:state.Failed'),
  Unknown: i18n.t('measurement:state.Unknown'),
  Rejected: i18n.t('measurement:state.Rejected'),
};

export const coverageLabels = {
  Full: i18n.t('measurement:coverage.Full'),
  Partial: i18n.t('measurement:coverage.Partial'),
  None: i18n.t('measurement:coverage.None'),
};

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
  const { t } = useTranslation('measurement');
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
      startBlockedReason = t('workspace.blocked.pendingUnknown');
    } else if (parameterSource === 'method') {
      if (!selectedRevisionId || !selectedRevision) {
        startBlockedReason = t('workspace.blocked.selectRevision');
      } else if (selectedRevision.isArchived) {
        startBlockedReason = t('workspace.blocked.archivedRevision');
      } else if (methodCheckQuery.isFetching) {
        startBlockedReason = t('workspace.blocked.checkingMethod');
      } else if (methodCheckError) {
        startBlockedReason = methodCheckError;
      } else if (methodCheckResult && !methodCheckResult.isCompatible) {
        startBlockedReason = methodCheckResult.compatibilityIssues[0]?.message ?? t('workspace.blocked.incompatible');
      } else if (methodCheckResult && !methodCheckResult.canStartAcquisition) {
        startBlockedReason = methodCheckResult.readinessBlockingReasons[0]?.message ?? t('workspace.blocked.notReady');
      } else if (!permitted) {
        startBlockedReason = systemStatus?.serverPermit.gateReason ?? t('workspace.blocked.serverNotReady');
      }
    } else if (!permitted) {
      startBlockedReason =
        systemStatus?.deviceHostReadiness.blockingReasons[0]?.summary ??
        systemStatus?.serverPermit.gateReason ??
        (serverReachable ? t('workspace.blocked.serverNotReady') : t('workspace.blocked.serverUnreachable'));
    }
  }

  return <div className="wb-workspace">
    <header className="wb-workspace-heading">
      <div><h1>{t('workspace.title')}</h1><p>{t('workspace.subtitle')} <span aria-hidden="true">/</span> Passive Scan</p></div>
      <div className="wb-command-group">
        <div className="wb-command-bar" role="group" aria-label={t('workspace.commandsAriaLabel')}>
          <Button variant="contained" type="submit" form="workbench-scan" startIcon={<PlayArrowIcon />}
            disabled={startDisabled}>
            {runtime.starting ? t('workspace.starting') : t('workspace.startScan')}
          </Button>
          <Button variant="outlined" color="error" startIcon={<StopOutlinedIcon />}
            disabled={!activeAcquisition || runtime.stopping}
            onClick={() => { if (activeAcquisition) void runtime.handleStopScan(activeAcquisition.acquisitionId); }}>
            {runtime.stopping ? t('workspace.stopping') : t('workspace.stopScan')}
          </Button>
        </div>
        {startBlockedReason && (
          <Typography variant="caption" color="warning.main" className="wb-command-blocked">
            {t('workspace.startBlocked', { reason: startBlockedReason })}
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
  const { t } = useTranslation('measurement');
  const [viewport, setViewport] = useState<SpectrumViewport>({ start: 0, end: 100 });
  const [showInspector, setShowInspector] = useState(true);
  const narrow = useMediaQuery('(max-width: 740px)');
  const inspectorSize = narrow ? '28%' : spacing.shell.inspectorWidth;
  const panel = usePanelRef();
  const { defaultLayout, onLayoutChanged } = useDefaultLayout({ id: `flow-pilot-${layoutId}-${narrow ? 'vertical' : 'horizontal'}-v1` });

  return <Group className="wb-spectra-group" orientation={narrow ? 'vertical' : 'horizontal'}
    defaultLayout={defaultLayout} onLayoutChanged={onLayoutChanged}>
    <Panel id="spectrum" minSize={narrow ? 190 : 260} className="wb-primary-panel">
      <section className="wb-spectrum-panel" aria-label={t('spectrum.regionAriaLabel')}>
        <div className="wb-section-head">
          <div><h2>{t('spectrum.heading')}</h2><p>{acquisition ? acquisitionTitle(acquisition) : t('spectrum.waiting')}</p></div>
          <div className="wb-inline">
            {acquisition && <span className="wb-pill">{live ? t('spectrum.livePreview') : t('spectrum.recorded')}</span>}
            <Button size="small" onClick={() => setViewport({ start: 0, end: 100 })}>{t('spectrum.resetZoom')}</Button>
            <Button size="small" aria-expanded={showInspector} onClick={() => {
              if (panel.current?.isCollapsed()) panel.current.expand();
              else panel.current?.collapse();
            }}>
              {showInspector ? t('spectrum.hideInspector') : t('spectrum.showInspector')}
            </Button>
            <Button size="small" onClick={() => panel.current?.resize(inspectorSize)}>{t('spectrum.resetLayout')}</Button>
          </div>
        </div>
        <Suspense fallback={<div className="wb-plot-frame" aria-busy="true" />}>
          <SpectrumPlot points={spectrum?.points ?? emptySpectrum} xUnit={spectrum?.xUnit} yUnit={spectrum?.yUnit}
            stepNm={acquisition?.methodSnapshot.intervalNm} viewport={viewport} onViewportChange={setViewport} />
        </Suspense>
        <footer className="wb-spectrum-meta">
          <span>{t('spectrum.metaState')} <strong>{acquisition ? t(`state.${acquisition.state}`) : '—'}</strong></span>
          <span>{t('spectrum.metaCoverage')} <strong>{acquisition ? t(`coverage.${acquisition.coverageState}`) : '—'}</strong></span>
          <span>{t('spectrum.metaPoints')} <strong>{acquisition ? `${acquisition.receivedPointCount} / ${acquisition.expectedPointCount}` : '—'}</strong></span>
          <span>{t('spectrum.metaUnit')} <strong>{spectrum?.yUnit ?? acquisition?.resultUnit ?? acquisition?.methodSnapshot.resultUnit ?? '—'}</strong></span>
        </footer>
      </section>
    </Panel>
    <Separator className="wb-splitter" aria-label={t('spectrum.splitterAriaLabel')} />
    <Panel id="inspector" panelRef={panel} collapsible minSize={narrow ? '145px' : '230px'}
      defaultSize={inspectorSize} className="wb-inspector" onResize={(size) => setShowInspector(size.asPercentage > 0)}>
      <aside aria-label={t('spectrum.inspectorAriaLabel')} inert={!showInspector}>{inspector}</aside>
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
  const { t } = useTranslation('measurement');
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
    <header className="wb-workspace-heading"><div><h1>{record ? acquisitionTitle(record) : t('acquisition.fallbackTitle')}</h1>
      <p className="wb-mono">{acquisitionId}</p></div><span className="wb-pill">{t('acquisition.readOnlyBadge')}</span></header>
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
  const { t } = useTranslation('measurement');
  return <div className="wb-workspace">
    <header className="wb-workspace-heading"><div><h1>{t('recovery.title')}</h1><p>{t('recovery.subtitle')}</p></div></header>
    <div className="wb-controls wb-recovery"><StatusGateBar serverReachable={runtime.serverReachable}
      realtimeState={runtime.realtimeState} systemStatus={runtime.systemStatus} statusError={runtime.statusError}
      confirming={runtime.confirming} confirmError={runtime.confirmError} hasActiveAcquisition={Boolean(runtime.activeAcquisition)}
      rebuilding={runtime.rebuilding} rebuildError={runtime.rebuildError} onConfirmRecovery={runtime.handleConfirmRecovery}
      onRebuildInstrumentSession={runtime.handleRebuildInstrumentSession} onManualResync={() => void runtime.resync()} /></div>
  </div>;
}
