import type { components } from '../../../infrastructure/http/generated/schema';

export type PortType = 'spectrum' | 'calculationResult';

export type PortSpec = {
  readonly id: string;
  readonly type: PortType;
  readonly label: string;
  readonly multiple?: boolean;
};

export const nodeTypes: Record<NodeTypeId, { readonly title: string }> = {
  'manual.confirm': { title: '人工确认' },
  'measurement.scan': { title: '可见光扫描' },
  'processing.scientific': { title: '科学计算' },
  'result.register': { title: '结果登记' },
};

export const portSpecs: Record<NodeTypeId, { input: PortSpec | null; output: PortSpec | null }> = {
  'manual.confirm': { input: null, output: null },
  'measurement.scan': {
    input: null,
    output: { id: 'spectrum', type: 'spectrum', label: '保存的原谱' },
  },
  'processing.scientific': {
    input: { id: 'spectrum', type: 'spectrum', label: '保存的原谱', multiple: false },
    output: { id: 'result', type: 'calculationResult', label: '正式计算结果' },
  },
  'result.register': {
    input: { id: 'results', type: 'calculationResult', label: '正式计算结果', multiple: true },
    output: null,
  },
};

type NodeConfig = {
  'manual.confirm': { instruction: string; role?: 'preparation' | 'review' };
  'measurement.scan': { methodRevisionId: string | null };
  'processing.scientific': components['schemas']['WorkflowFormula'] | { configId: string | null; pathlengthMm: number };
  'result.register': Record<string, never>;
};

export type NodeTypeId = keyof NodeConfig;
export type WorkflowNode = {
  [Type in NodeTypeId]: { id: string; title: string; typeId: Type; typeVersion: string; config: NodeConfig[Type] }
}[NodeTypeId];

type PortRef = { nodeId: string; portId: string };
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
    case 'manual.confirm':
      return { ...base, typeId, config: { instruction: '完成制样并确认样品已就绪。', role: 'preparation' } };
    case 'measurement.scan':
      return { ...base, typeId, config: { methodRevisionId: null } };
    case 'processing.scientific':
      return { ...base, typeId, config: { spectrumName: 'Spectrum', numericVariables: [], steps: [] } };
    case 'result.register':
      return { ...base, typeId, config: {} };
  }
}

export const chiantiDefinition: WorkflowDefinition = {
  schemaVersion: 1,
  definitionId: 'chianti-colour-analysis',
  title: 'Chianti 单样品色强分析',
  nodes: [
    { ...makeNode('manual.confirm', 'prepare'), title: '制样确认' },
    makeNode('measurement.scan', 'scan'),
    { id: 'colour', typeId: 'processing.scientific', typeVersion: '1.0.0', title: '色强计算',
      config: { configId: 'wine-colour-intensity/v1', pathlengthMm: 2 } },
    makeNode('result.register', 'register'),
  ],
  edges: [
    { id: 'prepare-scan', source: 'prepare', target: 'scan' },
    { id: 'scan-colour', source: 'scan', target: 'colour' },
    { id: 'colour-register', source: 'colour', target: 'register' },
  ],
  bindings: [
    { from: { nodeId: 'scan', portId: 'spectrum' }, to: { nodeId: 'colour', portId: 'spectrum' } },
    { from: { nodeId: 'colour', portId: 'result' }, to: { nodeId: 'register', portId: 'results' } },
  ],
};

export function canConnect(edges: WorkflowEdge[], source: string, target: string): boolean {
  if (!source || !target || source === target) return false;
  if (edges.some((edge) => edge.source === source || edge.target === target)) return false;

  const next = new Map(edges.map((edge) => [edge.source, edge.target]));
  const visited = new Set<string>();
  for (let current: string | undefined = target; current !== undefined; current = next.get(current)) {
    if (current === source || visited.has(current)) return false;
    visited.add(current);
  }
  return true;
}

export function insertAfter(
  edges: WorkflowEdge[],
  nodeId: string,
  afterNodeId: string,
  makeEdgeId: () => string = () => crypto.randomUUID(),
): WorkflowEdge[] | null {
  if (!nodeId || !afterNodeId || nodeId === afterNodeId) return null;
  if (edges.some((edge) => edge.source === nodeId || edge.target === nodeId)) return null;

  const existingOutgoing = edges.find((edge) => edge.source === afterNodeId);
  const kept = existingOutgoing ? edges.filter((edge) => edge.id !== existingOutgoing.id) : edges;
  const nextEdges: WorkflowEdge[] = [...kept, { id: makeEdgeId(), source: afterNodeId, target: nodeId }];
  if (existingOutgoing) {
    nextEdges.push({ id: makeEdgeId(), source: nodeId, target: existingOutgoing.target });
  }
  return nextEdges;
}

export function updateInputBinding(
  bindings: WorkflowBinding[],
  nodes: readonly WorkflowNode[],
  targetStep: WorkflowNode,
  sourceId: string,
  options: { multi: boolean; include: boolean },
): WorkflowBinding[] {
  const inPort = portSpecs[targetStep.typeId].input;
  if (!inPort) return bindings;
  const sourceNode = nodes.find((node) => node.id === sourceId);
  const outPort = sourceNode ? portSpecs[sourceNode.typeId].output : null;
  if (options.multi && !outPort) return bindings;

  const filtered = bindings.filter(({ from, to }) => {
    if (to.nodeId !== targetStep.id || to.portId !== inPort.id) return true;
    if (!options.multi) return false;
    return !(from.nodeId === sourceId && from.portId === outPort!.id);
  });

  if (options.include && sourceId && outPort && outPort.type === inPort.type) {
    return [...filtered, { from: { nodeId: sourceId, portId: outPort.id }, to: { nodeId: targetStep.id, portId: inPort.id } }];
  }
  return filtered;
}

