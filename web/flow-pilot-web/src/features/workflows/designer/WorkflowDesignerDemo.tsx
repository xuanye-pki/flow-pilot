import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import {
  Alert, Box, Button, Checkbox, Dialog, DialogActions, DialogContent, DialogTitle, FormControlLabel, FormGroup, FormLabel, MenuItem, Stack, Tab, Tabs, TextField, Typography, useMediaQuery,
} from '@mui/material';
import { useTheme } from '@mui/material/styles';
import { ArrowLeft, ArrowRight, CheckCircle2, CircleAlert, CircleDashed, CheckSquare2, ClipboardList, Download, FlaskConical, Plus, RefreshCw, ScanLine } from 'lucide-react';
import {
  Background, Controls, Handle, MarkerType, Position, ReactFlow,
  type Connection, type Edge, type NodeProps, type ReactFlowInstance,
} from '@xyflow/react';
import '@xyflow/react/dist/style.css';
import { Group, Panel, Separator } from 'react-resizable-panels';
import { useStore } from 'zustand';
import { colors, spacing, typography } from '../../../shared/tokens/designTokens';
import { numberIssueText, parseNumberDraft } from '../../../shared/ui/inputs/numberDraft';
import type { MethodRevisionSummary, PublishedProcessingConfigSummary, WorkflowIssue, WorkflowRevision, WorkflowRevisionSummary } from './workflowClient';
import { workflowContent, type CanvasNode, type WorkflowDocument } from './workflowDocument';
import { FormulaEditor } from './FormulaEditor';
import { FormulaSummary } from './FormulaSummary';
import type { Formula, FormulaSpectrum } from './formulaEditing';
import {
  canConnect, linearOrder, nodeTypes, portSpecs, updateInputBinding, validateWorkflow,
  type NodeTypeId, type WorkflowBinding, type WorkflowDefinition, type WorkflowNode,
} from './workflowSchema';

const shell = spacing.shell;
const nodeCardWidth = 204;
const icons = {
  'manual.confirm': CheckSquare2,
  'measurement.scan': ScanLine,
  'processing.scientific': FlaskConical,
  'result.register': ClipboardList,
};

function draftSpectrum(definition: WorkflowDefinition, methods: MethodRevisionSummary[], nodeId: string): FormulaSpectrum | undefined {
  const binding = definition.bindings.find(({ to }) => to.nodeId === nodeId && to.portId === 'spectrum');
  if (!binding) return;
  const source = definition.nodes.find(node => node.id === binding.from.nodeId);
  if (source?.typeId !== 'measurement.scan') return;
  const revision = methods.find(method => method.revisionId === source.config.methodRevisionId);
  const parameters = revision?.parameters;
  return {
    source: [source.title, binding.from.portId, revision && `${revision.methodName} V${revision.revisionNumber}`].filter(Boolean).join(' · '),
    unit: parameters?.measurementMode === 'Absorbance' ? 'Abs' : revision?.resultUnit,
    start: parameters?.startWavelengthNm,
    end: parameters?.endWavelengthNm,
    interval: parameters?.intervalNm,
  };
}

function PublishedFormulas({ document, onClose }: { document: WorkflowDocument; onClose: () => void }) {
  const [revisions, setRevisions] = useState<WorkflowRevisionSummary[]>();
  const [revisionId, setRevisionId] = useState('');
  const [revision, setRevision] = useState<WorkflowRevision>();
  const [error, setError] = useState('');
  const [inspection, setInspection] = useState<{ title: string; formula: Formula; spectrum: FormulaSpectrum }>();

  useEffect(() => {
    let active = true;
    void document.listRevisions?.().then(list => {
      if (!active) return;
      setRevisions(list);
      setRevisionId(list[0]?.revisionId ?? '');
    }, () => { if (active) setError('无法读取已发布修订。'); });
    return () => { active = false; };
  }, [document]);

  useEffect(() => {
    if (!revisionId) return;
    let active = true;
    void document.getRevision?.(revisionId).then(value => {
      if (active) setRevision(value);
    }, () => { if (active) setError('无法读取所选修订。'); });
    return () => { active = false; };
  }, [document, revisionId]);

  return inspection ? <FormulaEditor {...inspection} initial={inspection.formula} readOnly onClose={() => setInspection(undefined)} />
    : <Dialog open fullWidth maxWidth="md" aria-labelledby="published-formulas-title" onClose={onClose}>
        <DialogTitle id="published-formulas-title">已发布修订</DialogTitle>
        <DialogContent dividers>
          <Stack spacing={2}>
            {error && <Alert severity="error">{error}</Alert>}
            {revisions?.length ? <TextField select size="small" label="已发布修订" value={revisionId}
              onChange={event => { setError(''); setRevisionId(event.target.value); }}>
              {revisions.map(item => <MenuItem key={item.revisionId} value={item.revisionId}>V{item.revisionNumber}</MenuItem>)}
            </TextField> : revisions && <Typography>无已发布修订</Typography>}
            {!error && (!revisions || (revisionId && revisionId !== revision?.revisionId)) && <Typography role="status">正在读取修订…</Typography>}
            {revision?.revisionId === revisionId && revision.plan.steps.flatMap(step => {
              const snapshot = step.processing?.processingConfigSnapshot;
              if (!snapshot) return [];
              const scan = revision.plan.steps.find(item => item.id === snapshot.spectrum.source.nodeId);
              const formula = { spectrumName: snapshot.spectrum.name, numericVariables: snapshot.sampleFields, steps: snapshot.steps };
              const spectrum = {
                source: [scan?.title ?? snapshot.spectrum.source.nodeId, snapshot.spectrum.source.portId,
                  scan?.scan && `${scan.scan.methodName} V${scan.scan.methodRevisionNumber}`].filter(Boolean).join(' · '),
                unit: snapshot.spectrum.unit, start: scan?.scan?.startNm, end: scan?.scan?.endNm, interval: scan?.scan?.intervalNm,
              };
              return <Stack key={step.id} spacing={1}>
                <Typography component="h3" variant="subtitle2">{step.title}</Typography>
                <FormulaSummary formula={formula} spectrum={spectrum} revision={snapshot.formulaRevision} diagnosticCount={0} />
                <Button sx={{ alignSelf: 'start' }} onClick={() => setInspection({ title: step.title, formula, spectrum })}>查看处理步骤…</Button>
              </Stack>;
            })}
          </Stack>
        </DialogContent>
        <DialogActions><Button onClick={onClose}>关闭</Button></DialogActions>
      </Dialog>;
}

