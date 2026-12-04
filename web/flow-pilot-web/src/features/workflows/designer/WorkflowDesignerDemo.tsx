import { useRef, useState } from 'react';
import { Box, Button, MenuItem, Stack, Tab, Tabs, TextField, Typography } from '@mui/material';
import { useTheme } from '@mui/material/styles';
import { CheckCircle2, CheckSquare2, ClipboardList, Download, FlaskConical, Plus, ScanLine } from 'lucide-react';
import {
  Background, Controls, Handle, MarkerType, Position, ReactFlow,
  type Connection, type Edge, type NodeProps,
} from '@xyflow/react';
import '@xyflow/react/dist/style.css';
import { useStore } from 'zustand';
import { colors, spacing, typography } from '../../../shared/tokens/designTokens';
import type { CanvasNode, WorkflowDocument } from './workflowDocument';
import {
  canConnect, chiantiDefinition, nodeTypes, validateWorkflow,
  type NodeTypeId, type WorkflowBinding, type WorkflowDefinition, type WorkflowNode,
} from './workflowSchema';

const shell = spacing.shell;
const nodeCardWidth = 188;
const icons = {
  'manual.confirm': CheckSquare2,
  'measurement.scan': ScanLine,
  'processing.colourIntensity': FlaskConical,
  'result.register': ClipboardList,
};
const portLabels = { spectrum: '保存的原谱', colourIntensity: '色强结果' };

function stepSummary(step: WorkflowNode) {
  switch (step.typeId) {
    case 'manual.confirm': return '等待操作员确认';
    case 'measurement.scan': return `${step.config.startNm} → ${step.config.endNm} nm · ${step.config.intervalNm} nm 间隔`;
    case 'processing.colourIntensity': return `光程 ${step.config.pathlengthMm} mm`;
    case 'result.register': return '输入 · 色强结果';
  }
}

function StepCard({ data: { step }, selected }: NodeProps<CanvasNode>) {
  const { palette: { mode } } = useTheme();
  const palette = colors[mode];
  const Icon = icons[step.typeId];
  const { input, output } = nodeTypes[step.typeId];
  return (
    <Box sx={{ width: nodeCardWidth, bgcolor: 'background.paper', border: 1, borderRadius: '2px',
      borderColor: selected ? 'primary.main' : 'divider', outline: selected ? `1px solid ${palette.accent}` : undefined }}>
      <Handle id="control-in" type="target" position={input === 'spectrum' ? Position.Top : Position.Left} aria-label="控制输入" />
      <Handle id="control-out" type="source" position={output === 'spectrum' ? Position.Bottom : Position.Right} aria-label="控制输出" />
      {input && <Handle id="binding-in" type="target" position={input === 'spectrum' ? Position.Top : Position.Left}
        className="binding-handle" isConnectable={false} aria-hidden="true" />}
      {output && <Handle id="binding-out" type="source" position={output === 'spectrum' ? Position.Bottom : Position.Right}
        className="binding-handle" isConnectable={false} aria-hidden="true" />}
      <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', px: 1, py: 0.5, borderBottom: 1,
        borderColor: selected ? palette.accentBorder : 'divider', bgcolor: selected ? 'action.selected' : palette.surfaceSubtle }}>
        <Box component="span" sx={{ display: 'flex', color: selected ? 'primary.main' : 'text.secondary' }}>
          <Icon size={14} aria-hidden="true" />
        </Box>
        <Typography variant="h3" noWrap>{step.title || '未命名节点'}</Typography>
      </Stack>
      <Typography component="div" sx={{ ...typography.code, px: 1, py: 0.75, color: 'text.secondary' }}>{stepSummary(step)}</Typography>
    </Box>
  );
}

const canvasNodeTypes = { step: StepCard };

