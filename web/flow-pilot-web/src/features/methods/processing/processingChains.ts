import { compareNumberDrafts, parseNumberDraft } from '../../../shared/ui/inputs/numberDraft';
import type { MethodProcessingConfigurationSchema, MethodProcessingStepSchema } from '../api/methodContractTypes';
import type { TimeUnit } from '../domain/timeDriveDraft';

export type ProcessingConfiguration = MethodProcessingConfigurationSchema;
export type ProcessingStep = MethodProcessingStepSchema;
export type ChainKey = 'preProcessChain' | 'postProcessChain';

export const emptyProcessing: ProcessingConfiguration = { preProcessChain: [], postProcessChain: [] };
export const maxStepsPerChain = 64;

const pre: ChainKey = 'preProcessChain';
const post: ChainKey = 'postProcessChain';
type ChainSpec = { key: ChainKey; label: string };

export function processingSections(methodType: string): ChainSpec[] {
  switch (methodType) {
    case 'Scan':
    case 'WavelengthProgram':
    case 'ThermalDenaturation':
      return [{ key: pre, label: 'Processing' }];
    case 'ScanningQuant':
      return [{ key: pre, label: 'Pre-Processing' }, { key: post, label: 'Post-Processing' }];
    case 'WavelengthQuant':
      return [{ key: post, label: 'Processing' }];
    case 'TimeDrive':
      return [{ key: pre, label: 'Processing' }, { key: post, label: 'Post-Processing' }];
    default:
      return [];
  }
}

export function processingChainLabel(methodType: string | undefined, chain: ChainKey): string {
  return (methodType ? processingSections(methodType).find(({ key }) => key === chain)?.label : undefined)
    ?? (chain === 'preProcessChain' ? 'Pre-Processing' : 'Post-Processing');
}

export type StepGroup = 'Spectral Transforms' | 'Extraction & Calculation';
export type StepParameter = {
  key: string; label: string; initial: string;
  options?: readonly string[];
  group?: 'formatting';
  displayDefault?: string;
  visible?: (params: Record<string, string>) => boolean;
};

export const DISCRETE_FILTER_WIDTHS = ['5', '9', '13', '19', '25', '37', '49'] as const;

export const ABSCISSA_UNIT_LABELS: Readonly<Record<string, string>> = {
  nm: 'Nanometers (nm)',
  'cm-1': 'Wavenumber (cm⁻¹)',
  um: 'Microns (µm)',
  A: 'Angstrom (Å)',
  s: 'Seconds (s)',
  min: 'Minutes (min)',
  h: 'Hours (h)',
  C: 'Temperature (°C)',
};

export const ABSCISSA_SHORT_UNIT: Readonly<Record<string, string>> = {
  nm: 'nm',
  'cm-1': 'cm⁻¹',
  um: 'µm',
  A: 'Å',
  s: 's',
  min: 'min',
  h: 'h',
  C: '°C',
};

export const ORDINATE_UNIT_LABELS: Readonly<Record<string, string>> = {
  A: 'Absorbance (A)',
  '%T': 'Transmittance (%T)',
  '%R': 'Reflectance (%R)',
  'K-M': 'Kubelka-Munk (K-M)',
  'log(1/R)': 'log(1/R)',
};

export const UNARY_ARITHMETIC_OPERATORS = ['log', 'ln', 'sqr', 'sqrt'] as const;

export function isUnaryArithmeticOperator(op?: string): boolean {
  return op === 'log' || op === 'ln' || op === 'sqr' || op === 'sqrt';
}

export const CONVERT_Y_TARGETS = ['A', '%T', 'K-M', '%R', 'log(1/R)'] as const;
export const CONVERT_Y_ALLOWED_FROM: Readonly<Record<string, readonly string[]>> = {
  A: ['A', '%T'],
  '%T': ['A', '%T'],
  '%R': ['K-M', '%R', 'log(1/R)'],
  'K-M': ['K-M', '%R'],
  'log(1/R)': ['%R', 'log(1/R)'],
};

