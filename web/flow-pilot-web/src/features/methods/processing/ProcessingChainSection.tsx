import { useLayoutEffect, useRef, useState, type HTMLAttributes } from 'react';
import { createPortal } from 'react-dom';
import {
  ArrowDown,
  ArrowUp,
  ChevronDown,
  Copy,
  CornerUpLeft,
  GripVertical,
  MoreVertical,
  Plus,
  Trash2,
} from 'lucide-react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Divider from '@mui/material/Divider';
import IconButton from '@mui/material/IconButton';
import ListItemIcon from '@mui/material/ListItemIcon';
import ListItemText from '@mui/material/ListItemText';
import ListSubheader from '@mui/material/ListSubheader';
import Menu from '@mui/material/Menu';
import MenuItem from '@mui/material/MenuItem';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { parseNumberDraft, shiftDecimal } from '../../../shared/ui/inputs/numberDraft';
import { FormCardGrid, FormInput, FormNumberInput, FormSelect } from '../../../shared/ui/form';
import Switch from '@mui/material/Switch';
import FormControlLabel from '@mui/material/FormControlLabel';
import { RecordedSpectrumPreview, type RecordedSpectrumPreviewPorts } from './RecordedSpectrumPreview';
import { ProcessingReferenceField, referenceFields, referenceRequired } from './ProcessingReferenceField';
import {
  emptyEquationFormula,
  emptyEquationPreviewEntry,
  EquationFormulaFields,
  equationPreviewKey,
  requestEquationPreview,
  type EquationPreviewDiagnostic,
  type EquationPreviewEntry,
} from './EquationFormulaFields';
import { EquationPreviewPane, type EquationPreviewTab } from './EquationPreviewPane';
import { hasPeakThresholdPair } from './peakThresholdPair';
import type { MethodIssueLocation } from '../MethodIssuesInspector';
import type { TimeUnit } from '../timeDriveDraft';
import {
  allowedStepTypes, downstreamSteps, emptyProcessing, maxStepsPerChain, processingSections,
  newProcessingStep, processingInputRange, processingStepLabel, stepTypes, type StepParameter, type ProcessingAxisRange, type ChainKey, type ProcessingConfiguration, type ProcessingStep, type StepType,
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
  previewDock?: { open: boolean; target: HTMLDivElement | null };
  scanPeakThresholdPairVersion?: number | null;
  fieldErrors: Record<string, string>;
  focusRef?: (element: HTMLElement | null) => void;
  locate?: MethodIssueLocation;
  onEditFormula?: (stepId: string) => void;
  editingFormulaStep?: string;
  onFormulaSelectionLost?: () => void;
}

function PanelHeading({ children, action }: { children: React.ReactNode; action?: React.ReactNode }) {
  return (
    <Box
      sx={{
        minHeight: 'var(--wb-panel-header)',
        px: 'var(--wb-inset)',
        py: 0.75,
        borderBottom: '1px solid var(--wb-rule)',
        bgcolor: 'var(--wb-subtle)',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'space-between',
        gap: 0.75,
      }}
    >
      <Typography variant="h3" noWrap>{children}</Typography>
      {action}
    </Box>
  );
}

const panelSx = {
  minWidth: 0,
  display: 'flex',
  flexDirection: 'column',
  overflow: 'hidden',
  borderColor: 'var(--wb-rule)',
};

const unitBadgeSx = {
  px: 0.5,
  borderRadius: '2px',
  border: '1px solid var(--wb-info)',
  color: 'var(--wb-info)',
  fontSize: 10,
  fontWeight: 600,
  flexShrink: 0,
  lineHeight: '16px',
};

const shortAxisUnit = (unit: string) => (unit === 'A' ? 'Å' : parameterOptionLabel(unit));

