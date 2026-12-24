import { FormTextField } from '../../../shared/ui/form';
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import {
  Alert, Box, Button, Checkbox, Dialog, DialogActions, DialogContent, DialogTitle, FormControlLabel, FormGroup, FormLabel, MenuItem, Stack, Tab, Tabs, Typography, useMediaQuery,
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
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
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
    unit: parameters?.measurementMode === 'Absorbance' ? 'Abs' : revision?.resultUnit ?? undefined,
    start: parameters?.startWavelengthNm,
    end: parameters?.endWavelengthNm,
    interval: parameters?.intervalNm,
  };
}

function PublishedFormulas({ document, onClose }: { document: WorkflowDocument; onClose: () => void }) {
  const { t } = useTranslation('workflows');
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
    }, () => { if (active) setError(t('designer.published.loadListError')); });
    return () => { active = false; };
  }, [document, t]);

  useEffect(() => {
    if (!revisionId) return;
    let active = true;
    void document.getRevision?.(revisionId).then(value => {
      if (active) setRevision(value);
    }, () => { if (active) setError(t('designer.published.loadRevisionError')); });
    return () => { active = false; };
  }, [document, revisionId, t]);

  return inspection ? <FormulaEditor {...inspection} initial={inspection.formula} readOnly onClose={() => setInspection(undefined)} />
    : <Dialog open fullWidth maxWidth="md" aria-labelledby="published-formulas-title" onClose={onClose}>
        <DialogTitle id="published-formulas-title">{t('designer.published.title')}</DialogTitle>
        <DialogContent dividers>
          <Stack spacing={2}>
            {error && <Alert severity="error">{error}</Alert>}
            {revisions?.length ? <FormTextField select size="small" label={t('designer.published.selectLabel')} value={revisionId}
              onChange={event => { setError(''); setRevisionId(event.target.value); }}>
              {revisions.map(item => <MenuItem key={item.revisionId} value={item.revisionId}>V{item.revisionNumber}</MenuItem>)}
            </FormTextField> : revisions && <Typography>{t('designer.published.empty')}</Typography>}
            {!error && (!revisions || (revisionId && revisionId !== revision?.revisionId)) && <Typography role="status">{t('designer.published.loading')}</Typography>}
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
                <Button sx={{ alignSelf: 'start' }} onClick={() => setInspection({ title: step.title, formula, spectrum })}>{t('designer.published.viewSteps')}</Button>
              </Stack>;
            })}
          </Stack>
        </DialogContent>
        <DialogActions><Button onClick={onClose}>{t('designer.published.close')}</Button></DialogActions>
      </Dialog>;
}

function stepSummary(
  step: WorkflowNode,
  methodRevisions: MethodRevisionSummary[],
  processingConfigs: PublishedProcessingConfigSummary[],
  bindings: WorkflowBinding[],
  t: TFunction<'workflows'>,
) {
  switch (step.typeId) {
    case 'manual.confirm':
      return t('designer.summary.manualPending', {
        role: step.config.role === 'review' ? t('designer.summary.manualReview') : t('designer.summary.manualPreparation'),
      });
    case 'measurement.scan': {
      const rev = step.config.methodRevisionId
        ? methodRevisions.find((item) => item.revisionId === step.config.methodRevisionId)
        : undefined;
      if (rev?.parameters) {
        return `${rev.methodName} V${rev.revisionNumber} · ${rev.parameters.startWavelengthNm}→${rev.parameters.endWavelengthNm} nm`;
      }
      return step.config.methodRevisionId
        ? t('designer.summary.methodRevision', { id: step.config.methodRevisionId.slice(0, 8) })
        : t('designer.summary.methodUnselected');
    }
    case 'processing.scientific': {
      if ('steps' in step.config) {
        const { steps } = step.config;
        return t('designer.summary.formulaSteps', {
          steps: steps.length,
          registered: steps.filter(s => s.registerResult).length,
        });
      }
      const { configId } = step.config;
      const cfg = configId
        ? processingConfigs.find((item) => item.configId === configId)
        : undefined;
      const label = cfg?.displayName ?? step.config.configId ?? t('designer.summary.configUnselected');
      return t('designer.summary.legacyConfig', { label, pathlength: step.config.pathlengthMm });
    }
    case 'result.register': {
      const count = bindings.filter((binding) => binding.to.nodeId === step.id).length;
      return count > 0 ? t('designer.summary.registerCount', { count }) : t('designer.summary.registerEmpty');
    }
  }
}