function stepSummary(
  step: WorkflowNode,
  methodRevisions: MethodRevisionSummary[],
  processingConfigs: PublishedProcessingConfigSummary[],
  bindings: WorkflowBinding[],
) {
  switch (step.typeId) {
    case 'manual.confirm':
      return `${step.config.role === 'review' ? '结果复核' : '制样确认'} · 等待操作员确认`;
    case 'measurement.scan': {
      const rev = step.config.methodRevisionId
        ? methodRevisions.find((item) => item.revisionId === step.config.methodRevisionId)
        : undefined;
      if (rev) {
        return `${rev.methodName} V${rev.revisionNumber} · ${rev.parameters.startWavelengthNm}→${rev.parameters.endWavelengthNm} nm`;
      }
      return step.config.methodRevisionId ? `方法修订 ${step.config.methodRevisionId.slice(0, 8)}…` : '未选择采集方法修订';
    }
    case 'processing.scientific': {
      if ('steps' in step.config) {
        const { steps } = step.config;
        return `${steps.length} 个步骤 · ${steps.filter(s => s.registerResult).length} 项登记结果`;
      }
      const { configId } = step.config;
      const cfg = configId
        ? processingConfigs.find((item) => item.configId === configId)
        : undefined;
      const label = cfg?.displayName ?? step.config.configId ?? '未选择处理配置';
      return `${label} · 光程 ${step.config.pathlengthMm} mm`;
    }
    case 'result.register': {
      const count = bindings.filter((binding) => binding.to.nodeId === step.id).length;
      return count > 0 ? `登记 ${count} 项正式计算结果` : '未绑定计算结果';
    }
  }
}

function StepCard({ data: { step }, selected }: NodeProps<CanvasNode>) {
  const { palette: { mode } } = useTheme();
  const palette = colors[mode];
  const Icon = icons[step.typeId];
  const { input, output } = portSpecs[step.typeId];
  return (
    <Box sx={{ width: nodeCardWidth, bgcolor: 'background.paper', border: 1, borderRadius: '2px',
      borderColor: selected ? 'primary.main' : 'divider', outline: selected ? `1px solid ${palette.accent}` : undefined }}>
      <Handle id="control-in" type="target" position={input?.type === 'spectrum' ? Position.Top : Position.Left} aria-label="控制输入" />
      <Handle id="control-out" type="source" position={output?.type === 'spectrum' ? Position.Bottom : Position.Right} aria-label="控制输出" />
      {input && <Handle id="binding-in" type="target" position={input.type === 'spectrum' ? Position.Top : Position.Left}
        className="binding-handle" isConnectable={false} aria-hidden="true" />}
      {output && <Handle id="binding-out" type="source" position={output.type === 'spectrum' ? Position.Bottom : Position.Right}
        className="binding-handle" isConnectable={false} aria-hidden="true" />}
      <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', px: 1, py: 0.5, borderBottom: 1,
        borderColor: selected ? palette.accentBorder : 'divider', bgcolor: selected ? 'action.selected' : palette.surfaceSubtle }}>
        <Box component="span" sx={{ display: 'flex', color: selected ? 'primary.main' : 'text.secondary' }}>
          <Icon size={14} aria-hidden="true" />
        </Box>
        <Typography variant="h3" noWrap>{step.title || '未命名节点'}</Typography>
      </Stack>
      <Box sx={{ px: 1, py: 0.75 }}>
        <Typography component="div" sx={{ ...typography.code, color: 'text.secondary', overflowWrap: 'anywhere' }}>
          {step.typeId}
        </Typography>
        {step.typeId === 'manual.confirm' && (
          <Typography component="div" variant="caption" color="text.secondary">
            {step.config.role === 'review' ? '结果复核' : '制样确认'}
          </Typography>
        )}
      </Box>
    </Box>
  );
}

const canvasNodeTypes = { step: StepCard };