export function resolveUpstreamUnits(
  preceding: readonly ProcessingStep[],
  methodType: string,
  timeAxisUnit?: string,
  scanOrdinate?: 'A' | '%T',
): { xUnit: string; xShort: string; yUnit: string; isTimeAxis: boolean } {
  const isTimeAxis = methodType === 'TimeDrive';
  let xUnit = isTimeAxis ? (timeAxisUnit ?? 's') : methodType === 'ThermalDenaturation' ? 'C' : 'nm';
  let yUnit: string = scanOrdinate ?? 'A';
  for (const prev of preceding) {
    if (!prev.enabled) continue;
    if (prev.type === 'ConvertX' && prev.parameters.unit) xUnit = prev.parameters.unit;
    if (prev.type === 'ConvertY' && prev.parameters.unit) yUnit = prev.parameters.unit;
  }
  return { xUnit, xShort: ABSCISSA_SHORT_UNIT[xUnit] ?? xUnit, yUnit, isTimeAxis };
}
export type ProcessingAxisRange = readonly [number | string, number | string];
const axisNotation = { allowScientificNotation: true };
const axisMagnitude = 1_000_000_000;
const axisScale = 10n ** 28n;
const maxDecimalCoefficient = 79_228_162_514_264_337_593_543_950_335n;

// Configured ranges are bounded decimals. Keep the authored text, using fixed-scale
// integers only to decide whether a new default can fit without rounding.
function axisUnits(value: number | string | undefined) {
  const text = String(value ?? '');
  if (text.length > 100) return;
  const parsed = parseNumberDraft(text, { ...axisNotation, min: -axisMagnitude, max: axisMagnitude });
  if (parsed.status !== 'valid') return;
  const { digits, order, sign } = parsed.decimal;
  const places = order - digits.length + 1;
  if (places < -28 || digits.length + Math.max(0, places) > 29) return;
  const coefficient = BigInt(digits) * (places > 0 ? 10n ** BigInt(places) : 1n);
  if (coefficient > maxDecimalCoefficient) return;
  return BigInt(sign) * BigInt(digits) * 10n ** BigInt(28 + places);
}

export function processingInputRange(initial: ProcessingAxisRange | undefined, preceding: readonly ProcessingStep[]) {
  let range = initial;
  for (const step of preceding) {
    if (!step.enabled) continue;
    // Displayed converted bounds come from a real spectrum, not from draft acquisition settings.
    if (step.type === 'ConvertX') return;
    if (step.type !== 'Interpolate') continue;
    if (!range) return;
    const { start, end, delta } = step.parameters;
    const stepStart = axisUnits(start);
    const stepEnd = axisUnits(end);
    const interval = axisUnits(delta);
    const incomingStart = axisUnits(range[0]);
    const incomingEnd = axisUnits(range[1]);
    if (stepStart === undefined || stepEnd === undefined || interval === undefined ||
        incomingStart === undefined || incomingEnd === undefined) return;
    const forward = stepStart <= stepEnd;
    const low = forward ? stepStart : stepEnd, high = forward ? stepEnd : stepStart;
    const min = incomingStart <= incomingEnd ? incomingStart : incomingEnd;
    const max = incomingStart <= incomingEnd ? incomingEnd : incomingStart;
    if (low < min || high > max || interval < axisScale / 100n || interval > axisScale * 1000n || interval > high - low) return;
    range = forward ? [start, end] : [end, start];
  }
  return range;
}

const width: StepParameter = { key: 'width', label: 'Window width (pts)', initial: '9',
  options: ['5', '9', '13', '19', '25', '37', '49'] };
const smoothRange = (params: Record<string, string>) => params.overRange === 'true';
const maxBasis = (params: Record<string, string>) => params.flag !== 'AbscissaPoint';