function NodeInspector({ step, definition, onUpdate, onBind, onRemove }: {
  step: WorkflowNode;
  definition: WorkflowDefinition;
  onUpdate: (step: WorkflowNode) => void;
  onBind: (nodeId: string) => void;
  onRemove: () => void;
}) {
  const inputPort = nodeTypes[step.typeId].input;
  const outputPort = nodeTypes[step.typeId].output;
  const sourceId = definition.bindings.find((binding) => binding.to.nodeId === step.id)?.from.nodeId ?? '';
  const sources = definition.nodes.filter((node) => inputPort && nodeTypes[node.typeId].output === inputPort);

  return (
    <Stack spacing={1.5}>
      <Box>
        <Typography variant="h3">节点属性</Typography>
        <Typography variant="caption" color="text.secondary">{step.typeId} · {step.typeVersion}</Typography>
      </Box>
      <TextField label="节点名称" value={step.title} onChange={(event) => onUpdate({ ...step, title: event.target.value })} />
      {step.typeId === 'manual.confirm' && (
        <TextField label="确认说明" multiline minRows={2} value={step.config.instruction}
          onChange={(event) => onUpdate({ ...step, config: { instruction: event.target.value } })} />
      )}
      {step.typeId === 'measurement.scan' && (
        <>
          <TextField type="number" label="起始波长 (nm)" value={step.config.startNm || ''}
            onChange={(event) => onUpdate({ ...step, config: { ...step.config, startNm: Number(event.target.value) } })} />
          <TextField type="number" label="结束波长 (nm)" value={step.config.endNm || ''}
            onChange={(event) => onUpdate({ ...step, config: { ...step.config, endNm: Number(event.target.value) } })} />
          <TextField type="number" label="波长间隔 (nm)" value={step.config.intervalNm || ''}
            onChange={(event) => onUpdate({ ...step, config: { ...step.config, intervalNm: Number(event.target.value) } })} />
        </>
      )}
      {step.typeId === 'processing.colourIntensity' && (
        <TextField type="number" label="光程 (mm)" value={step.config.pathlengthMm || ''}
          onChange={(event) => onUpdate({ ...step, config: { pathlengthMm: Number(event.target.value) } })} />
      )}
      {inputPort && (
        <TextField select label={`输入 · ${portLabels[inputPort]}`} value={sourceId} onChange={(event) => onBind(event.target.value)}>
          <MenuItem value="">未绑定</MenuItem>
          {sources.map((node) => <MenuItem key={node.id} value={node.id}>{node.title || node.id}</MenuItem>)}
        </TextField>
      )}
      {outputPort && <TextField label="输出端口" value={outputPort} slotProps={{ input: { readOnly: true } }} />}
      <Button color="error" sx={{ alignSelf: 'start' }} onClick={onRemove}>移除节点</Button>
    </Stack>
  );
}