function NodeInspector({
  step,
  definition,
  methodRevisions,
  processingConfigs,
  onLocateSource,
  formulaRevision,
  onEditFormula,
  onLocateRegistration,
  linearPosition,
  linearLength,
  onUpdate,
  onBindSingle,
  onToggleMultiBind,
  onSetControlNext,
  onDisconnectIncoming,
  onInsertAfter,
  onReorder,
  onRemove,
}: {
  step: WorkflowNode;
  definition: WorkflowDefinition;
  methodRevisions: MethodRevisionSummary[];
  processingConfigs: PublishedProcessingConfigSummary[];
  onLocateSource: (nodeId: string) => void;
  formulaRevision?: string;
  onEditFormula: () => void;
  onLocateRegistration?: () => void;
  linearPosition: number | null;
  linearLength: number;
  onUpdate: (step: WorkflowNode) => void;
  onBindSingle: (sourceNodeId: string) => void;
  onToggleMultiBind: (sourceNodeId: string, checked: boolean) => void;
  onSetControlNext: (targetNodeId: string) => void;
  onDisconnectIncoming: () => void;
  onInsertAfter: (afterNodeId: string) => void;
  onReorder: (delta: -1 | 1) => void;
  onRemove: () => void;
}) {
  const { input: inputPort, output: outputPort } = portSpecs[step.typeId];
  const boundSourceIds = definition.bindings
    .filter((binding) => binding.to.nodeId === step.id && (!inputPort || binding.to.portId === inputPort.id))
    .map((binding) => binding.from.nodeId);
  const sources = definition.nodes.filter((node) => {
    const outPort = portSpecs[node.typeId].output;
    return node.id !== step.id && inputPort && outPort && outPort.type === inputPort.type;
  });
  const sourceTitleCounts = new Map<string, number>();
  for (const source of sources) {
    const label = source.title || source.id;
    sourceTitleCounts.set(label, (sourceTitleCounts.get(label) ?? 0) + 1);
  }

  const [changingSource, setChangingSource] = useState<boolean>();
  const boundSource = sources.find(node => node.id === boundSourceIds[0]);
  function sourceName(node: WorkflowNode) {
    const label = node.title || node.id;
    return (sourceTitleCounts.get(label) ?? 0) > 1 ? `${label} (${node.id.slice(0, 6)})` : label;
  }

  const incomingEdge = definition.edges.find((edge) => edge.target === step.id);
  const incomingSource = incomingEdge ? definition.nodes.find((node) => node.id === incomingEdge.source) : undefined;
  const currentNextId = definition.edges.find((edge) => edge.source === step.id)?.target ?? '';
  const isUnattached = !incomingEdge && !currentNextId;
  const insertableAfterNodes = isUnattached ? definition.nodes.filter((candidate) => candidate.id !== step.id) : [];
  const connectableTargets = definition.nodes.filter((candidate) =>
    candidate.id !== step.id &&
    (candidate.id === currentNextId ||
      canConnect(definition.edges.filter((e) => e.source !== step.id), step.id, candidate.id)));

  const selectedMethod = step.typeId === 'measurement.scan' && step.config.methodRevisionId
    ? methodRevisions.find((item) => item.revisionId === step.config.methodRevisionId)
    : undefined;

  const pathlengthRules = { required: true, allowNegative: false } as const;
  const legacy = step.typeId === 'processing.scientific' && 'configId' in step.config ? step.config : undefined;
  const currentPathlength = legacy?.pathlengthMm;
  const [pathlengthDraft, setPathlengthDraft] = useState(() =>
    currentPathlength !== undefined && Number.isFinite(currentPathlength) ? String(currentPathlength) : '');
  const committedPathlengthRef = useRef<{ nodeId: string; value: number | undefined }>({
    nodeId: step.id,
    value: currentPathlength,
  });

  useEffect(() => {
    if (currentPathlength === undefined) return;
    if (committedPathlengthRef.current.nodeId !== step.id ||
        committedPathlengthRef.current.value !== currentPathlength) {
      committedPathlengthRef.current = { nodeId: step.id, value: currentPathlength };
      setPathlengthDraft(Number.isFinite(currentPathlength) ? String(currentPathlength) : '');
    }
  }, [step.id, currentPathlength]);

  const pathlengthCheck = legacy
    ? parseNumberDraft(pathlengthDraft.trim(), pathlengthRules)
    : null;
  const pathlengthError = !legacy
    ? undefined
    : pathlengthCheck?.status === 'invalid'
      ? numberIssueText(pathlengthCheck.issue, pathlengthRules)
      : legacy.pathlengthMm <= 0
        ? '光程须大于 0。'
        : undefined;

  return (
    <Stack spacing={1.5}>
      {step.typeId === 'processing.scientific' && 'steps' in step.config && (
        <Stack direction="row" sx={{ alignItems: 'center', flexWrap: 'wrap', gap: 0.5, justifyContent: 'space-between' }}>
          <Typography variant="body2">{stepSummary(step, methodRevisions, processingConfigs, definition.bindings)}</Typography>
          <Button variant="contained" onClick={onEditFormula}>编辑处理步骤…</Button>
        </Stack>
      )}
      <TextField data-field="title" label="节点名称" value={step.title} onChange={(event) => onUpdate({ ...step, title: event.target.value })} />

      {step.typeId === 'manual.confirm' && (
        <>
          <TextField
            select
            data-field="role" label="确认阶段"
            value={step.config.role ?? 'preparation'}
            onChange={(event) => onUpdate({
              ...step,
              config: { ...step.config, role: event.target.value as 'preparation' | 'review' },
            })}
          >
            <MenuItem value="preparation">制样确认 (preparation)</MenuItem>
            <MenuItem value="review">结果复核 (review)</MenuItem>
          </TextField>
          <TextField
            data-field="instruction" label="确认说明"
            multiline
            minRows={2}
            value={step.config.instruction}
            onChange={(event) => onUpdate({ ...step, config: { ...step.config, instruction: event.target.value } })}
          />
        </>
      )}

      {step.typeId === 'measurement.scan' && (
        <>
          <TextField
            select
            data-field="methodRevisionId" label="已发布采集方法"
            value={step.config.methodRevisionId ?? ''}
            slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true, title: selectedMethod?.methodName } }}
            onChange={(event) => onUpdate({
              ...step,
              config: { methodRevisionId: event.target.value || null },
            })}
          >
            <MenuItem value="">请选择已发布方法修订</MenuItem>
            {step.config.methodRevisionId && !selectedMethod && (
              <MenuItem value={step.config.methodRevisionId}>
                已引用修订 ({step.config.methodRevisionId})
              </MenuItem>
            )}
            {selectedMethod?.isArchived && (
              <MenuItem value={selectedMethod.revisionId} disabled>
                {selectedMethod.methodName} · V{selectedMethod.revisionNumber}（已归档，固定修订）
              </MenuItem>
            )}
            {methodRevisions.filter(rev => !rev.isArchived).map((rev) => (
              <MenuItem key={rev.revisionId} value={rev.revisionId}>
                {rev.methodName} · V{rev.revisionNumber} ({rev.parameters.startWavelengthNm}→{rev.parameters.endWavelengthNm} nm · {rev.resultUnit})
              </MenuItem>
            ))}
          </TextField>
          {selectedMethod && (
            <Box sx={{ p: 1, bgcolor: 'action.hover', borderRadius: '2px' }}>
              <Typography variant="caption" component="div" color="text.secondary">
                {selectedMethod.methodCode} · V{selectedMethod.revisionNumber} · {selectedMethod.parameters.measurementMode} ({selectedMethod.resultUnit})
              </Typography>
              <Typography variant="caption" component="div" sx={typography.code}>
                {selectedMethod.parameters.startWavelengthNm} → {selectedMethod.parameters.endWavelengthNm} nm · 间隔 {selectedMethod.parameters.intervalNm} nm · {selectedMethod.expectedPointCount} 点
              </Typography>
            </Box>
          )}
        </>
      )}

      {step.typeId === 'processing.scientific' && legacy && (
        <>
          <TextField
            select
            data-field="configId" label="处理配置"
            value={legacy.configId ?? ''}
            slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true } }}
            onChange={(event) => onUpdate({
              ...step,
              config: { ...legacy, configId: event.target.value || null },
            })}
          >
            <MenuItem value="">请选择处理配置</MenuItem>
            {legacy.configId && !processingConfigs.some((c) => c.configId === legacy.configId) && (
              <MenuItem value={legacy.configId}>{legacy.configId}</MenuItem>
            )}
            {processingConfigs.map((cfg) => (
              <MenuItem key={cfg.configId} value={cfg.configId}>
                {cfg.displayName} ({cfg.outputUnit})
              </MenuItem>
            ))}
          </TextField>
          <TextField
            type="text"
            data-field="pathlengthMm" label="光程 (mm)"
            value={pathlengthDraft}
            error={Boolean(pathlengthError)}
            helperText={pathlengthError}
            slotProps={{ htmlInput: { inputMode: 'decimal' } }}
            onChange={(event) => {
              const next = event.target.value;
              setPathlengthDraft(next);
              const trimmed = next.trim();
              const parsed = parseNumberDraft(trimmed, pathlengthRules);
              const nextValue = parsed.status === 'valid' ? Number(trimmed) : 0;
              committedPathlengthRef.current = { nodeId: step.id, value: nextValue };
              onUpdate({ ...step, config: { ...legacy, pathlengthMm: nextValue } });
            }}
          />
        </>
      )}

      {inputPort && !inputPort.multiple && (
        <Box data-field="binding">
          {boundSource && !changingSource ? (
            <Stack direction="row" sx={{ alignItems: 'center', gap: 0.5, flexWrap: 'wrap' }}>
              <Typography variant="body2" noWrap title={sourceName(boundSource)} sx={{ flex: '1 1 auto', maxWidth: '100%' }}>
                {sourceName(boundSource)} → {inputPort.label}
              </Typography>
              <Stack direction="row" sx={{ ml: 'auto', '& button': { px: 0.5, minWidth: 0 } }} spacing={0.5}>
                <Button onClick={() => onLocateSource(boundSource.id)}>定位上游</Button>
                <Button data-binding-edit="" autoFocus={changingSource === false} onClick={() => setChangingSource(true)}>更换绑定</Button>
              </Stack>
            </Stack>
          ) : (
            <TextField fullWidth select label={`输入 · ${inputPort.label}`} value={boundSourceIds[0] ?? ''}
              slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true, open: !!changingSource,
                onOpen: () => setChangingSource(true), onClose: () => setChangingSource(false) } }}
              onChange={(event) => onBindSingle(event.target.value)}>
              <MenuItem value="">未绑定</MenuItem>
              {boundSourceIds[0] && !boundSource && <MenuItem disabled value={boundSourceIds[0]}>来源不可用 · {boundSourceIds[0]}</MenuItem>}
              {sources.map(node => <MenuItem key={node.id} value={node.id}>{sourceName(node)}</MenuItem>)}
            </TextField>
          )}
        </Box>
      )}

      {inputPort?.multiple && (
        <Box component="fieldset" data-field="binding" sx={{ m: 0, p: 0, border: 0, minWidth: 0 }}>
          <FormLabel component="legend" sx={{ ...typography.labelSm, mb: 0.5 }}>
            输入 · {inputPort.label} ({boundSourceIds.length} 项已绑定)
          </FormLabel>
          <FormGroup>
            {sources.length === 0 && (
              <Typography variant="caption" color="text.secondary">暂无可绑定的计算节点</Typography>
            )}
            {sources.map(node => {
              const bound = boundSourceIds.includes(node.id);
              const label = sourceName(node);
              return (
                <Stack key={node.id} direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
                  <FormControlLabel sx={{ minWidth: 0 }} disableTypography
                    control={<Checkbox size="small" checked={bound} onChange={(event) => onToggleMultiBind(node.id, event.target.checked)} />}
                    label={<Typography variant="body2" noWrap title={label}>{label}</Typography>} />
                  {bound && <Button sx={{ flexShrink: 0 }} aria-label={`定位上游 · ${label}`}
                    onClick={() => onLocateSource(node.id)}>定位上游</Button>}
                </Stack>
              );
            })}
          </FormGroup>
        </Box>
      )}

      {step.typeId === 'processing.scientific' && 'steps' in step.config
        ? <FormulaSummary compact formula={step.config} spectrum={draftSpectrum(definition, methodRevisions, step.id)}
            revision={formulaRevision} onLocateRegistration={onLocateRegistration} />
        : outputPort && <Typography variant="body2" color="text.secondary">输出 · {outputPort.label}</Typography>}

      <Typography variant="h3" sx={{ borderTop: 1, borderColor: 'divider', pt: 1 }}>控制流</Typography>
      <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
        <TextField
          fullWidth
          label="控制前驱节点"
          value={incomingSource ? (incomingSource.title || incomingSource.id) : '无（起点或未连接）'}
          slotProps={{ input: { readOnly: true } }}
        />
        {incomingEdge && (
          <Button size="small" variant="outlined" onClick={onDisconnectIncoming} sx={{ flexShrink: 0 }}>
            断开前驱
          </Button>
        )}
      </Stack>

      <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
        <TextField
          select
          fullWidth
          data-field="control" label="控制后继节点"
          value={currentNextId}
          onChange={(event) => onSetControlNext(event.target.value)}
        >
          <MenuItem value="">无（终点或未连接）</MenuItem>
          {connectableTargets.map((node) => (
            <MenuItem key={node.id} value={node.id}>{node.title || node.id}</MenuItem>
          ))}
        </TextField>
        {currentNextId && (
          <Button size="small" variant="outlined" onClick={() => onSetControlNext('')} sx={{ flexShrink: 0 }}>
            断开后继
          </Button>
        )}
      </Stack>

      {insertableAfterNodes.length > 0 && (
        <TextField
          select
          label="插入到节点之后"
          value=""
          slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true } }}
          onChange={(event) => {
            if (event.target.value) onInsertAfter(event.target.value);
          }}
        >
          <MenuItem value="">选择前驱以插入线性路径…</MenuItem>
          {insertableAfterNodes.map((node) => (
            <MenuItem key={node.id} value={node.id}>{node.title || node.id}</MenuItem>
          ))}
        </TextField>
      )}

      {linearPosition !== null && (
        <Stack direction="row" spacing={1}>
          <Button
            size="small"
            variant="outlined"
            startIcon={<ArrowLeft size={14} />}
            disabled={linearPosition === 0}
            onClick={() => onReorder(-1)}
          >
            前移
          </Button>
          <Button
            size="small"
            variant="outlined"
            endIcon={<ArrowRight size={14} />}
            disabled={linearPosition >= linearLength - 1}
            onClick={() => onReorder(1)}
          >
            后移
          </Button>
        </Stack>
      )}

      <Button color="error" sx={{ alignSelf: 'start' }} onClick={onRemove}>移除节点</Button>
    </Stack>
  );
}