const delta: StepParameter = { key: 'delta', label: 'Interval', initial: '1' };
const precisionDigits = Array.from({ length: 16 }, (_, index) => String(index));
const peakPrecisionParameters: StepParameter[] = (['x', 'y'] as const).flatMap(axis => {
  const name = axis.toUpperCase();
  const significant = (params: Record<string, string>) => params[`${axis}PrecisionMode`] === 'SignificantFigure';
  return [
    { key: `${axis}PrecisionMode`, label: `${name} precision mode`, initial: '', displayDefault: 'DecimalPlace',
      group: 'formatting', options: ['DecimalPlace', 'SignificantFigure'] },
    { key: `${axis}Decimals`, label: `${name} decimal places`, initial: axis === 'x' ? '1' : '4',
      group: 'formatting', options: precisionDigits, visible: (params: Record<string, string>) => !significant(params) },
    { key: `${axis}SignificantFigures`, label: `${name} significant figures`, initial: '', displayDefault: '4',
      group: 'formatting', options: precisionDigits.slice(1), visible: significant },
  ] satisfies StepParameter[];
});
export const stepTypes = {
  Smooth: { label: 'Smooth', group: 'Spectral Transforms', parameters: [
    { key: 'smoothType', label: 'Smoothing algorithm', initial: 'SavitzkyGolay', options: ['BlockAverage', 'Triangular', 'SavitzkyGolay'] },
    width, { key: 'overRange', label: 'Smooth over range', initial: 'false', options: ['false', 'true'] },
    { key: 'start', label: 'Start', initial: '', visible: smoothRange },
    { key: 'end', label: 'End', initial: '', visible: smoothRange },
  ] },
  Derivative: { label: 'Derivative', group: 'Spectral Transforms', parameters: [
    { key: 'order', label: 'Derivative order', initial: '1', options: ['1', '2', '3', '4'] }, width,
  ] },
  Normalize: { label: 'Normalize', group: 'Spectral Transforms', parameters: [
    { key: 'value', label: 'Normalize to', initial: '1' },
    { key: 'flag', label: 'Normalize on', initial: 'MaximumOrdinate', options: ['MaximumOrdinate', 'AbscissaPoint'] },
    { key: 'start', label: 'Start', initial: '', visible: maxBasis },
    { key: 'end', label: 'End', initial: '', visible: maxBasis },
    { key: 'abscissaPoint', label: 'Abscissa point', initial: '', visible: (params: Record<string, string>) => !maxBasis(params) },
    { key: 'zeroPoint', label: 'Zero point', initial: 'Off', options: ['Off', 'Autozero', 'Manualzero'] },
    { key: 'manualVal', label: 'Manual zero position', initial: '', visible: (params: Record<string, string>) => params.zeroPoint === 'Manualzero' },
  ] },
  Arithmetic: { label: 'Arithmetic', group: 'Spectral Transforms', parameters: [
    { key: 'operator', label: 'Operator', initial: '+', options: ['+', '-', '*', '/', 'log', 'ln', 'sqr', 'sqrt'] },
    { key: 'operand', label: 'Operand source', initial: 'Constant', options: ['Constant', 'Reference'],
      visible: params => !isUnaryArithmeticOperator(params.operator) },
    { key: 'value', label: 'Constant', initial: '0.1',
      visible: params => !isUnaryArithmeticOperator(params.operator) && params.operand !== 'Reference' },
  ] },
  Difference: { label: 'Difference', group: 'Spectral Transforms', parameters: [
    { key: 'autoFactor', label: 'Auto factor', initial: 'false', options: ['false', 'true'] },
    { key: 'factor', label: 'Manual scale factor', initial: '1', visible: params => params.autoFactor !== 'true' },
  ] },
  ConvertX: { label: 'Convert X', group: 'Spectral Transforms', parameters: [
    { key: 'unit', label: 'X unit', initial: 'cm-1', options: ['nm', 'cm-1', 'um', 'A', 's', 'min', 'h'] },
    { ...delta, label: 'Target unit interval', initial: '100' },
  ] },
  ConvertY: { label: 'Convert Y', group: 'Spectral Transforms', parameters: [
    { key: 'unit', label: 'Y unit', initial: '%T', options: ['A', '%T', 'K-M', '%R', 'log(1/R)'] },
  ] },
  Interpolate: { label: 'Interpolate', group: 'Spectral Transforms', parameters: [
    { key: 'start', label: 'Start', initial: '' },
    { key: 'end', label: 'End', initial: '' }, delta,
  ] },
  PeakTable: { label: 'Peak Table', group: 'Extraction & Calculation', parameters: [
    { key: 'start', label: 'Start', initial: '' },
    { key: 'end', label: 'End', initial: '' },
    { key: 'threshold', label: 'Peak threshold', initial: '0.1' },
    { key: 'peaks', label: 'Find peaks', initial: 'true' },
    { key: 'bases', label: 'Find bases', initial: 'false' },
    { key: 'refinePosition', label: 'Estimate between grid points', initial: 'true' },
    { key: 'topCount', label: 'Top results', initial: '' },
    ...peakPrecisionParameters,
  ] },
  Equation: { label: 'Equation', group: 'Extraction & Calculation', parameters: [{ key: 'variableName', label: 'Variable name', initial: 'Equation1' }] },
} satisfies Record<string, { label: string; group: StepGroup; parameters: StepParameter[] }>;

export type StepType = keyof typeof stepTypes;

