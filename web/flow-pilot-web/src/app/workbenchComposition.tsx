import { lazy, useCallback, useEffect, useState, type ReactNode } from 'react';
import Box from '@mui/material/Box';
import Typography from '@mui/material/Typography';
import { Cpu, FlaskConical, History, LineChart, PlayCircle, ShieldCheck, Workflow } from 'lucide-react';
import { createWorkbenchQueryClient } from '../infrastructure/query/queryClient';
import { i18n } from '../shared/i18n';
import { InstrumentsWorkspace } from '../features/instruments/InstrumentsWorkspace';
import {
  AcquisitionWorkspace, acquisitionTitle, MeasurementWorkspace, measurementMethodRevisionsKey, RecoveryWorkspace, type AcquisitionConsole,
} from '../features/measurement/AcquisitionWorkspaces';
import type { MethodRevisionLinkRef } from '../features/measurement/AcquisitionDetailPanel';
import type { AcquisitionRecord, PublishedMethodRevisionSummary } from '../features/measurement/acquisitionTypes';
import { createHttpApiClient } from '../features/measurement/acquisitionApi';
import { SpectrumPlot } from '../features/measurement/SpectrumPlot';
import { useAcquisitionConsole, type AcquisitionClients } from '../features/measurement/useAcquisitionConsole';
import { createMethodApiClient, type MethodApiClient } from '../features/methods/methodApi';
import { createMethodEditorController, type NewMethodDraft } from '../features/methods/methodEditorStore';
import { MethodEditorWorkspace } from '../features/methods/MethodEditorWorkspace';
import { MethodLibraryWorkspace, methodsListKey } from '../features/methods/MethodLibraryWorkspace';
import type { RecordedSpectrumPreviewPorts } from '../features/methods/processing/RecordedSpectrumPreview';
import { methodFoldersKey } from '../features/methods/methodFolderUi';
import { MethodRevisionDocument } from '../features/methods/MethodRevisionDocument';
import { createWorkflowClient } from '../features/workflows/designer/workflowClient';
import { createWorkflowDocument } from '../features/workflows/designer/workflowDocument';
import { createWorkflowRunClient } from '../features/workflows/runs/workflowRunClient';
import { createDocumentStore, type DocumentDescriptor } from '../workbench/documents';
import type { DocumentSession } from '../workbench/sessions/useDocumentSessions';

const HistoryWorkspace = lazy(async () => ({ default: (await import('../features/measurement/HistoryWorkspace')).HistoryWorkspace }));
const WorkflowDesigner = lazy(async () => ({ default: (await import('../features/workflows/designer/WorkflowDesignerDemo')).WorkflowDesigner }));
const WorkflowExplorer = lazy(async () => ({ default: (await import('../features/workflows/designer/WorkflowDesignerDemo')).WorkflowExplorer }));
const WorkflowRuns = lazy(async () => ({ default: (await import('../features/workflows/runs/WorkflowRuns')).WorkflowRuns }));
const WorkflowRunDetails = lazy(async () => ({ default: (await import('../features/workflows/runs/WorkflowRuns')).WorkflowRunDetails }));

async function listRecordedSpectrumPage(offset: number, signal?: AbortSignal) {
  const { items, totalCount } = await createHttpApiClient().listAcquisitions(50, offset, signal);
  const after = offset + items.length;
  return {
    sources: items.filter(item => item.state === 'Completed' && item.coverageState === 'Full' && item.artifactId)
      .map(item => ({
        acquisitionId: item.acquisitionId,
        label: item.sampleLabel || item.methodName || item.acquisitionId,
        createdAtUtc: item.createdAtUtc,
      })),
    nextOffset: items.length > 0 && after < totalCount ? after : null,
  };
}

const recordedSpectrumPreviewPorts: RecordedSpectrumPreviewPorts = {
  async listSources() { return (await listRecordedSpectrumPage(0)).sources; },
  listReferencePage: listRecordedSpectrumPage,
  async readReferencePin(acquisitionId, signal) {
    const artifact = await createHttpApiClient().getArtifactInfo(acquisitionId, signal);
    return artifact && !artifact.isPartial && artifact.pointCount >= 2 && artifact.pointCount <= 20_000 &&
      artifact.byteLength > 0 && artifact.byteLength <= 4 * 1024 * 1024
      ? { referenceAcquisitionId: acquisitionId, referenceArtifactId: artifact.artifactId,
        referenceFormatId: artifact.formatId, referenceSha256: artifact.contentSha256.toLowerCase() } : null;
  },
  renderCurve({ name, points, xUnit, yUnit, highlight }) {
    return <Box component="section" aria-label={name} sx={{ minWidth: 0 }}>
      <Typography variant="subtitle2">{name}</Typography>
      <Box sx={{ height: 175, '& .wb-plot-frame': { height: '100%', minHeight: 0 }, '& .wb-plot': { minHeight: 0 } }}>
        <SpectrumPlot points={points.map(({ x, y }) => ({ wavelengthNm: x, signalValue: y }))} xUnit={xUnit} yUnit={yUnit} highlight={highlight} />
      </Box>
    </Box>;
  },
};

