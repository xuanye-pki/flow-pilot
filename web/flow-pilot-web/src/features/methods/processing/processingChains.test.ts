import { describe, expect, it } from 'vitest';
import type { TimeUnit } from '../domain/timeDriveDraft';
import {
  allowedStepTypes, downstreamSteps, newProcessingStep, newStepAtPosition, processingChainLabel, processingInputRange,
  processingSections, type ProcessingStep,
} from './processingChains';

describe('processing configuration', () => {
  it.each([
    ['Scan', ['Processing'], ['preProcessChain']],
    ['ScanningQuant', ['Pre-Processing', 'Post-Processing'], ['preProcessChain', 'postProcessChain']],
    ['WavelengthProgram', ['Processing'], ['preProcessChain']],
    ['WavelengthQuant', ['Processing'], ['postProcessChain']],
    ['TimeDrive', ['Processing', 'Post-Processing'], ['preProcessChain', 'postProcessChain']],
    ['ThermalDenaturation', ['Processing'], ['preProcessChain']],
  ])('places chains for %s as in the pinned Spectrum UV', (type, labels, chains) => {
    expect(processingSections(type).map(({ label }) => label)).toEqual(labels);
    expect(processingSections(type).map(({ key }) => key)).toEqual(chains);
  });

  it.each([
    ['Scan', 'preProcessChain', 'Processing'],
    ['WavelengthProgram', 'preProcessChain', 'Processing'],
    ['ThermalDenaturation', 'preProcessChain', 'Processing'],
    ['WavelengthQuant', 'postProcessChain', 'Processing'],
    ['ScanningQuant', 'preProcessChain', 'Pre-Processing'],
    ['ScanningQuant', 'postProcessChain', 'Post-Processing'],
    ['TimeDrive', 'preProcessChain', 'Processing'],
    ['TimeDrive', 'postProcessChain', 'Post-Processing'],
    [undefined, 'preProcessChain', 'Pre-Processing'],
    [undefined, 'postProcessChain', 'Post-Processing'],
    ['UnknownMethod', 'preProcessChain', 'Pre-Processing'],
    ['UnknownMethod', 'postProcessChain', 'Post-Processing'],
  ] as const)('resolves Equation header label for %s %s as %s', (methodType, chain, label) => {
    expect(processingChainLabel(methodType, chain)).toBe(label);
  });

  it('uses method- and chain-specific step choices without expanding support', () => {
    expect(allowedStepTypes('Scan', 'preProcessChain')).toHaveLength(10);
    expect(allowedStepTypes('Scan', 'postProcessChain')).toEqual([]);
    expect(allowedStepTypes('ScanningQuant', 'preProcessChain')).toEqual([
      'Equation', 'Arithmetic', 'ConvertY', 'Derivative', 'Difference', 'Normalize', 'Smooth',
    ]);
    expect(allowedStepTypes('ScanningQuant', 'postProcessChain')).toEqual(['Equation']);
    expect(allowedStepTypes('WavelengthQuant', 'preProcessChain')).toEqual([]);
    expect(allowedStepTypes('WavelengthQuant', 'postProcessChain')).toEqual(['Equation']);
    expect(allowedStepTypes('WavelengthProgram', 'preProcessChain')).toEqual(['Equation']);
    expect(allowedStepTypes('TimeDrive', 'preProcessChain')).not.toContain('Difference');
    expect(allowedStepTypes('ThermalDenaturation', 'preProcessChain')).not.toContain('ConvertX');
  });

  it('copies only the step with a new ID and keeps downstream IDs, even when order is invalid', () => {
    const source = newProcessingStep('Smooth', []);
    const dependant = { ...newProcessingStep('Equation', []), dependsOn: [source.id] };
    const another = { ...newProcessingStep('Equation', [dependant]), dependsOn: [dependant.id] };
    const duplicate = newProcessingStep('Equation', [dependant, another], dependant);
    expect(duplicate.id).not.toBe(dependant.id);
    expect(duplicate.dependsOn).toEqual([source.id]);
    expect(duplicate.parameters.variableName).toBe('Equation3');
    expect(downstreamSteps([another, dependant, source, duplicate], source.id).map(({ id }) => id))
      .toEqual([another.id, dependant.id, duplicate.id]);
  });

  it('does not invent a range after an unknown transform or an invalid upstream interval', () => {
    const raw = [200, 800] as const;
    const resample = { ...newProcessingStep('Interpolate', []), parameters: { start: '400.01', end: '400.02', delta: '0.01' } };
    const converted = newProcessingStep('ConvertX', []);
    expect(processingInputRange(raw, [{ ...converted, enabled: false }])).toBe(raw);
    expect(processingInputRange(raw, [converted, resample])).toBeUndefined();
    expect(processingInputRange(raw, [{ ...resample, parameters: { ...resample.parameters, delta: '0.0100000000000001' } }])).toBeUndefined();
    expect(processingInputRange(raw, [{ ...resample, parameters: { ...resample.parameters, start: '199' } }])).toBeUndefined();
    expect(processingInputRange(raw, [{ ...resample, parameters: { start: '400.01', delta: '0.01' } }])).toBeUndefined();
    expect(processingInputRange(raw, [{ ...resample, parameters: { ...resample.parameters, delta: ' 0.01' } }])).toBeUndefined();
    expect(processingInputRange(raw, [{ ...resample, parameters: { start: ' 400', end: '500', delta: '1' } }])).toBeUndefined();
    expect(processingInputRange(raw, [{ ...resample, parameters: { start: '400.00000000000000000000000001', end: '500', delta: '1' } }]))
      .toEqual(['400.00000000000000000000000001', '500']);
    const exact = processingInputRange(raw, [resample]);
    expect(exact).toEqual(['400.01', '400.02']);
    expect(newProcessingStep('Interpolate', [], undefined, exact).parameters).toEqual({ delta: '1' });
    expect(newProcessingStep('Normalize', [], undefined, exact).parameters).toMatchObject({
      start: '400.01', end: '400.02', abscissaPoint: '400.01', manualVal: '400.01',
    });
    expect(newProcessingStep('Normalize', [], undefined, processingInputRange(raw, [converted])).parameters.start).toBeUndefined();
    const copy = newProcessingStep('Interpolate', [converted], resample, raw);
    expect(copy.id).not.toBe(resample.id);
    expect(copy.parameters).toEqual(resample.parameters);
  });
});