export function processingStepLabel(step: ProcessingStep): string {
  if (step.type === 'Equation') return step.name?.trim() || stepTypes.Equation.label;
  return stepTypes[step.type as StepType]?.label ?? step.type;
}

const allTypes = Object.keys(stepTypes) as StepType[];

export function allowedStepTypes(methodType: string, chain: ChainKey): StepType[] {
  if (!processingSections(methodType).some(({ key }) => key === chain)) return [];
  if (chain === post) return ['Equation'];
  switch (methodType) {
    case 'Scan': return allTypes;
    case 'ScanningQuant': return ['Equation', 'Arithmetic', 'ConvertY', 'Derivative', 'Difference', 'Normalize', 'Smooth'];
    case 'WavelengthProgram': return ['Equation'];
    case 'TimeDrive': return allTypes.filter((type) => type !== 'Difference');
    case 'ThermalDenaturation': return allTypes.filter((type) => type !== 'ConvertX');
    default: return [];
  }
}

export function newProcessingStep(
  type: StepType,
  steps: ProcessingStep[],
  source?: ProcessingStep,
  range?: ProcessingAxisRange,
): ProcessingStep {
  const { label, parameters }: { label: string; parameters: StepParameter[] } = stepTypes[type];
  const values = source ? { ...source.parameters } :
    Object.fromEntries(parameters.filter(({ initial }) => initial !== '').map(({ key, initial }) => [key, initial]));
  if (!source && type === 'Difference') values.autoFactor = 'true';
  if (!source && range && (type === 'Smooth' || type === 'Normalize' || type === 'PeakTable' || type === 'Interpolate')) {
    const start = axisUnits(range[0]), end = axisUnits(range[1]);
    const span = start === undefined || end === undefined ? 0n : start < end ? end - start : start - end;
    if (type !== 'Interpolate' || span >= axisScale) {
      values.start = String(range[0]);
      values.end = String(range[1]);
    }
    if (type === 'Normalize') {
      const midpoint = String(Number(((Number(range[0]) + Number(range[1])) / 2).toFixed(1)));
      const afterStart = compareNumberDrafts(midpoint, values.start, axisNotation);
      const afterEnd = compareNumberDrafts(midpoint, values.end, axisNotation);
      values.abscissaPoint = afterStart !== undefined && afterEnd !== undefined && afterStart * afterEnd <= 0
        ? midpoint : values.start;
      values.manualVal = values.start;
    }
  }
  if (type === 'Equation') {
    const used = new Set(steps.filter((step) => step.type === 'Equation').map((step) =>
      step.parameters.variableName?.toLowerCase()));
    let n = 1;
    while (used.has(`equation${n}`)) n++;
    values.variableName = `Equation${n}`;
  }
  return {
    id: crypto.randomUUID(),
    type,
    ...(type === 'Equation' ? { name: source ? `${processingStepLabel(source).slice(0, 93)} (copy)` : label } : {}),
    enabled: source?.enabled ?? true,
    dependsOn: [...(source?.dependsOn ?? [])],
    parameters: values,
    ...(source?.equation ? { equation: source.equation } : {}),
  };
}

export const timeAxisUnits = ['s', 'min', 'h'] as const;
export const scanWavelengthUnits = ['nm', 'cm-1', 'um', 'A'] as const;
export const convertXIntervals: Record<string, string> = {
  'cm-1': '100', um: '0.001', nm: '1', A: '10', h: '0.001', min: '0.1', s: '10',
};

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

