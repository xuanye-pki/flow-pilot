import { lazy, useCallback, useEffect, useState, type ReactNode } from 'react';
import DeveloperBoardOutlinedIcon from '@mui/icons-material/DeveloperBoardOutlined';
import FolderOpenOutlinedIcon from '@mui/icons-material/FolderOpenOutlined';
import HistoryIcon from '@mui/icons-material/History';
import SettingsInputComponentOutlinedIcon from '@mui/icons-material/SettingsInputComponentOutlined';
import ShowChartIcon from '@mui/icons-material/ShowChart';
import PlayCircleOutlinedIcon from '@mui/icons-material/PlayCircleOutlined';
import { createWorkbenchQueryClient } from '../infrastructure/query/queryClient';
import { InstrumentsWorkspace } from '../features/instruments/InstrumentsWorkspace';
import {
  AcquisitionWorkspace, acquisitionTitle, MeasurementWorkspace, RecoveryWorkspace, type AcquisitionConsole,
} from '../features/measurement/AcquisitionWorkspaces';
import type { MethodRevisionLinkRef } from '../features/measurement/AcquisitionDetailPanel';
import type { AcquisitionRecord } from '../features/measurement/acquisitionTypes';
import { createMockRuntime, mockTaskIds } from '../features/measurement/mockMeasurement';
import { useAcquisitionConsole, type AcquisitionClients } from '../features/measurement/useAcquisitionConsole';
import { createMethodApiClient, type MethodApiClient } from '../features/methods/methodApi';
import { createMethodEditorController, type NewMethodDraft } from '../features/methods/methodEditorStore';
import { MethodEditorWorkspace } from '../features/methods/MethodEditorWorkspace';
import { MethodLibraryWorkspace } from '../features/methods/MethodLibraryWorkspace';
import { MethodRevisionDocument } from '../features/methods/MethodRevisionDocument';
import { createWorkflowClient } from '../features/workflows/designer/workflowClient';
import { createWorkflowDocument } from '../features/workflows/designer/workflowDocument';
import { createWorkflowRunClient } from '../features/workflows/runs/workflowRunClient';
import { createDocumentStore, type DocumentDescriptor } from '../workbench/documents';
import type { DocumentSession } from '../workbench/sessions/useDocumentSessions';

const HistoryWorkspace = lazy(async () => ({ default: (await import('../features/measurement/HistoryWorkspace')).HistoryWorkspace }));
const MeasurementMock = lazy(async () => ({ default: (await import('../features/measurement/MeasurementMock')).MeasurementMock }));
const WorkflowDesigner = lazy(async () => ({ default: (await import('../features/workflows/designer/WorkflowDesignerDemo')).WorkflowDesigner }));
const WorkflowExplorer = lazy(async () => ({ default: (await import('../features/workflows/designer/WorkflowDesignerDemo')).WorkflowExplorer }));
const WorkflowRuns = lazy(async () => ({ default: (await import('../features/workflows/runs/WorkflowRuns')).WorkflowRuns }));
const WorkflowRunDetails = lazy(async () => ({ default: (await import('../features/workflows/runs/WorkflowRuns')).WorkflowRunDetails }));

interface WorkspaceView {
  runtime: AcquisitionConsole;
  dense: boolean;
  visible: boolean;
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
    key: 'measurement', title: '独立测量', navigationKey: 'measurement',
    render: ({ runtime }) => <MeasurementWorkspace runtime={runtime} />,
  },
  instruments: {
    key: 'instruments', title: '仪器管理', navigationKey: 'instruments',
    render: ({ runtime }) => <InstrumentsWorkspace api={runtime.api.instruments}
      selection={runtime.systemStatus?.instrumentSelection} instruments={runtime.registeredInstruments}
      instrumentLinkState={runtime.systemStatus?.deviceHostReadiness.instrumentLinkState}
      statusInstrumentId={runtime.systemStatus?.instrumentId}
      canAcceptNewWork={runtime.systemStatus?.canAcceptNewWork}
      onInstrumentsChanged={runtime.setRegisteredInstruments} onSelectionChanged={runtime.resync} />,
  },
  history: {
    key: 'history', title: '采集历史', navigationKey: 'history',
    render: (view) => <HistoryDocument {...view} />,
  },
  recovery: {
    key: 'recovery', title: '状态与恢复', navigationKey: 'recovery',
    render: ({ runtime }) => <RecoveryWorkspace runtime={runtime} />,
  },
} satisfies Record<string, WorkbenchDocument>;

const liveNavigation = [
  { document: liveDocuments.measurement, icon: ShowChartIcon },
  { document: liveDocuments.history, icon: HistoryIcon },
  { document: liveDocuments.instruments, icon: DeveloperBoardOutlinedIcon },
  { document: liveDocuments.recovery, icon: SettingsInputComponentOutlinedIcon },
];