describe('conversion defaults at the insertion point', () => {
  function defaults(
    type: 'ConvertX' | 'ConvertY',
    before: ProcessingStep[],
    context: Omit<Parameters<typeof newStepAtPosition>[3], 'chain'>,
  ) {
    const original = structuredClone(before);
    const step = newStepAtPosition(type, before, before, { ...context, chain: 'preProcessChain' });
    expect(before).toEqual(original);
    return step.parameters;
  }

  it.each([
    { input: '%T', prior: undefined, enabled: true, expected: 'A' },
    { input: 'A', prior: undefined, enabled: true, expected: '%T' },
    { input: 'A', prior: '%T', enabled: true, expected: 'A' },
    { input: 'A', prior: '%T', enabled: false, expected: '%T' },
  ] as const)('seeds a fresh Scan Convert Y for $input after a $enabled conversion to $prior', ({ input, prior, enabled, expected }) => {
    const before = prior ? [{ ...newProcessingStep('ConvertY', []), enabled, parameters: { unit: prior } }] : [];
    expect(defaults('ConvertY', before, { methodType: 'Scan', scanOrdinate: input })).toEqual({ unit: expected });
  });

  it.each([
    { type: 'ConvertX', unit: 'um', enabled: true, expected: 'A' },
    { type: 'Smooth', unit: undefined, enabled: true, expected: 'A' },
    { type: 'Interpolate', unit: undefined, enabled: true, expected: 'A' },
    { type: 'PeakTable', unit: undefined, enabled: true, expected: 'A' },
    { type: 'ConvertY', unit: '%R', enabled: true, expected: '%T' },
    { type: 'ConvertY', unit: '', enabled: true, expected: '%T' },
    { type: 'ConvertX', unit: 'min', enabled: true, expected: '%T' },
    { type: 'Derivative', unit: undefined, enabled: true, expected: '%T' },
    { type: 'Derivative', unit: undefined, enabled: false, expected: 'A' },
    { type: 'Normalize', unit: undefined, enabled: true, expected: '%T' },
    { type: 'Arithmetic', unit: undefined, enabled: true, expected: '%T' },
    { type: 'Difference', unit: undefined, enabled: true, expected: '%T' },
    { type: 'Equation', unit: undefined, enabled: true, expected: '%T' },
  ] as const)('only uses proven basis after $type / $unit (enabled: $enabled)', ({ type, unit, enabled, expected }) => {
    const step = newProcessingStep(type, []);
    const earlier = { ...step, enabled, parameters: unit === undefined ? step.parameters : { ...step.parameters, unit } };
    // A later known unit declaration must not revive an ambiguous or incompatible prefix.
    const conversion = { ...newProcessingStep('ConvertY', [earlier]), name: 'Later Y conversion' };
    expect(defaults('ConvertY', [earlier, conversion], { methodType: 'Scan', scanOrdinate: 'A' }))
      .toEqual({ unit: expected });
  });

  it.each([
    { methodType: 'Scan', scanOrdinate: undefined, invalidDependency: false },
    { methodType: 'Scan', scanOrdinate: '%T', invalidDependency: true },
    { methodType: 'ThermalDenaturation', scanOrdinate: '%T', invalidDependency: false },
  ] as const)('preserves the generic default when $methodType lacks supported authoring context', ({ methodType, scanOrdinate, invalidDependency }) => {
    const steps = invalidDependency ? [{ ...newProcessingStep('Smooth', []), dependsOn: [crypto.randomUUID()] }] : [];
    expect(defaults('ConvertY', steps, { methodType, scanOrdinate })).toEqual({ unit: '%T' });
  });

  it.each([
    ['none', '', undefined, 'cm-1', '100'],
    ['ConvertX', 'nm', '1', 'cm-1', '100'],
    ['ConvertX', 'cm-1', '100', 'nm', '1'],
    ['ConvertX', 'um', '0.0010', 'nm', '1'],
    ['ConvertX', 'A', '10', 'nm', '1'],
    ['ConvertX', 'cm-1', '1e2', 'nm', '1'],
    ['ConvertX', 'cm-1', '0.0001', 'nm', '1'],
    ['ConvertX', 'cm-1', '10000', 'nm', '1'],
    ['ConvertX', 'cm-1', '0.00009999999999999999999999999999999', 'cm-1', '100'],
    ['ConvertX', 'cm-1', '10000.00000000000000001', 'cm-1', '100'],
    ['ConvertX', 'cm-1', '2e', 'cm-1', '100'],
    ['ConvertX', 'cm-1', '100\n', 'cm-1', '100'],
    ['ConvertX', 'cm-1', undefined, 'cm-1', '100'],
    ['ConvertX', 'min', '100', 'cm-1', '100'],
  ] as const)('seeds fresh Scan Convert X after %s %s / %s as %s / %s', (type, unit, delta, target, interval) => {
    const before = type === 'none' ? [] : [{
      ...newProcessingStep(type, []), parameters: { unit, ...(delta === undefined ? {} : { delta }) },
    }];
    expect(defaults('ConvertX', before, { methodType: 'Scan' })).toEqual({ unit: target, delta: interval });
  });

  it.each(['disabled', 'missing-reference', 'disabled-reference', 'future-reference', 'duplicate-reference',
    'unknown', 'unsupported-y-unit', 'malformed-x', 'valid-reference'] as const)(
    'only infers the Scan Convert X target from a known enabled prefix (%s)', scenario => {
      const conversion = newProcessingStep('ConvertX', []);
      const prior = newProcessingStep('ConvertY', []);
      const reference = scenario === 'missing-reference' ? crypto.randomUUID()
        : scenario === 'future-reference' ? conversion.id : prior.id;
      const before = (() => {
        switch (scenario) {
          case 'disabled': return [{ ...conversion, enabled: false }];
          case 'unknown': return [{ ...prior, type: 'LegacyUnknown' }, conversion];
          case 'unsupported-y-unit': return [{ ...prior, parameters: { unit: '%R' } }, conversion];
          case 'malformed-x': return [
            { ...prior, type: 'ConvertX', name: 'Malformed conversion', parameters: { unit: 'um', delta: '0.001', extra: 'legacy' } }, conversion,
          ];
          default: return [
            { ...prior, enabled: scenario !== 'disabled-reference' },
            { ...conversion, dependsOn: scenario === 'duplicate-reference' ? [reference, reference] : [reference] },
          ];
        }
      })();
      expect(defaults('ConvertX', before, { methodType: 'Scan' })).toEqual(scenario === 'valid-reference'
        ? { unit: 'nm', delta: '1' } : { unit: 'cm-1', delta: '100' });
    },
  );

  it.each([
    { type: 'Interpolate', extraParameter: false, expected: { unit: 'cm-1', delta: '100' } },
    { type: 'ConvertY', extraParameter: true, expected: { unit: 'cm-1', delta: '100' } },
    { type: 'ConvertY', extraParameter: false, expected: { unit: 'nm', delta: '1' } },
  ] as const)(
    'seeds a new Scan conversion after $type (extra parameter: $extraParameter)', ({ type, extraParameter, expected }) => {
      const conversion = newProcessingStep('ConvertX', []);
      const incomplete = newProcessingStep(type, [conversion]);
      if (extraParameter) incomplete.parameters.legacy = 'unexpected parameter';
      const before = [conversion, incomplete];
      expect(defaults('ConvertX', before, { methodType: 'Scan' })).toEqual(expected);
    },
  );

  it.each([
    { base: 's', unit: 'min', delta: '0.1' },
    { base: 'min', unit: 'h', delta: '0.001' },
    { base: 'h', unit: 'h', delta: '0.001' },
    { base: undefined, unit: '', delta: '' },
  ] satisfies { base: TimeUnit | undefined; unit: string; delta: string }[])(
    'seeds a new TimeDrive conversion from the actual $base axis only', ({ base, unit, delta }) => {
      expect(defaults('ConvertX', [], { methodType: 'TimeDrive', timeAxisUnit: base })).toEqual({ unit, delta });
    },
  );

  it.each([
    { preceding: 'min', enabled: true, unit: 'h', delta: '0.001' },
    { preceding: 'cm-1', enabled: true, unit: '', delta: '' },
    { preceding: 'cm-1', enabled: false, unit: 'min', delta: '0.1' },
  ])('uses preceding Convert X $preceding only when enabled and a valid time axis', ({ preceding, enabled, unit, delta }) => {
    const previous = { ...newProcessingStep('ConvertX', []), name: 'Earlier conversion',
      enabled, parameters: { unit: preceding, delta: '0.123400' } };
    expect(defaults('ConvertX', [previous], { methodType: 'TimeDrive', timeAxisUnit: 's' })).toEqual({ unit, delta });
  });
});
