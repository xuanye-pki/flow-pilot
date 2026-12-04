import type { Edge, Node } from '@xyflow/react';
import { createStore } from 'zustand/vanilla';
import type { DocumentSession } from '../../../workbench/sessions/useDocumentSessions';
import { chiantiDefinition, makeNode, type NodeTypeId, type WorkflowBinding, type WorkflowNode } from './workflowSchema';

export type CanvasNode = Node<{ step: WorkflowNode }, 'step'>;
type WorkflowDraft = { title: string; nodes: CanvasNode[]; edges: Edge[]; bindings: WorkflowBinding[] };
type EditorState = WorkflowDraft & { saved: WorkflowDraft; tab: number };

const initialPositions = [{ x: 0, y: 0 }, { x: 236, y: 0 }, { x: 236, y: 140 }, { x: 472, y: 140 }];

function snapshot({ title, nodes, edges, bindings }: WorkflowDraft): WorkflowDraft {
  return {
    title, bindings,
    nodes: nodes.map(({ id, type, position, data, ariaLabel }) => ({ id, type, position, data, ariaLabel })),
    edges: edges.map(({ id, source, target }) => ({ id, source, target })),
  };
}

export function createWorkflowDocument() {
  const initial: WorkflowDraft = {
    title: chiantiDefinition.title, edges: chiantiDefinition.edges, bindings: chiantiDefinition.bindings,
    nodes: chiantiDefinition.nodes.map((step, index) => ({
      id: step.id, type: 'step', position: initialPositions[index], data: { step },
      ariaLabel: step.title, selected: step.id === 'scan',
    })),
  };
  const store = createStore<EditorState>()(() => ({ ...initial, saved: snapshot(initial), tab: 0 }));
  const session: DocumentSession = {
    commitPendingEdit: () => undefined,
    closeState: () => {
      const state = store.getState();
      return JSON.stringify(snapshot(state)) === JSON.stringify(state.saved) ? 'clean' : 'dirty';
    },
    async save() {
      store.setState((state) => ({ saved: snapshot(state) }));
      return true;
    },
    release() {
      store.setState(({ saved }) => ({
        ...saved, tab: 0,
        nodes: saved.nodes.map((node) => ({ ...node, selected: node.id === 'scan' })),
      }));
    },
  };

  function showDefinition() {
    store.setState(({ nodes }) => ({ tab: 0, nodes: nodes.map((node) => node.selected ? { ...node, selected: false } : node) }));
  }

  function addNode(typeId: NodeTypeId) {
    const step = makeNode(typeId);
    store.setState(({ nodes }) => ({
      tab: 0,
      nodes: [
        ...nodes.map((node) => node.selected ? { ...node, selected: false } : node),
        { id: step.id, type: 'step', data: { step }, selected: true, ariaLabel: step.title,
          position: { x: 0, y: Math.max(0, ...nodes.filter((node) => node.position.x === 0).map((node) => node.position.y + 108)) } },
      ],
    }));
  }

  return { store, session, showDefinition, addNode };
}

export type WorkflowDocument = ReturnType<typeof createWorkflowDocument>;