function scanConvertYTarget(initial: 'A' | '%T' | undefined, preceding: readonly ProcessingStep[]) {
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

interface InsertionContext {
  methodType: string;
  chain: ChainKey;
  range?: ProcessingAxisRange;
  timeAxisUnit?: TimeUnit;
  scanOrdinate?: 'A' | '%T';
}

export function newStepAtPosition(
  type: StepType,
  allSteps: ProcessingStep[],
  preceding: ProcessingStep[],
  { methodType, chain, range, timeAxisUnit, scanOrdinate }: InsertionContext,
  source?: ProcessingStep,
): ProcessingStep {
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
  return added;
}

export function downstreamSteps(steps: ProcessingStep[], sourceId: string) {
  const affected = new Set([sourceId]);
  // Fixed point also displays impact if a draft temporarily contains out-of-order references.
  for (let i = 0; i < steps.length; i++) {
    const size = affected.size;
    for (const step of steps) if (step.dependsOn.some((id) => affected.has(id))) affected.add(step.id);
    if (size === affected.size) break;
  }
  affected.delete(sourceId);
  return steps.filter((step) => affected.has(step.id));
}

function replaceBracketedToken(text: string, oldLower: string, nextName: string): { text: string; count: number } {
  let out = '';
  let count = 0;
  let quote: "'" | '"' | undefined;
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (quote) {
      out += ch;
      if (ch === '\\' && i + 1 < text.length) out += text[++i];
      else if (ch === quote) quote = undefined;
      continue;
    }
    if (ch === "'" || ch === '"') {
      quote = ch;
      out += ch;
      continue;
    }
    if (ch === '[') {
      const close = text.indexOf(']', i + 1);
      if (close > i) {
        const inner = text.slice(i + 1, close);
        const trimmed = inner.trim();
        if (!inner.includes('[') && !/[\p{Cc}]/u.test(inner) && trimmed.toLowerCase() === oldLower) {
          out += `[${nextName}]`;
          count += 1;
          i = close;
          continue;
        }
      }
    }
    out += ch;
  }
  return { text: out, count };
}

function hasBracketedToken(text: string, targetLower: string): boolean {
  return replaceBracketedToken(text, targetLower, targetLower).count > 0;
}

export function findDownstreamEquationReferences(steps: ProcessingStep[], target: ProcessingStep): ProcessingStep[] {
  const varLower = target.type === 'Equation' ? target.parameters.variableName?.trim().toLowerCase() : undefined;
  return steps.filter((step) => {
    if (step.id === target.id) return false;
    if (step.dependsOn.includes(target.id)) return true;
    if (!varLower || step.type !== 'Equation' || !step.equation) return false;
    if (hasBracketedToken(step.equation.text, varLower)) return true;
    const cond = step.equation.condition;
    if (!cond) return false;
    return [cond.targetVariable, cond.value1, cond.value2].some((v) => v?.trim().toLowerCase() === varLower);
  });
}

export function renameEquationVariableReferences(
  processing: ProcessingConfiguration,
  oldVarName: string,
  newVarName: string,
  excludeStepId: string,
): { processing: ProcessingConfiguration; renamedCount: number } {
  const oldTrim = oldVarName.trim();
  const newTrim = newVarName.trim();
  if (!oldTrim || !newTrim || oldTrim === newTrim) return { processing, renamedCount: 0 };
  const oldLower = oldTrim.toLowerCase();
  let renamedCount = 0;

  const rewriteChain = (chain: ProcessingStep[]) => chain.map((step) => {
    if (step.id === excludeStepId || step.type !== 'Equation' || !step.equation) return step;
    // Skip formula rewrites when the step declares an explicit operand with the same name.
    const hasExplicitOperand = step.equation.operands.some((op) => op.name.trim().toLowerCase() === oldLower);
    const formula = hasExplicitOperand ? { text: step.equation.text, count: 0 } : replaceBracketedToken(step.equation.text, oldLower, newTrim);
    let stepChanged = formula.count > 0;
    renamedCount += formula.count;
    let nextCondition = step.equation.condition;
    if (nextCondition) {
      const replaceExact = (value: string | null): string | null => {
        if (value?.trim().toLowerCase() === oldLower) {
          renamedCount += 1;
          stepChanged = true;
          return newTrim;
        }
        return value;
      };
      const targetVariable = replaceExact(nextCondition.targetVariable);
      const value1 = replaceExact(nextCondition.value1);
      const value2 = replaceExact(nextCondition.value2);
      if (targetVariable !== nextCondition.targetVariable || value1 !== nextCondition.value1 || value2 !== nextCondition.value2) {
        nextCondition = { ...nextCondition, targetVariable, value1, value2 };
      }
    }
    if (!stepChanged) return step;
    return {
      ...step,
      equation: {
        ...step.equation,
        text: formula.text,
        ...(nextCondition !== step.equation.condition ? { condition: nextCondition } : {}),
      },
    };
  });

  const preProcessChain = rewriteChain(processing.preProcessChain);
  const postProcessChain = rewriteChain(processing.postProcessChain);
  if (renamedCount === 0) return { processing, renamedCount: 0 };
  return { processing: { preProcessChain, postProcessChain }, renamedCount };
}

export function hasActiveProcessing(value?: ProcessingConfiguration | null) {
  return Boolean(value && [...value.preProcessChain, ...value.postProcessChain].some(({ enabled }) => enabled));
}