function EdgeInspector({
  edge,
  definition,
  onInsertBetween,
  onRemoveEdge,
}: {
  edge: Edge;
  definition: WorkflowDefinition;
  onInsertBetween: (nodeId: string) => void;
  onRemoveEdge: () => void;
}) {
  const sourceTitle = definition.nodes.find((node) => node.id === edge.source)?.title || edge.source;
  const targetTitle = definition.nodes.find((node) => node.id === edge.target)?.title || edge.target;
  const unattachedNodes = definition.nodes.filter((node) =>
    !definition.edges.some((item) => item.source === node.id || item.target === node.id));

  return (
    <Stack spacing={1.5}>
      <Box>
        <Typography variant="h3">控制边属性</Typography>
        <Typography variant="caption" color="text.secondary">{sourceTitle} → {targetTitle}</Typography>
      </Box>
      <TextField label="源节点" value={sourceTitle} slotProps={{ input: { readOnly: true } }} />
      <TextField label="目标节点" value={targetTitle} slotProps={{ input: { readOnly: true } }} />
      {unattachedNodes.length > 0 && (
        <TextField
          select
          label="在边中间插入节点"
          value=""
          slotProps={{ select: { displayEmpty: true } }}
          onChange={(event) => {
            if (event.target.value) onInsertBetween(event.target.value);
          }}
        >
          <MenuItem value="">选择未连接节点…</MenuItem>
          {unattachedNodes.map((node) => (
            <MenuItem key={node.id} value={node.id}>{node.title || node.id}</MenuItem>
          ))}
        </TextField>
      )}
      <Button color="error" variant="outlined" sx={{ alignSelf: 'start' }} onClick={onRemoveEdge}>
        删除控制边
      </Button>
    </Stack>
  );
}

