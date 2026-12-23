import { describe, expect, it } from 'vitest';
import {
  canConnect, chiantiDefinition, insertAfter, linearOrder, makeNode, updateInputBinding, validateWorkflow,
  type WorkflowDefinition, type WorkflowNode,
} from './workflowSchema';

const rev1 = '11111111-1111-1111-1111-111111111101';

function configuredChianti(): WorkflowDefinition {
  const def = structuredClone(chiantiDefinition);
  const scan = def.nodes.find((node) => node.typeId === 'measurement.scan');
  if (scan && scan.typeId === 'measurement.scan') {
    scan.config.methodRevisionId = rev1;
  }
  return def;
}

describe('Workflow Schema v1 generic linear model', () => {
  it('creates incomplete inline processing steps without runtime values', () => {
    const def = configuredChianti();
    const node = makeNode('processing.scientific', 'colour');
    expect(node.config).toEqual({ spectrumName: 'Spectrum', numericVariables: [], steps: [] });
    def.nodes[2] = node;
    expect(validateWorkflow(def)).toContain('Register at least one result for "Scientific calculation".');
  });

  it('accepts the configured Chianti V1 definition independently of node array order', () => {
    const def = configuredChianti();
    expect(validateWorkflow({ ...def, nodes: [...def.nodes].reverse() })).toEqual([]);
  });

  it('requires methodRevisionId on measurement.scan and configId on processing.scientific', () => {
    expect(validateWorkflow(chiantiDefinition)).toContain('Select a published acquisition method revision for "Visible scan".');

    const def = configuredChianti();
    const proc = def.nodes.find((node) => node.typeId === 'processing.scientific');
    if (proc && proc.typeId === 'processing.scientific' && 'configId' in proc.config) {
      proc.config.configId = null;
    }
    expect(validateWorkflow(def)).toContain('Select a processing configuration for "Colour intensity calculation".');
  });

  it('allows a draft to reconnect but rejects branches, joins and cycles', () => {
    const { edges } = configuredChianti();
    expect(canConnect(edges, 'scan', 'register')).toBe(false);
    expect(canConnect(edges, 'register', 'colour')).toBe(false);
    expect(canConnect(edges, 'register', 'prepare')).toBe(false);
    expect(canConnect(edges, 'extra', 'extra')).toBe(false);
    expect(canConnect(edges.slice(0, 1), 'scan', 'colour')).toBe(true);
    expect(validateWorkflow({ ...configuredChianti(), edges: edges.slice(0, 2) }))
      .toContain('Control edges must connect all nodes into a single acyclic path.');
  });

  it('validates typed ports, cardinality, and upstream-only bindings', () => {
    const definition = configuredChianti();
    definition.bindings.shift();
    expect(validateWorkflow(definition)).toContain('Bind the input for "Colour intensity calculation".');

    definition.bindings.push({ from: { nodeId: 'prepare', portId: 'spectrum' }, to: { nodeId: 'colour', portId: 'spectrum' } });
    expect(validateWorkflow(definition)).toContain('Data bindings must reference existing, type-compatible output and input ports.');

    definition.bindings = configuredChianti().bindings;
    definition.edges = [
      { id: 'prepare-colour', source: 'prepare', target: 'colour' },
      { id: 'colour-scan', source: 'colour', target: 'scan' },
      { id: 'scan-register', source: 'scan', target: 'register' },
    ];
    expect(validateWorkflow(definition)).toEqual(['Data source for "Colour intensity calculation" must run before that step.']);
  });

  it('accepts workflows without preparation and multi-processing workflows with review before registration', () => {
    const direct: WorkflowDefinition = {
      schemaVersion: 1,
      definitionId: 'chianti-colour-analysis',
      title: 'Direct Scan',
      nodes: [
        { id: 'scan', title: 'Visible scan', typeId: 'measurement.scan', typeVersion: '1.0.0', config: { methodRevisionId: rev1 } },
        { id: 'colour', typeId: 'processing.scientific', typeVersion: '1.0.0', title: 'Scientific calculation',
          config: { spectrumName: 'Spectrum', numericVariables: [],
            steps: [{ name: 'A', expression: 'YVal(420)', unit: 'Abs', registerResult: true }] } },
        makeNode('result.register', 'register'),
      ],
      edges: [
        { id: 'e1', source: 'scan', target: 'colour' },
        { id: 'e2', source: 'colour', target: 'register' },
      ],
      bindings: [
        { from: { nodeId: 'scan', portId: 'spectrum' }, to: { nodeId: 'colour', portId: 'spectrum' } },
        { from: { nodeId: 'colour', portId: 'result' }, to: { nodeId: 'register', portId: 'results' } },
      ],
    };
    expect(validateWorkflow(direct)).toEqual([]);

    const multi: WorkflowDefinition = {
      ...configuredChianti(),
      nodes: [
        ...configuredChianti().nodes.slice(0, 3),
        { id: 'hue', title: 'Hue calculation', typeId: 'processing.scientific', typeVersion: '1.0.0', config: { configId: 'wine-hue/v1', pathlengthMm: 2 } },
        { id: 'review', title: 'Result review', typeId: 'manual.confirm', typeVersion: '1.0.0', config: { instruction: 'Review results.', role: 'review' } },
        makeNode('result.register', 'register'),
      ],
      edges: [
        { id: 'e1', source: 'prepare', target: 'scan' },
        { id: 'e2', source: 'scan', target: 'colour' },
        { id: 'e3', source: 'colour', target: 'hue' },
        { id: 'e4', source: 'hue', target: 'review' },
        { id: 'e5', source: 'review', target: 'register' },
      ],
      bindings: [
        { from: { nodeId: 'scan', portId: 'spectrum' }, to: { nodeId: 'colour', portId: 'spectrum' } },
        { from: { nodeId: 'scan', portId: 'spectrum' }, to: { nodeId: 'hue', portId: 'spectrum' } },
        { from: { nodeId: 'colour', portId: 'result' }, to: { nodeId: 'register', portId: 'results' } },
        { from: { nodeId: 'hue', portId: 'result' }, to: { nodeId: 'register', portId: 'results' } },
      ],
    };
    expect(validateWorkflow(multi)).toEqual([]);

    // Reject duplicate same-source binding on result.register
    const dupMulti = structuredClone(multi);
    dupMulti.bindings.push(dupMulti.bindings[2]);
    expect(validateWorkflow(dupMulti)).toContain('The same source cannot be bound multiple times to "Result registration".');

    // Reject review node with blank instruction
    const blankReview = structuredClone(multi);
    const reviewNode = blankReview.nodes.find((n) => n.id === 'review');
    if (reviewNode && reviewNode.typeId === 'manual.confirm') {
      reviewNode.config.instruction = '   ';
    }
    expect(validateWorkflow(blankReview)).toContain('Enter confirmation instructions for "Result review".');
  });

  it('rejects preparation after scan, review after registration, and multiple registration nodes', () => {
    const prepAfterScan = configuredChianti();
    prepAfterScan.edges = [
      { id: 'e1', source: 'scan', target: 'prepare' },
      { id: 'e2', source: 'prepare', target: 'colour' },
      { id: 'e3', source: 'colour', target: 'register' },
    ];
    expect(validateWorkflow(prepAfterScan)).toContain('Preparation confirmation "Preparation confirmation" must run before the visible scan.');

    const reviewAfterReg = configuredChianti();
    reviewAfterReg.nodes.push({
      id: 'review',
      title: 'Manual review',
      typeId: 'manual.confirm',
      typeVersion: '1.0.0',
      config: { instruction: 'Check', role: 'review' },
    });
    reviewAfterReg.edges.push({ id: 'e4', source: 'register', target: 'review' });
    expect(validateWorkflow(reviewAfterReg)).toContain('Manual review "Manual review" must run before result registration.');

    const twoRegs = configuredChianti();
    twoRegs.nodes.push(makeNode('result.register', 'register2'));
    twoRegs.edges.push({ id: 'e4', source: 'register', target: 'register2' });
    twoRegs.bindings.push({ from: { nodeId: 'colour', portId: 'result' }, to: { nodeId: 'register2', portId: 'results' } });
    expect(validateWorkflow(twoRegs)).toContain('Each linear workflow can include at most one result registration node.');

    const missingReg = configuredChianti();
    missingReg.nodes = missingReg.nodes.filter((n) => n.id !== 'register');
    missingReg.edges = missingReg.edges.filter((e) => e.target !== 'register');
    missingReg.bindings = missingReg.bindings.filter((b) => b.to.nodeId !== 'register');
    expect(validateWorkflow(missingReg)).toContain('Each linear workflow must include one result registration node.');

    const trailingStep = configuredChianti();
    trailingStep.nodes.push({
      id: 'scan2',
      title: 'Follow-up scan',
      typeId: 'measurement.scan',
      typeVersion: '1.0.0',
      config: { methodRevisionId: rev1 },
    });
    trailingStep.edges.push({ id: 'e4', source: 'register', target: 'scan2' });
    expect(validateWorkflow(trailingStep)).toContain('Result registration must be the last step in a linear workflow.');

    const reviewBeforeScan = configuredChianti();
    reviewBeforeScan.nodes.push({
      id: 'review',
      title: 'Manual review',
      typeId: 'manual.confirm',
      typeVersion: '1.0.0',
      config: { instruction: 'Check', role: 'review' },
    });
    reviewBeforeScan.edges[0].target = 'review';
    reviewBeforeScan.edges.push({ id: 'e4', source: 'review', target: 'scan' });
    expect(validateWorkflow(reviewBeforeScan)).toContain('Manual review "Manual review" must run after acquisition and scientific calculation.');

    const reviewBeforeProcessing = configuredChianti();
    reviewBeforeProcessing.nodes.push({
      id: 'review',
      title: 'Manual review',
      typeId: 'manual.confirm',
      typeVersion: '1.0.0',
      config: { instruction: 'Check', role: 'review' },
    });
    reviewBeforeProcessing.edges[1].target = 'review';
    reviewBeforeProcessing.edges.push({ id: 'e4', source: 'review', target: 'colour' });
    expect(validateWorkflow(reviewBeforeProcessing)).toContain('Manual review "Manual review" must run after acquisition and scientific calculation.');
  });

  it('inserts an unattached node after an existing node in the linear control path', () => {
    const def = configuredChianti();
    const hue: WorkflowNode = {
      id: 'hue',
      title: 'Hue calculation',
      typeId: 'processing.scientific',
      typeVersion: '1.0.0',
      config: { configId: 'wine-hue/v1', pathlengthMm: 2 },
    };
    def.nodes.push(hue);

    // Self or already-connected node cannot be inserted
    expect(insertAfter(def.edges, 'hue', 'hue')).toBeNull();
    expect(insertAfter(def.edges, 'colour', 'scan')).toBeNull();

    const updated = insertAfter(def.edges, 'hue', 'colour');
    expect(updated).not.toBeNull();
    const order = linearOrder(new Map(def.nodes.map((n) => [n.id, n])), updated!);
    expect([...order!.entries()].sort((a, b) => a[1] - b[1]).map(([id]) => id))
      .toEqual(['prepare', 'scan', 'colour', 'hue', 'register']);

    // Inserting after the tail node appends to the end
    const review = { ...makeNode('manual.confirm', 'tail'), title: 'Tail node' };
    const appended = insertAfter(updated!, 'tail', 'register');
    expect(appended).not.toBeNull();
    const tailOrder = linearOrder(new Map([...def.nodes, review].map((n) => [n.id, n])), appended!);
    expect([...tailOrder!.entries()].sort((a, b) => a[1] - b[1]).map(([id]) => id))
      .toEqual(['prepare', 'scan', 'colour', 'hue', 'register', 'tail']);
  });

  it('updates single and multiple input bindings via shared helper', () => {
    const def = configuredChianti();
    const scanNode = def.nodes.find((n) => n.id === 'scan')!;
    const colourNode = def.nodes.find((n) => n.id === 'colour')!;
    const registerNode = def.nodes.find((n) => n.id === 'register')!;
    const hueNode: WorkflowNode = {
      id: 'hue',
      title: 'Hue calculation',
      typeId: 'processing.scientific',
      typeVersion: '1.0.0',
      config: { configId: 'wine-hue/v1', pathlengthMm: 2 },
    };
    const allNodes = [...def.nodes, hueNode];

    const clearedSingle = updateInputBinding(def.bindings, allNodes, colourNode, '', { multi: false, include: false });
    expect(clearedSingle.some((b) => b.to.nodeId === 'colour')).toBe(false);

    const restoredSingle = updateInputBinding(clearedSingle, allNodes, colourNode, scanNode.id, { multi: false, include: true });
    expect(restoredSingle).toContainEqual({
      from: { nodeId: 'scan', portId: 'spectrum' },
      to: { nodeId: 'colour', portId: 'spectrum' },
    });

    const addedMulti = updateInputBinding(restoredSingle, allNodes, registerNode, hueNode.id, { multi: true, include: true });
    expect(addedMulti).toContainEqual({
      from: { nodeId: 'hue', portId: 'result' },
      to: { nodeId: 'register', portId: 'results' },
    });

    const removedMulti = updateInputBinding(addedMulti, allNodes, registerNode, hueNode.id, { multi: true, include: false });
    expect(removedMulti.some((b) => b.from.nodeId === 'hue' && b.to.nodeId === 'register')).toBe(false);
  });
});