function StepCard({ data: { step }, selected }: NodeProps<CanvasNode>) {
  const { t } = useTranslation('workflows');
  const { palette: { mode } } = useTheme();
  const palette = colors[mode];
  const Icon = icons[step.typeId];
  const { input, output } = portSpecs[step.typeId];
  return (
    <Box sx={{ width: nodeCardWidth, bgcolor: 'background.paper', border: 1, borderRadius: '2px',
      borderColor: selected ? 'primary.main' : 'divider', outline: selected ? `1px solid ${palette.accent}` : undefined }}>
      <Handle id="control-in" type="target" position={input?.type === 'spectrum' ? Position.Top : Position.Left} aria-label={t('designer.stepCard.controlInAria')} />
      <Handle id="control-out" type="source" position={output?.type === 'spectrum' ? Position.Bottom : Position.Right} aria-label={t('designer.stepCard.controlOutAria')} />
      {input && <Handle id="binding-in" type="target" position={input.type === 'spectrum' ? Position.Top : Position.Left}
        className="binding-handle" isConnectable={false} aria-hidden="true" />}
      {output && <Handle id="binding-out" type="source" position={output.type === 'spectrum' ? Position.Bottom : Position.Right}
        className="binding-handle" isConnectable={false} aria-hidden="true" />}
      <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', px: 1, py: 0.5, borderBottom: 1,
        borderColor: selected ? palette.accentBorder : 'divider', bgcolor: selected ? 'action.selected' : palette.surfaceSubtle }}>
        <Box component="span" sx={{ display: 'flex', color: selected ? 'primary.main' : 'text.secondary' }}>
          <Icon size={14} aria-hidden="true" />
        </Box>
        <Typography variant="h3" noWrap>{step.title || t('designer.stepCard.unnamed')}</Typography>
      </Stack>
      <Box sx={{ px: 1, py: 0.75 }}>
        <Typography component="div" sx={{ ...typography.code, color: 'text.secondary', overflowWrap: 'anywhere' }}>
          {step.typeId}
        </Typography>
        {step.typeId === 'manual.confirm' && (
          <Typography component="div" variant="caption" color="text.secondary">
            {step.config.role === 'review' ? t('designer.summary.manualReview') : t('designer.summary.manualPreparation')}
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
  const { t } = useTranslation('workflows');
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
        ? t('designer.inspector.pathlengthPositive')
        : undefined;

  return (
    <Stack spacing={1.5}>
      {step.typeId === 'processing.scientific' && 'steps' in step.config && (
        <Stack direction="row" sx={{ alignItems: 'center', flexWrap: 'wrap', gap: 0.5, justifyContent: 'space-between' }}>
          <Typography variant="body2">{stepSummary(step, methodRevisions, processingConfigs, definition.bindings, t)}</Typography>
          <Button variant="contained" onClick={onEditFormula}>{t('designer.inspector.editSteps')}</Button>
        </Stack>
      )}
      <FormTextField data-field="title" label={t('designer.inspector.nodeTitle')} value={step.title} onChange={(event) => onUpdate({ ...step, title: event.target.value })} />

      {step.typeId === 'manual.confirm' && (
        <>
          <FormTextField
            select
            data-field="role" label={t('designer.inspector.confirmationRole')}
            value={step.config.role ?? 'preparation'}
            onChange={(event) => onUpdate({
              ...step,
              config: { ...step.config, role: event.target.value as 'preparation' | 'review' },
            })}
          >
            <MenuItem value="preparation">{t('designer.inspector.rolePreparation')}</MenuItem>
            <MenuItem value="review">{t('designer.inspector.roleReview')}</MenuItem>
          </FormTextField>
          <FormTextField
            data-field="instruction" label={t('designer.inspector.instruction')}
            multiline
            minRows={2}
            value={step.config.instruction}
            onChange={(event) => onUpdate({ ...step, config: { ...step.config, instruction: event.target.value } })}
          />
        </>
      )}

      {step.typeId === 'measurement.scan' && (
        <>
          <FormTextField
            select
            data-field="methodRevisionId" label={t('designer.inspector.methodLabel')}
            value={step.config.methodRevisionId ?? ''}
            slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true, title: selectedMethod?.methodName } }}
            onChange={(event) => onUpdate({
              ...step,
              config: { methodRevisionId: event.target.value || null },
            })}
          >
            <MenuItem value="">{t('designer.inspector.methodPlaceholder')}</MenuItem>
            {step.config.methodRevisionId && !selectedMethod && (
              <MenuItem value={step.config.methodRevisionId}>
                {t('designer.inspector.referencedRevision', { id: step.config.methodRevisionId })}
              </MenuItem>
            )}
            {selectedMethod?.isArchived && (
              <MenuItem value={selectedMethod.revisionId} disabled>
                {t('designer.inspector.archivedPin', { name: selectedMethod.methodName, version: selectedMethod.revisionNumber })}
              </MenuItem>
            )}
            {methodRevisions.map((rev) => !rev.isArchived && rev.parameters && (
              <MenuItem key={rev.revisionId} value={rev.revisionId}>
                {rev.methodName} · V{rev.revisionNumber} ({rev.parameters.startWavelengthNm}→{rev.parameters.endWavelengthNm} nm · {rev.resultUnit})
              </MenuItem>
            ))}
          </FormTextField>
          {selectedMethod?.parameters && (
            <Box sx={{ p: 1, bgcolor: 'action.hover', borderRadius: '2px' }}>
              <Typography variant="caption" component="div" color="text.secondary">
                {selectedMethod.methodCode} · V{selectedMethod.revisionNumber} · {selectedMethod.parameters.measurementMode} ({selectedMethod.resultUnit})
              </Typography>
              <Typography variant="caption" component="div" sx={typography.code}>
                {t('designer.inspector.methodDetails', {
                  start: selectedMethod.parameters.startWavelengthNm,
                  end: selectedMethod.parameters.endWavelengthNm,
                  interval: selectedMethod.parameters.intervalNm,
                  points: selectedMethod.expectedPointCount,
                })}
              </Typography>
            </Box>
          )}
        </>
      )}

      {step.typeId === 'processing.scientific' && legacy && (
        <>
          <FormTextField
            select
            data-field="configId" label={t('designer.inspector.configLabel')}
            value={legacy.configId ?? ''}
            slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true } }}
            onChange={(event) => onUpdate({
              ...step,
              config: { ...legacy, configId: event.target.value || null },
            })}
          >
            <MenuItem value="">{t('designer.inspector.configPlaceholder')}</MenuItem>
            {legacy.configId && !processingConfigs.some((c) => c.configId === legacy.configId) && (
              <MenuItem value={legacy.configId}>{legacy.configId}</MenuItem>
            )}
            {processingConfigs.map((cfg) => (
              <MenuItem key={cfg.configId} value={cfg.configId}>
                {cfg.displayName} ({cfg.outputUnit})
              </MenuItem>
            ))}
          </FormTextField>
          <FormTextField
            type="text"
            data-field="pathlengthMm" label={t('designer.inspector.pathlengthLabel')}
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
                <Button onClick={() => onLocateSource(boundSource.id)}>{t('designer.inspector.locateUpstream')}</Button>
                <Button data-binding-edit="" autoFocus={changingSource === false} onClick={() => setChangingSource(true)}>{t('designer.inspector.changeBinding')}</Button>
              </Stack>
            </Stack>
          ) : (
            <FormTextField fullWidth select label={t('designer.inspector.inputLabel', { label: inputPort.label })} value={boundSourceIds[0] ?? ''}
              slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true, open: !!changingSource,
                onOpen: () => setChangingSource(true), onClose: () => setChangingSource(false) } }}
              onChange={(event) => onBindSingle(event.target.value)}>
              <MenuItem value="">{t('designer.inspector.unbound')}</MenuItem>
              {boundSourceIds[0] && !boundSource && <MenuItem disabled value={boundSourceIds[0]}>{t('designer.inspector.sourceUnavailable', { id: boundSourceIds[0] })}</MenuItem>}
              {sources.map(node => <MenuItem key={node.id} value={node.id}>{sourceName(node)}</MenuItem>)}
            </FormTextField>
          )}
        </Box>
      )}

      {inputPort?.multiple && (
        <Box component="fieldset" data-field="binding" sx={{ m: 0, p: 0, border: 0, minWidth: 0 }}>
          <FormLabel component="legend" sx={{ ...typography.labelSm, mb: 0.5 }}>
            {t('designer.inspector.inputMultiLabel', { label: inputPort.label, count: boundSourceIds.length })}
          </FormLabel>
          <FormGroup>
            {sources.length === 0 && (
              <Typography variant="caption" color="text.secondary">{t('designer.inspector.noCalculators')}</Typography>
            )}
            {sources.map(node => {
              const bound = boundSourceIds.includes(node.id);
              const label = sourceName(node);
              return (
                <Stack key={node.id} direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
                  <FormControlLabel sx={{ minWidth: 0 }} disableTypography
                    control={<Checkbox size="small" checked={bound} onChange={(event) => onToggleMultiBind(node.id, event.target.checked)} />}
                    label={<Typography variant="body2" noWrap title={label}>{label}</Typography>} />
                  {bound && <Button sx={{ flexShrink: 0 }} aria-label={t('designer.inspector.locateUpstreamAria', { label })}
                    onClick={() => onLocateSource(node.id)}>{t('designer.inspector.locateUpstream')}</Button>}
                </Stack>
              );
            })}
          </FormGroup>
        </Box>
      )}

      {step.typeId === 'processing.scientific' && 'steps' in step.config
        ? <FormulaSummary compact formula={step.config} spectrum={draftSpectrum(definition, methodRevisions, step.id)}
            revision={formulaRevision} onLocateRegistration={onLocateRegistration} />
        : outputPort && <Typography variant="body2" color="text.secondary">{t('designer.inspector.outputLabel', { label: outputPort.label })}</Typography>}

      <Typography variant="h3" sx={{ borderTop: 1, borderColor: 'divider', pt: 1 }}>{t('designer.inspector.controlFlow')}</Typography>
      <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
        <FormTextField
          fullWidth
          label={t('designer.inspector.predecessor')}
          value={incomingSource ? (incomingSource.title || incomingSource.id) : t('designer.inspector.noPredecessor')}
          slotProps={{ input: { readOnly: true } }}
        />
        {incomingEdge && (
          <Button size="small" variant="outlined" onClick={onDisconnectIncoming} sx={{ flexShrink: 0 }}>
            {t('designer.inspector.disconnectPredecessor')}
          </Button>
        )}
      </Stack>

      <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
        <FormTextField
          select
          fullWidth
          data-field="control" label={t('designer.inspector.successor')}
          value={currentNextId}
          onChange={(event) => onSetControlNext(event.target.value)}
        >
          <MenuItem value="">{t('designer.inspector.noSuccessor')}</MenuItem>
          {connectableTargets.map((node) => (
            <MenuItem key={node.id} value={node.id}>{node.title || node.id}</MenuItem>
          ))}
        </FormTextField>
        {currentNextId && (
          <Button size="small" variant="outlined" onClick={() => onSetControlNext('')} sx={{ flexShrink: 0 }}>
            {t('designer.inspector.disconnectSuccessor')}
          </Button>
        )}
      </Stack>

      {insertableAfterNodes.length > 0 && (
        <FormTextField
          select
          label={t('designer.inspector.insertAfter')}
          value=""
          slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true } }}
          onChange={(event) => {
            if (event.target.value) onInsertAfter(event.target.value);
          }}
        >
          <MenuItem value="">{t('designer.inspector.insertAfterPlaceholder')}</MenuItem>
          {insertableAfterNodes.map((node) => (
            <MenuItem key={node.id} value={node.id}>{node.title || node.id}</MenuItem>
          ))}
        </FormTextField>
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
            {t('designer.inspector.moveEarlier')}
          </Button>
          <Button
            size="small"
            variant="outlined"
            endIcon={<ArrowRight size={14} />}
            disabled={linearPosition >= linearLength - 1}
            onClick={() => onReorder(1)}
          >
            {t('designer.inspector.moveLater')}
          </Button>
        </Stack>
      )}

      <Button color="error" sx={{ alignSelf: 'start' }} onClick={onRemove}>{t('designer.inspector.removeNode')}</Button>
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
  const { t } = useTranslation('workflows');
  const sourceTitle = definition.nodes.find((node) => node.id === edge.source)?.title || edge.source;
  const targetTitle = definition.nodes.find((node) => node.id === edge.target)?.title || edge.target;
  const unattachedNodes = definition.nodes.filter((node) =>
    !definition.edges.some((item) => item.source === node.id || item.target === node.id));

  return (
    <Stack spacing={1.5}>
      <Box>
        <Typography variant="h3">{t('designer.edgeInspector.title')}</Typography>
        <Typography variant="caption" color="text.secondary">{sourceTitle} → {targetTitle}</Typography>
      </Box>
      <FormTextField label={t('designer.edgeInspector.sourceNode')} value={sourceTitle} slotProps={{ input: { readOnly: true } }} />
      <FormTextField label={t('designer.edgeInspector.targetNode')} value={targetTitle} slotProps={{ input: { readOnly: true } }} />
      {unattachedNodes.length > 0 && (
        <FormTextField
          select
          label={t('designer.edgeInspector.insertBetween')}
          value=""
          slotProps={{ select: { displayEmpty: true } }}
          onChange={(event) => {
            if (event.target.value) onInsertBetween(event.target.value);
          }}
        >
          <MenuItem value="">{t('designer.edgeInspector.insertPlaceholder')}</MenuItem>
          {unattachedNodes.map((node) => (
            <MenuItem key={node.id} value={node.id}>{node.title || node.id}</MenuItem>
          ))}
        </FormTextField>
      )}
      <Button color="error" variant="outlined" sx={{ alignSelf: 'start' }} onClick={onRemoveEdge}>
        {t('designer.edgeInspector.deleteEdge')}
      </Button>
    </Stack>
  );
}

