import type { Edge, Node } from '@xyflow/react';
import { createStore } from 'zustand/vanilla';
import type { DocumentSession } from '../../../workbench/sessions/useDocumentSessions';
import { i18n } from '../../../shared/i18n';
import {
  WorkflowCommandError,
  type MethodRevisionSummary,
  type PublishedProcessingConfigSummary,
  type WorkflowClient,
  type WorkflowContent,
  type WorkflowIssue,
  type WorkflowRevisionSummary,
} from './workflowClient';
import {
  canConnect,
  chiantiDefinition,
  insertAfter,
  linearOrder,
  makeNode,
  type NodeTypeId,
  type WorkflowBinding,
  type WorkflowDefinition,
  type WorkflowNode,
} from './workflowSchema';

export type CanvasNode = Node<{ step: WorkflowNode }, 'step'>;
type CanvasContent = { title: string; nodes: CanvasNode[]; edges: Edge[]; bindings: WorkflowBinding[] };
type EditorState = CanvasContent & {
  saved: WorkflowContent;
  version: number;
  latestRevision: WorkflowRevisionSummary | null;
  methodRevisions: MethodRevisionSummary[];
  processingConfigs: PublishedProcessingConfigSummary[];
  tab: number;
  loadState: 'idle' | 'loading' | 'error' | 'ready';
  busy: 'save' | 'validate' | 'publish' | null;
  error: string;
  validation: { definitionKey: string; issues: WorkflowIssue[] } | null;
};

const initialDraft: WorkflowContent = {
  definition: chiantiDefinition,
  positions: {
    prepare: { x: 0, y: 0 }, scan: { x: 236, y: 0 }, colour: { x: 236, y: 140 }, register: { x: 472, y: 140 },
  },
};

function toCanvas({ definition, positions }: WorkflowContent): CanvasContent {
  return {
    title: definition.title,
    edges: definition.edges,
    bindings: definition.bindings,
    nodes: definition.nodes.map((step) => ({
      id: step.id,
      type: 'step',
      position: positions[step.id] ?? { x: 0, y: 0 },
      data: { step },
      ariaLabel: step.title,
      selected: step.id === 'scan',
    })),
  };
}

export function workflowContent({ title, nodes, edges, bindings }: CanvasContent): WorkflowContent {
  return {
    definition: {
      schemaVersion: 1,
      definitionId: chiantiDefinition.definitionId,
      title,
      nodes: nodes.map((node) => node.data.step),
      edges: edges.map(({ id, source, target }) => ({ id, source, target })),
      bindings: bindings.map(({ from, to }) => ({
        from: { nodeId: from.nodeId, portId: from.portId },
        to: { nodeId: to.nodeId, portId: to.portId },
      })),
    },
    positions: Object.fromEntries(nodes.map(({ id, position }) => [id, { x: position.x, y: position.y }])),
  };
}

function isDirty(state: EditorState) {
  const current = workflowContent(state);
  return JSON.stringify(current) !== JSON.stringify(state.saved);
}