export function linearOrder(nodes: Map<string, WorkflowNode>, edges: WorkflowEdge[]): Map<string, number> | null {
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

  const boundTargets = new Set<string>();
  const boundSources = new Set<string>();
  for (const binding of definition.bindings) {
    const source = nodes.get(binding.from.nodeId);
    const target = nodes.get(binding.to.nodeId);
    const outPort = source ? portSpecs[source.typeId].output : null;
    const inPort = target ? portSpecs[target.typeId].input : null;
    if (!source || !target || !outPort || !inPort ||
        outPort.id !== binding.from.portId || inPort.id !== binding.to.portId ||
        outPort.type !== inPort.type) {
      errors.push('数据绑定须引用存在且类型匹配的输出和输入端口。');
      continue;
    }

    const targetKey = `${target.id}:${inPort.id}`;
    if (inPort.multiple) {
      boundTargets.add(targetKey);
      const sourceKey = `${targetKey}:${source.id}:${outPort.id}`;
      if (boundSources.has(sourceKey)) {
        errors.push(`同一来源不能重复绑定到「${target.title}」。`);
      }
      boundSources.add(sourceKey);
    } else {
      if (boundTargets.has(targetKey)) {
        errors.push(`「${target.title}」的输入只能绑定一次。`);
      }
      boundTargets.add(targetKey);
    }

    if (order && (order.get(source.id)! >= order.get(target.id)!)) {
      errors.push(`「${target.title}」的数据来源须先于该步骤执行。`);
    }
  }

  if (order) {
    const ordered = [...order.entries()]
      .sort((a, b) => a[1] - b[1])
      .map(([id]) => nodes.get(id)!);
    const registrations = ordered.filter((node) => node.typeId === 'result.register');
    if (registrations.length === 0) {
      errors.push('每条线性工作流必须包含一个结果登记节点。');
    } else if (registrations.length > 1) {
      errors.push('每条线性工作流最多只能包含一个结果登记节点。');
    }

    const firstScan = ordered.findIndex((node) => node.typeId === 'measurement.scan');
    if (firstScan >= 0) {
      for (const node of ordered.slice(firstScan + 1)) {
        if (node.typeId === 'manual.confirm' && (node.config.role ?? 'preparation') === 'preparation') {
          errors.push(`制样确认「${node.title}」必须先于可见光扫描执行。`);
        }
      }
    }

    const firstRegister = ordered.findIndex((node) => node.typeId === 'result.register');
    if (firstRegister >= 0 && firstRegister !== ordered.length - 1) {
      errors.push('结果登记必须位于线性工作流的最后一步。');
    }

    let lastScanOrProcessing = -1;
    for (let i = ordered.length - 1; i >= 0; i--) {
      const typeId = ordered[i].typeId;
      if (typeId === 'measurement.scan' || typeId === 'processing.scientific') {
        lastScanOrProcessing = i;
        break;
      }
    }

    for (let i = 0; i < ordered.length; i++) {
      const node = ordered[i];
      if (node.typeId !== 'manual.confirm' || node.config.role !== 'review') continue;
      if (lastScanOrProcessing >= 0 && i < lastScanOrProcessing) {
        errors.push(`人工复核「${node.title}」必须在采集和科学计算完成之后执行。`);
      }
      if (firstRegister >= 0 && i > firstRegister) {
        errors.push(`人工复核「${node.title}」必须先于结果登记执行。`);
      }
    }
  }

  for (const node of definition.nodes) {
    if (!node.title.trim()) errors.push(`填写节点 ${node.id} 的名称。`);
    const inPort = portSpecs[node.typeId].input;
    if (inPort && !boundTargets.has(`${node.id}:${inPort.id}`)) {
      errors.push(`绑定「${node.title}」的输入。`);
    }
    if (node.typeId === 'manual.confirm') {
      if (!node.config.instruction.trim()) {
        errors.push(`填写「${node.title}」的确认说明。`);
      }
      if (node.config.role !== undefined && node.config.role !== 'preparation' && node.config.role !== 'review') {
        errors.push(`检查「${node.title}」的确认角色。`);
      }
    }
    if (node.typeId === 'measurement.scan' && !node.config.methodRevisionId?.trim()) {
      errors.push(`为「${node.title}」选择已发布的采集方法修订。`);
    }
    if (node.typeId === 'processing.scientific') {
      if ('steps' in node.config) {
        if (!node.config.steps.some(step => step.registerResult)) {
          errors.push(`为「${node.title}」至少登记一个结果。`);
        }
        continue;
      }
      if (!node.config.configId?.trim()) {
        errors.push(`为「${node.title}」选择处理配置。`);
      }
      if (!Number.isFinite(node.config.pathlengthMm) || node.config.pathlengthMm <= 0) {
        errors.push(`「${node.title}」的光程须大于 0。`);
      }
    }
  }
  return errors;
}
