import { useLayoutEffect, useRef, useState, type HTMLAttributes } from 'react';
import AddIcon from '@mui/icons-material/Add';
import MoreHorizIcon from '@mui/icons-material/MoreHoriz';
import DragIndicatorIcon from '@mui/icons-material/DragIndicator';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import IconButton from '@mui/material/IconButton';
import ListSubheader from '@mui/material/ListSubheader';
import Menu from '@mui/material/Menu';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { parseNumberDraft, shiftDecimal } from '../../../shared/ui/inputs/numberDraft';
import { FormGrid } from '../../../shared/ui/forms/FormLayout';
import Switch from '@mui/material/Switch';
import FormControlLabel from '@mui/material/FormControlLabel';
import { RecordedSpectrumPreview, type RecordedSpectrumPreviewPorts } from './RecordedSpectrumPreview';
import { ProcessingReferenceField, referenceFields, referenceRequired } from './ProcessingReferenceField';
import { EquationFormulaFields } from './EquationFormulaFields';
import { hasPeakThresholdPair } from './peakThresholdPair';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import type { MethodIssueLocation } from '../MethodIssuesInspector';
import type { TimeUnit } from '../timeDriveDraft';
import {
  allowedStepTypes, downstreamSteps, emptyProcessing, maxStepsPerChain, processingSections,
  newProcessingStep, processingInputRange, stepTypes, type StepParameter, type ProcessingAxisRange, type ChainKey, type ProcessingConfiguration, type ProcessingStep, type StepType,
} from './processingChains';

interface Props {
  methodType: string;
  chain: ChainKey;
  label: string;
  value?: ProcessingConfiguration | null;
  onChange: (value: ProcessingConfiguration) => void;
  revision?: string | null;
  range?: ProcessingAxisRange;
  timeAxisUnit?: TimeUnit;
  scanOrdinate?: 'A' | '%T';
  previewPorts?: RecordedSpectrumPreviewPorts;
  scanPeakThresholdPairVersion?: number | null;
  fieldErrors: Record<string, string>;
  focusRef?: (element: HTMLElement | null) => void;
  locate?: MethodIssueLocation;
  onEditFormula?: (stepId: string) => void;
  editingFormulaStep?: string;
  onFormulaSelectionLost?: () => void;
}

function PanelHeading({ children, action }: { children: React.ReactNode; action?: React.ReactNode }) {
  return <Stack direction="row"
    sx={{ alignItems: 'center', justifyContent: 'space-between', gap: 1, minHeight: 38, px: 1.25, py: 0.5, bgcolor: 'var(--wb-subtle)', borderBottom: '1px solid var(--wb-rule)' }}>
    <Typography variant="subtitle2">{children}</Typography>{action}
  </Stack>;
}

const panelSx = { border: '1px solid var(--wb-rule)', borderRadius: 1, minWidth: 0, overflow: 'hidden' };

const pairedThresholdFields = [
  { key: 'thresholdA', label: 'Peak threshold (A)', initial: '', hint: '0.00001–10 A' },
  { key: 'thresholdT', label: 'Peak threshold (%T)', initial: '', hint: '0.00001–100 %T' },
];

const timeAxisUnits = ['s', 'min', 'h'] as const;
const scanWavelengthUnits = ['nm', 'cm-1', 'um', 'A'] as const;
const convertXIntervals: Record<string, string> = { 'cm-1': '100', um: '0.001', nm: '1', A: '10', h: '0.001', min: '0.1', s: '10' };

function timeConvertXDefaults(base: TimeUnit | undefined, preceding: readonly ProcessingStep[]) {
  let current = base;
  for (const step of preceding) {
    if (!current) break;
    if (step.enabled && step.type === 'ConvertX')
      current = timeAxisUnits.find(unit => unit === step.parameters.unit);
  }
  if (!current) return { unit: '', delta: '' };
  const unit = current === 's' ? 'min' : 'h';
  return { unit, delta: convertXIntervals[unit] };
}

function scanConvertXTarget(preceding: readonly ProcessingStep[]) {
  let current: typeof scanWavelengthUnits[number] = 'nm';
  const seen = new Set<string>();
  const enabled = new Set<string>();
  for (const step of preceding) {
    if (seen.has(step.id)) return;
    seen.add(step.id);
    if (!step.enabled) continue;
    if (new Set(step.dependsOn).size !== step.dependsOn.length
      || step.dependsOn.some(id => !enabled.has(id))) return;
    enabled.add(step.id);
    // Only infer units through explicit conversions we can validate here.
    // Bounds and data-dependent outcomes still belong to the recorded preview.
    switch (step.type) {
      case 'ConvertX': {
        const { unit, delta } = step.parameters;
        const target = scanWavelengthUnits.find(option => option === unit);
        if (!target || Object.keys(step.parameters).length !== 2 || !delta || delta.length > 100
          || delta !== delta.trim()
          || parseNumberDraft(delta, { allowScientificNotation: true, min: 0.0001, max: 10000 }).status !== 'valid') return;
        current = target;
        break;
      }
      case 'ConvertY':
        if (Object.keys(step.parameters).length !== 1
          || (step.parameters.unit !== 'A' && step.parameters.unit !== '%T')) return;
        break;
      default:
        return;
    }
  }
  return current !== 'nm' ? 'nm' : undefined;
}

