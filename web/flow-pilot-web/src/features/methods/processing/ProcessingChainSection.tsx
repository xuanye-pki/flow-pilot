import { useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import {
  ArrowDown,
  ArrowUp,
  ChevronDown,
  ChevronRight,
  Copy,
  CornerUpLeft,
  GripVertical,
  Maximize2,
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
import Tab from '@mui/material/Tab';
import Tabs from '@mui/material/Tabs';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { FormCardGrid, FormInput } from '../../../shared/ui/form';
import { EquationColumnFields } from './EquationColumnFields';
import { EquationConditionalFields } from './EquationConditionalFields';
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
import { ProcessingStepParams, convertXIntervals } from './ProcessingStepParams';
import { referenceFields } from './ProcessingReferenceField';
import { RecordedSpectrumPreview, type RecordedSpectrumPreviewPorts } from './RecordedSpectrumPreview';
import type { MethodIssueLocation } from '../components/MethodIssuesInspector';
import type { TimeUnit } from '../domain/timeDriveDraft';
import { parseNumberDraft } from '../../../shared/ui/inputs/numberDraft';
import {
  allowedStepTypes,
  downstreamSteps,
  emptyProcessing,
  findDownstreamEquationReferences,
  isUnaryArithmeticOperator,
  maxStepsPerChain,
  newProcessingStep,
  processingInputRange,
  processingSections,
  processingStepLabel,
  renameEquationVariableReferences,
  resolveUpstreamUnits,
  stepTypes,
  type ChainKey,
  type ProcessingAxisRange,
  type ProcessingConfiguration,
  type ProcessingStep,
  type StepType,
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
  discreteWavelengths?: readonly number[];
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

const parameterLabels: Record<string, string> = {
  SavitzkyGolay: 'Savitzky–Golay', BlockAverage: 'Block average', MaximumOrdinate: 'Maximum ordinate', AbscissaPoint: 'Abscissa point',
  Autozero: 'Autozero', Manualzero: 'Manual zero', DecimalPlace: 'Decimal places', SignificantFigure: 'Significant figures', 'cm-1': 'cm⁻¹', um: 'µm', A: 'A',
};
const parameterOptionLabel = (value: string) => parameterLabels[value] ?? value;
const shortAxisUnit = (unit: string) => (unit === 'A' ? 'Å' : parameterOptionLabel(unit));

const timeAxisUnits = ['s', 'min', 'h'] as const;
const scanWavelengthUnits = ['nm', 'cm-1', 'um', 'A'] as const;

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

function timeConvertXDefaults(base: TimeUnit | undefined, preceding: readonly ProcessingStep[]) {
  let current = base;
  for (const step of preceding) {
    if (!current) break;
    if (step.enabled && step.type === 'ConvertX')
      current = timeAxisUnits.find((unit) => unit === step.parameters.unit);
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
      || step.dependsOn.some((id) => !enabled.has(id))) return;
    enabled.add(step.id);
    switch (step.type) {
      case 'ConvertX': {
        const { unit, delta } = step.parameters;
        const target = scanWavelengthUnits.find((option) => option === unit);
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
    if (step.dependsOn.some((id) => !enabled.has(id))) return;
    enabled.add(step.id);
    switch (step.type) {
      case 'ConvertY':
        if (step.parameters.unit !== 'A' && step.parameters.unit !== '%T') return;
        ordinate = step.parameters.unit;
        break;
      case 'ConvertX':
        if (!scanWavelengthUnits.some((unit) => unit === step.parameters.unit)) return;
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
  if (step.type === 'Arithmetic') {
    const op = step.parameters.operator ?? '+';
    if (isUnaryArithmeticOperator(op)) return `${op}(Sample)`;
    return `Sample ${op} ${step.parameters.operand === 'Reference' ? 'Reference' : value ?? '0.1'}`;
  }
  if (step.type === 'Difference') return `Reference · ${step.parameters.autoFactor === 'true' ? 'Auto factor' : `Scale ${step.parameters.factor ?? '1'}`}`;
  return Object.values(step.parameters).filter(Boolean).join(' · ') || (stepTypes[step.type as StepType]?.label ?? step.type);
}

export function ProcessingChainSection({
  methodType, chain, label, value, onChange, revision, range, timeAxisUnit, scanOrdinate, discreteWavelengths,
  previewPorts, previewDock, scanPeakThresholdPairVersion, fieldErrors, focusRef, locate,
  onEditFormula, editingFormulaStep, onFormulaSelectionLost,
}: Props) {
  const [selectedId, setSelectedId] = useState<string>();
  const [focusedSmoothBound, setFocusedSmoothBound] = useState<{ stepId: string; key: string }>();
  const sectionRef = useRef<HTMLDivElement>(null);
  const paramsBodyRef = useRef<HTMLDivElement>(null);
  const stepOptionRefs = useRef<Map<string, HTMLElement>>(new Map());
  const handledLocate = useRef<MethodIssueLocation | undefined>(undefined);
  const [addMenu, setAddMenu] = useState<{ anchor: HTMLElement; beforeId?: string }>();
  const [stepMenu, setStepMenu] = useState<{ anchor: HTMLElement; id: string }>();
  const [pendingDeleteId, setPendingDeleteId] = useState<string>();
  const [pendingInsert, setPendingInsert] = useState<{ anchor: HTMLElement; beforeId: string }>();
  const [deleteId, setDeleteId] = useState<string>();
  const [draggedId, setDraggedId] = useState<string>();
  const [dropTargetIndex, setDropTargetIndex] = useState<number | null>(null);
  const [dependsOpen, setDependsOpen] = useState(false);
  const [equationTab, setEquationTab] = useState<'formula' | 'column' | 'conditional'>('formula');
  const [renameNotice, setRenameNotice] = useState('');
  const varOriginRef = useRef<string>('');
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
  const spectralTypes = types.filter((type) => stepTypes[type].group === 'Spectral Transforms');
  const extractionTypes = types.filter((type) => stepTypes[type].group === 'Extraction & Calculation');
  const referenceLabels = new Map(processingSections(methodType).flatMap(({ key, label: sectionLabel }) =>
    configuration[key].map((step, index) => [step.id, `${processingStepLabel(step)} · ${sectionLabel} #${index + 1}`] as const)));
  const selectedIndex = Math.max(0, steps.findIndex(({ id }) => id === selectedId));
  const selected = steps[selectedIndex];
  const selectedStepId = selected?.id;
  selectedStepIdRef.current = selectedStepId;

  useLayoutEffect(() => {
    setFocusedSmoothBound((current) => current?.stepId === selectedStepId ? current : undefined);
    setRenameNotice('');
    setDependsOpen(false);
    varOriginRef.current = selected?.type === 'Equation' ? (selected.parameters.variableName ?? '') : '';
  }, [selectedStepId]);

  useLayoutEffect(() => {
    setEquationSpectrumOpen(false);
    return () => {
      if (!selectedStepId) return;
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

  const selectedSpec = selected ? stepTypes[selected.type as StepType] : undefined;
  const earlier = selected ? [
    ...(chain === 'postProcessChain' ? configuration.preProcessChain : []),
    ...steps.slice(0, selectedIndex),
  ] : [];
  const precedingInChain = selected ? steps.slice(0, selectedIndex) : [];
  const upstream = resolveUpstreamUnits(precedingInChain, methodType, timeAxisUnit, scanOrdinate);
  const candidateIds = new Set(earlier.filter((step) => step.enabled || !selected?.enabled).map(({ id }) => id));
  const invalidDependencies = selected?.dependsOn.filter((id) => !candidateIds.has(id)) ?? [];
  const affected = selected ? downstreamSteps(allSteps, selected.id) : [];
  const later = selected ? allSteps.slice(allSteps.findIndex(({ id }) => id === selected.id) + 1) : [];
  const deleteTarget = deleteId ? allSteps.find(({ id }) => id === deleteId) : undefined;
  const directRefs = deleteTarget ? findDownstreamEquationReferences(allSteps, deleteTarget) : [];
  const activeCount = steps.filter(({ enabled }) => enabled).length;
  const path = `configuration.processing.${chain}`;
  const activePath = `${path}[${selectedIndex}]`;
  const pathErrors = Object.entries(fieldErrors).filter(([key]) => key.startsWith(path));
  const stepActionIndex = steps.findIndex((step) => step.id === stepMenu?.id);
  const stepAction = steps[stepActionIndex];
  const beforeIndex = addMenu?.beforeId === undefined ? undefined : steps.findIndex(({ id }) => id === addMenu.beforeId);
  const canInsert = (type: StepType) => steps.length < maxStepsPerChain
    && (type !== 'PeakTable' || !steps.some((step) => step.type === type));
  const effectiveDependsOpen = dependsOpen || invalidDependencies.length > 0 || Boolean(fieldErrors[`${activePath}.dependsOn`]);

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
    const root = sectionRef.current;
    if (!root) return;
    if (!exists) {
      handledLocate.current = locate;
      root.focus();
      return;
    }
    if (target.field === 'dependsOn' && !effectiveDependsOpen) {
      setDependsOpen(true);
      return;
    }
    const focusTarget = () => {
      const fields = Array.from(root.querySelectorAll<HTMLElement>('[data-processing-field]'));
      const exact = fields.find((element) => element.dataset.processingField === target.field);
      const parameters = target.field === 'parameters'
        ? fields.filter((element) => element.dataset.processingField?.startsWith('parameters.')) : [];
      const group = target.field === 'parameters'
        ? root.querySelector<HTMLElement>('[data-processing-parameters]') : null;
      const step = Array.from(root.querySelectorAll<HTMLElement>('[data-processing-step]'))
        .find((element) => element.dataset.processingStep === target.id);
      (exact ?? (parameters.length === 1 ? parameters[0] : group) ?? step ?? root).focus();
    };
    const exactNow = Array.from(root.querySelectorAll<HTMLElement>('[data-processing-field]'))
      .find((element) => element.dataset.processingField === target.field);
    if (!exactNow && target.field?.startsWith('parameters.')) {
      // Wait one layout tick when PeakTable switches tabs from Detection to Formatting.
      requestAnimationFrame(() => {
        handledLocate.current = locate;
        focusTarget();
      });
      return;
    }
    handledLocate.current = locate;
    focusTarget();
  }, [effectiveDependsOpen, locate, selected?.id, steps]);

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
    const target = allSteps.find((step) => step.id === id);
    if (target && findDownstreamEquationReferences(allSteps, target).length > 0) setPendingDeleteId(id);
    else remove(id);
  }

  function selectAndFocusStep(id: string) {
    setSelectedId(id);
    requestAnimationFrame(() => {
      const node = stepOptionRefs.current.get(id);
      node?.focus();
      node?.scrollIntoView?.({ block: 'nearest' });
    });
  }

  function handleRailKeyDown(event: KeyboardEvent<HTMLElement>) {
    if (steps.length === 0) return;
    if (event.key === 'ArrowDown') {
      event.preventDefault();
      selectAndFocusStep(steps[Math.min(steps.length - 1, selectedIndex + 1)].id);
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      selectAndFocusStep(steps[Math.max(0, selectedIndex - 1)].id);
    } else if (event.key === 'Home') {
      event.preventDefault();
      selectAndFocusStep(steps[0].id);
    } else if (event.key === 'End') {
      event.preventDefault();
      selectAndFocusStep(steps[steps.length - 1].id);
    }
  }

  function focusFirstEditableParam() {
    requestAnimationFrame(() => {
      const root = paramsBodyRef.current;
      if (!root) return;
      const target = root.querySelector<HTMLElement>(
        'textarea:not([disabled]):not([readonly]), input:not([type="hidden"]):not([disabled]):not([readonly]), [role="combobox"]:not([aria-disabled="true"]), button:not([disabled]):not([role="tab"])',
      );
      target?.focus();
    });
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
    setEquationTab('formula');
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
  const equationEntry = selected ? (equationPreviews[selected.id] ?? emptyEquationPreviewEntry) : emptyEquationPreviewEntry;
  const equationTargetTable = equationEntry.preview?.result?.state === 'Ready'
    ? equationEntry.preview.result.target
    : 'Pending';
  const equationVariableOptions = allSteps
    .filter((step) => step.type === 'Equation' && step.parameters.variableName?.trim())
    .map((step) => step.parameters.variableName!.trim());
  const selectedOperandNames = selected?.equation?.operands
    .filter((op) => op.name.trim())
    .map((op) => op.name.trim()) ?? [];
  const conditionVarOptions = [...new Set([...equationVariableOptions, ...selectedOperandNames])];

  const commitVariableRename = (step: ProcessingStep) => {
    const oldName = varOriginRef.current.trim();
    const newName = (step.parameters.variableName ?? '').trim();
    if (!oldName || !newName || oldName === newName) return;
    const { processing: renamed, renamedCount } = renameEquationVariableReferences(configuration, oldName, newName, step.id);
    varOriginRef.current = newName;
    if (renamedCount > 0) {
      onChange(renamed);
      setRenameNotice(`Updated ${renamedCount} reference${renamedCount === 1 ? '' : 's'}.`);
    }
  };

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
        {Object.entries(selected.parameters).filter(([key]) => !referenceFields.some((field) => field === key)).map(([key, val]) =>
          <Typography key={key} variant="caption" className="tabular-nums" sx={{ overflowWrap: 'anywhere' }}>{key}: {val || '—'}</Typography>)}
        <Typography variant="h3">Downstream order</Typography>
        {later.length ? later.map((step) => <Typography key={step.id} variant="body2" sx={{ overflowWrap: 'anywhere' }}>
          {processingStepLabel(step)}{step.enabled ? '' : ' (disabled)'}
        </Typography>) : <Typography variant="caption" color="text.secondary">No later steps.</Typography>}
        {affected.length > 0 && <Typography variant="caption" sx={{ overflowWrap: 'anywhere' }}>
          Explicit dependents: {affected.map((step) => referenceLabels.get(step.id) ?? processingStepLabel(step)).join(', ')}
        </Typography>}
      </>}
      {revision && <Typography variant="caption" color="text.secondary" className="tabular-nums" title={revision}>
        Saved processing revision · {revision.slice(0, 15)}
      </Typography>}
    </Stack>
  );

  const renderMenuGroup = (header: string, groupTypes: StepType[]) => groupTypes.length > 0 ? [
    <ListSubheader key={`hdr-${header}`} sx={{ lineHeight: '26px', fontSize: 11, bgcolor: 'var(--wb-subtle)' }}>
      {header}
    </ListSubheader>,
    ...groupTypes.map((type) => {
      const disabled = !canInsert(type);
      const isPeakMax = type === 'PeakTable' && steps.some((step) => step.type === 'PeakTable');
      return (
        <MenuItem
          key={type}
          disabled={disabled}
          onClick={() => {
            if (!addMenu?.anchor.isConnected) return;
            if (addMenu.beforeId !== undefined) insertBefore(type, addMenu.beforeId);
            else insert(type, selected ? selectedIndex : -1);
            setAddMenu(undefined);
          }}
        >
          <Stack direction="row" sx={{ width: '100%', justifyContent: 'space-between', alignItems: 'center', gap: 1 }}>
            <span>{stepTypes[type].label}</span>
            {isPeakMax && <Typography variant="caption" color="text.secondary">Max 1</Typography>}
          </Stack>
        </MenuItem>
      );
    }),
  ] : [];

  return <Stack spacing={1.5} tabIndex={-1} ref={(node) => { sectionRef.current = node; focusRef?.(node); }} sx={{ height: '100%', flex: 1, minHeight: 0, outlineOffset: 3 }}>
    <Stack direction="row" sx={{ justifyContent: 'space-between', alignItems: 'center', gap: 1 }}>
      <Typography variant="h2">{label}</Typography>
      <Typography variant="caption" color="text.secondary" className="tabular-nums">{activeCount} / {steps.length} active</Typography>
    </Stack>
    {pathErrors.length > 0 && <Alert severity="error">
      {pathErrors.map(([field, issue]) => <Button
        key={field} size="small" color="error" sx={{ display: 'block', textAlign: 'left', whiteSpace: 'normal', p: 0 }}
        onClick={() => { setSelectedId(steps[Number(field.match(/\[(\d+)\]/)?.[1])]?.id); }}>{issue}</Button>)}
    </Alert>}
    <Box sx={{ flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column', containerType: 'inline-size' }}>
    <Box
      sx={
        showInlinePreview
          ? {
              flex: 1,
              minHeight: 400,
              display: 'grid',
              gridTemplateColumns: 'minmax(0, 1fr)',
              gap: 1.5,
              '@container (min-width: 640px) and (max-width: 959px)': {
                gridTemplateColumns: 'minmax(230px, 270px) minmax(0, 1fr)',
                '& > :nth-of-type(3)': { gridColumn: '1 / -1' },
              },
              '@container (min-width: 960px)': {
                gridTemplateColumns: '256px minmax(300px, 1.05fr) minmax(260px, 0.95fr)',
              },
            }
          : {
              flex: 1,
              minHeight: 400,
              display: 'grid',
              gridTemplateColumns: 'minmax(0, 1fr)',
              gap: 1.5,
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
          {steps.length === 0 ? (
            <Stack spacing={1} sx={{ p: 0.75, alignItems: 'flex-start' }}>
              <Typography color="text.secondary" variant="body2">No processing steps.</Typography>
              {types.length > 0 && (
                <Button
                  size="small"
                  variant="outlined"
                  color="inherit"
                  startIcon={<Plus size={13} />}
                  onClick={(event) => {
                    if (types.length === 1) insert(types[0], -1);
                    else setAddMenu({ anchor: event.currentTarget });
                  }}
                >
                  {types.length === 1 ? `Add ${stepTypes[types[0]].label}` : 'Add first step'}
                </Button>
              )}
            </Stack>
          ) : (
            <Stack
              role="listbox"
              aria-label={`${label} pipeline steps`}
              spacing={0.75}
              onKeyDown={handleRailKeyDown}
            >
              {steps.map((step, index) => {
                const isSelected = selected?.id === step.id;
                const summary = stepSummary(step);
                const unitBadge = resolveStepUnitBadge(step, steps.slice(0, index), methodType, timeAxisUnit, scanOrdinate);
                const displayName = `${index + 1}. ${processingStepLabel(step)}`;
                const issueCount = Object.keys(fieldErrors).filter((key) =>
                  key === `${path}[${index}]` || key.startsWith(`${path}[${index}].`)).length;
                return (
                  <Paper
                    key={step.id}
                    ref={(node: HTMLDivElement | null) => {
                      if (node) stepOptionRefs.current.set(step.id, node);
                      else stepOptionRefs.current.delete(step.id);
                    }}
                    role="option"
                    aria-selected={isSelected}
                    aria-label={`${displayName}${summary ? `, ${summary}` : ''}`}
                    tabIndex={isSelected ? 0 : -1}
                    data-processing-step={step.id}
                    variant="outlined"
                    draggable
                    onDragStart={(event) => {
                      event.dataTransfer.effectAllowed = 'move';
                      event.dataTransfer.setData('text/plain', step.id);
                      setDraggedId(step.id);
                    }}
                    onDragEnd={() => {
                      setDraggedId(undefined);
                      setDropTargetIndex(null);
                    }}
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
                    onClick={() => setSelectedId(step.id)}
                    onKeyDown={(event) => {
                      if (event.target !== event.currentTarget) return;
                      if (event.key === 'Enter') {
                        event.preventDefault();
                        setSelectedId(step.id);
                        focusFirstEditableParam();
                      } else if (event.key === ' ') {
                        event.preventDefault();
                        setSelectedId(step.id);
                      }
                    }}
                    sx={{
                      px: 0.75,
                      py: 0.65,
                      cursor: 'pointer',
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
                      '&:focus-visible': { outline: '2px solid var(--wb-focus)', outlineOffset: '1px' },
                    }}
                  >
                    <Stack direction="row" spacing={0.25} sx={{ alignItems: 'center', justifyContent: 'space-between', minWidth: 0 }}>
                      <Stack direction="row" spacing={0.25} sx={{ alignItems: 'center', minWidth: 0, flex: 1 }}>
                        <GripVertical size={13} aria-hidden="true" style={{ color: 'var(--wb-muted)', cursor: 'grab', flexShrink: 0 }} />
                        <Checkbox
                          size="small"
                          checked={step.enabled}
                          onClick={(event) => event.stopPropagation()}
                          onKeyDown={(event) => {
                            if (event.key === ' ' || event.key === 'Enter') event.stopPropagation();
                          }}
                          onChange={(_, enabled) => edit(step.id, { enabled })}
                          slotProps={{ input: { 'aria-label': `Enable ${processingStepLabel(step)}` } }}
                          sx={{ p: 0.25 }}
                        />
                        <Tooltip title={displayName} enterDelay={450} placement="top-start">
                          <Typography
                            variant="body2"
                            noWrap
                            sx={{
                              flex: 1,
                              minWidth: 0,
                              fontWeight: isSelected ? 600 : 500,
                              textDecoration: step.enabled ? 'none' : 'line-through',
                              opacity: step.enabled ? 1 : 0.55,
                            }}
                          >
                            {displayName}
                          </Typography>
                        </Tooltip>
                        {issueCount > 0 && (
                          <Tooltip title={`${issueCount} issue${issueCount === 1 ? '' : 's'}`}>
                            <Box
                              aria-label={`${issueCount} issue${issueCount === 1 ? '' : 's'}`}
                              sx={{ width: 7, height: 7, borderRadius: '50%', bgcolor: 'var(--wb-danger)', flexShrink: 0 }}
                            />
                          </Tooltip>
                        )}
                      </Stack>
                      <IconButton
                        size="small"
                        aria-label={`Actions for ${processingStepLabel(step)}`}
                        aria-haspopup="menu"
                        onClick={(event) => {
                          event.stopPropagation();
                          setStepMenu({ anchor: event.currentTarget, id: step.id });
                        }}
                        onKeyDown={(event) => {
                          if (event.key === ' ' || event.key === 'Enter') event.stopPropagation();
                        }}
                        sx={{ p: 0.25, flexShrink: 0, color: 'var(--wb-muted)' }}
                      >
                        <MoreVertical size={13} />
                      </IconButton>
                    </Stack>
                    <Stack direction="row" spacing={0.5} sx={{ mt: 0.25, pl: 3, alignItems: 'center', justifyContent: 'space-between', minWidth: 0 }}>
                      <Tooltip title={summary} enterDelay={450} placement="bottom-start">
                        <Typography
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
                  </Paper>
                );
              })}
            </Stack>
          )}
        </Box>
      </Paper>

      <Paper variant="outlined" sx={panelSx}>
        <PanelHeading
          action={selected && (
            <Typography variant="caption" color="text.secondary" className="tabular-nums" sx={{ flexShrink: 0 }}>
              {upstream.xShort} · {upstream.yUnit}
            </Typography>
          )}
        >
          Step Parameters{selected ? ` · ${selectedSpec?.label ?? selected.type}` : ''}
        </PanelHeading>
        {selected ? (
          <Stack
            ref={paramsBodyRef}
            sx={{ p: 'var(--wb-card-pad)' }}
            spacing={1.25}
            tabIndex={-1}
            aria-label="Step Parameters"
            data-processing-parameters
          >
            {selected.type === 'Equation' ? (
              <Stack spacing={1.25}>
                <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center', justifyContent: 'space-between', borderBottom: '1px solid var(--wb-rule)' }}>
                  <Tabs
                    value={equationTab}
                    onChange={(_, next: 'formula' | 'column' | 'conditional') => setEquationTab(next)}
                    sx={{ minHeight: 30, '& .MuiTab-root': { minHeight: 30, py: 0.25, px: 1, fontSize: 12, textTransform: 'none' } }}
                  >
                    <Tab value="formula" label="Formula" />
                    <Tab value="column" label="Column" />
                    <Tab value="conditional" label="Conditional" />
                  </Tabs>
                  {onEditFormula && (
                    <Button
                      size="small"
                      color="inherit"
                      startIcon={<Maximize2 size={12} />}
                      onClick={() => onEditFormula(selected.id)}
                      sx={{ minHeight: 24, px: 0.75, flexShrink: 0, textTransform: 'none' }}
                    >
                      Expand
                    </Button>
                  )}
                </Stack>

                {equationTab === 'formula' && (
                  <Stack spacing={1.25}>
                    <FormCardGrid minTwoColWidth={420}>
                      <FormInput
                        label="Equation name"
                        value={selected.name ?? ''}
                        onChange={(event) => edit(selected.id, { name: event.target.value })}
                        error={fieldErrors[`${activePath}.name`]}
                        htmlInputProps={{ maxLength: 100, 'data-processing-field': 'name' }}
                      />
                      <FormInput
                        label="Variable name"
                        mono
                        value={selected.parameters.variableName ?? ''}
                        hint={renameNotice || undefined}
                        error={fieldErrors[`${activePath}.parameters.variableName`]}
                        onFocus={() => { varOriginRef.current = selected.parameters.variableName ?? ''; }}
                        onChange={(event) => {
                          setRenameNotice('');
                          edit(selected.id, { parameters: { ...selected.parameters, variableName: event.target.value } });
                        }}
                        onBlur={() => commitVariableRename(selected)}
                        onKeyDown={(event) => {
                          if (event.key === 'Enter') {
                            event.preventDefault();
                            commitVariableRename(selected);
                          }
                        }}
                        htmlInputProps={{ maxLength: 100, 'data-processing-field': 'parameters.variableName' }}
                      />
                    </FormCardGrid>
                    <EquationFormulaFields
                      key={selected.id}
                      formula={selected.equation}
                      fieldError={fieldErrors[`${activePath}.equation`]}
                      inputRef={equationFormulaInputRef}
                      previewEntry={equationEntry}
                      onValuesChange={(updater) => updateEquationValues(selected.id, updater)}
                      onRequestResetPreview={() => resetEquationPreview(selected.id)}
                      onCalculatePreview={(values) => void calculateEquationPreview(selected, values)}
                      spectrumOpen={equationSpectrumOpen}
                      onSpectrumOpenChange={setEquationSpectrumOpen}
                      showResult={!hasPreviewSurface}
                      previewPorts={previewPorts}
                      discreteWavelengths={discreteWavelengths}
                      axisUnitShort={upstream.xShort}
                      axisRange={range}
                      variableName={selected.parameters.variableName}
                      onChange={(equation) => edit(selected.id, { equation })}
                    />
                  </Stack>
                )}

                {equationTab === 'column' && (
                  <EquationColumnFields
                    value={selected.equation?.equationResult}
                    fallbackName={selected.parameters.variableName || selected.name || 'Result'}
                    targetTable={equationTargetTable}
                    onChange={(equationResult) => {
                      const base = selected.equation ?? emptyEquationFormula;
                      edit(selected.id, { equation: { ...base, equationResult } });
                    }}
                  />
                )}

                {equationTab === 'conditional' && (
                  <EquationConditionalFields
                    value={selected.equation?.condition}
                    variableOptions={conditionVarOptions}
                    onChange={(condition) => {
                      const base = selected.equation ?? emptyEquationFormula;
                      edit(selected.id, { equation: { ...base, condition } });
                    }}
                  />
                )}
              </Stack>
            ) : (
              <ProcessingStepParams
                step={selected}
                methodType={methodType}
                activePath={activePath}
                upstream={upstream}
                range={range}
                precedingHasConvertX={earlier.some((step) => step.enabled && step.type === 'ConvertX')}
                pairedPeak={pairedPeak}
                canEditPeakPair={canEditPeakPair}
                previewPorts={previewPorts}
                fieldErrors={fieldErrors}
                focusedSmoothBound={focusedSmoothBound}
                onFocusedSmoothBoundChange={setFocusedSmoothBound}
                locateField={locate?.target?.kind === 'step' && locate.target.id === selected.id ? locate.target.field : undefined}
                onEdit={(changes) => edit(selected.id, changes)}
              />
            )}

            <Box sx={{ border: '1px solid var(--wb-rule)', borderRadius: 'var(--wb-radius)', minWidth: 0 }}>
              <Button
                fullWidth
                size="small"
                color="inherit"
                aria-expanded={effectiveDependsOpen}
                startIcon={effectiveDependsOpen ? <ChevronDown size={13} /> : <ChevronRight size={13} />}
                onClick={() => setDependsOpen((open) => !open)}
                sx={{ justifyContent: 'flex-start', px: 1, py: 0.5, textTransform: 'none' }}
              >
                References to earlier steps ({selected.dependsOn.length})
              </Button>
              {effectiveDependsOpen && (
                <Box tabIndex={-1} data-processing-field="dependsOn" sx={{ px: 1, pb: 0.75, pt: 0.25, borderTop: '1px solid var(--wb-rule)' }}>
                  {candidateIds.size === 0 && invalidDependencies.length === 0 && (
                    <Typography variant="caption" color="text.secondary">No available earlier steps.</Typography>
                  )}
                  {earlier.filter(({ id }) => candidateIds.has(id)).map((step) => {
                    const checked = selected.dependsOn.includes(step.id);
                    return (
                      <Box component="label" key={step.id} sx={{ display: 'flex', alignItems: 'center', gap: 0.25, cursor: 'pointer' }}>
                        <Checkbox
                          size="small"
                          checked={checked}
                          sx={{ p: 0.5 }}
                          onChange={(_, on) => edit(selected.id, {
                            dependsOn: on ? [...selected.dependsOn, step.id] : selected.dependsOn.filter((id) => id !== step.id),
                          })}
                        />
                        <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
                          {referenceLabels.get(step.id) ?? processingStepLabel(step)}
                        </Typography>
                      </Box>
                    );
                  })}
                  {invalidDependencies.map((id) => {
                    const reference = referenceLabels.get(id);
                    const reason = !reference ? '' : earlier.some((step) => step.id === id) ? ' (disabled)' : ' (not earlier)';
                    return (
                      <Stack key={id} direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', gap: 0.5 }}>
                        <Typography variant="caption" color="error" sx={{ overflowWrap: 'anywhere' }}>
                          Unavailable reference: {reference ?? id}{reason}
                        </Typography>
                        <Button size="small" onClick={() => edit(selected.id, {
                          dependsOn: selected.dependsOn.filter((dependency) => dependency !== id),
                        })}>Remove</Button>
                      </Stack>
                    );
                  })}
                </Box>
              )}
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
    </Box>
    {!showInlinePreview && previewDock?.target && createPortal(previewBody, previewDock.target)}
    <Menu anchorEl={addMenu?.anchor ?? null} open={Boolean(addMenu?.anchor.isConnected) && beforeIndex !== -1}
      onClose={() => setAddMenu(undefined)}
      slotProps={{ paper: { sx: { minWidth: 215 } } }}>
      {beforeIndex !== undefined && beforeIndex >= 0 && (
        <ListSubheader sx={{ lineHeight: '24px', fontSize: 11, color: 'var(--wb-accent)', bgcolor: 'var(--wb-subtle)' }}>
          Insert before step {beforeIndex + 1}
        </ListSubheader>
      )}
      {renderMenuGroup('Spectral Transforms', spectralTypes)}
      {spectralTypes.length > 0 && extractionTypes.length > 0 && <Divider sx={{ my: 0.5 }} />}
      {renderMenuGroup('Extraction & Calculation', extractionTypes)}
    </Menu>
    <Menu anchorEl={stepMenu?.anchor ?? null} open={Boolean(stepMenu)} onClose={() => setStepMenu(undefined)}
      slotProps={{
        paper: { sx: { minWidth: 175 } },
        transition: { onExited: () => {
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
          {directRefs.map((step) => referenceLabels.get(step.id) ?? processingStepLabel(step)).join(', ')} will have unresolved references. Resolve them before saving.
        </Typography>
      </DialogContent>
      <DialogActions sx={{ px: 2, py: 1.25, borderTop: '1px solid var(--wb-rule)', bgcolor: 'var(--wb-subtle)' }}>
        <Button autoFocus variant="outlined" color="inherit" onClick={() => setDeleteId(undefined)}>Cancel</Button>
        <Button variant="contained" color="error" onClick={() => { if (deleteId) remove(deleteId); }}>Delete step</Button>
      </DialogActions>
    </Dialog>
  </Stack>;
}