interface WorkspaceView {
  runtime: AcquisitionConsole;
  dense: boolean;
  visible: boolean;
  editorFocusRequest?: number;
  openDocument: (document: WorkbenchDocument) => void;
}

interface WorkbenchDocument extends DocumentDescriptor {
  title: string;
  navigationKey: string;
  render(view: WorkspaceView): ReactNode;
  renderExplorer?(): ReactNode;
  session?: DocumentSession;
}

function acquisitionDocument(
  row: AcquisitionRecord,
  onOpenMethodRevision?: (revision: MethodRevisionLinkRef) => void,
  onOpenRecovery?: () => void,
): WorkbenchDocument {
  return {
    key: `acquisition:${row.acquisitionId}`,
    title: acquisitionTitle(row),
    navigationKey: 'history',
    render: ({ runtime }) => (
      <AcquisitionWorkspace
        runtime={runtime}
        acquisitionId={row.acquisitionId}
        onOpenMethodRevision={onOpenMethodRevision}
        onOpenRecovery={onOpenRecovery}
      />
    ),
  };
}

function HistoryDocument({
  runtime,
  openDocument,
  dense,
  visible,
  onOpenMethodRevision,
  onOpenRecovery,
}: WorkspaceView & {
  onOpenMethodRevision?: (revision: MethodRevisionLinkRef) => void;
  onOpenRecovery?: () => void;
}) {
  const openAcquisition = useCallback(
    (row: AcquisitionRecord) => openDocument(acquisitionDocument(row, onOpenMethodRevision, onOpenRecovery)),
    [openDocument, onOpenMethodRevision, onOpenRecovery],
  );
  return <HistoryWorkspace runtime={runtime} open={openAcquisition} dense={dense} visible={visible} />;
}

export const liveDocuments = {
  measurement: {
    key: 'measurement',
    get title() { return i18n.t('shell:nav.documents.measurement'); },
    navigationKey: 'measurement',
    render: ({ runtime }) => <MeasurementWorkspace runtime={runtime} />,
  },
  instruments: {
    key: 'instruments',
    get title() { return i18n.t('shell:nav.documents.instruments'); },
    navigationKey: 'instruments',
    render: ({ runtime }) => <InstrumentsWorkspace api={runtime.api.instruments}
      selection={runtime.systemStatus?.instrumentSelection} instruments={runtime.registeredInstruments}
      instrumentLinkState={runtime.systemStatus?.deviceHostReadiness.instrumentLinkState}
      statusInstrumentId={runtime.systemStatus?.instrumentId}
      canAcceptNewWork={runtime.systemStatus?.canAcceptNewWork}
      onInstrumentsChanged={runtime.setRegisteredInstruments} onSelectionChanged={runtime.resync} />,
  },
  history: {
    key: 'history',
    get title() { return i18n.t('shell:nav.documents.history'); },
    navigationKey: 'history',
    render: (view) => <HistoryDocument {...view} />,
  },
  recovery: {
    key: 'recovery',
    get title() { return i18n.t('shell:nav.documents.recovery'); },
    navigationKey: 'recovery',
    render: ({ runtime }) => <RecoveryWorkspace runtime={runtime} />,
  },
} satisfies Record<string, WorkbenchDocument>;