export function WorkflowDesigner({ document, visible = true }: { document: WorkflowDocument; visible?: boolean }) {
  const canvas = useRef<HTMLDivElement>(null);
  const flowRef = useRef<ReactFlowInstance<CanvasNode> | null>(null);
  const inspector = useRef<HTMLDivElement>(null);
  const pendingFocus = useRef<string | null>(null);
  const theme = useTheme();
  const wide = useMediaQuery(theme.breakpoints.up('md'));

  useLayoutEffect(() => {
    const field = pendingFocus.current;
    if (!field || !inspector.current) return;
    pendingFocus.current = null;
    const group = inspector.current.querySelector<HTMLElement>(`[data-field="${field}"]`);
    const control = group?.querySelector<HTMLElement>('[role="combobox"], input:not([aria-hidden="true"]), textarea, [data-binding-edit]');
    (control ?? inspector.current).focus();
  });

  const mode = theme.palette.mode;
  const palette = colors[mode];
  const bindingStroke = mode === 'dark' ? '#2CA6AA' : colors.series.teal;
  const { store, session, serverBacked } = document;
  const state = useStore(store);
  const {
    title, nodes, edges, bindings, tab, loadState, busy, version,
    latestRevision, methodRevisions, processingConfigs, validation, error,
  } = state;
  const [connectionMessage, setConnectionMessage] = useState('');
  const [formulaDialog, setFormulaDialog] = useState<{ nodeId: string; issue?: WorkflowIssue }>();
  const [showRevisions, setShowRevisions] = useState(false);
  const [publishedSnapshot, setPublishedSnapshot] = useState<WorkflowRevision>();
  const matchingRevisionId = latestRevision?.draftVersion === version ? latestRevision.revisionId : undefined;
  const needsInitialLoadRef = useRef(store.getState().loadState !== 'ready');
  const wasVisibleRef = useRef(visible);

  const previewFormula = useCallback(async (config: Formula) => {
    const nodeId = formulaDialog?.nodeId;
    const { definition } = workflowContent(store.getState());
    const candidate = { ...definition, nodes: definition.nodes.map(node =>
      node.id === nodeId && node.typeId === 'processing.scientific' ? { ...node, config } : node) };
    return (await document.checkDefinition(candidate)).filter(issue => issue.nodeId === nodeId);
  }, [document, formulaDialog?.nodeId, store]);

  useEffect(() => { void document.load(); }, [document]);

  useEffect(() => {
    if (!matchingRevisionId || !document.getRevision) return;
    let active = true;
    void document.getRevision(matchingRevisionId).then(revision => {
      if (active) setPublishedSnapshot(revision);
    }, () => {
      if (active) setPublishedSnapshot(undefined);
    });
    return () => { active = false; };
  }, [document, matchingRevisionId]);

  useEffect(() => {
    if (loadState !== 'ready') {
      needsInitialLoadRef.current = true;
      wasVisibleRef.current = visible;
      return;
    }

    const becameVisible = visible && !wasVisibleRef.current;
    wasVisibleRef.current = visible;
    if (needsInitialLoadRef.current) {
      needsInitialLoadRef.current = false;
      if (!becameVisible) return;
    }

    if (visible) {
      void document.refreshCatalogs();
    }
  }, [document, loadState, visible]);

  useEffect(() => {
    if (loadState !== 'ready' || !visible) return;
    const handleFocus = () => {
      void document.refreshCatalogs();
    };
    window.addEventListener('focus', handleFocus);
    return () => window.removeEventListener('focus', handleFocus);
  }, [document, loadState, visible]);

  if (loadState !== 'ready') {
    return (
      <Stack spacing={1} sx={{ p: 1.5, alignItems: 'flex-start' }}>
        {loadState === 'error' ? (
          <>
            <Alert severity="error">{error}</Alert>
            <Button variant="outlined" onClick={() => void document.load()}>重新读取草稿</Button>
          </>
        ) : <Typography role="status">正在读取 Chianti 草稿…</Typography>}
      </Stack>
    );
  }

  const selected = nodes.find((node) => node.selected)?.data.step;
  const selectedEdge = selected ? undefined : edges.find((edge) => edge.selected);
  const { definition } = workflowContent(state);
  const definitionKey = JSON.stringify(definition);
  const currentValidation = validation?.definitionKey === definitionKey ? validation : null;
  const issues: WorkflowIssue[] | undefined = serverBacked
    ? currentValidation?.issues
    : validateWorkflow(definition).map((message) => ({ code: 'WorkflowValidation', message }));
  const affectsSelection = (issue: WorkflowIssue) => selected
    ? (issue.nodeId ?? issue.binding?.to?.nodeId) === selected.id
    : selectedEdge ? issue.edgeId === selectedEdge.id : true;
  const selectedIssues = issues?.filter(affectsSelection) ?? [];
  const issueCount = selectedIssues.length;
  const registrationIssue = selectedIssues.find(issue => issue.code === 'ResultRequired');
  const firstIssue = registrationIssue ?? selectedIssues[0];
  const validationLabel = busy === 'validate' ? '校验中' : !issues ? validation ? '需重新校验' : '未校验'
    : issueCount ? `${issueCount} 项问题` : issues.length ? '流程有问题' : serverBacked ? '校验通过' : '拓扑通过';
  const StatusIcon = busy === 'validate' || !issues ? CircleDashed : issues.length ? CircleAlert : CheckCircle2;
  const statusColor = busy === 'validate' || !issues ? 'text.secondary' : issues.length ? 'error.main' : 'success.main';
  const definitionJson = JSON.stringify(definition, null, 2);
  const closeState = session.closeState();
  const canExport = serverBacked ? issues?.length === 0 : !issues?.length;
  const published = latestRevision?.draftVersion === version;
  const savedFormulaRevision = publishedSnapshot?.revisionId === matchingRevisionId && definitionKey === JSON.stringify(state.saved.definition)
    ? publishedSnapshot?.plan?.steps.find(step => step.id === selected?.id)?.processing?.processingConfigSnapshot?.formulaRevision
    : undefined;
  const editing = nodes.find(node => node.id === formulaDialog?.nodeId)?.data.step;
  const orderMap = linearOrder(new Map(definition.nodes.map((node) => [node.id, node])), definition.edges);
  const canvasEdges: Edge[] = [
    ...edges.map((edge) => ({ ...edge, sourceHandle: 'control-out', targetHandle: 'control-in' })),
    ...bindings.map(({ from, to }, index): Edge => ({
      id: `binding:${from.nodeId}:${to.nodeId}:${index}`, source: from.nodeId, target: to.nodeId,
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

  function nodeLabel(id: string) {
    return nodes.find((node) => node.id === id)?.data.step.title || id;
  }

  function issueLocation(issue: WorkflowIssue) {
    if (issue.binding?.from && issue.binding.to) {
      return `${nodeLabel(issue.binding.from.nodeId)} → ${nodeLabel(issue.binding.to.nodeId)} · 数据绑定`;
    }
    const edge = edges.find(({ id }) => id === issue.edgeId);
    if (edge) return `${nodeLabel(edge.source)} → ${nodeLabel(edge.target)} · 控制边`;
    if (!issue.nodeId) return issue.code === 'WorkflowTitleRequired' ? '工作流名称' : issue.edgeId;
    const row = issue.stepNumber ? `第 ${issue.stepNumber} 步` : issue.variableRow ? `变量 ${issue.variableRow}` : null;
    return [nodeLabel(issue.nodeId), row, issue.field].filter(Boolean).join(' · ');
  }

  function selectTarget(nodeId?: string | null, edgeId?: string | null) {
    store.setState(({ nodes, edges }) => ({
      tab: 0,
      nodes: nodes.map((node) => ({ ...node, selected: node.id === nodeId })),
      edges: edges.map((edge) => ({ ...edge, selected: edge.id === edgeId })),
    }));
    const target = nodes.find(node => node.id === nodeId);
    if (target && flowRef.current && canvas.current) {
      const { position, measured } = target;
      const { x, y, zoom } = flowRef.current.getViewport();
      const width = measured?.width ?? nodeCardWidth;
      const height = measured?.height ?? 0;
      const left = x + position.x * zoom;
      const top = y + position.y * zoom;
      if (left < 0 || top < 0 || left + width * zoom > canvas.current.clientWidth || top + height * zoom > canvas.current.clientHeight) {
        void flowRef.current.setCenter(position.x + width / 2, position.y + height / 2, { zoom });
      }
    }
  }

  function locateIssue(issue: WorkflowIssue) {
    const nodeId = issue.nodeId ?? issue.binding?.to?.nodeId;
    selectTarget(nodeId, issue.edgeId);
    const node = definition.nodes.find(node => node.id === nodeId);
    if (node?.typeId === 'processing.scientific' && 'steps' in node.config &&
      (issue.stepNumber != null || issue.variableRow != null || issue.code === 'ResultRequired')) {
      setFormulaDialog({ nodeId: node.id, issue });
      return;
    }
    const field = issue.field?.split('.').pop();
    if (field && ['title', 'methodRevisionId', 'role', 'instruction', 'pathlengthMm', 'configId'].includes(field)) {
      pendingFocus.current = field;
    } else if (issue.binding || issue.code === 'MissingInputBinding') {
      pendingFocus.current = 'binding';
    } else if (issue.code.startsWith('MethodRevision') || (node?.typeId === 'measurement.scan' && issue.code === 'InvalidNodeParameters')) {
      pendingFocus.current = 'methodRevisionId';
    } else if (issue.code === 'InvalidNodeParameters' && node?.typeId === 'manual.confirm') {
      pendingFocus.current = 'instruction';
    } else {
      pendingFocus.current = issue.code === 'InvalidControlPath' ? 'control' : 'title';
    }
  }

  function removeBindings(ids: Set<string>) {
    store.setState(({ bindings }) => ({ bindings: bindings.filter(({ from, to }) => !ids.has(from.nodeId) && !ids.has(to.nodeId)) }));
  }

  function updateBinding(step: WorkflowNode, sourceId: string, options: { multi: boolean; include: boolean }) {
    store.setState(({ bindings, nodes }) => ({
      bindings: updateInputBinding(bindings, nodes.map((node) => node.data.step), step, sourceId, options),
    }));
  }

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', minHeight: '100%', height: { md: '100%' } }}>
      <Box role="toolbar" aria-label="工作流命令" sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between',
        minHeight: 'var(--wb-toolbar)', gap: 0.5, flexWrap: 'wrap', px: 1.5, py: 0.5, bgcolor: 'background.paper',
        borderBottom: 1, borderColor: 'divider' }}>
        <Stack direction="row" sx={{ flexWrap: 'wrap', gap: 0.75 }}>
          {serverBacked && (
            <Button variant="contained" disabled={closeState !== 'clean' || published || !!issues?.length}
              onClick={() => void document.publish()}>发布修订</Button>
          )}
          {document.listRevisions && document.getRevision && <Button onClick={() => setShowRevisions(true)}>已发布修订</Button>}
          <Button variant="outlined" disabled={closeState !== 'dirty'} onClick={() => void session.save()}>保存草稿</Button>
          <Button variant="outlined" startIcon={<CheckCircle2 size={16} />} disabled={!!busy}
            onClick={() => void document.validate()}>{serverBacked ? '校验定义' : '校验拓扑'}</Button>
          <Button component="a" variant={serverBacked ? 'text' : 'contained'} startIcon={<Download size={16} />} disabled={!canExport}
            href={canExport ? `data:application/json;charset=utf-8,${encodeURIComponent(definitionJson)}` : undefined}
            download={`${definition.definitionId}.workflow.json`}>导出定义</Button>
          {serverBacked && (
            <Button variant="text" startIcon={<RefreshCw size={15} />} disabled={!!busy}
              onClick={() => void document.refreshCatalogs()}>刷新目录</Button>
          )}
        </Stack>
        <Typography role="status" variant="caption" color={issues?.length ? 'error.main' : 'text.secondary'}>
          {busy === 'save' ? '正在保存草稿…' : busy === 'validate' ? '正在校验定义…' : busy === 'publish' ? '正在发布修订…'
            : closeState === 'dirty' ? '草稿有未保存的修改' : issues?.length ? '请修正校验错误后发布。' : ''}
        </Typography>
      </Box>
      {error && <Alert severity="error">{error}</Alert>}

      <Group disabled={!wide} orientation={wide ? 'horizontal' : 'vertical'} style={{ flex: 1, minHeight: wide ? 0 : 740 }}>
        <Panel minSize={wide ? 260 : 360}>
        <Box component="section" aria-label="流程画布" sx={{ height: '100%', display: 'flex', flexDirection: 'column' }}>
          <Stack direction="row" component="header" sx={{ alignItems: 'center', flexWrap: 'wrap', gap: 1.5, px: 1.5, py: 0.5,
            bgcolor: 'background.paper', borderBottom: 1, borderColor: 'divider' }}>
            <Typography variant="caption" color="text.secondary" sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
              <Box component="span" aria-hidden="true" sx={{ width: 16, borderBottom: `2px solid ${palette.borderStrong}` }} />控制流
            </Typography>
            <Typography variant="caption" color="text.secondary" sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
              <Box component="span" aria-hidden="true" sx={{ width: 16, borderBottom: `2px dashed ${bindingStroke}` }} />数据绑定
            </Typography>
            {selected && !(selected.typeId === 'processing.scientific' && 'steps' in selected.config) && (
              <Typography variant="caption" color="text.secondary" noWrap>
                {stepSummary(selected, methodRevisions, processingConfigs, bindings)}
              </Typography>
            )}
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
              onNodeClick={() => store.setState({ tab: 0 })}
              onNodeDoubleClick={(_, node) => {
                const step = node.data.step;
                if (step.typeId === 'processing.scientific' && 'steps' in step.config) setFormulaDialog({ nodeId: step.id });
              }}
              onEdgeClick={() => store.setState({ tab: 0 })}
              onConnectStart={() => setConnectionMessage('')}
              onConnectEnd={(_, connection) => {
                if (connection.toHandle && !connection.isValid) setConnectionMessage('一个节点只能有一条入边和一条出边，且连接不能形成环。');
              }}
              isValidConnection={({ source, target }) => canConnect(edges, source, target)}
              onInit={(flow) => {
                flowRef.current = flow;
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
        </Panel>
        {wide && <Separator className="wb-splitter" aria-label="调整流程画布和检查器空间" />}
        <Panel defaultSize={shell.inspectorWidth} minSize={wide ? 280 : 260} maxSize={wide ? '50%' : '65%'}
          groupResizeBehavior="preserve-pixel-size">
        <Box component="aside" aria-label="流程检查器" sx={{ height: '100%', bgcolor: 'background.paper', display: 'flex',
          flexDirection: 'column', borderTop: wide ? 0 : 1, borderColor: 'divider' }}>
          <Stack direction="row" spacing={1} sx={{ alignItems: 'center', flexShrink: 0, px: 1.5, py: 1,
            bgcolor: palette.surfaceSubtle, borderBottom: 1, borderColor: 'divider' }}>
            <Typography component="h2" variant="h3" noWrap title={selected?.title} sx={{ flex: 1 }}>{selected
              ? `节点检查器 · ${selected.title || '未命名节点'}`
              : selectedEdge
                ? `控制边检查器 · ${nodeLabel(selectedEdge.source)} → ${nodeLabel(selectedEdge.target)}`
                : '流程检查器'}</Typography>
            <Typography variant="caption" aria-live="polite"
              sx={{ color: statusColor, display: 'inline-flex', alignItems: 'center', gap: 0.5, flexShrink: 0 }}>
              <StatusIcon size={14} aria-hidden="true" />{validationLabel}
            </Typography>
          </Stack>
          <Tabs value={tab} onChange={(_, next: number) => store.setState({ tab: next })} aria-label="检查器视图"
            sx={{ borderBottom: 1, borderColor: 'divider', flexShrink: 0, '& .MuiTab-root': { minWidth: 0, px: 1.5 } }}>
            <Tab label="属性" id="workflow-tab-0" aria-controls="workflow-inspector" />
            <Tab label="定义 JSON" id="workflow-tab-1" aria-controls="workflow-inspector" />
            <Tab label={issueCount ? `校验 (${issueCount})` : '校验'} id="workflow-tab-2" aria-controls="workflow-inspector" />
          </Tabs>
          <Box ref={inspector} key={`${tab}:${selected?.id ?? selectedEdge?.id ?? ''}`} id="workflow-inspector" role="tabpanel"
            aria-labelledby={`workflow-tab-${tab}`} tabIndex={tab === 1 ? 0 : -1}
            sx={{ p: 1.5, flex: 1, minHeight: 0, overflow: 'auto', overscrollBehaviorY: 'contain', overflowWrap: 'anywhere' }}>
            {tab === 0 && firstIssue && (
              <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center', mb: 1.5, color: 'error.main' }}>
                <Typography variant="body2" sx={{ flex: 1 }}>{firstIssue.message}</Typography>
                {issueLocation(firstIssue) && <Button aria-label={`定位 · ${issueLocation(firstIssue)} · ${firstIssue.message}`}
                  onClick={() => locateIssue(firstIssue)}>定位</Button>}
              </Stack>
            )}
            {tab === 0 && (selected ? <NodeInspector
              step={selected}
              definition={definition}
              methodRevisions={methodRevisions}
              processingConfigs={processingConfigs}
              onLocateSource={nodeId => { pendingFocus.current = 'title'; selectTarget(nodeId); }}
              formulaRevision={savedFormulaRevision}
              onEditFormula={() => setFormulaDialog({ nodeId: selected.id })}
              onLocateRegistration={!registrationIssue && selected.typeId === 'processing.scientific' && 'steps' in selected.config ? () =>
                locateIssue({ code: 'ResultRequired', message: '至少将一个步骤登记为结果。', nodeId: selected.id,
                  stepNumber: 1, field: 'registerResult' }) : undefined}
              linearPosition={orderMap?.get(selected.id) ?? null}
              linearLength={definition.nodes.length}
              onUpdate={(step) => store.setState(({ nodes }) => ({ nodes: nodes.map((node) => node.id === step.id
                ? { ...node, data: { step }, ariaLabel: step.title } : node) }))}
              onBindSingle={(sourceId) => updateBinding(selected, sourceId, { multi: false, include: Boolean(sourceId) })}
              onToggleMultiBind={(sourceId, checked) => updateBinding(selected, sourceId, { multi: true, include: checked })}
              onSetControlNext={(targetId) => document.setControlNext(selected.id, targetId)}
              onDisconnectIncoming={() => document.disconnectIncoming(selected.id)}
              onInsertAfter={(afterNodeId) => document.insertNodeAfter(selected.id, afterNodeId)}
              onReorder={(delta) => document.reorderNode(selected.id, delta)}
              onRemove={() => {
                store.setState(({ nodes, edges }) => ({
                  nodes: nodes.filter((node) => node.id !== selected.id),
                  edges: edges.filter(({ source, target }) => source !== selected.id && target !== selected.id),
                }));
                removeBindings(new Set([selected.id]));
              }} />
              : selectedEdge
                ? <EdgeInspector
                    edge={selectedEdge}
                    definition={definition}
                    onInsertBetween={(nodeId) => document.insertNodeAfter(nodeId, selectedEdge.source)}
                    onRemoveEdge={() => document.removeEdge(selectedEdge.id)}
                  />
                : <TextField data-field="title" fullWidth label="工作流名称" value={title}
                    onChange={(event) => store.setState({ title: event.target.value })} />)}
            {tab === 1 && <Box component="pre" sx={{ m: 0, ...typography.code, whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
              {definitionJson}
            </Box>}
            {tab === 2 && (!issues ? <Typography color="text.secondary">{busy === 'validate' ? '正在校验定义…'
              : validation ? '定义已修改，请重新校验。' : '尚未校验当前定义。'}</Typography>
              : issues.length > 0 ? (
                <Box component="ul" sx={{ m: 0, pl: 2.5, color: 'error.main' }}>
                  {[...selectedIssues, ...issues.filter(issue => !affectsSelection(issue))].map((issue, index) => {
                    const location = issueLocation(issue);
                    return (
                      <Box component="li" key={`${issue.code}-${index}`} sx={{ mb: 1 }}>
                        {location && <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
                          <Typography variant="caption" color="text.secondary" sx={{ flex: 1 }}>{location}</Typography>
                          <Button aria-label={`定位 · ${location} · ${issue.message}`} onClick={() => locateIssue(issue)}>定位</Button>
                        </Stack>}
                        <Typography variant="body2">{issue.message}</Typography>
                      </Box>
                    );
                  })}
                </Box>
              ) : <Typography color="success.main">定义校验通过。</Typography>)}
          </Box>
          {editing?.typeId === 'processing.scientific' && 'steps' in editing.config &&
            <FormulaEditor key={editing.id} title={editing.title} initial={editing.config}
              spectrum={draftSpectrum(definition, methodRevisions, editing.id)} location={formulaDialog?.issue}
              issues={currentValidation?.issues.filter(issue => issue.nodeId === editing.id)}
              validate={serverBacked ? previewFormula : undefined}
              onApply={config => document.applyFormula({ ...editing, config })} onClose={() => setFormulaDialog(undefined)} />}
          {showRevisions && <PublishedFormulas document={document} onClose={() => setShowRevisions(false)} />}
        </Box>
        </Panel>
      </Group>
      <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 1,
        minHeight: 'var(--wb-panel-header)', px: 1.5, borderTop: 1, borderColor: 'divider', bgcolor: 'background.paper' }}>
        <Typography variant="caption" color={connectionMessage ? 'error.main' : 'text.secondary'} aria-live="polite">
          {connectionMessage || `${nodes.length} 个节点 · ${edges.length} 条控制边 · ${bindings.length} 个数据绑定`}
        </Typography>
        <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
          <Typography variant="caption" color="text.secondary">
            {serverBacked ? `草稿版本 ${version}` : 'Schema v1 · 会话草稿'}
          </Typography>
          {latestRevision && (
            <Typography variant="caption" color="success.main" title={latestRevision.revisionId}>
              已发布 V{latestRevision.revisionNumber}
            </Typography>
          )}
        </Stack>
      </Box>
    </Box>
  );
}

export function WorkflowExplorer({ document }: { document: WorkflowDocument }) {
  const { palette: { mode } } = useTheme();
  const palette = colors[mode];
  const title = useStore(document.store, (state) => state.title);
  const ready = useStore(document.store, (state) => state.loadState === 'ready');

  return (
    <Box sx={{ minWidth: 0 }}>
      <h2 className="wb-explorer-heading">工作流</h2>
      <Box sx={{ p: 0.5, borderBottom: 1, borderColor: 'divider' }}>
        <Typography component="h3" variant="caption" color="text.secondary" sx={{ px: 1, py: 0.5 }}>流程定义</Typography>
        <Button fullWidth disabled={!ready} onClick={document.showDefinition} sx={{ display: 'flex', justifyContent: 'space-between', gap: 0.5,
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
              disabled={!ready} onClick={() => document.addNode(typeId)} aria-label={`添加${nodeTypes[typeId].title}`}
              sx={{ justifyContent: 'flex-start', bgcolor: palette.surfaceSubtle, borderColor: 'divider', px: 1,
                '& .MuiButton-endIcon': { ml: 'auto', pl: 1 } }}>{nodeTypes[typeId].title}</Button>;
          })}
        </Stack>
      </Box>
    </Box>
  );
}
