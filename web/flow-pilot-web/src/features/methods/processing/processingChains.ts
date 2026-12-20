import type { components } from '../../../infrastructure/http/generated/schema';

export type ProcessingConfiguration = components['schemas']['MethodProcessingConfiguration'];
export type ProcessingStep = components['schemas']['MethodProcessingStep'];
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

export type StepParameter = {
  key: string; label: string; initial: string;
  options?: readonly string[];
  group?: 'formatting';
  displayDefault?: string;
  visible?: (params: Record<string, string>) => boolean;
};
export type ProcessingAxisRange = readonly [number, number];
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
  Smooth: { label: 'Smooth', parameters: [
    { key: 'smoothType', label: 'Smoothing algorithm', initial: 'SavitzkyGolay', options: ['BlockAverage', 'Triangular', 'SavitzkyGolay'] },
    width, { key: 'overRange', label: 'Smooth over range', initial: 'false', options: ['false', 'true'] },
    { key: 'start', label: 'Start', initial: '', visible: smoothRange },
    { key: 'end', label: 'End', initial: '', visible: smoothRange },
  ] },
  Derivative: { label: 'Derivative', parameters: [
    { key: 'order', label: 'Derivative order', initial: '1', options: ['1', '2', '3', '4'] }, width,
  ] },
  Normalize: { label: 'Normalize', parameters: [
    { key: 'value', label: 'Normalize to', initial: '1' },
    { key: 'flag', label: 'Normalize on', initial: 'MaximumOrdinate', options: ['MaximumOrdinate', 'AbscissaPoint'] },
    { key: 'start', label: 'Start', initial: '', visible: maxBasis },
    { key: 'end', label: 'End', initial: '', visible: maxBasis },
    { key: 'abscissaPoint', label: 'Abscissa point', initial: '', visible: (params: Record<string, string>) => !maxBasis(params) },
    { key: 'zeroPoint', label: 'Zero point', initial: 'Off', options: ['Off', 'Autozero', 'Manualzero'] },
    { key: 'manualVal', label: 'Manual zero position', initial: '', visible: (params: Record<string, string>) => params.zeroPoint === 'Manualzero' },
  ] },
  Arithmetic: { label: 'Arithmetic', parameters: [
    { key: 'operator', label: 'Operator', initial: '+', options: ['+', '-', '*', '/'] },
    { key: 'operand', label: 'Operand source', initial: 'Constant', options: ['Constant', 'Reference'] },
    { key: 'value', label: 'Constant', initial: '0.1', visible: params => params.operand !== 'Reference' },
  ] },
  Difference: { label: 'Difference', parameters: [
    { key: 'autoFactor', label: 'Auto factor', initial: 'false', options: ['false', 'true'] },
    { key: 'factor', label: 'Manual scale factor', initial: '1', visible: params => params.autoFactor !== 'true' },
  ] },
  ConvertX: { label: 'Convert X', parameters: [
    { key: 'unit', label: 'X unit', initial: 'cm-1', options: ['nm', 'cm-1', 'um', 'A', 's', 'min', 'h'] },
    { ...delta, label: 'Target unit interval', initial: '100' },
  ] },
  ConvertY: { label: 'Convert Y', parameters: [
    { key: 'unit', label: 'Y unit', initial: '%T', options: ['A', '%T', '%R', 'log(1/R)'] },
  ] },
  Interpolate: { label: 'Interpolate', parameters: [
    { key: 'start', label: 'Start (current X unit)', initial: '' },
    { key: 'end', label: 'End (current X unit)', initial: '' }, delta,
  ] },
  PeakTable: { label: 'Peak Table', parameters: [
    { key: 'start', label: 'Start (current X unit)', initial: '' },
    { key: 'end', label: 'End (current X unit)', initial: '' },
    { key: 'threshold', label: 'Peak threshold (current Y unit)', initial: '0.1' },
    { key: 'peaks', label: 'Find peaks', initial: 'true' },
    { key: 'bases', label: 'Find bases', initial: 'false' },
    { key: 'refinePosition', label: 'Estimate between grid points', initial: 'true' },
    { key: 'topCount', label: 'Top results (blank: all)', initial: '' },
    ...peakPrecisionParameters,
  ] },
  Equation: { label: 'Equation', parameters: [{ key: 'variableName', label: 'Variable name', initial: 'Equation1' }] },
} satisfies Record<string, { label: string; parameters: StepParameter[] }>;

export type StepType = keyof typeof stepTypes;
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
  if (!source && (type === 'Smooth' || type === 'Normalize') && range) {
    values.start = String(range[0]);
    values.end = String(range[1]);
    if (type === 'Normalize') {
      values.abscissaPoint = String(Number(((range[0] + range[1]) / 2).toFixed(1)));
      values.manualVal = values.start;
    }
  }
  if (!source && range && (type === 'Interpolate' || type === 'PeakTable')
      && !steps.some(step => step.enabled && (step.type === 'ConvertX' || step.type === 'Interpolate'))) {
    values.start = String(range[0]);
    values.end = String(range[1]);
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
    name: source ? `${source.name.slice(0, 93)} (copy)` : label,
    enabled: source?.enabled ?? true,
    dependsOn: [...(source?.dependsOn ?? [])],
    parameters: values,
    ...(source?.equation ? { equation: source.equation } : {}),
  };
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

export function hasActiveProcessing(value?: ProcessingConfiguration | null) {
  return Boolean(value && [...value.preProcessChain, ...value.postProcessChain].some(({ enabled }) => enabled));
}
