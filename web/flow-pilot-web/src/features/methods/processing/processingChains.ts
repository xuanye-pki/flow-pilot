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

export type StepParameter = { key: string; label: string; initial: string; options?: readonly string[] };
const width: StepParameter = { key: 'width', label: 'Window width', initial: '9' };
const delta: StepParameter = { key: 'delta', label: 'Interval', initial: '1' };
export const stepTypes = {
  Smooth: { label: 'Smooth', parameters: [width] },
  Derivative: { label: 'Derivative', parameters: [
    { key: 'order', label: 'Derivative order', initial: '1', options: ['1', '2', '3', '4'] }, width,
  ] },
  Normalize: { label: 'Normalize', parameters: [{ key: 'value', label: 'Normalization value', initial: '1' }] },
  Arithmetic: { label: 'Arithmetic', parameters: [
    { key: 'operator', label: 'Operator', initial: '+', options: ['+', '-', '*', '/'] },
    { key: 'value', label: 'Operand', initial: '0.1' },
  ] },
  Difference: { label: 'Difference', parameters: [{ key: 'factor', label: 'Scale factor', initial: '1' }] },
  ConvertX: { label: 'Convert X', parameters: [
    { key: 'unit', label: 'X unit', initial: 'cm-1', options: ['nm', 'cm-1', 'um', 'A', 's', 'min', 'h'] }, delta,
  ] },
  ConvertY: { label: 'Convert Y', parameters: [
    { key: 'unit', label: 'Y unit', initial: '%T', options: ['A', '%T', '%R', 'log(1/R)'] },
  ] },
  Interpolate: { label: 'Interpolate', parameters: [delta] },
  PeakTable: { label: 'Peak Table', parameters: [{ key: 'threshold', label: 'Threshold', initial: '0.1' }] },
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
): ProcessingStep {
  const { label, parameters }: { label: string; parameters: StepParameter[] } = stepTypes[type];
  const values = source ? { ...source.parameters } :
    Object.fromEntries(parameters.map(({ key, initial }) => [key, initial]));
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