export function WorkflowDesigner({ document, visible = true }: { document: WorkflowDocument; visible?: boolean }) {
  const { t } = useTranslation('workflows');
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
            <Button variant="outlined" onClick={() => void document.load()}>{t('designer.load.retry')}</Button>
          </>
        ) : <Typography role="status">{t('designer.load.loading')}</Typography>}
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
  const validationLabel = busy === 'validate' ? t('designer.panel.statusValidating')
    : !issues ? validation ? t('designer.panel.statusRevalidate') : t('designer.panel.statusUnvalidated')
    : issueCount ? t('designer.panel.statusIssueCount', { count: issueCount })
    : issues.length ? t('designer.panel.statusFlowIssues')
    : serverBacked ? t('designer.panel.statusValid') : t('designer.panel.statusTopologyValid');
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
      return t('designer.panel.locationBinding', {
        from: nodeLabel(issue.binding.from.nodeId),
        to: nodeLabel(issue.binding.to.nodeId),
      });
    }
    const edge = edges.find(({ id }) => id === issue.edgeId);
    if (edge) {
      return t('designer.panel.locationEdge', {
        from: nodeLabel(edge.source),
        to: nodeLabel(edge.target),
      });
    }
    if (!issue.nodeId) return issue.code === 'WorkflowTitleRequired' ? t('designer.panel.locationTitle') : issue.edgeId;
    const row = issue.stepNumber
      ? t('designer.panel.locationStep', { number: issue.stepNumber })
      : issue.variableRow ? t('designer.panel.locationVariable', { row: issue.variableRow }) : null;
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
      <Box role="toolbar" aria-label={t('designer.toolbar.ariaLabel')} sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between',
        minHeight: 'var(--wb-toolbar)', gap: 0.5, flexWrap: 'wrap', px: 1.5, py: 0.5, bgcolor: 'background.paper',
        borderBottom: 1, borderColor: 'divider' }}>
        <Stack direction="row" sx={{ flexWrap: 'wrap', gap: 0.75 }}>
          {serverBacked && (
            <Button variant="contained" disabled={closeState !== 'clean' || published || !!issues?.length}
              onClick={() => void document.publish()}>{t('designer.toolbar.publish')}</Button>
          )}
          {document.listRevisions && document.getRevision && <Button onClick={() => setShowRevisions(true)}>{t('designer.toolbar.publishedRevisions')}</Button>}
          <Button variant="outlined" disabled={closeState !== 'dirty'} onClick={() => void session.save()}>{t('designer.toolbar.saveDraft')}</Button>
          <Button variant="outlined" startIcon={<CheckCircle2 size={16} />} disabled={!!busy}
            onClick={() => void document.validate()}>{serverBacked ? t('designer.toolbar.validateDefinition') : t('designer.toolbar.validateTopology')}</Button>
          <Button component="a" variant={serverBacked ? 'text' : 'contained'} startIcon={<Download size={16} />} disabled={!canExport}
            href={canExport ? `data:application/json;charset=utf-8,${encodeURIComponent(definitionJson)}` : undefined}
            download={`${definition.definitionId}.workflow.json`}>{t('designer.toolbar.exportDefinition')}</Button>
          {serverBacked && (
            <Button variant="text" startIcon={<RefreshCw size={15} />} disabled={!!busy}
              onClick={() => void document.refreshCatalogs()}>{t('designer.toolbar.refreshCatalogs')}</Button>
          )}
        </Stack>
        <Typography role="status" variant="caption" color={issues?.length ? 'error.main' : 'text.secondary'}>
          {busy === 'save' ? t('designer.toolbar.saving') : busy === 'validate' ? t('designer.toolbar.validating') : busy === 'publish' ? t('designer.toolbar.publishing')
            : closeState === 'dirty' ? t('designer.toolbar.dirty') : issues?.length ? t('designer.toolbar.fixErrors') : ''}
        </Typography>
      </Box>
      {error && <Alert severity="error">{error}</Alert>}

      <Group disabled={!wide} orientation={wide ? 'horizontal' : 'vertical'} style={{ flex: 1, minHeight: wide ? 0 : 740 }}>
        <Panel minSize={wide ? 260 : 360}>
        <Box component="section" aria-label={t('designer.canvas.ariaLabel')} sx={{ height: '100%', display: 'flex', flexDirection: 'column' }}>
          <Stack direction="row" component="header" sx={{ alignItems: 'center', flexWrap: 'wrap', gap: 1.5, px: 1.5, py: 0.5,
            bgcolor: 'background.paper', borderBottom: 1, borderColor: 'divider' }}>
            <Typography variant="caption" color="text.secondary" sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
              <Box component="span" aria-hidden="true" sx={{ width: 16, borderBottom: `2px solid ${palette.borderStrong}` }} />{t('designer.canvas.controlFlow')}
            </Typography>
            <Typography variant="caption" color="text.secondary" sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
              <Box component="span" aria-hidden="true" sx={{ width: 16, borderBottom: `2px dashed ${bindingStroke}` }} />{t('designer.canvas.dataBinding')}
            </Typography>
            {selected && !(selected.typeId === 'processing.scientific' && 'steps' in selected.config) && (
              <Typography variant="caption" color="text.secondary" noWrap>
                {stepSummary(selected, methodRevisions, processingConfigs, bindings, t)}
              </Typography>
            )}
            <Typography variant="caption" color="text.secondary" sx={{ ml: 'auto' }}>{t('designer.canvas.positionNote')}</Typography>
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
                if (connection.toHandle && !connection.isValid) setConnectionMessage(t('designer.canvas.connectionInvalid'));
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
              <Controls position="bottom-left" showInteractive={false} aria-label={t('designer.canvas.zoomAria')} />
            </ReactFlow>
          </Box>
        </Box>
        </Panel>
        {wide && <Separator className="wb-splitter" aria-label={t('designer.canvas.splitterAria')} />}
        <Panel defaultSize={shell.inspectorWidth} minSize={wide ? 280 : 260} maxSize={wide ? '50%' : '65%'}
          groupResizeBehavior="preserve-pixel-size">
        <Box component="aside" aria-label={t('designer.panel.ariaLabel')} sx={{ height: '100%', bgcolor: 'background.paper', display: 'flex',
          flexDirection: 'column', borderTop: wide ? 0 : 1, borderColor: 'divider' }}>
          <Stack direction="row" spacing={1} sx={{ alignItems: 'center', flexShrink: 0, px: 1.5, py: 1,
            bgcolor: palette.surfaceSubtle, borderBottom: 1, borderColor: 'divider' }}>
            <Typography component="h2" variant="h3" noWrap title={selected?.title} sx={{ flex: 1 }}>{selected
              ? t('designer.panel.nodeHeading', { title: selected.title || t('designer.stepCard.unnamed') })
              : selectedEdge
                ? t('designer.panel.edgeHeading', { source: nodeLabel(selectedEdge.source), target: nodeLabel(selectedEdge.target) })
                : t('designer.panel.defaultHeading')}</Typography>
            <Typography variant="caption" aria-live="polite"
              sx={{ color: statusColor, display: 'inline-flex', alignItems: 'center', gap: 0.5, flexShrink: 0 }}>
              <StatusIcon size={14} aria-hidden="true" />{validationLabel}
            </Typography>
          </Stack>
          <Tabs value={tab} onChange={(_, next: number) => store.setState({ tab: next })} aria-label={t('designer.panel.tabsAria')}
            sx={{ borderBottom: 1, borderColor: 'divider', flexShrink: 0, '& .MuiTab-root': { minWidth: 0, px: 1.5 } }}>
            <Tab label={t('designer.panel.tabProperties')} id="workflow-tab-0" aria-controls="workflow-inspector" />
            <Tab label={t('designer.panel.tabJson')} id="workflow-tab-1" aria-controls="workflow-inspector" />
            <Tab label={issueCount ? t('designer.panel.tabValidationCount', { count: issueCount }) : t('designer.panel.tabValidation')} id="workflow-tab-2" aria-controls="workflow-inspector" />
          </Tabs>
          <Box ref={inspector} key={`${tab}:${selected?.id ?? selectedEdge?.id ?? ''}`} id="workflow-inspector" role="tabpanel"
            aria-labelledby={`workflow-tab-${tab}`} tabIndex={tab === 1 ? 0 : -1}
            sx={{ p: 1.5, flex: 1, minHeight: 0, overflow: 'auto', overscrollBehaviorY: 'contain', overflowWrap: 'anywhere' }}>
            {tab === 0 && firstIssue && (
              <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center', mb: 1.5, color: 'error.main' }}>
                <Typography variant="body2" sx={{ flex: 1 }}>{firstIssue.message}</Typography>
                {issueLocation(firstIssue) && <Button aria-label={t('designer.panel.locateAria', { location: issueLocation(firstIssue), message: firstIssue.message })}
                  onClick={() => locateIssue(firstIssue)}>{t('designer.panel.locate')}</Button>}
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
                locateIssue({ code: 'ResultRequired', message: t('formula.resultRequired'), nodeId: selected.id,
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
                : <FormTextField data-field="title" fullWidth label={t('designer.panel.workflowTitle')} value={title}
                    onChange={(event) => store.setState({ title: event.target.value })} />)}
            {tab === 1 && <Box component="pre" sx={{ m: 0, ...typography.code, whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>
              {definitionJson}
            </Box>}
            {tab === 2 && (!issues ? <Typography color="text.secondary">{busy === 'validate' ? t('designer.panel.validationInProgress')
              : validation ? t('designer.panel.validationStale') : t('designer.panel.validationNone')}</Typography>
              : issues.length > 0 ? (
                <Box component="ul" sx={{ m: 0, pl: 2.5, color: 'error.main' }}>
                  {[...selectedIssues, ...issues.filter(issue => !affectsSelection(issue))].map((issue, index) => {
                    const location = issueLocation(issue);
                    return (
                      <Box component="li" key={`${issue.code}-${index}`} sx={{ mb: 1 }}>
                        {location && <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
                          <Typography variant="caption" color="text.secondary" sx={{ flex: 1 }}>{location}</Typography>
                          <Button aria-label={t('designer.panel.locateAria', { location, message: issue.message })} onClick={() => locateIssue(issue)}>{t('designer.panel.locate')}</Button>
                        </Stack>}
                        <Typography variant="body2">{issue.message}</Typography>
                      </Box>
                    );
                  })}
                </Box>
              ) : <Typography color="success.main">{t('designer.panel.validationPassed')}</Typography>)}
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
          {connectionMessage || t('designer.footer.counts', { nodes: nodes.length, edges: edges.length, bindings: bindings.length })}
        </Typography>
        <Stack direction="row" spacing={1} sx={{ alignItems: 'center' }}>
          <Typography variant="caption" color="text.secondary">
            {serverBacked ? t('designer.footer.draftVersion', { version }) : t('designer.footer.sessionDraft')}
          </Typography>
          {latestRevision && (
            <Typography variant="caption" color="success.main" title={latestRevision.revisionId}>
              {t('designer.footer.publishedVersion', { version: latestRevision.revisionNumber })}
            </Typography>
          )}
        </Stack>
      </Box>
    </Box>
  );
}

export function WorkflowExplorer({ document }: { document: WorkflowDocument }) {
  const { t } = useTranslation('workflows');
  const { palette: { mode } } = useTheme();
  const palette = colors[mode];
  const title = useStore(document.store, (state) => state.title);
  const ready = useStore(document.store, (state) => state.loadState === 'ready');

  return (
    <Box sx={{ minWidth: 0 }}>
      <h2 className="wb-explorer-heading">{t('designer.explorer.heading')}</h2>
      <Box sx={{ p: 0.5, borderBottom: 1, borderColor: 'divider' }}>
        <Typography component="h3" variant="caption" color="text.secondary" sx={{ px: 1, py: 0.5 }}>{t('designer.explorer.definition')}</Typography>
        <Button fullWidth disabled={!ready} onClick={document.showDefinition} sx={{ display: 'flex', justifyContent: 'space-between', gap: 0.5,
          bgcolor: 'action.selected', border: 1, borderColor: palette.accentBorder, color: 'text.primary', px: 1 }}>
          <Typography variant="caption" noWrap>{title || t('designer.explorer.unnamed')}</Typography>
          <Typography variant="caption" color="warning.main" sx={{ flexShrink: 0 }}>{t('designer.explorer.draftBadge')}</Typography>
        </Button>
      </Box>
      <Box aria-label={t('designer.explorer.nodeLibrary')} role="group" sx={{ p: 1 }}>
        <Typography component="h3" variant="caption" color="text.secondary" sx={{ mb: 1 }}>{t('designer.explorer.nodeLibrary')}</Typography>
        <Stack direction={{ xs: 'row', md: 'column' }} sx={{ flexWrap: 'wrap', gap: 0.5 }}>
          {(Object.keys(nodeTypes) as NodeTypeId[]).map((typeId) => {
            const Icon = icons[typeId];
            return <Button key={typeId} variant="outlined" startIcon={<Icon size={16} />} endIcon={<Plus size={14} />}
              disabled={!ready} onClick={() => document.addNode(typeId)} aria-label={t('designer.explorer.addNodeAria', { title: nodeTypes[typeId].title })}
              sx={{ justifyContent: 'flex-start', bgcolor: palette.surfaceSubtle, borderColor: 'divider', px: 1,
                '& .MuiButton-endIcon': { ml: 'auto', pl: 1 } }}>{nodeTypes[typeId].title}</Button>;
          })}
        </Stack>
      </Box>
    </Box>
  );
}