export function createWorkflowDocument(client?: WorkflowClient) {
  const initial = toCanvas(initialDraft);
  const store = createStore<EditorState>()(() => ({
    ...initial,
    saved: workflowContent(initial),
    version: 1,
    latestRevision: null,
    methodRevisions: [],
    processingConfigs: [],
    tab: 0,
    loadState: client ? 'idle' : 'ready',
    busy: null,
    error: '',
    validation: null,
  }));

  const confirmedArchives = new Set<string>();
  const applyConfirmedArchives = (revisions: MethodRevisionSummary[]) =>
    revisions.map(revision => confirmedArchives.has(revision.methodId) ? { ...revision, isArchived: true } : revision);

  function markMethodArchived(methodId: string) {
    confirmedArchives.add(methodId);
    store.setState(({ methodRevisions }) => ({ methodRevisions: applyConfirmedArchives(methodRevisions) }));
  }

  async function legacyConfigs(nodes: CanvasNode[]) {
    if (!client || !nodes.some(({ data: { step } }) =>
      step.typeId === 'processing.scientific' && 'configId' in step.config)) return [];
    return client.listProcessingConfigs().catch(() => store.getState().processingConfigs);
  }

  async function refreshCatalogs() {
    if (!client || store.getState().loadState !== 'ready') return;
    const [methodRevisions, processingConfigs] = await Promise.all([
      client.listMethodRevisions().catch(() => store.getState().methodRevisions),
      legacyConfigs(store.getState().nodes),
    ]);
    store.setState({ methodRevisions: applyConfirmedArchives(methodRevisions), processingConfigs });
  }

  async function load() {
    const { loadState } = store.getState();
    if (!client || loadState === 'loading' || loadState === 'ready') return;
    store.setState({ loadState: 'loading', error: '' });
    try {
      const [{ result, canvas, processingConfigs }, methodRevisions] = await Promise.all([
        client.getDraft().then(async result => {
          const canvas = toCanvas(result);
          return { result, canvas, processingConfigs: await legacyConfigs(canvas.nodes) };
        }),
        client.listMethodRevisions().catch(() => [] as MethodRevisionSummary[]),
      ]);
      store.setState({
        ...canvas,
        saved: workflowContent(canvas),
        version: result.version,
        latestRevision: result.latestRevision,
        methodRevisions: applyConfirmedArchives(methodRevisions),
        processingConfigs,
        loadState: 'ready',
      });
    } catch {
      store.setState({ loadState: 'error', error: i18n.t('workflows:document.loadError') });
    }
  }

  function showError(error: unknown, fallback: string, definitionKey: string) {
    if (error instanceof WorkflowCommandError) {
      store.setState({ error: error.message });
      if (error.issues.length > 0) store.setState({ validation: { definitionKey, issues: error.issues }, tab: 2 });
      return;
    }
    store.setState({ error: fallback });
  }

  const session: DocumentSession = {
    commitPendingEdit: () => undefined,
    closeState: () => {
      const state = store.getState();
      if (state.busy || state.loadState === 'loading') return 'saving';
      return state.loadState === 'ready' && isDirty(state) ? 'dirty' : 'clean';
    },
    async save() {
      const state = store.getState();
      if (state.loadState !== 'ready' || state.busy) return false;
      if (!isDirty(state)) return true;
      const content = workflowContent(state);
      store.setState({ busy: 'save', error: '' });
      try {
        const result = await client?.saveDraft(content, state.version);
        store.setState({ saved: content, version: result?.version ?? state.version + 1, latestRevision: result?.latestRevision ?? null });
        return !isDirty(store.getState());
      } catch (error) {
        showError(error, i18n.t('workflows:document.saveError'), JSON.stringify(content.definition));
        return false;
      } finally {
        store.setState({ busy: null });
      }
    },
    release() {
      store.setState(({ saved }) => ({
        ...toCanvas(saved), tab: 0, loadState: client ? 'idle' : 'ready', error: '', validation: null,
      }));
    },
  };

  async function validate() {
    const state = store.getState();
    if (state.loadState !== 'ready' || state.busy) return;
    store.setState({ tab: 2, error: '' });
    if (!client) return;
    const { definition } = workflowContent(state);
    const definitionKey = JSON.stringify(definition);
    store.setState({ busy: 'validate', validation: null });
    try {
      const { issues } = await client.validate(definition);
      store.setState({ validation: { definitionKey, issues } });
    } catch (error) {
      if (error instanceof WorkflowCommandError && error.issues.length > 0) {
        store.setState({ validation: { definitionKey, issues: error.issues } });
      } else {
        showError(error, i18n.t('workflows:document.validateError'), definitionKey);
      }
    } finally {
      store.setState({ busy: null });
    }
  }

  async function checkDefinition(definition: WorkflowDefinition) {
    try {
      return client ? (await client.validate(definition)).issues : [];
    } catch (error) {
      if (error instanceof WorkflowCommandError && error.issues.length) return error.issues;
      throw error;
    }
  }

  function applyFormula(step: WorkflowNode) {
    store.setState(({ nodes }) => ({ nodes: nodes.map(node => node.id === step.id ? { ...node, data: { step } } : node) }));
    if (!client) return;
    const { definition } = workflowContent(store.getState());
    const definitionKey = JSON.stringify(definition);
    void checkDefinition(definition).then(issues => {
      const current = store.getState();
      if (!current.busy && JSON.stringify(workflowContent(current).definition) === definitionKey) {
        store.setState({ validation: { definitionKey, issues } });
      }
    }, () => { /* Keep explicit validation available when the preview request fails. */ });
  }

  async function publish() {
    const state = store.getState();
    if (!client || state.loadState !== 'ready' || state.busy || isDirty(state)) return;
    const definitionKey = JSON.stringify(state.saved.definition);
    store.setState({ busy: 'publish', error: '' });
    try {
      const latestRevision = await client.publish(state.version);
      store.setState({ latestRevision, validation: { definitionKey, issues: [] } });
    } catch (error) {
      showError(error, i18n.t('workflows:document.publishError'), definitionKey);
    } finally {
      store.setState({ busy: null });
    }
  }

  function showDefinition() {
    store.setState(({ nodes, edges }) => ({
      tab: 0,
      nodes: nodes.map((node) => node.selected ? { ...node, selected: false } : node),
      edges: edges.map((edge) => edge.selected ? { ...edge, selected: false } : edge),
    }));
  }

  function addNode(typeId: NodeTypeId) {
    const { loadState } = store.getState();
    if (loadState !== 'ready') return;
    const step = makeNode(typeId);
    store.setState(({ nodes, edges }) => ({
      tab: 0,
      nodes: [
        ...nodes.map((node) => node.selected ? { ...node, selected: false } : node),
        { id: step.id, type: 'step', data: { step }, selected: true, ariaLabel: step.title,
          position: { x: 0, y: Math.max(0, ...nodes.filter((node) => node.position.x === 0).map((node) => node.position.y + 108)) } },
      ],
      edges: edges.map((edge) => edge.selected ? { ...edge, selected: false } : edge),
    }));
  }

  function setControlNext(sourceId: string, targetId: string) {
    store.setState(({ edges }) => {
      const withoutOutgoing = edges.filter((edge) => edge.source !== sourceId);
      if (!targetId) return { edges: withoutOutgoing };
      if (!canConnect(withoutOutgoing, sourceId, targetId)) return {};
      return { edges: [...withoutOutgoing, { id: crypto.randomUUID(), source: sourceId, target: targetId }] };
    });
  }

  function disconnectIncoming(nodeId: string) {
    store.setState(({ edges }) => ({
      edges: edges.filter((edge) => edge.target !== nodeId),
    }));
  }

  function removeEdge(edgeId: string) {
    store.setState(({ edges }) => ({
      edges: edges.filter((edge) => edge.id !== edgeId),
    }));
  }

  function insertNodeAfter(nodeId: string, afterNodeId: string) {
    store.setState(({ edges }) => {
      const updated = insertAfter(
        edges.map(({ id, source, target }) => ({ id, source, target })),
        nodeId,
        afterNodeId,
      );
      return updated ? { edges: updated } : {};
    });
  }

  function reorderNode(nodeId: string, delta: -1 | 1) {
    const state = store.getState();
    const nodeMap = new Map(state.nodes.map((node) => [node.id, node.data.step]));
    const simpleEdges = state.edges.map(({ id, source, target }) => ({ id, source, target }));
    const order = linearOrder(nodeMap, simpleEdges);
    if (!order) return;
    const orderedIds = [...order.entries()].sort((a, b) => a[1] - b[1]).map(([id]) => id);
    const index = orderedIds.indexOf(nodeId);
    const swapIndex = index + delta;
    if (index < 0 || swapIndex < 0 || swapIndex >= orderedIds.length) return;
    [orderedIds[index], orderedIds[swapIndex]] = [orderedIds[swapIndex], orderedIds[index]];
    const rebuilt: Edge[] = [];
    for (let i = 0; i < orderedIds.length - 1; i++) {
      const source = orderedIds[i];
      const target = orderedIds[i + 1];
      const existing = state.edges.find((e) => e.source === source && e.target === target);
      rebuilt.push(existing ?? { id: `${source}-${target}`, source, target });
    }
    store.setState({ edges: rebuilt });
  }

  return {
    store,
    session,
    serverBacked: !!client,
    load,
    refreshCatalogs,
    markMethodArchived,
    validate,
    checkDefinition,
    applyFormula,
    publish,
    listRevisions: client?.listRevisions,
    getRevision: client?.getRevision,
    showDefinition,
    addNode,
    setControlNext,
    disconnectIncoming,
    removeEdge,
    insertNodeAfter,
    reorderNode,
  };
}

export type WorkflowDocument = ReturnType<typeof createWorkflowDocument>;