export function WorkflowDesigner({ document }: { document: WorkflowDocument }) {
  const canvas = useRef<HTMLDivElement>(null);
  const { palette: { mode } } = useTheme();
  const palette = colors[mode];
  const bindingStroke = mode === 'dark' ? '#2CA6AA' : colors.series.teal;
  const { store, session } = document;
  const { title, nodes, edges, bindings, tab } = useStore(store);
  const [connectionMessage, setConnectionMessage] = useState('');
  const selected = nodes.find((node) => node.selected)?.data.step;
  const definition: WorkflowDefinition = {
    ...chiantiDefinition, title, bindings,
    nodes: nodes.map((node) => node.data.step),
    edges: edges.map(({ id, source, target }) => ({ id, source, target })),
  };
  const errors = validateWorkflow(definition);
  const definitionJson = JSON.stringify(definition, null, 2);
  const canvasEdges: Edge[] = [
    ...edges.map((edge) => ({ ...edge, sourceHandle: 'control-out', targetHandle: 'control-in' })),
    ...bindings.map(({ from, to }): Edge => ({
      id: `binding:${from.nodeId}:${to.nodeId}`, source: from.nodeId, target: to.nodeId,
      sourceHandle: 'binding-out', targetHandle: 'binding-in', type: 'smoothstep',
      deletable: false, selectable: false, focusable: false, interactionWidth: 0,
      markerEnd: { type: MarkerType.ArrowClosed, color: bindingStroke },
      style: { stroke: bindingStroke, strokeDasharray: '4 3' },
    })),
  ];

  function connect({ source, target }: Connection) {
    const id = crypto.randomUUID();
    store.setState(({ edges }) => canConnect(edges, source, target) ? { edges: [...edges, { id, source, target }] } : {});
  }

  function removeBindings(ids: Set<string>) {
    store.setState(({ bindings }) => ({ bindings: bindings.filter(({ from, to }) => !ids.has(from.nodeId) && !ids.has(to.nodeId)) }));
  }

  function bindInput(step: WorkflowNode, sourceId: string) {
    const portId = nodeTypes[step.typeId].input;
    if (!portId) return;
    const binding: WorkflowBinding = { from: { nodeId: sourceId, portId }, to: { nodeId: step.id, portId } };
    store.setState(({ bindings }) => ({
      bindings: [...bindings.filter(({ to }) => to.nodeId !== step.id), ...(sourceId ? [binding] : [])],
    }));
  }

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', minHeight: '100%', height: { md: '100%' } }}>
      <Box role="toolbar" aria-label="工作流命令" sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between',
        minHeight: 'var(--wb-toolbar)', gap: 0.5, flexWrap: 'wrap', px: 1.5, py: 0.5, bgcolor: 'background.paper',
        borderBottom: 1, borderColor: 'divider' }}>
        <Stack direction="row" sx={{ flexWrap: 'wrap', gap: 0.75 }}>
          <Button component="a" variant="contained" startIcon={<Download size={16} />} disabled={errors.length > 0}
            href={errors.length === 0 ? `data:application/json;charset=utf-8,${encodeURIComponent(definitionJson)}` : undefined}
            download={`${definition.definitionId}.workflow.json`}>导出定义</Button>
          <Button variant="outlined" disabled={session.closeState() === 'clean'} onClick={() => void session.save()}>保存草稿</Button>
          <Button variant="outlined" startIcon={<CheckCircle2 size={16} />} onClick={() => store.setState({ tab: 2 })}>校验拓扑</Button>
        </Stack>
        <Typography role="status" variant="caption" color={errors.length ? 'error.main' : 'success.main'}
          sx={{ border: 1, borderColor: 'divider', borderRadius: 1, px: 1, py: 0.25, bgcolor: palette.surfaceSubtle }}>
          {errors.length ? `${errors.length} 项待修正` : '定义校验通过'}
        </Typography>
      </Box>

      <Box sx={{ display: 'flex', flex: 1, minHeight: 0, flexDirection: { xs: 'column', md: 'row' } }}>
        <Box component="section" aria-label="流程画布" sx={{ flex: 1, minWidth: 0, minHeight: { xs: 420, md: 0 },
          display: 'flex', flexDirection: 'column', borderRight: { md: 1 }, borderColor: 'divider' }}>
          <Stack direction="row" component="header" sx={{ alignItems: 'center', flexWrap: 'wrap', gap: 1.5, px: 1.5, py: 0.5,
            bgcolor: 'background.paper', borderBottom: 1, borderColor: 'divider' }}>
            <Typography variant="caption" color="text.secondary" sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
              <Box component="span" aria-hidden="true" sx={{ width: 16, borderBottom: `2px solid ${palette.borderStrong}` }} />控制流
            </Typography>
            <Typography variant="caption" color="text.secondary" sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
              <Box component="span" aria-hidden="true" sx={{ width: 16, borderBottom: `2px dashed ${bindingStroke}` }} />数据绑定
            </Typography>
            <Typography variant="caption" color="text.secondary" sx={{ ml: 'auto' }}>画布位置独立于定义</Typography>
          </Stack>
          <Box ref={canvas} sx={{ flex: 1, minHeight: 0,
            '& .react-flow': { '--xy-background-color-default': palette.canvas,
              '--xy-edge-stroke-default': palette.borderStrong, '--xy-edge-stroke-width-default': 1.5 },
            '& .react-flow__edge.selected .react-flow__edge-path': { stroke: palette.accent },
            '& .react-flow__handle': { width: 9, height: 9, background: palette.surface, border: `1.5px solid ${palette.accent}` },
            '& .binding-handle': { borderColor: bindingStroke, background: bindingStroke, pointerEvents: 'none' },
            '& .binding-handle.react-flow__handle-top, & .binding-handle.react-flow__handle-bottom': { left: '76%' },
            '& .binding-handle.react-flow__handle-left, & .binding-handle.react-flow__handle-right': { top: '76%' },
            '& .react-flow__controls': { boxShadow: 'none', border: 1, borderColor: 'divider' },
            '& .react-flow__controls-button': { bgcolor: 'background.paper', color: 'text.primary',
              borderBottomColor: 'divider', '&:hover': { bgcolor: palette.surfaceSubtle }, '& svg': { fill: 'currentColor' } },
            '& .react-flow__attribution': { bgcolor: 'background.paper', '& a': { color: 'text.secondary' } },
          }}>
            <ReactFlow<CanvasNode> nodes={nodes} edges={canvasEdges} nodeTypes={canvasNodeTypes}
              defaultEdgeOptions={{ markerEnd: { type: MarkerType.ArrowClosed, color: palette.borderStrong } }}
              onNodesChange={(changes) => store.setState(({ nodes }) => ({ nodes: changes.applyTo(nodes) }))}
              onEdgesChange={(changes) => store.setState(({ edges }) => ({ edges: changes.applyTo(edges) }))}
              onConnect={connect}
              onNodesDelete={(deleted) => removeBindings(new Set(deleted.map((node) => node.id)))}
              onNodeClick={() => store.setState({ tab: 0 })} onConnectStart={() => setConnectionMessage('')}
              onConnectEnd={(_, connection) => {
                if (connection.toHandle && !connection.isValid) setConnectionMessage('一个节点只能有一条入边和一条出边，且连接不能形成环。');
              }}
              isValidConnection={({ source, target }) => canConnect(edges, source, target)}
              onInit={(flow) => {
                const left = Math.min(0, ...nodes.map(({ position }) => position.x));
                const top = Math.min(0, ...nodes.map(({ position }) => position.y));
                const graphWidth = Math.max(0, ...nodes.map(({ position }) => position.x)) - left + nodeCardWidth;
                const width = canvas.current?.clientWidth ?? graphWidth;
                const zoom = Math.max(0.3, Math.min(1, (width - 48) / graphWidth));
                void flow.setViewport({ x: 32 - left * zoom, y: 80 - top * zoom, zoom });
              }}
              minZoom={0.3} deleteKeyCode="Delete" edgesReconnectable={false}>
              <Background color={palette.border} gap={20} size={1} />
              <Controls position="bottom-left" showInteractive={false} aria-label="画布缩放" />
            </ReactFlow>
          </Box>
        </Box>

        <Box component="aside" aria-label="流程检查器" sx={{ width: { md: 270, lg: shell.inspectorWidth }, flexShrink: 0,
          bgcolor: 'background.paper', borderTop: { xs: 1, md: 0 }, borderColor: 'divider', display: 'flex', flexDirection: 'column', minHeight: 0 }}>
          <Typography component="h2" variant="h3" noWrap sx={{ flexShrink: 0, px: 1.5, py: 1, bgcolor: palette.surfaceSubtle,
            borderBottom: 1, borderColor: 'divider' }}>{selected ? `节点检查器 · ${selected.title || '未命名节点'}` : '流程检查器'}</Typography>
          <Tabs value={tab} onChange={(_, next: number) => store.setState({ tab: next })} aria-label="检查器视图"
            sx={{ borderBottom: 1, borderColor: 'divider', flexShrink: 0 }}>
            <Tab label="属性" id="workflow-tab-0" aria-controls="workflow-inspector" />
            <Tab label="定义 JSON" id="workflow-tab-1" aria-controls="workflow-inspector" />
            <Tab label="校验" id="workflow-tab-2" aria-controls="workflow-inspector" />
          </Tabs>
          <Box key={tab} id="workflow-inspector" role="tabpanel" aria-labelledby={`workflow-tab-${tab}`} tabIndex={tab === 1 ? 0 : undefined}
            sx={{ p: 1.5, flex: { xs: '0 0 auto', md: 1 }, height: { xs: '50dvh', md: 'auto' }, minHeight: 0,
              overflow: 'auto', overscrollBehaviorY: 'contain' }}>
            {tab === 0 && (selected ? <NodeInspector step={selected} definition={definition}
              onUpdate={(step) => store.setState(({ nodes }) => ({ nodes: nodes.map((node) => node.id === step.id
                ? { ...node, data: { step }, ariaLabel: step.title } : node) }))}
              onBind={(sourceId) => bindInput(selected, sourceId)} onRemove={() => {
                store.setState(({ nodes, edges }) => ({
                  nodes: nodes.filter((node) => node.id !== selected.id),
                  edges: edges.filter(({ source, target }) => source !== selected.id && target !== selected.id),
                }));
                removeBindings(new Set([selected.id]));
              }} /> : <TextField fullWidth label="工作流名称" value={title}
                onChange={(event) => store.setState({ title: event.target.value })} />)}
            {tab === 1 && <Box component="pre" sx={{ m: 0, ...typography.code, whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
              {definitionJson}
            </Box>}
            {tab === 2 && (errors.length ? <Box component="ul" sx={{ m: 0, pl: 2.5, color: 'error.main' }}>
              {errors.map((error, index) => <Typography component="li" key={`${index}-${error}`} sx={{ mb: 1 }}>{error}</Typography>)}
            </Box> : <Typography color="success.main">定义校验通过。</Typography>)}
          </Box>
        </Box>
      </Box>
      <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 1,
        minHeight: 'var(--wb-panel-header)', px: 1.5, borderTop: 1, borderColor: 'divider', bgcolor: 'background.paper' }}>
        <Typography variant="caption" color={connectionMessage ? 'error.main' : 'text.secondary'} aria-live="polite">
          {connectionMessage || `${nodes.length} 个节点 · ${edges.length} 条控制边 · ${bindings.length} 个数据绑定`}
        </Typography>
        <Typography variant="caption" color="text.secondary">Schema v1 · 会话草稿</Typography>
      </Box>
    </Box>
  );
}

