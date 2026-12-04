export const nodeTypes = {
  'manual.confirm': { title: '人工确认', input: null, output: null },
  'measurement.scan': { title: '可见光扫描', input: null, output: 'spectrum' },
  'processing.colourIntensity': { title: '色强计算', input: 'spectrum', output: 'colourIntensity' },
  'result.register': { title: '结果登记', input: 'colourIntensity', output: null },
} as const;

type NodeConfig = {
  'manual.confirm': { instruction: string };
  'measurement.scan': { startNm: number; endNm: number; intervalNm: number; speedCode?: number };
  'processing.colourIntensity': { pathlengthMm: number };
  'result.register': Record<string, never>;
};

export type NodeTypeId = keyof NodeConfig;
export type WorkflowNode = {
  [Type in NodeTypeId]: { id: string; title: string; typeId: Type; typeVersion: string; config: NodeConfig[Type] }
}[NodeTypeId];

type PortId = NonNullable<(typeof nodeTypes)[NodeTypeId]['input' | 'output']>;
type PortRef = { nodeId: string; portId: PortId };
export type WorkflowEdge = { id: string; source: string; target: string };
export type WorkflowBinding = { from: PortRef; to: PortRef };

export type WorkflowDefinition = {
  schemaVersion: 1;
  definitionId: string;
  title: string;
  nodes: WorkflowNode[];
  edges: WorkflowEdge[];
  bindings: WorkflowBinding[];
};

export function makeNode(typeId: NodeTypeId, id: string = crypto.randomUUID()): WorkflowNode {
  const base = { id, title: nodeTypes[typeId].title, typeVersion: '1.0.0' } as const;
  switch (typeId) {
    case 'manual.confirm': return { ...base, typeId, config: { instruction: '完成制样并确认样品已就绪。' } };
    case 'measurement.scan': return { ...base, typeId, config: { startNm: 780, endNm: 380, intervalNm: 1 } };
    case 'processing.colourIntensity': return { ...base, typeId, config: { pathlengthMm: 2 } };
    case 'result.register': return { ...base, typeId, config: {} };
  }
}

export const chiantiDefinition: WorkflowDefinition = {
  schemaVersion: 1,
  definitionId: 'chianti-colour-analysis',
  title: 'Chianti 单样品色强分析',
  nodes: [
    { ...makeNode('manual.confirm', 'prepare'), title: '制样确认' },
    makeNode('measurement.scan', 'scan'),
    makeNode('processing.colourIntensity', 'colour'),
    makeNode('result.register', 'register'),
  ],
  edges: [
    { id: 'prepare-scan', source: 'prepare', target: 'scan' },
    { id: 'scan-colour', source: 'scan', target: 'colour' },
    { id: 'colour-register', source: 'colour', target: 'register' },
  ],
  bindings: [
    { from: { nodeId: 'scan', portId: 'spectrum' }, to: { nodeId: 'colour', portId: 'spectrum' } },
    { from: { nodeId: 'colour', portId: 'colourIntensity' }, to: { nodeId: 'register', portId: 'colourIntensity' } },
  ],
};

export function canConnect(edges: WorkflowEdge[], source: string, target: string): boolean {
  if (edges.some((edge) => edge.source === source || edge.target === target)) return false;

  const next = new Map(edges.map((edge) => [edge.source, edge.target]));
  const visited = new Set<string>();
  for (let current: string | undefined = target; current !== undefined; current = next.get(current)) {
    if (current === source || visited.has(current)) return false;
    visited.add(current);
  }
  return true;
}

function linearOrder(nodes: Map<string, WorkflowNode>, edges: WorkflowEdge[]): Map<string, number> | null {
  if (nodes.size === 0 || edges.length !== nodes.size - 1) return null;

  const next = new Map(edges.map((edge) => [edge.source, edge.target]));
  const incoming = new Set(edges.map((edge) => edge.target));
  if (next.size !== edges.length || incoming.size !== edges.length) return null;

  const entry = [...nodes.keys()].find((id) => !incoming.has(id));
  const order = new Map<string, number>();
  for (let id = entry; id !== undefined; id = next.get(id)) {
    if (!nodes.has(id) || order.has(id)) return null;
    order.set(id, order.size);
  }
  return order.size === nodes.size ? order : null;
}

export function validateWorkflow(definition: WorkflowDefinition): string[] {
  const errors: string[] = [];
  const nodes = new Map(definition.nodes.map((node) => [node.id, node]));
  const order = linearOrder(nodes, definition.edges);
  if (!definition.title.trim()) errors.push('填写工作流名称。');
  if (nodes.size !== definition.nodes.length) errors.push('节点 ID 必须唯一。');
  if (!order) errors.push('控制边须把所有节点连成一条无环路径。');

  const bindingsByTarget = new Map<string, WorkflowBinding>();
  for (const binding of definition.bindings) {
    const source = nodes.get(binding.from.nodeId);
    const target = nodes.get(binding.to.nodeId);
    if (!source || !target || nodeTypes[source.typeId].output !== binding.from.portId ||
        nodeTypes[target.typeId].input !== binding.to.portId || binding.from.portId !== binding.to.portId) {
      errors.push('数据绑定须引用存在且类型匹配的输出和输入端口。');
      continue;
    }

    if (bindingsByTarget.has(target.id)) errors.push(`「${target.title}」的输入只能绑定一次。`);
    bindingsByTarget.set(target.id, binding);
    if (order && order.get(source.id)! >= order.get(target.id)!) {
      errors.push(`「${target.title}」的数据来源须先于该步骤执行。`);
    }
  }

  for (const node of definition.nodes) {
    if (!node.title.trim()) errors.push(`填写节点 ${node.id} 的名称。`);
    if (nodeTypes[node.typeId].input && !bindingsByTarget.has(node.id)) errors.push(`绑定「${node.title}」的输入。`);
    if (node.typeId === 'manual.confirm' && !node.config.instruction.trim()) {
      errors.push(`填写「${node.title}」的确认说明。`);
    }
    if (node.typeId === 'measurement.scan') {
      const { startNm, endNm, intervalNm } = node.config;
      if (![startNm, endNm, intervalNm].every((value) => Number.isFinite(value) && value > 0) ||
          Math.abs(endNm - startNm) < intervalNm) errors.push(`检查「${node.title}」的起止波长与间隔。`);
    }
    if (node.typeId === 'processing.colourIntensity' &&
        (!Number.isFinite(node.config.pathlengthMm) || node.config.pathlengthMm <= 0)) {
      errors.push(`「${node.title}」的光程须大于 0。`);
    }
  }
  return errors;
}