function resolveStepUnitBadge(
  step: ProcessingStep,
  preceding: readonly ProcessingStep[],
  methodType: string,
  timeAxisUnit?: TimeUnit,
  scanOrdinate?: 'A' | '%T',
): string | null {
  if (step.type === 'ConvertX') {
    let fromUnit: string | undefined = methodType === 'TimeDrive' ? timeAxisUnit : methodType === 'Scan' || methodType === 'ScanningQuant' || methodType === 'ThermalDenaturation' ? 'nm' : undefined;
    for (const prev of preceding) {
      if (prev.enabled && prev.type === 'ConvertX' && prev.parameters.unit) {
        fromUnit = prev.parameters.unit;
      }
    }
    const toUnit = step.parameters.unit;
    if (!toUnit) return null;
    return fromUnit ? `${shortAxisUnit(fromUnit)} → ${shortAxisUnit(toUnit)}` : shortAxisUnit(toUnit);
  }
  if (step.type === 'ConvertY') {
    let fromUnit: string | undefined = scanOrdinate;
    for (const prev of preceding) {
      if (prev.enabled && prev.type === 'ConvertY' && prev.parameters.unit) {
        fromUnit = prev.parameters.unit;
      }
    }
    const toUnit = step.parameters.unit;
    if (!toUnit) return null;
    return fromUnit ? `${fromUnit} → ${toUnit}` : toUnit;
  }
  return null;
}