export function WorkflowExplorer({ document }: { document: WorkflowDocument }) {
  const { palette: { mode } } = useTheme();
  const palette = colors[mode];
  const title = useStore(document.store, (state) => state.title);

  return (
    <Box sx={{ minWidth: 0 }}>
      <h2 className="wb-explorer-heading">工作流</h2>
      <Box sx={{ p: 0.5, borderBottom: 1, borderColor: 'divider' }}>
        <Typography component="h3" variant="caption" color="text.secondary" sx={{ px: 1, py: 0.5 }}>流程定义</Typography>
        <Button fullWidth onClick={document.showDefinition} sx={{ display: 'flex', justifyContent: 'space-between', gap: 0.5,
          bgcolor: 'action.selected', border: 1, borderColor: palette.accentBorder, color: 'text.primary', px: 1 }}>
          <Typography variant="caption" noWrap>{title || '未命名工作流'}</Typography>
          <Typography variant="caption" color="warning.main" sx={{ flexShrink: 0 }}>草稿</Typography>
        </Button>
      </Box>
      <Box aria-label="节点库" role="group" sx={{ p: 1 }}>
        <Typography component="h3" variant="caption" color="text.secondary" sx={{ mb: 1 }}>节点库</Typography>
        <Stack direction={{ xs: 'row', md: 'column' }} sx={{ flexWrap: 'wrap', gap: 0.5 }}>
          {(Object.keys(nodeTypes) as NodeTypeId[]).map((typeId) => {
            const Icon = icons[typeId];
            return <Button key={typeId} variant="outlined" startIcon={<Icon size={16} />} endIcon={<Plus size={14} />}
              onClick={() => document.addNode(typeId)} aria-label={`添加${nodeTypes[typeId].title}`}
              sx={{ justifyContent: 'flex-start', bgcolor: palette.surfaceSubtle, borderColor: 'divider', px: 1,
                '& .MuiButton-endIcon': { ml: 'auto', pl: 1 } }}>{nodeTypes[typeId].title}</Button>;
          })}
        </Stack>
      </Box>
    </Box>
  );
}