function scanConvertYTarget(initial: Props['scanOrdinate'], preceding: readonly ProcessingStep[]) {
  if (!initial) return;
  let ordinate = initial;
  const enabled = new Set<string>();
  for (const step of preceding) {
    if (!step.enabled) continue;
    if (step.dependsOn.some(id => !enabled.has(id))) return;
    enabled.add(step.id);
    // Infer only the configured quantity, not whether the prefix can run on particular data.
    switch (step.type) {
      case 'ConvertY':
        if (step.parameters.unit !== 'A' && step.parameters.unit !== '%T') return;
        ordinate = step.parameters.unit;
        break;
      case 'ConvertX':
        if (!scanWavelengthUnits.some(unit => unit === step.parameters.unit)) return;
        break;
      case 'Smooth':
      case 'Interpolate':
      case 'PeakTable':
        break;
      default:
        return;
    }
  }
  return ordinate === '%T' ? 'A' : undefined;
}

function stepSummary(step: ProcessingStep): string {
  const { order, width, variableName, smoothType = 'SavitzkyGolay', value, flag, zeroPoint } = step.parameters;
  if (step.type === 'Smooth' && width) return `${parameterOptionLabel(smoothType)} · ${width} pts`;
  if (step.type === 'Derivative' && order && width) return `Order ${order} · ${width} pts`;
  if (step.type === 'Normalize')
    return `Target ${value ?? '1'} · ${flag === 'AbscissaPoint' ? 'At point' : 'Maximum'}${zeroPoint && zeroPoint !== 'Off' ? ` · ${parameterOptionLabel(zeroPoint)}` : ''}`;
  const { unit, delta, start, end, threshold, topCount } = step.parameters;
  if (step.type === 'ConvertX') return `${parameterOptionLabel(unit ?? '—')} · Δ ${delta ?? '—'}`;
  if (step.type === 'ConvertY') return parameterOptionLabel(unit ?? '—');
  if (step.type === 'Interpolate') return `${start ?? '—'} to ${end ?? '—'} · Δ ${delta ?? '—'}`;
  if (step.type === 'PeakTable') {
    const { thresholdA, thresholdT } = step.parameters;
    const summary = hasPeakThresholdPair(step)
      ? `Threshold ${thresholdA || '—'} A / ${thresholdT || '—'} %T`
      : `Threshold ${threshold ?? '—'}`;
    return `${summary} · ${topCount ? `Top ${topCount}` : 'All features'}`;
  }
  if (step.type === 'Equation' && variableName) return variableName;
  if (step.type === 'Arithmetic') return `Sample ${step.parameters.operator ?? '+'} ${step.parameters.operand === 'Reference' ? 'Reference' : value ?? '0.1'}`;
  if (step.type === 'Difference') return `Reference · ${step.parameters.autoFactor === 'true' ? 'Auto factor' : `Scale ${step.parameters.factor ?? '1'}`}`;
  return Object.values(step.parameters).filter(Boolean).join(' · ') || (stepTypes[step.type as StepType]?.label ?? step.type);
}

const parameterLabels: Record<string, string> = {
  SavitzkyGolay: 'Savitzky–Golay', BlockAverage: 'Block average', MaximumOrdinate: 'Maximum ordinate', AbscissaPoint: 'Abscissa point',
  Autozero: 'Autozero', Manualzero: 'Manual zero', DecimalPlace: 'Decimal places', SignificantFigure: 'Significant figures', 'cm-1': 'cm⁻¹', um: 'µm', A: 'A',
};
const parameterOptionLabel = (value: string) => parameterLabels[value] ?? value;
const isDormantSmoothBound = (step: ProcessingStep, key: string) =>
  step.type === 'Smooth' && step.parameters.overRange !== 'true' && (key === 'start' || key === 'end');