const numericParamKeys = new Set([
  'start', 'end', 'delta', 'value', 'factor', 'abscissaPoint', 'manualVal',
  'threshold', 'thresholdA', 'thresholdT', 'topCount',
]);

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
  methodType, chain, label, value, onChange, revision, range, timeAxisUnit, scanOrdinate, previewPorts, previewDock, scanPeakThresholdPairVersion, fieldErrors, focusRef, locate,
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
  const [dropTargetIndex, setDropTargetIndex] = useState<number | null>(null);
  const [equationPreviews, setEquationPreviews] = useState<Record<string, EquationPreviewEntry>>({});
  const [equationPreviewTab, setEquationPreviewTab] = useState<EquationPreviewTab>('current');
  const [equationSpectrumOpen, setEquationSpectrumOpen] = useState(false);
  const equationFormulaInputRef = useRef<HTMLTextAreaElement>(null);
  const equationTokenRef = useRef(0);
  const activeEquationTokensRef = useRef<Record<string, number>>({});
  const selectedStepIdRef = useRef<string | undefined>(undefined);
  const pendingFormulaLocateRef = useRef<{ stepId: string; issue?: EquationPreviewDiagnostic } | null>(null);
  const configuration = value ?? emptyProcessing;
  const steps = configuration[chain];
  const recordedPreview = chain === 'preProcessChain' && steps.some((step) =>
    ['Smooth', 'Derivative', 'Normalize', 'Arithmetic', 'Difference', 'ConvertX', 'ConvertY', 'Interpolate', 'PeakTable'].includes(step.type)) ? previewPorts : undefined;
  const allSteps = [...configuration.preProcessChain, ...configuration.postProcessChain];
  const types = allowedStepTypes(methodType, chain);
  const referenceLabels = new Map(processingSections(methodType).flatMap(({ key, label }) =>
    configuration[key].map((step, index) => [step.id, `${processingStepLabel(step)} · ${label} #${index + 1}`] as const)));
  const selectedIndex = Math.max(0, steps.findIndex(({ id }) => id === selectedId));
  const selected = steps[selectedIndex];
  const selectedStepId = selected?.id;
  selectedStepIdRef.current = selectedStepId;
  useLayoutEffect(() => {
    setFocusedSmoothBound(current => current?.stepId === selectedStepId ? current : undefined);
  }, [selectedStepId]);
  useLayoutEffect(() => {
    setEquationSpectrumOpen(false);
    return () => {
      if (!selectedStepId) return;
      // Invalidate any in-flight equation preview when switching away from this step.
      equationTokenRef.current += 1;
      activeEquationTokensRef.current[selectedStepId] = equationTokenRef.current;
      setEquationPreviews((current) => {
        const entry = current[selectedStepId];
        if (!entry?.running) return current;
        return { ...current, [selectedStepId]: { ...entry, running: false } };
      });
    };
  }, [selectedStepId]);
  useLayoutEffect(() => {
    const pending = pendingFormulaLocateRef.current;
    if (!pending || pending.stepId !== selectedStepId) return;
    const field = equationFormulaInputRef.current;
    if (!field) return;
    pendingFormulaLocateRef.current = null;
    field.focus();
    if (pending.issue) field.setSelectionRange(pending.issue.start, pending.issue.start + pending.issue.length);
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
    const hasGroupError = Boolean(fieldErrors[`${activePath}.parameters`]);
    const errorProp = fieldError || (hasGroupError ? true : undefined);
    const hintProp = input || repairingDormantSmoothBound ? (fieldError ? undefined : input?.hint) : undefined;
    if (options) {
      return (
        <FormSelect
          key={parameter.key}
          label={parameter.label}
          value={current}
          error={errorProp}
          hint={hintProp}
          onChange={set}
          selectDisplayProps={{ 'data-processing-field': `parameters.${parameter.key}` }}
        >
          {options.map((option) => (
            <MenuItem key={option} value={option}>
              {step.type === 'ConvertX' && option === 'A' ? 'Å' : parameterOptionLabel(option)}
            </MenuItem>
          ))}
          {current && !options.includes(current) && (
            <MenuItem value={current} disabled>{current} (unsupported)</MenuItem>
          )}
        </FormSelect>
      );
    }
    if (numericParamKeys.has(parameter.key)) {
      return (
        <FormNumberInput
          key={parameter.key}
          label={parameter.label}
          value={current}
          integer={parameter.key === 'topCount'}
          readOnly={input?.readOnly}
          error={errorProp}
          hint={hintProp}
          onValueChange={set}
          onFocus={repairingDormantSmoothBound ? () => setFocusedSmoothBound({ stepId: step.id, key: parameter.key }) : undefined}
          onBlur={repairingDormantSmoothBound ? () => setFocusedSmoothBound(cur =>
            cur?.stepId === step.id && cur.key === parameter.key ? undefined : cur) : undefined}
          htmlInputProps={{ maxLength: 100, 'data-processing-field': `parameters.${parameter.key}` }}
        />
      );
    }
    return (
      <FormInput
        key={parameter.key}
        label={parameter.label}
        value={current}
        readOnly={input?.readOnly}
        error={errorProp}
        hint={hintProp}
        onChange={(event) => set(event.target.value)}
        onFocus={repairingDormantSmoothBound ? () => setFocusedSmoothBound({ stepId: step.id, key: parameter.key }) : undefined}
        onBlur={repairingDormantSmoothBound ? () => setFocusedSmoothBound(cur =>
          cur?.stepId === step.id && cur.key === parameter.key ? undefined : cur) : undefined}
        htmlInputProps={{ maxLength: 100, 'data-processing-field': `parameters.${parameter.key}` }}
      />
    );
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

  function updateEquationValues(
    stepId: string,
    updater: (current: Record<string, string | undefined>) => Record<string, string | undefined>,
  ) {
    setEquationPreviews((current) => {
      const entry = current[stepId] ?? emptyEquationPreviewEntry;
      return { ...current, [stepId]: { ...entry, values: updater(entry.values) } };
    });
  }

  function resetEquationPreview(stepId: string) {
    equationTokenRef.current += 1;
    activeEquationTokensRef.current[stepId] = equationTokenRef.current;
    setEquationPreviews((current) => {
      const entry = current[stepId];
      if (!entry || (!entry.running && !entry.preview)) return current;
      return { ...current, [stepId]: { ...entry, running: false, preview: undefined } };
    });
  }

  async function calculateEquationPreview(step: ProcessingStep, values: Record<string, string | undefined>) {
    const stepId = step.id;
    const definition = step.equation ?? emptyEquationFormula;
    const requestKey = equationPreviewKey(definition, values);
    const token = ++equationTokenRef.current;
    activeEquationTokensRef.current[stepId] = token;
    setEquationPreviewTab('current');
    setEquationPreviews((current) => ({
      ...current,
      [stepId]: { values, running: true, preview: undefined },
    }));
    try {
      const result = await requestEquationPreview(definition, values);
      if (selectedStepIdRef.current !== stepId || activeEquationTokensRef.current[stepId] !== token) return;
      setEquationPreviews((current) => {
        const entry = current[stepId] ?? { values, running: false };
        return { ...current, [stepId]: { ...entry, running: false, preview: { key: requestKey, result } } };
      });
    } catch (error) {
      if (selectedStepIdRef.current !== stepId || activeEquationTokensRef.current[stepId] !== token) return;
      setEquationPreviews((current) => {
        const entry = current[stepId] ?? { values, running: false };
        return {
          ...current,
          [stepId]: {
            ...entry,
            running: false,
            preview: { key: requestKey, error: error instanceof Error ? error.message : 'Equation preview failed.' },
          },
        };
      });
    }
  }

  function locateEquationIssue(stepId: string, issue?: EquationPreviewDiagnostic) {
    if (selected?.id !== stepId) {
      pendingFormulaLocateRef.current = { stepId, issue };
      setSelectedId(stepId);
      return;
    }
    const field = equationFormulaInputRef.current;
    field?.focus();
    if (issue) field?.setSelectionRange(issue.start, issue.start + issue.length);
  }

  const showInlinePreview = !previewDock?.open;
  const hasPreviewSurface = showInlinePreview || Boolean(previewDock?.target);
  const isEquationSelected = selected?.type === 'Equation';
  const previewHeading = isEquationSelected
    ? 'Equation Results'
    : recordedPreview
      ? 'Spectrum Preview'
      : 'Configuration Preview';
  const previewBody = isEquationSelected ? (
    <Stack spacing={0.75}>
      <EquationPreviewPane
        steps={steps}
        selectedStep={selected}
        selectedFieldError={fieldErrors[`${activePath}.equation`]}
        entries={equationPreviews}
        tab={equationPreviewTab}
        onTabChange={setEquationPreviewTab}
        spectrumOpen={equationSpectrumOpen}
        recordedPreview={recordedPreview}
        onSelectStep={setSelectedId}
        onLocateIssue={locateEquationIssue}
      />
      {revision && <Typography variant="caption" color="text.secondary" className="tabular-nums" title={revision}>
        Saved processing revision · {revision.slice(0, 15)}
      </Typography>}
    </Stack>
  ) : (
    <Stack spacing={0.75}>
      {recordedPreview && <>
        <RecordedSpectrumPreview steps={steps} selectedId={selected?.id} ports={recordedPreview} />
        <Typography variant="h3" sx={{ borderTop: '1px solid var(--wb-rule)', pt: 1 }}>
          Configuration &amp; impact
        </Typography>
      </>}
      {!recordedPreview && <Typography variant="caption" color="text.secondary">
        Configuration and impact only. No data is processed.
      </Typography>}
      {selected && <>
        <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{processingStepLabel(selected)} · {selected.enabled ? 'Active' : 'Disabled'}</Typography>
        {Object.entries(selected.parameters).filter(([key]) => !referenceFields.some(field => field === key)).map(([key, val]) =>
          <Typography key={key} variant="caption" className="tabular-nums" sx={{ overflowWrap: 'anywhere' }}>{key}: {val || '—'}</Typography>)}
        <Typography variant="h3">Downstream order</Typography>
        {later.length ? later.map((step) => <Typography key={step.id} variant="body2" sx={{ overflowWrap: 'anywhere' }}>
          {processingStepLabel(step)}{step.enabled ? '' : ' (disabled)'}
        </Typography>) : <Typography variant="caption" color="text.secondary">No later steps.</Typography>}
        {affected.length > 0 && <Typography variant="caption" sx={{ overflowWrap: 'anywhere' }}>
          Explicit dependents: {affected.map(step => referenceLabels.get(step.id) ?? processingStepLabel(step)).join(', ')}
        </Typography>}
      </>}
      {revision && <Typography variant="caption" color="text.secondary" className="tabular-nums" title={revision}>
        Saved processing revision · {revision.slice(0, 15)}
      </Typography>}
    </Stack>
  );

  return <Stack spacing={1.5} tabIndex={-1} ref={(node) => { sectionRef.current = node; focusRef?.(node); }} sx={{ containerType: 'inline-size', outlineOffset: 3 }}>
    <Stack direction="row" sx={{ justifyContent: 'space-between', alignItems: 'center', gap: 1 }}>
      <Typography variant="h2">{label}</Typography>
      <Typography variant="caption" color="text.secondary" className="tabular-nums">{activeCount} / {steps.length} active</Typography>
    </Stack>
    {pathErrors.length > 0 && <Alert severity="error">
      {pathErrors.map(([field, issue]) => <Button
        key={field} size="small" color="error" sx={{ display: 'block', textAlign: 'left', whiteSpace: 'normal', p: 0 }}
        onClick={() => { setSelectedId(steps[Number(field.match(/\[(\d+)\]/)?.[1])]?.id); }}>{issue}</Button>)}
    </Alert>}
    <Box
      sx={
        showInlinePreview
          ? {
              minHeight: 400,
              display: 'grid',
              gridTemplateColumns: 'minmax(0, 1fr)',
              gap: 1.5,
              alignItems: 'start',
              '@container (min-width: 640px) and (max-width: 959px)': {
                gridTemplateColumns: 'minmax(230px, 270px) minmax(0, 1fr)',
                '& > :nth-of-type(3)': { gridColumn: '1 / -1' },
              },
              '@container (min-width: 960px)': {
                gridTemplateColumns: '256px minmax(300px, 1.05fr) minmax(260px, 0.95fr)',
              },
            }
          : {
              minHeight: 400,
              display: 'grid',
              gridTemplateColumns: 'minmax(0, 1fr)',
              gap: 1.5,
              alignItems: 'start',
              '@container (min-width: 600px)': {
                gridTemplateColumns: 'minmax(225px, 260px) minmax(0, 1fr)',
              },
            }
      }
    >
      <Paper variant="outlined" sx={panelSx}>
        <PanelHeading action={<Button variant="contained" size="small" startIcon={<Plus size={14} />}
          endIcon={types.length > 1 ? <ChevronDown size={13} /> : undefined}
          aria-haspopup={types.length > 1 ? 'menu' : undefined}
          aria-expanded={addMenu && beforeIndex === undefined ? true : undefined}
          disabled={types.length === 0 || steps.length >= maxStepsPerChain}
          onClick={(event) => {
            if (types.length === 1) insert(types[0], selected ? selectedIndex : -1);
            else setAddMenu({ anchor: event.currentTarget });
          }}>{types.length === 1 ? `Add ${stepTypes[types[0]].label}` : 'Add Step'}</Button>}>Pipeline</PanelHeading>
        <Box sx={{ p: 'var(--wb-inset)' }}>
          {steps.length === 0 && <Typography color="text.secondary" variant="body2" sx={{ px: 0.5, py: 1 }}>No processing steps.</Typography>}
          <Box component="ol" aria-label={`${label} pipeline steps`}
            sx={{ display: 'grid', gap: 0.75, m: 0, p: 0, listStyle: 'none' }}>
            {steps.map((step, index) => {
              const isSelected = selected?.id === step.id;
              const summary = stepSummary(step);
              const unitBadge = resolveStepUnitBadge(step, steps.slice(0, index), methodType, timeAxisUnit, scanOrdinate);
              const displayName = `${index + 1}. ${processingStepLabel(step)}`;
              return (
                <Paper
                  component="li"
                  variant="outlined"
                  key={step.id}
                  onDragOver={(event) => {
                    if (!draggedId) return;
                    event.preventDefault();
                    setDropTargetIndex(index);
                  }}
                  onDragLeave={() => setDropTargetIndex((cur) => (cur === index ? null : cur))}
                  onDrop={(event) => {
                    if (!draggedId) return;
                    event.preventDefault();
                    move(steps.findIndex(({ id }) => id === draggedId), index);
                    setDraggedId(undefined);
                    setDropTargetIndex(null);
                  }}
                  sx={{
                    px: 0.75,
                    py: 0.65,
                    borderRadius: 'var(--wb-radius)',
                    minWidth: 0,
                    borderColor: isSelected ? 'var(--wb-selection-border)' : 'var(--wb-rule)',
                    bgcolor: isSelected ? 'var(--wb-selection)' : 'var(--wb-surface)',
                    boxShadow:
                      dropTargetIndex === index
                        ? 'inset 0 -2px var(--wb-accent)'
                        : isSelected
                          ? 'inset 2px 0 var(--wb-accent)'
                          : undefined,
                  }}
                >
                  <Stack direction="row" spacing={0.25} sx={{ alignItems: 'center', justifyContent: 'space-between', minWidth: 0 }}>
                    <Stack direction="row" spacing={0.25} sx={{ alignItems: 'center', minWidth: 0, flex: 1 }}>
                      <Box
                        component="span"
                        draggable
                        title="Drag to reorder"
                        aria-hidden="true"
                        onDragStart={(event) => {
                          event.dataTransfer.effectAllowed = 'move';
                          event.dataTransfer.setData('text/plain', step.id);
                          setDraggedId(step.id);
                        }}
                        onDragEnd={() => {
                          setDraggedId(undefined);
                          setDropTargetIndex(null);
                        }}
                        sx={{ display: 'flex', cursor: 'grab', color: 'var(--wb-muted)', flexShrink: 0 }}
                      >
                        <GripVertical size={13} aria-hidden="true" />
                      </Box>
                      <Checkbox
                        size="small"
                        checked={step.enabled}
                        onChange={(_, enabled) => edit(step.id, { enabled })}
                        slotProps={{ input: { 'aria-label': `Enable ${processingStepLabel(step)}` } }}
                        sx={{ p: 0.25 }}
                      />
                      <Button
                        size="small"
                        color="inherit"
                        aria-pressed={isSelected}
                        data-processing-step={step.id}
                        onClick={() => setSelectedId(step.id)}
                        sx={{
                          flex: 1,
                          minWidth: 0,
                          justifyContent: 'flex-start',
                          textAlign: 'left',
                          px: 0.5,
                          py: 0.25,
                          textTransform: 'none',
                          display: 'block',
                          color: 'var(--wb-text)',
                        }}
                      >
                        <Tooltip title={displayName} enterDelay={450} placement="top-start">
                          <Typography
                            component="span"
                            variant="body2"
                            noWrap
                            sx={{
                              display: 'block',
                              fontWeight: isSelected ? 600 : 500,
                              textDecoration: step.enabled ? 'none' : 'line-through',
                              opacity: step.enabled ? 1 : 0.55,
                            }}
                          >
                            {displayName}
                          </Typography>
                        </Tooltip>
                        <Stack direction="row" spacing={0.5} sx={{ mt: 0.25, alignItems: 'center', justifyContent: 'space-between', minWidth: 0 }}>
                          <Tooltip title={summary} enterDelay={450} placement="bottom-start">
                            <Typography
                              component="span"
                              variant="caption"
                              color="text.secondary"
                              noWrap
                              className="tabular-nums"
                              sx={{ fontSize: 11, lineHeight: 1.2, opacity: step.enabled ? 1 : 0.6, minWidth: 0 }}
                            >
                              {summary}
                              {step.dependsOn.length ? ` · ${step.dependsOn.length} reference${step.dependsOn.length === 1 ? '' : 's'}` : ''}
                            </Typography>
                          </Tooltip>
                          {unitBadge && (
                            <Box component="span" sx={unitBadgeSx}>
                              {unitBadge}
                            </Box>
                          )}
                        </Stack>
                      </Button>
                    </Stack>
                    <IconButton
                      size="small"
                      aria-label={`Actions for ${processingStepLabel(step)}`}
                      aria-haspopup="menu"
                      onClick={(event) => setStepMenu({ anchor: event.currentTarget, id: step.id })}
                      sx={{ p: 0.25, flexShrink: 0, color: 'var(--wb-muted)' }}
                    >
                      <MoreVertical size={13} />
                    </IconButton>
                  </Stack>
                </Paper>
              );
            })}
          </Box>
        </Box>
      </Paper>

      <Paper variant="outlined" sx={panelSx}>
        <PanelHeading>Step Parameters{selected ? ` · ${selectedSpec?.label ?? selected.type}` : ''}</PanelHeading>
        {selected ? (
          <Stack sx={{ p: 'var(--wb-card-pad)' }} spacing={1.25} tabIndex={-1} aria-label="Step Parameters" data-processing-parameters>
            <FormCardGrid minTwoColWidth={520}>
              {selected.type === 'Equation' && <FormInput
                label="Equation name"
                value={selected.name ?? ''}
                onChange={(event) => edit(selected.id, { name: event.target.value })}
                error={fieldErrors[`${activePath}.name`]}
                htmlInputProps={{ maxLength: 100, 'data-processing-field': 'name' }}
              />}
              {visibleParameters.filter(({ group }) => !group).flatMap(parameter =>
                pairedPeak && parameter.key === 'threshold' ? [
                  ...pairedThresholdFields.map(field => renderParameter(field, selected,
                    { hint: field.hint, readOnly: !canEditPeakPair })),
                  ...(Object.hasOwn(selected.parameters, 'threshold') || fieldErrors[`${activePath}.parameters.threshold`]
                    ? [renderParameter({ ...parameter, label: 'Legacy threshold (unused)', initial: '' }, selected, { readOnly: true })] : []),
                ] : [renderParameter(parameter, selected)])}
            </FormCardGrid>
            {recordedPreview && selected.type === 'Interpolate' && earlier.some(step => step.enabled && step.type === 'ConvertX') &&
              <Typography variant="caption" color="text.secondary">
                Converted bounds depend on the recorded spectrum. Select the preceding enabled step and calculate an Up to selected step preview before entering Start and End.
              </Typography>}
            {selected.type === 'PeakTable' && !pairedPeak && canEditPeakPair &&
              <Button size="small" variant="outlined" color="inherit" sx={{ alignSelf: 'flex-start' }} onClick={() => edit(selected.id, {
                parameters: { ...selected.parameters, thresholdA: '0.1', thresholdT: '1' },
              })}>Use separate A and %T thresholds</Button>}
            {pairedPeak && !canEditPeakPair && <Typography variant="caption" color="text.secondary">
              Separate thresholds are read-only in this editor.
            </Typography>}
            {selected.type === 'PeakTable' && (
              <Box component="fieldset" sx={{ border: '1px solid var(--wb-rule)', borderRadius: 'var(--wb-radius)', m: 0, p: 1, minWidth: 0 }}>
                <Typography component="legend" variant="caption" sx={{ px: 0.5 }}>Formatting</Typography>
                <FormCardGrid minTwoColWidth={520}>{visibleParameters.filter(({ group }) => group === 'formatting')
                  .map(parameter => renderParameter(parameter, selected))}</FormCardGrid>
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
              <EquationFormulaFields
                key={selected.id}
                formula={selected.equation}
                fieldError={fieldErrors[`${activePath}.equation`]}
                inputRef={equationFormulaInputRef}
                previewEntry={equationPreviews[selected.id] ?? emptyEquationPreviewEntry}
                onValuesChange={(updater) => updateEquationValues(selected.id, updater)}
                onRequestResetPreview={() => resetEquationPreview(selected.id)}
                onCalculatePreview={(values) => void calculateEquationPreview(selected, values)}
                spectrumOpen={equationSpectrumOpen}
                onSpectrumOpenChange={setEquationSpectrumOpen}
                showResult={!hasPreviewSurface}
                onChange={(equation) => edit(selected.id, { equation })}
              />
              {onEditFormula && <Button size="small" variant="outlined" color="inherit" sx={{ alignSelf: 'flex-start' }}
                onClick={() => onEditFormula(selected.id)}>Edit Formula separately</Button>}
            </>}
            <Box component="fieldset" tabIndex={-1} data-processing-field="dependsOn" sx={{ border: '1px solid var(--wb-rule)', m: 0, px: 1, pb: 0.5, borderRadius: 'var(--wb-radius)', minWidth: 0 }}>
              <Typography component="legend" variant="caption" sx={{ px: 0.5 }}>References to earlier steps</Typography>
              {candidateIds.size === 0 && invalidDependencies.length === 0 &&
                <Typography variant="caption" color="text.secondary">No available earlier steps.</Typography>}
              {earlier.filter(({ id }) => candidateIds.has(id)).map((step) => {
                const checked = selected.dependsOn.includes(step.id);
                return <Box component="label" key={step.id} sx={{ display: 'flex', alignItems: 'center', gap: 0.25, cursor: 'pointer' }}>
                  <Checkbox size="small" checked={checked} sx={{ p: 0.5 }} onChange={(_, on) => edit(selected.id, {
                    dependsOn: on ? [...selected.dependsOn, step.id] : selected.dependsOn.filter((id) => id !== step.id),
                  })} />
                  <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>{referenceLabels.get(step.id) ?? processingStepLabel(step)}</Typography>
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
        ) : (
          <Box sx={{ p: 'var(--wb-card-pad)' }}>
            <Typography variant="body2" color="text.secondary">Select or add a step to edit parameters.</Typography>
          </Box>
        )}
      </Paper>

      {showInlinePreview && (
        <Paper variant="outlined" sx={panelSx}>
          <PanelHeading>{previewHeading}</PanelHeading>
          <Box sx={{ p: 'var(--wb-inset)' }}>{previewBody}</Box>
        </Paper>
      )}
    </Box>
    {!showInlinePreview && previewDock?.target && createPortal(previewBody, previewDock.target)}
    <Menu anchorEl={addMenu?.anchor ?? null} open={Boolean(addMenu?.anchor.isConnected) && beforeIndex !== -1}
      onClose={() => setAddMenu(undefined)}
      slotProps={{ paper: { sx: { minWidth: 200 } } }}>
      {beforeIndex !== undefined && beforeIndex >= 0 && (
        <ListSubheader sx={{ lineHeight: '24px', fontSize: 11, color: 'var(--wb-accent)', bgcolor: 'var(--wb-subtle)' }}>
          Insert before step {beforeIndex + 1}
        </ListSubheader>
      )}
      {types.map((type) => <MenuItem key={type} disabled={!canInsert(type)}
        onClick={() => {
          if (!addMenu?.anchor.isConnected) return;
          if (addMenu.beforeId !== undefined) insertBefore(type, addMenu.beforeId);
          else insert(type, selected ? selectedIndex : -1);
          setAddMenu(undefined);
        }}>{stepTypes[type].label}</MenuItem>)}
    </Menu>
    <Menu anchorEl={stepMenu?.anchor ?? null} open={Boolean(stepMenu)} onClose={() => setStepMenu(undefined)}
      slotProps={{
        paper: { sx: { minWidth: 175 } },
        transition: { onExited: () => {
          // Release the row menu's focus trap before opening the next popover or dialog.
          if (pendingDeleteId) {
            setDeleteId(pendingDeleteId);
            setPendingDeleteId(undefined);
          } else if (pendingInsert) {
            if (pendingInsert.anchor.isConnected) setAddMenu((current) => current ?? pendingInsert);
            setPendingInsert(undefined);
          }
        } },
      }}>
      <MenuItem disabled={!stepAction || stepAction.type === 'PeakTable' || steps.length >= maxStepsPerChain}
        onClick={() => {
          if (stepAction) insert(stepAction.type as StepType, stepActionIndex, stepAction);
          setStepMenu(undefined);
        }}>
        <ListItemIcon sx={{ minWidth: 26 }}><Copy size={13} /></ListItemIcon>
        <ListItemText primary="Duplicate" slotProps={{ primary: { sx: { fontSize: 12 } } }} />
      </MenuItem>
      <MenuItem disabled={!stepAction || types.length === 0 || steps.length >= maxStepsPerChain}
        onClick={() => {
          if (stepAction && stepMenu) {
            if (types.length === 1) insertBefore(types[0], stepAction.id);
            else setPendingInsert({ anchor: stepMenu.anchor, beforeId: stepAction.id });
          }
          setStepMenu(undefined);
        }}>
        <ListItemIcon sx={{ minWidth: 26 }}><CornerUpLeft size={13} /></ListItemIcon>
        <ListItemText
          primary={types.length === 1 ? `Insert ${stepTypes[types[0]].label} before` : 'Insert step before…'}
          slotProps={{ primary: { sx: { fontSize: 12 } } }}
        />
      </MenuItem>
      <Divider sx={{ my: 0.5 }} />
      <MenuItem disabled={stepActionIndex < 1} onClick={() => { move(stepActionIndex, stepActionIndex - 1); setStepMenu(undefined); }}>
        <ListItemIcon sx={{ minWidth: 26 }}><ArrowUp size={13} /></ListItemIcon>
        <ListItemText primary="Move up" slotProps={{ primary: { sx: { fontSize: 12 } } }} />
      </MenuItem>
      <MenuItem disabled={stepActionIndex < 0 || stepActionIndex >= steps.length - 1} onClick={() => {
        move(stepActionIndex, stepActionIndex + 1); setStepMenu(undefined);
      }}>
        <ListItemIcon sx={{ minWidth: 26 }}><ArrowDown size={13} /></ListItemIcon>
        <ListItemText primary="Move down" slotProps={{ primary: { sx: { fontSize: 12 } } }} />
      </MenuItem>
      <Divider sx={{ my: 0.5 }} />
      <MenuItem sx={{ color: 'var(--wb-danger)' }} onClick={() => { if (stepAction) requestRemove(stepAction.id); setStepMenu(undefined); }}>
        <ListItemIcon sx={{ minWidth: 26, color: 'var(--wb-danger)' }}><Trash2 size={13} /></ListItemIcon>
        <ListItemText primary="Delete" slotProps={{ primary: { sx: { fontSize: 12, color: 'var(--wb-danger)' } } }} />
      </MenuItem>
    </Menu>
    <Dialog open={Boolean(deleteId)} onClose={() => setDeleteId(undefined)} fullWidth maxWidth="xs" aria-labelledby="processing-delete-title">
      <DialogTitle id="processing-delete-title" sx={{ py: 1.25, px: 2, borderBottom: '1px solid var(--wb-rule)' }}>
        <Typography variant="h3" component="span">Delete referenced step?</Typography>
      </DialogTitle>
      <DialogContent sx={{ p: 2 }}>
        <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
          {directRefs.map(step => referenceLabels.get(step.id) ?? processingStepLabel(step)).join(', ')} will have unresolved references. Resolve them before saving.
        </Typography>
      </DialogContent>
      <DialogActions sx={{ px: 2, py: 1.25, borderTop: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
        <Button autoFocus variant="outlined" color="inherit" onClick={() => setDeleteId(undefined)}>Cancel</Button>
        <Button variant="contained" color="error" onClick={() => { if (deleteId) remove(deleteId); }}>Delete step</Button>
      </DialogActions>
    </Dialog>
  </Stack>;
}
