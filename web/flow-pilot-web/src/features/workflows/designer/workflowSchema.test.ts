import { describe, expect, it } from 'vitest';
import {
  canConnect, chiantiDefinition, insertAfter, linearOrder, makeNode, validateWorkflow,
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
  it('accepts the configured Chianti V1 definition independently of node array order', () => {
    const def = configuredChianti();
    expect(validateWorkflow({ ...def, nodes: [...def.nodes].reverse() })).toEqual([]);
  });

  it('requires methodRevisionId on measurement.scan and configId on processing.scientific', () => {
    expect(validateWorkflow(chiantiDefinition)).toContain('为「可见光扫描」选择已发布的采集方法修订。');

    const def = configuredChianti();
    const proc = def.nodes.find((node) => node.typeId === 'processing.scientific');
    if (proc && proc.typeId === 'processing.scientific') {
      proc.config.configId = null;
    }
    expect(validateWorkflow(def)).toContain('为「色强计算」选择处理配置。');
  });

  it('allows a draft to reconnect but rejects branches, joins and cycles', () => {
    const { edges } = configuredChianti();
    expect(canConnect(edges, 'scan', 'register')).toBe(false);
    expect(canConnect(edges, 'register', 'colour')).toBe(false);
    expect(canConnect(edges, 'register', 'prepare')).toBe(false);
    expect(canConnect(edges, 'extra', 'extra')).toBe(false);
    expect(canConnect(edges.slice(0, 1), 'scan', 'colour')).toBe(true);
    expect(validateWorkflow({ ...configuredChianti(), edges: edges.slice(0, 2) }))
      .toContain('控制边须把所有节点连成一条无环路径。');
  });

  it('validates typed ports, cardinality, and upstream-only bindings', () => {
    const definition = configuredChianti();
    definition.bindings.shift();
    expect(validateWorkflow(definition)).toContain('绑定「色强计算」的输入。');

    definition.bindings.push({ from: { nodeId: 'prepare', portId: 'spectrum' }, to: { nodeId: 'colour', portId: 'spectrum' } });
    expect(validateWorkflow(definition)).toContain('数据绑定须引用存在且类型匹配的输出和输入端口。');

    definition.bindings = configuredChianti().bindings;
    definition.edges = [
      { id: 'prepare-colour', source: 'prepare', target: 'colour' },
      { id: 'colour-scan', source: 'colour', target: 'scan' },
      { id: 'scan-register', source: 'scan', target: 'register' },
    ];
    expect(validateWorkflow(definition)).toEqual(['「色强计算」的数据来源须先于该步骤执行。']);
  });

  it('accepts workflows without preparation and multi-processing workflows with review before registration', () => {
    const direct: WorkflowDefinition = {
      schemaVersion: 1,
      definitionId: 'chianti-colour-analysis',
      title: 'Direct Scan',
      nodes: [
        { id: 'scan', title: '可见光扫描', typeId: 'measurement.scan', typeVersion: '1.0.0', config: { methodRevisionId: rev1 } },
        makeNode('processing.scientific', 'colour'),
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
        { id: 'hue', title: '色调计算', typeId: 'processing.scientific', typeVersion: '1.0.0', config: { configId: 'wine-hue/v1', pathlengthMm: 2 } },
        { id: 'review', title: '结果复核', typeId: 'manual.confirm', typeVersion: '1.0.0', config: { instruction: '复核结果。', role: 'review' } },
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
    expect(validateWorkflow(dupMulti)).toContain('同一来源不能重复绑定到「结果登记」。');

    // Reject review node with blank instruction
    const blankReview = structuredClone(multi);
    const reviewNode = blankReview.nodes.find((n) => n.id === 'review');
    if (reviewNode && reviewNode.typeId === 'manual.confirm') {
      reviewNode.config.instruction = '   ';
    }
    expect(validateWorkflow(blankReview)).toContain('填写「结果复核」的确认说明。');
  });

  it('rejects preparation after scan, review after registration, and multiple registration nodes', () => {
    const prepAfterScan = configuredChianti();
    prepAfterScan.edges = [
      { id: 'e1', source: 'scan', target: 'prepare' },
      { id: 'e2', source: 'prepare', target: 'colour' },
      { id: 'e3', source: 'colour', target: 'register' },
    ];
    expect(validateWorkflow(prepAfterScan)).toContain('制样确认「制样确认」必须先于可见光扫描执行。');

    const reviewAfterReg = configuredChianti();
    reviewAfterReg.nodes.push({
      id: 'review',
      title: '人工复核',
      typeId: 'manual.confirm',
      typeVersion: '1.0.0',
      config: { instruction: 'Check', role: 'review' },
    });
    reviewAfterReg.edges.push({ id: 'e4', source: 'register', target: 'review' });
    expect(validateWorkflow(reviewAfterReg)).toContain('人工复核「人工复核」必须先于结果登记执行。');

    const twoRegs = configuredChianti();
    twoRegs.nodes.push(makeNode('result.register', 'register2'));
    twoRegs.edges.push({ id: 'e4', source: 'register', target: 'register2' });
    twoRegs.bindings.push({ from: { nodeId: 'colour', portId: 'result' }, to: { nodeId: 'register2', portId: 'results' } });
    expect(validateWorkflow(twoRegs)).toContain('每条线性工作流最多只能包含一个结果登记节点。');
  });

  it('inserts an unattached node after an existing node in the linear control path', () => {
    const def = configuredChianti();
    const hue: WorkflowNode = {
      id: 'hue',
      title: '色调计算',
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
    const review = { ...makeNode('manual.confirm', 'tail'), title: '尾节点' };
    const appended = insertAfter(updated!, 'tail', 'register');
    expect(appended).not.toBeNull();
    const tailOrder = linearOrder(new Map([...def.nodes, review].map((n) => [n.id, n])), appended!);
    expect([...tailOrder!.entries()].sort((a, b) => a[1] - b[1]).map(([id]) => id))
      .toEqual(['prepare', 'scan', 'colour', 'hue', 'register', 'tail']);
  });
});
