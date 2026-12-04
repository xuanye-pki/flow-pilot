import { describe, expect, it } from 'vitest';
import { canConnect, chiantiDefinition, validateWorkflow } from './workflowSchema';

describe('Workflow Schema v1 prototype', () => {
  it('accepts the Chianti definition independently of node array order', () => {
    expect(validateWorkflow({ ...chiantiDefinition, nodes: [...chiantiDefinition.nodes].reverse() })).toEqual([]);
  });

  it('allows a draft to reconnect but rejects branches, joins and cycles', () => {
    const { edges } = chiantiDefinition;
    expect(canConnect(edges, 'scan', 'register')).toBe(false);
    expect(canConnect(edges, 'register', 'colour')).toBe(false);
    expect(canConnect(edges, 'register', 'prepare')).toBe(false);
    expect(canConnect(edges, 'extra', 'extra')).toBe(false);
    expect(canConnect(edges.slice(0, 1), 'scan', 'colour')).toBe(true);
    expect(validateWorkflow({ ...chiantiDefinition, edges: edges.slice(0, 2) }))
      .toContain('控制边须把所有节点连成一条无环路径。');
  });

  it('requires an explicit compatible binding from an earlier step', () => {
    const definition = structuredClone(chiantiDefinition);
    definition.bindings.shift();
    expect(validateWorkflow(definition)).toContain('绑定「色强计算」的输入。');

    definition.bindings.push({ from: { nodeId: 'prepare', portId: 'spectrum' }, to: { nodeId: 'colour', portId: 'spectrum' } });
    expect(validateWorkflow(definition)).toContain('数据绑定须引用存在且类型匹配的输出和输入端口。');

    definition.bindings = chiantiDefinition.bindings;
    definition.edges = [
      { id: 'prepare-colour', source: 'prepare', target: 'colour' },
      { id: 'colour-scan', source: 'colour', target: 'scan' },
      { id: 'scan-register', source: 'scan', target: 'register' },
    ];
    expect(validateWorkflow(definition)).toEqual(['「色强计算」的数据来源须先于该步骤执行。']);
  });
});