function createWorkbenchComposition(
  simulationOnly: boolean,
  openWorkflow: boolean,
  methodApiClient?: MethodApiClient,
) {
  const query = createWorkbenchQueryClient();
  const demo = createMockRuntime(query);
  const demoNavigation = mockTaskIds.map((taskId) => {
    const key = `mock:${taskId}`;
    return {
      key,
      title: taskId,
      open: (): WorkbenchDocument => ({
        key,
        title: taskId,
        navigationKey: key,
        session: demo.openDocumentSession(taskId),
        render: ({ dense, visible }) => <MeasurementMock runtime={demo} taskId={taskId} dense={dense} visible={visible} />,
      }),
    };
  });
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
    title: '独立测量',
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
    title: '采集历史',
    navigationKey: 'history',
    render: (view) => (
      <HistoryDocument
        {...view}
        onOpenMethodRevision={openRevision}
        onOpenRecovery={openRecovery}
      />
    ),
  };

  const documents = createDocumentStore<WorkbenchDocument>(simulationOnly ? demoNavigation[0].open() : measurementDocument);

  // Tabs opened for new methods keep their key after the first save; map methodId back to that tab.
  const persistedMethodKeys = new Map<string, string>();
  let newMethodSeq = 0;

  function openMethod(method: { methodId: string; name: string }) {
    const keys = [`method:${method.methodId}`, persistedMethodKeys.get(method.methodId)];
    const existing = documents.getState().documents.find((doc) => keys.includes(doc.key));
    if (existing) {
      documents.getState().open(existing);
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
      undefined,
      (saved) => persistedMethodKeys.set(saved.methodId, key),
    );
    documents.getState().open({
      key,
      title,
      navigationKey: 'methods',
      dirty: false,
      session: controller.session,
      render: ({ runtime, visible }) => (
        <MethodEditorWorkspace
          controller={controller}
          visible={visible}
          instrumentReadiness={{
            serverReachable: runtime.serverReachable,
            canAcceptNewWork: runtime.systemStatus?.canAcceptNewWork,
            linkState: runtime.systemStatus?.deviceHostReadiness.instrumentLinkState,
            canExecuteNewScan: runtime.systemStatus?.deviceHostReadiness.canExecuteNewScan,
          }}
          onOpenRevision={openRevision}
          onOpenMethod={openMethod}
        />
      ),
    });
  }

  const methodsLibrary: WorkbenchDocument = {
    key: 'methods',
    title: '方法库',
    navigationKey: 'methods',
    render: ({ dense }) => (
      <MethodLibraryWorkspace
        api={methodsClient}
        dense={dense}
        onOpenMethod={openMethod}
        onNewMethod={openNewMethod}
      />
    ),
  };

  const workflow = createWorkflowDocument(simulationOnly ? undefined : createWorkflowClient());
  const workflowDesigner: WorkbenchDocument = {
    key: 'workflow-designer', title: '工作流设计器', navigationKey: 'workflow-designer',
    session: workflow.session,
    render: () => <WorkflowDesigner document={workflow} />,
    renderExplorer: () => <WorkflowExplorer document={workflow} />,
  };
  if (openWorkflow) documents.getState().open(workflowDesigner);
  const runClient = createWorkflowRunClient();
  const workflowRuns: WorkbenchDocument = {
    key: 'workflow-runs', title: '工作流运行', navigationKey: 'workflow-runs',
    render: ({ openDocument }) => <WorkflowRuns client={runClient} open={(run) => openDocument({
      key: 'workflow-run:' + run.runId,
      title: '运行 · ' + run.sample.name,
      navigationKey: 'workflow-runs',
      render: () => <WorkflowRunDetails client={runClient} runId={run.runId} />,
    })} />,
  };
  return {
    query, documents, demoNavigation, workflowDesigner,
    liveNavigation: [
      { document: measurementDocument, icon: ShowChartIcon },
      { document: historyDocument, icon: HistoryIcon },
      { document: methodsLibrary, icon: FolderOpenOutlinedIcon },
      liveNavigation[2],
      liveNavigation[3],
      { document: workflowRuns, icon: PlayCircleOutlinedIcon },
    ],
  };
}

export type WorkbenchProps = AcquisitionClients & {
  methods?: MethodApiClient;
  simulationOnly?: boolean;
  openWorkflow?: boolean;
};

export function useWorkbenchComposition(
  simulationOnly: boolean,
  openWorkflow: boolean,
  clients: AcquisitionClients & { methods?: MethodApiClient },
) {
  const [composition] = useState(() => createWorkbenchComposition(simulationOnly, openWorkflow, clients.methods));
  const runtime = useAcquisitionConsole(clients, { enabled: !simulationOnly });
  const { api, setRegisteredInstruments } = runtime;

  useEffect(() => {
    if (simulationOnly || !api.instruments) return;
    let disposed = false;
    void api.instruments.list().then((items) => { if (!disposed) setRegisteredInstruments(items); }).catch(() => {
      // The instrument workspace reports the GET error when the user opens it.
    });
    return () => { disposed = true; };
  }, [api, setRegisteredInstruments, simulationOnly]);

  return { ...composition, runtime };
}