function createWorkbenchComposition(
  offlineWorkflow: boolean,
  methodApiClient?: MethodApiClient,
) {
  const query = createWorkbenchQueryClient();
  const methodsClient = methodApiClient ?? createMethodApiClient();

  function openRevision(revision: MethodRevisionLinkRef) {
    const key = `method-revision:${revision.revisionId}`;
    const existing = documents.getState().documents.find((doc) => doc.key === key);
    if (existing) {
      documents.getState().open(existing);
      return;
    }
    documents.getState().open({
      key,
      title: `${revision.methodName} · V${revision.revisionNumber}`,
      navigationKey: 'methods',
      readOnly: true,
      render: () => <MethodRevisionDocument revisionId={revision.revisionId} api={methodsClient} />,
    });
  }

  function openRecovery() {
    documents.getState().open(liveDocuments.recovery);
  }

  const measurementDocument: WorkbenchDocument = {
    key: 'measurement',
    title: i18n.t('shell:nav.documents.measurement'),
    navigationKey: 'measurement',
    render: ({ runtime }) => (
      <MeasurementWorkspace
        runtime={runtime}
        listMethodRevisions={methodsClient.listRevisions}
        onOpenMethodRevision={openRevision}
        onOpenRecovery={openRecovery}
      />
    ),
  };

  const historyDocument: WorkbenchDocument = {
    key: 'history',
    title: i18n.t('shell:nav.documents.history'),
    navigationKey: 'history',
    render: (view) => (
      <HistoryDocument
        {...view}
        onOpenMethodRevision={openRevision}
        onOpenRecovery={openRecovery}
      />
    ),
  };

  const baseWorkflowClient = offlineWorkflow ? undefined : createWorkflowClient();
  const workflowClient = baseWorkflowClient
    ? {
        ...baseWorkflowClient,
        listMethodRevisions: methodsClient.listRevisions,
      }
    : undefined;
  const workflow = createWorkflowDocument(workflowClient);
  const workflowDesigner: WorkbenchDocument = {
    key: 'workflow-designer', title: i18n.t('shell:nav.documents.workflowDesigner'), navigationKey: 'workflow-designer',
    session: workflow.session,
    render: ({ visible }) => <WorkflowDesigner document={workflow} visible={visible} />,
    renderExplorer: () => <WorkflowExplorer document={workflow} />,
  };
  const documents = createDocumentStore<WorkbenchDocument>(offlineWorkflow ? workflowDesigner : measurementDocument);

  // Tabs opened for new methods keep their key after the first save; map methodId back to that tab.
  const persistedMethodKeys = new Map<string, string>();
  let newMethodSeq = 0;

  function findOpenMethod(methodId: string) {
    const keys = [`method:${methodId}`, persistedMethodKeys.get(methodId)];
    return documents.getState().documents.find((doc) => keys.includes(doc.key));
  }

  async function checkArchiveSession(methodId: string) {
    await findOpenMethod(methodId)?.session?.commitPendingEdit();
    return findOpenMethod(methodId)?.session?.closeState() ?? 'clean';
  }

  async function handleMethodArchived(methodId: string) {
    workflow.markMethodArchived(methodId);
    void workflow.refreshCatalogs();
    await query.cancelQueries({ queryKey: measurementMethodRevisionsKey });
    query.setQueryData<PublishedMethodRevisionSummary[]>(measurementMethodRevisionsKey, revisions =>
      revisions?.map(revision => revision.methodId === methodId ? { ...revision, isArchived: true } : revision));
    void query.invalidateQueries({ queryKey: measurementMethodRevisionsKey });

    if (await checkArchiveSession(methodId) !== 'clean') return;
    const existing = findOpenMethod(methodId);
    if (!existing?.session || existing.session.closeState() !== 'clean') return;
    existing.session.release();
    documents.getState().close(existing.key);
  }

  function openMethod(method: { methodId: string; name: string }, activate: WorkspaceView['openDocument']) {
    const existing = findOpenMethod(method.methodId);
    if (existing) {
      activate(existing);
      return;
    }
    openMethodEditor(`method:${method.methodId}`, method.name, method.methodId);
  }

  function openNewMethod(draft: NewMethodDraft) {
    newMethodSeq += 1;
    openMethodEditor(`method:new-${newMethodSeq}`, draft.name, draft);
  }

  function openMethodEditor(key: string, title: string, target: string | NewMethodDraft) {
    const controller = createMethodEditorController(
      target,
      methodsClient,
      ({ title, dirty }) => {
        documents.getState().updateTitle(key, title);
        documents.getState().setDirty(key, dirty);
      },
      () => {
        const id = controller.store.getState().methodId;
        if (persistedMethodKeys.get(id) === key) persistedMethodKeys.delete(id);
      },
      (saved) => {
        persistedMethodKeys.set(saved.methodId, key);
        void query.invalidateQueries({ queryKey: methodFoldersKey });
      },
      () => { void query.invalidateQueries({ queryKey: methodsListKey }); },
    );
    documents.getState().open({
      key,
      title,
      navigationKey: 'methods',
      dirty: false,
      session: controller.session,
      render: ({ runtime, visible, editorFocusRequest, openDocument }) => (
        <MethodEditorWorkspace
          controller={controller}
          previewPorts={recordedSpectrumPreviewPorts}
          methodFolderApi={methodsClient}
          onBackToLibrary={() => openDocument(methodsLibrary)}
          onRestartClone={() => {
            void query.invalidateQueries({ queryKey: methodsListKey });
            openDocument(methodsLibrary);
          }}
          visible={visible}
          editorFocusRequest={editorFocusRequest}
          instrumentId={runtime.systemStatus?.instrumentId}
          instrumentReadiness={{
            serverReachable: runtime.serverReachable,
            canAcceptNewWork: runtime.systemStatus?.canAcceptNewWork,
            linkState: runtime.systemStatus?.deviceHostReadiness.instrumentLinkState,
            canExecuteNewScan: runtime.systemStatus?.deviceHostReadiness.canExecuteNewScan,
          }}
          onAutoZero={runtime.api.instruments?.autoZero}
          onStartAcquisition={runtime.api.startAcquisition}
          onOpenRevision={openRevision}
          onOpenMethod={(method) => openMethod(method, openDocument)}
        />
      ),
    });
  }

  const methodsLibrary: WorkbenchDocument = {
    key: 'methods',
    title: i18n.t('shell:nav.documents.methods'),
    navigationKey: 'methods',
    render: ({ dense, openDocument }) => (
      <MethodLibraryWorkspace
        api={methodsClient}
        dense={dense}
        onOpenMethod={(method) => openMethod(method, openDocument)}
        onNewMethod={openNewMethod}
        checkArchiveSession={checkArchiveSession}
        onMethodArchived={handleMethodArchived}
      />
    ),
  };

  const runClient = createWorkflowRunClient();
  const workflowRuns: WorkbenchDocument = {
    key: 'workflow-runs', title: i18n.t('shell:nav.documents.workflowRuns'), navigationKey: 'workflow-runs',
    render: ({ openDocument }) => <WorkflowRuns client={runClient} open={(run) => openDocument({
      key: 'workflow-run:' + run.runId,
      title: i18n.t('shell:nav.documents.workflowRunTitle', { sample: run.sample.name }),
      navigationKey: 'workflow-runs',
      render: () => <WorkflowRunDetails client={runClient} runId={run.runId} />,
    })} />,
  };
  const designerEntry = {
    document: workflowDesigner,
    icon: Workflow,
    accessibleName: i18n.t('shell:nav.openItem', { title: workflowDesigner.title }),
  };
  const navigationGroups = offlineWorkflow
    ? [{ id: 'workflow', title: i18n.t('shell:nav.groups.workflow'), items: [designerEntry] }]
    : [
        {
          id: 'laboratory',
          title: i18n.t('shell:nav.groups.laboratory'),
          items: [
            { document: measurementDocument, icon: LineChart, accessibleName: i18n.t('shell:nav.openItem', { title: measurementDocument.title }) },
            { document: historyDocument, icon: History, accessibleName: i18n.t('shell:nav.openItem', { title: historyDocument.title }) },
            { document: methodsLibrary, icon: FlaskConical, accessibleName: i18n.t('shell:nav.openItem', { title: methodsLibrary.title }) },
          ],
        },
        {
          id: 'workflow',
          title: i18n.t('shell:nav.groups.workflow'),
          items: [
            { document: workflowRuns, icon: PlayCircle, accessibleName: i18n.t('shell:nav.openItem', { title: workflowRuns.title }) },
            designerEntry,
          ],
        },
        {
          id: 'system',
          title: i18n.t('shell:nav.groups.system'),
          items: [
            { document: liveDocuments.recovery, icon: ShieldCheck, accessibleName: i18n.t('shell:nav.openItem', { title: liveDocuments.recovery.title }) },
            { document: liveDocuments.instruments, icon: Cpu, accessibleName: i18n.t('shell:nav.openItem', { title: liveDocuments.instruments.title }) },
          ],
        },
      ];
  return {
    query,
    documents,
    workflowDesigner,
    navigationGroups,
    navigation: navigationGroups.flatMap((group) => group.items),
  };
}

export type WorkbenchProps = AcquisitionClients & {
  methods?: MethodApiClient;
  offlineWorkflow?: boolean;
};

export function useWorkbenchComposition(
  offlineWorkflow: boolean,
  clients: AcquisitionClients & { methods?: MethodApiClient },
) {
  const [composition] = useState(() => createWorkbenchComposition(offlineWorkflow, clients.methods));
  const runtime = useAcquisitionConsole(clients, { enabled: !offlineWorkflow });
  const { api, setRegisteredInstruments } = runtime;

  useEffect(() => {
    if (offlineWorkflow || !api.instruments) return;
    let disposed = false;
    void api.instruments.list().then((items) => { if (!disposed) setRegisteredInstruments(items); }).catch(() => {
      // The instrument workspace reports the GET error when the user opens it.
    });
    return () => { disposed = true; };
  }, [api, setRegisteredInstruments, offlineWorkflow]);

  return { ...composition, runtime };
}