export function ProcessingChainSection({
  methodType, chain, label, value, onChange, revision, range, timeAxisUnit, scanOrdinate, previewPorts, scanPeakThresholdPairVersion, fieldErrors, focusRef, locate,
  onEditFormula, editingFormulaStep, onFormulaSelectionLost,
}: Props) {
  const [selectedId, setSelectedId] = useState<string>();
  const [focusedSmoothBound, setFocusedSmoothBound] = useState<{ stepId: string; key: string }>();
  const sectionRef = useRef<HTMLDivElement>(null);
  const handledLocate = useRef<MethodIssueLocation | undefined>(undefined);
  const [addMenu, setAddMenu] = useState<{ anchor: HTMLElement; beforeId?: string }>();
  const [stepMenu, setStepMenu] = useState<{ anchor: HTMLElement; id: string }>();
  const [pendingDeleteId, setPendingDeleteId] = useState<string>();
  const [pendingInsert, setPendingInsert] = useState<{ anchor: HTMLElement; beforeId: string }>();
  const [deleteId, setDeleteId] = useState<string>();
  const [draggedId, setDraggedId] = useState<string>();
  const configuration = value ?? emptyProcessing;
  const steps = configuration[chain];
  const recordedPreview = chain === 'preProcessChain' && steps.some((step) =>
    ['Smooth', 'Derivative', 'Normalize', 'Arithmetic', 'Difference', 'ConvertX', 'ConvertY', 'Interpolate', 'PeakTable'].includes(step.type)) ? previewPorts : undefined;
  const allSteps = [...configuration.preProcessChain, ...configuration.postProcessChain];
  const types = allowedStepTypes(methodType, chain);
  const referenceLabels = new Map(processingSections(methodType).flatMap(({ key, label }) =>
    configuration[key].map((step, index) => [step.id, `${step.name.trim() || '(Unnamed step)'} · ${label} #${index + 1}`] as const)));
  const selectedIndex = Math.max(0, steps.findIndex(({ id }) => id === selectedId));
  const selected = steps[selectedIndex];
  const selectedStepId = selected?.id;
  useLayoutEffect(() => {
    setFocusedSmoothBound(current => current?.stepId === selectedStepId ? current : undefined);
  }, [selectedStepId]);
  const pairedPeak = selected?.type === 'PeakTable' && hasPeakThresholdPair(selected);
  const canEditPeakPair = methodType === 'Scan' && chain === 'preProcessChain' && scanPeakThresholdPairVersion === 1;
  useLayoutEffect(() => {
    if (editingFormulaStep && selected?.id !== editingFormulaStep) onFormulaSelectionLost?.();
  }, [editingFormulaStep, onFormulaSelectionLost, selected?.id]);
  const selectedSpec: { label: string; parameters: StepParameter[] } | undefined = selected ? stepTypes[selected.type as StepType] : undefined;
  const earlier = selected ? [
    ...(chain === 'postProcessChain' ? configuration.preProcessChain : []),
    ...steps.slice(0, selectedIndex),
  ] : [];
  const candidateIds = new Set(earlier.filter((step) => step.enabled || !selected?.enabled).map(({ id }) => id));
  const invalidDependencies = selected?.dependsOn.filter((id) => !candidateIds.has(id)) ?? [];
  const affected = selected ? downstreamSteps(allSteps, selected.id) : [];
  const later = selected ? allSteps.slice(allSteps.findIndex(({ id }) => id === selected.id) + 1) : [];
  const directRefs = deleteId ? allSteps.filter(({ dependsOn }) => dependsOn.includes(deleteId)) : [];
  const activeCount = steps.filter(({ enabled }) => enabled).length;
  const path = `configuration.processing.${chain}`;
  const activePath = `${path}[${selectedIndex}]`;
  const pathErrors = Object.entries(fieldErrors).filter(([key]) => key.startsWith(path));
  const stepActionIndex = steps.findIndex((step) => step.id === stepMenu?.id);
  const stepAction = steps[stepActionIndex];
  const beforeIndex = addMenu?.beforeId === undefined ? undefined : steps.findIndex(({ id }) => id === addMenu.beforeId);
  const canInsert = (type: StepType) => steps.length < maxStepsPerChain
    && (type !== 'PeakTable' || !steps.some((step) => step.type === type));

  useLayoutEffect(() => {
    if (beforeIndex === -1) setAddMenu(undefined);
  }, [beforeIndex]);

  useLayoutEffect(() => {
    if (!locate || handledLocate.current === locate) return;
    const target = locate.target;
    const exists = target?.kind === 'step' && steps.some(({ id }) => id === target.id);
    if (exists && selected?.id !== target.id) {
      setSelectedId(target.id);
      return;
    }
    handledLocate.current = locate;
    const root = sectionRef.current;
    if (!root) return;
    if (!exists) {
      root.focus();
      return;
    }
    const fields = Array.from(root.querySelectorAll<HTMLElement>('[data-processing-field]'));
    const exact = fields.find((element) => element.dataset.processingField === target.field);
    const parameters = target.field === 'parameters'
      ? fields.filter((element) => element.dataset.processingField?.startsWith('parameters.')) : [];
    const group = target.field === 'parameters'
      ? root.querySelector<HTMLElement>('[data-processing-parameters]') : null;
    const step = Array.from(root.querySelectorAll<HTMLElement>('[data-processing-step]'))
      .find((element) => element.dataset.processingStep === target.id);
    (exact ?? (parameters.length === 1 ? parameters[0] : group) ?? step ?? root).focus();
  }, [locate, selected?.id, steps]);

  const visibleParameters = selected ? selectedSpec?.parameters.filter(parameter =>
    (parameter.visible?.(selected.parameters) ?? true) ||
    (parameter.group === 'formatting' && Boolean(fieldErrors[`${activePath}.parameters.${parameter.key}`])) ||
    (isDormantSmoothBound(selected, parameter.key) && (
      Boolean(fieldErrors[`${activePath}.parameters.${parameter.key}`]) ||
      (focusedSmoothBound?.stepId === selected.id && focusedSmoothBound.key === parameter.key)))) ?? [] : [];

  function renderParameter(parameter: StepParameter, step: ProcessingStep,
    input?: { readOnly?: boolean; hint?: string }) {
    const fieldError = fieldErrors[`${activePath}.parameters.${parameter.key}`];
    const repairingDormantSmoothBound = isDormantSmoothBound(step, parameter.key);
    const raw = step.parameters[parameter.key] ?? parameter.displayDefault ?? parameter.initial;
    // Project the legacy exact numeric aliases to select options without rewriting the draft.
    const numericPrecision = /^(x|y)Decimals$/u.test(parameter.key)
      || (/^(x|y)SignificantFigures$/u.test(parameter.key) && /^[0-9]+$/u.test(raw));
    const exponent = /[eE]([+-]?\d+)$/u.exec(raw)?.[1];
    const canProject = numericPrecision && raw.length <= 100 && raw === raw.trim()
      && (exponent === undefined || Math.abs(Number(exponent)) <= 100);
    const current = (canProject ? shiftDecimal(raw.replace(/(\d)\.(?=[eE]|$)/u, '$1'), 0) : null) ?? raw;
    let options = parameter.options;
    if (step.type === 'ConvertX' && parameter.key === 'unit') {
      if (methodType === 'Scan') options = scanWavelengthUnits;
      else if (methodType === 'TimeDrive') options = timeAxisUnits;
    } else if (step.type === 'Arithmetic' && parameter.key === 'operator' && step.parameters.operand === 'Reference') {
      options = ['+', '-'];
    }
    const set = (value: string) => {
      if (input?.readOnly) return;
      const parameters = { ...step.parameters, [parameter.key]: value };
      if (step.type === 'PeakTable' && parameter.key === 'topCount' && value === '') delete parameters.topCount;
      if (step.type === 'PeakTable' && (parameter.key === 'xPrecisionMode' || parameter.key === 'yPrecisionMode')
        && value === 'DecimalPlace') delete parameters[parameter.key];
      if (step.type === 'ConvertX' && parameter.key === 'unit') {
        parameters.delta = convertXIntervals[value] ?? parameters.delta;
      }
      edit(step.id, { parameters });
    };
    if (['overRange', 'peaks', 'bases', 'refinePosition'].includes(parameter.key)) return <FormControlLabel key={parameter.key}
      label={parameter.label} control={<Switch size="small" checked={current === 'true'}
        slotProps={{ input: { 'data-processing-field': `parameters.${parameter.key}` } as HTMLAttributes<HTMLInputElement> }}
        onChange={(_, checked) => set(String(checked))} />} />;
    return <TextField
      key={parameter.key} label={parameter.label} size="small" select={Boolean(options)}
      value={current} sx={formControlSx}
      error={Boolean(fieldErrors[`${activePath}.parameters`] || fieldError)}
      helperText={input || repairingDormantSmoothBound ? fieldError || input?.hint : undefined}
      onFocus={repairingDormantSmoothBound ? () => setFocusedSmoothBound({ stepId: step.id, key: parameter.key }) : undefined}
      onBlur={repairingDormantSmoothBound ? () => setFocusedSmoothBound(current =>
        current?.stepId === step.id && current.key === parameter.key ? undefined : current) : undefined}
      onChange={(event) => set(event.target.value)}
      slotProps={options
        ? { select: { SelectDisplayProps: { 'data-processing-field': `parameters.${parameter.key}` } as HTMLAttributes<HTMLDivElement> } }
        : { htmlInput: { maxLength: 100, readOnly: input?.readOnly, 'data-processing-field': `parameters.${parameter.key}` } }}>
      {options?.map((option) => <MenuItem key={option} value={option}>{step.type === 'ConvertX' && option === 'A' ? 'Å' : parameterOptionLabel(option)}</MenuItem>)}
      {options && current && !options.includes(current) &&
        <MenuItem value={current} disabled>{current} (unsupported)</MenuItem>}
    </TextField>;
  }

  function update(items: ProcessingStep[]) {
    onChange({ ...configuration, [chain]: items });
  }

  function edit(id: string, changes: Partial<ProcessingStep>) {
    update(steps.map((step) => step.id === id ? { ...step, ...changes } : step));
  }

  function insert(type: StepType, after: number, source?: ProcessingStep) {
    if (!canInsert(type)) return;
    const preceding = steps.slice(0, after + 1);
    const added = newProcessingStep(type, allSteps, source, source ? undefined : processingInputRange(range, preceding));
    if (methodType === 'TimeDrive' && type === 'ConvertX' && !source)
      added.parameters = timeConvertXDefaults(timeAxisUnit, preceding);
    if (methodType === 'Scan' && chain === 'preProcessChain' && type === 'ConvertX' && !source) {
      const target = scanConvertXTarget(preceding);
      if (target) added.parameters = { unit: target, delta: convertXIntervals[target] };
    }
    if (methodType === 'Scan' && chain === 'preProcessChain' && type === 'ConvertY' && !source) {
      const target = scanConvertYTarget(scanOrdinate, preceding);
      if (target) added.parameters.unit = target;
    }
    update([...preceding, added, ...steps.slice(after + 1)]);
    setSelectedId(added.id);
  }

  function insertBefore(type: StepType, id: string) {
    const index = steps.findIndex((step) => step.id === id);
    if (index >= 0) insert(type, index - 1);
  }

  function move(from: number, to: number) {
    if (from < 0 || to < 0 || from === to || to >= steps.length) return;
    const next = steps.slice();
    const [moved] = next.splice(from, 1);
    next.splice(to, 0, moved);
    update(next);
    setSelectedId(moved.id);
  }

  function remove(id: string) {
    const index = steps.findIndex((step) => step.id === id);
    const next = steps.filter((step) => step.id !== id);
    update(next);
    if (id === selected?.id) setSelectedId(next[Math.min(index, next.length - 1)]?.id);
    setDeleteId(undefined);
  }

  function requestRemove(id: string) {
    if (allSteps.some(({ dependsOn }) => dependsOn.includes(id))) setPendingDeleteId(id);
    else remove(id);
  }

  return <Stack spacing={1.5} tabIndex={-1} ref={(node) => { sectionRef.current = node; focusRef?.(node); }} sx={{ containerType: 'inline-size', outlineOffset: 3 }}>
    <Stack direction="row" sx={{ justifyContent: 'space-between', alignItems: 'baseline', gap: 1 }}>
      <Typography variant="h2">{label}</Typography>
      <Typography variant="caption" color="text.secondary">{activeCount} / {steps.length} active</Typography>
    </Stack>
    {pathErrors.length > 0 && <Alert severity="error">
      {pathErrors.map(([field, issue]) => <Button
        key={field} size="small" color="error" sx={{ display: 'block', textAlign: 'left', whiteSpace: 'normal', p: 0 }}
        onClick={() => { setSelectedId(steps[Number(field.match(/\[(\d+)\]/)?.[1])]?.id); }}>{issue}</Button>)}
    </Alert>}
    <Box sx={{
      display: 'grid', gap: 1.5, gridTemplateColumns: 'minmax(0, 1fr)', alignItems: 'start',
      '@container (min-width: 49rem)': { gridTemplateColumns: 'minmax(0, 1fr) clamp(210px, 29cqw, 320px)' },
    }}>
      <Box sx={{
        display: 'grid', gap: 1.5, minWidth: 0, alignItems: 'start',
        gridTemplateColumns: 'minmax(0, 1fr)',
        '@container (min-width: 68rem)': { gridTemplateColumns: 'minmax(210px, 0.65fr) minmax(0, 1fr)' },
      }}>
        <Box sx={panelSx}>
          <PanelHeading action={<Button variant="contained" size="small" startIcon={<AddIcon />}
            aria-haspopup={types.length > 1 ? 'menu' : undefined}
            aria-expanded={addMenu && beforeIndex === undefined ? true : undefined}
            disabled={types.length === 0 || steps.length >= maxStepsPerChain}
            onClick={(event) => {
              if (types.length === 1) insert(types[0], selected ? selectedIndex : -1);
              else setAddMenu({ anchor: event.currentTarget });
            }}>{types.length === 1 ? `Add ${stepTypes[types[0]].label}` : 'Add Step'}</Button>}>Pipeline</PanelHeading>
          <Box sx={{ p: 1 }}>
            {steps.length === 0 && <Typography color="text.secondary" variant="body2" sx={{ px: 0.5, py: 1 }}>No processing steps.</Typography>}
            <Box component="ol" aria-label={`${label} pipeline steps`}
              sx={{ display: 'grid', gap: 0.5, m: 0, p: 0, listStyle: 'none' }}>
              {steps.map((step, index) => <Box component="li" key={step.id}
                onDragOver={(event) => { if (draggedId) event.preventDefault(); }}
                onDrop={(event) => {
                  if (!draggedId) return;
                  event.preventDefault();
                  move(steps.findIndex(({ id }) => id === draggedId), index);
                  setDraggedId(undefined);
                }}
                sx={{
                  display: 'flex', alignItems: 'center', borderRadius: 1, gap: 0.25, minWidth: 0,
                  border: '1px solid', borderColor: selected?.id === step.id ? 'primary.main' : 'var(--wb-rule)',
                  backgroundColor: selected?.id === step.id ? 'action.selected' : 'background.paper',
                }}>
                <Box component="span" draggable
                  title="Drag to reorder" aria-hidden="true"
                  onDragStart={(event) => {
                    event.dataTransfer.effectAllowed = 'move';
                    event.dataTransfer.setData('text/plain', step.id);
                    setDraggedId(step.id);
                  }} onDragEnd={() => setDraggedId(undefined)} sx={{ display: 'flex', cursor: 'grab', ml: 0.25 }}>
                  <DragIndicatorIcon sx={{ fontSize: 16, color: 'text.secondary' }} />
                </Box>
                <Checkbox size="small" checked={step.enabled} onChange={(_, enabled) => edit(step.id, { enabled })}
                  slotProps={{ input: { 'aria-label': `Enable ${step.name}` } }} sx={{ p: 0.5 }} />
                <Button size="small" color="inherit" aria-pressed={selected?.id === step.id} data-processing-step={step.id}
                  onClick={() => setSelectedId(step.id)}
                  sx={{ flex: 1, minWidth: 0, justifyContent: 'flex-start', textAlign: 'left', py: 0.5,
                    textTransform: 'none', color: step.enabled ? 'text.primary' : 'text.secondary' }}>
                  <Box sx={{ minWidth: 0 }}>
                    <Typography component="span" variant="body2" sx={{ display: 'block', overflowWrap: 'anywhere' }}>{index + 1}. {step.name || '(Unnamed step)'}</Typography>
                    <Typography component="span" variant="caption" color="text.secondary" sx={{ display: 'block', lineHeight: 1.2, overflowWrap: 'anywhere' }}>
                      {stepSummary(step)}
                      {step.dependsOn.length ? ` · ${step.dependsOn.length} reference${step.dependsOn.length === 1 ? '' : 's'}` : ''}
                    </Typography>
                  </Box>
                </Button>
                <IconButton size="small" aria-label={`Actions for ${step.name}`} aria-haspopup="menu"
                  onClick={(event) => setStepMenu({ anchor: event.currentTarget, id: step.id })}>
                  <MoreHorizIcon fontSize="small" />
                </IconButton>
              </Box>)}
            </Box>
          </Box>
        </Box>
        {selected && <Box sx={panelSx}>
          <PanelHeading>Step Parameters · {selectedSpec?.label ?? selected.type}</PanelHeading>
          <Stack sx={{ p: 1.25 }} spacing={1.25} tabIndex={-1} aria-label="Step Parameters" data-processing-parameters>
            <FormGrid>
              <TextField label="Step name" size="small" value={selected.name} sx={formControlSx}
                onChange={(event) => edit(selected.id, { name: event.target.value })}
                error={Boolean(fieldErrors[`${activePath}.name`])} helperText={fieldErrors[`${activePath}.name`]}
                slotProps={{ htmlInput: { maxLength: 100, 'data-processing-field': 'name' } }} />
              {visibleParameters.filter(({ group }) => !group).flatMap(parameter =>
                pairedPeak && parameter.key === 'threshold' ? [
                  ...pairedThresholdFields.map(field => renderParameter(field, selected,
                    { hint: field.hint, readOnly: !canEditPeakPair })),
                  ...(Object.hasOwn(selected.parameters, 'threshold') || fieldErrors[`${activePath}.parameters.threshold`]
                    ? [renderParameter({ ...parameter, label: 'Legacy threshold (unused)', initial: '' }, selected, { readOnly: true })] : []),
                ] : [renderParameter(parameter, selected)])}
            </FormGrid>
            {recordedPreview && selected.type === 'Interpolate' && earlier.some(step => step.enabled && step.type === 'ConvertX') &&
              <Typography variant="caption" color="text.secondary">
                Converted bounds depend on the recorded spectrum. Select the preceding enabled step and calculate an Up to selected step preview before entering Start and End.
              </Typography>}
            {selected.type === 'PeakTable' && !pairedPeak && canEditPeakPair &&
              <Button size="small" sx={{ alignSelf: 'flex-start' }} onClick={() => edit(selected.id, {
                parameters: { ...selected.parameters, thresholdA: '0.1', thresholdT: '1' },
              })}>Use separate A and %T thresholds</Button>}
            {pairedPeak && !canEditPeakPair && <Typography variant="caption" color="text.secondary">
              Separate thresholds are read-only in this editor.
            </Typography>}
            {selected.type === 'PeakTable' && (
              <Box component="fieldset" sx={{ border: '1px solid var(--wb-rule)', borderRadius: 'var(--wb-radius)', m: 0, p: 1, minWidth: 0 }}>
                <Typography component="legend" variant="caption" sx={{ px: 0.5 }}>Formatting</Typography>
                <FormGrid>{visibleParameters.filter(({ group }) => group === 'formatting')
                  .map(parameter => renderParameter(parameter, selected))}</FormGrid>
              </Box>
            )}
            {previewPorts && referenceRequired(selected.type, selected.parameters) && <ProcessingReferenceField
              key={selected.id} params={selected.parameters} ports={previewPorts}
              error={fieldErrors[`${activePath}.parameters.referenceAcquisitionId`]}
              onPin={pin => {
                const parameters = { ...selected.parameters };
                for (const key of referenceFields) delete parameters[key];
                edit(selected.id, { parameters: { ...parameters, ...pin } });
              }} />}
            {selected.type === 'Equation' && <>
              {onEditFormula && <Button size="small" sx={{ alignSelf: 'flex-start' }}
                onClick={() => onEditFormula(selected.id)}>Edit Formula separately</Button>}
              <EquationFormulaFields key={selected.id} formula={selected.equation}
                fieldError={fieldErrors[`${activePath}.equation`]} onChange={(equation) => edit(selected.id, { equation })} />
            </>}
            <Box component="fieldset" tabIndex={-1} data-processing-field="dependsOn" sx={{ border: '1px solid var(--wb-rule)', m: 0, px: 1, borderRadius: 1, minWidth: 0 }}>
              <Typography component="legend" variant="caption" sx={{ px: 0.5 }}>References to earlier steps</Typography>
              {candidateIds.size === 0 && invalidDependencies.length === 0 &&
                <Typography variant="caption" color="text.secondary">No available earlier steps.</Typography>}
              {earlier.filter(({ id }) => candidateIds.has(id)).map((step) => {
                const checked = selected.dependsOn.includes(step.id);
                return <Box component="label" key={step.id} sx={{ display: 'flex', alignItems: 'center', gap: 0.25, cursor: 'pointer' }}>
                  <Checkbox size="small" checked={checked} sx={{ p: 0.5 }} onChange={(_, on) => edit(selected.id, {
                    dependsOn: on ? [...selected.dependsOn, step.id] : selected.dependsOn.filter((id) => id !== step.id),
                  })} />
                  <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{referenceLabels.get(step.id) ?? step.name}</Typography>
                </Box>;
              })}
              {invalidDependencies.map((id) => {
                const reference = referenceLabels.get(id);
                const reason = !reference ? '' : earlier.some((step) => step.id === id) ? ' (disabled)' : ' (not earlier)';
                return <Stack key={id} direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', gap: 0.5 }}>
                  <Typography variant="caption" color="error" sx={{ overflowWrap: 'anywhere' }}>
                    Unavailable reference: {reference ?? id}{reason}
                  </Typography>
                  <Button size="small" onClick={() => edit(selected.id, {
                    dependsOn: selected.dependsOn.filter((dependency) => dependency !== id),
                  })}>Remove</Button>
                </Stack>;
              })}
            </Box>
          </Stack>
        </Box>}
      </Box>
      <Box sx={panelSx}>
        <PanelHeading>{recordedPreview ? 'Spectrum Preview' : 'Configuration Preview'}</PanelHeading>
        <Stack spacing={0.75} sx={{ p: 1.25 }}>
          {recordedPreview && <>
            <RecordedSpectrumPreview steps={steps} selectedId={selected?.id} ports={recordedPreview} />
            <Typography variant="subtitle2" sx={{ borderTop: '1px solid var(--wb-rule)', pt: 1 }}>
              Configuration &amp; impact
            </Typography>
          </>}
          {!recordedPreview && <Typography variant="caption" color="text.secondary">
            Configuration and impact only. No data is processed.
          </Typography>}
          {selected && <>
            <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{selected.name || '(Unnamed step)'} · {selected.enabled ? 'Active' : 'Disabled'}</Typography>
            {Object.entries(selected.parameters).filter(([key]) => !referenceFields.some(field => field === key)).map(([key, value]) =>
              <Typography key={key} variant="caption" sx={{ overflowWrap: 'anywhere' }}>{key}: {value || '—'}</Typography>)}
            <Typography variant="subtitle2">Downstream order</Typography>
            {later.length ? later.map((step) => <Typography key={step.id} variant="body2" sx={{ overflowWrap: 'anywhere' }}>
              {step.name || '(Unnamed step)'}{step.enabled ? '' : ' (disabled)'}
            </Typography>) : <Typography variant="caption" color="text.secondary">No later steps.</Typography>}
            {affected.length > 0 && <Typography variant="caption" sx={{ overflowWrap: 'anywhere' }}>
              Explicit dependents: {affected.map(({ id, name }) => referenceLabels.get(id) ?? name).join(', ')}
            </Typography>}
          </>}
          {revision && <Typography variant="caption" color="text.secondary" title={revision}>
            Saved processing revision · {revision.slice(0, 15)}
          </Typography>}
        </Stack>
      </Box>
    </Box>
    <Menu anchorEl={addMenu?.anchor ?? null} open={Boolean(addMenu?.anchor.isConnected) && beforeIndex !== -1}
      onClose={() => setAddMenu(undefined)}>
      {beforeIndex !== undefined && beforeIndex >= 0 && <ListSubheader>Insert before step {beforeIndex + 1}</ListSubheader>}
      {types.map((type) => <MenuItem key={type} disabled={!canInsert(type)}
        onClick={() => {
          if (!addMenu?.anchor.isConnected) return;
          if (addMenu.beforeId !== undefined) insertBefore(type, addMenu.beforeId);
          else insert(type, selected ? selectedIndex : -1);
          setAddMenu(undefined);
        }}>{stepTypes[type].label}</MenuItem>)}
    </Menu>
    <Menu anchorEl={stepMenu?.anchor ?? null} open={Boolean(stepMenu)} onClose={() => setStepMenu(undefined)}
      slotProps={{ transition: { onExited: () => {
        // Release the row menu's focus trap before opening the next popover or dialog.
        if (pendingDeleteId) {
          setDeleteId(pendingDeleteId);
          setPendingDeleteId(undefined);
        } else if (pendingInsert) {
          if (pendingInsert.anchor.isConnected) setAddMenu((current) => current ?? pendingInsert);
          setPendingInsert(undefined);
        }
      } } }}>
      <MenuItem disabled={!stepAction || stepAction.type === 'PeakTable' || steps.length >= maxStepsPerChain}
        onClick={() => {
          if (stepAction) insert(stepAction.type as StepType, stepActionIndex, stepAction);
          setStepMenu(undefined);
        }}>Duplicate</MenuItem>
      <MenuItem disabled={!stepAction || types.length === 0 || steps.length >= maxStepsPerChain}
        onClick={() => {
          if (stepAction && stepMenu) {
            if (types.length === 1) insertBefore(types[0], stepAction.id);
            else setPendingInsert({ anchor: stepMenu.anchor, beforeId: stepAction.id });
          }
          setStepMenu(undefined);
        }}>{types.length === 1 ? `Insert ${stepTypes[types[0]].label} before` : 'Insert step before…'}</MenuItem>
      <MenuItem disabled={stepActionIndex < 1} onClick={() => { move(stepActionIndex, stepActionIndex - 1); setStepMenu(undefined); }}>Move up</MenuItem>
      <MenuItem disabled={stepActionIndex < 0 || stepActionIndex >= steps.length - 1} onClick={() => {
        move(stepActionIndex, stepActionIndex + 1); setStepMenu(undefined);
      }}>Move down</MenuItem>
      <MenuItem onClick={() => { if (stepAction) requestRemove(stepAction.id); setStepMenu(undefined); }}>Delete</MenuItem>
    </Menu>
    <Dialog open={Boolean(deleteId)} onClose={() => setDeleteId(undefined)} fullWidth maxWidth="xs" aria-labelledby="processing-delete-title">
      <DialogTitle id="processing-delete-title">Delete referenced step?</DialogTitle>
      <DialogContent>
        <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
          {directRefs.map(({ id, name }) => referenceLabels.get(id) ?? name).join(', ')} will have unresolved references. Resolve them before saving.
        </Typography>
      </DialogContent>
      <DialogActions>
        <Button autoFocus onClick={() => setDeleteId(undefined)}>Cancel</Button>
        <Button color="error" onClick={() => { if (deleteId) remove(deleteId); }}>Delete step</Button>
      </DialogActions>
    </Dialog>
  </Stack>;
}
