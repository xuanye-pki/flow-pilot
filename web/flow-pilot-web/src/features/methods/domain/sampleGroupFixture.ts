import { addSampleRow, EMPTY_SAMPLE_TEMPLATE, type SampleTemplate } from './methodSampleTemplate';

export function countFixture() {
  const generated = Array.from({ length: 6 }).reduce<SampleTemplate>(
    (template) => addSampleRow(template).template, EMPTY_SAMPLE_TEMPLATE);
  const [blank, first, standard, tail, control, last] = generated.rows;
  const tailId = tail!.id;
  return { ...generated, rows: [
    { ...blank!, type: 'Blank' },
    { ...first!, values: { opaque: null }, description: 'keep me' },
    { ...standard!, type: 'Standard', concentration: '1.000' },
    { ...tail!, groupId: tailId, comments: 'explicit user values' },
    { ...control!, type: 'Control', concentration: '0.000' },
    { ...last!, groupId: tailId, sampleId: tail!.sampleId, factor: '1.0300' },
  ] };
}

export function manualCountFixture() {
  const template = countFixture();
  return { ...template, preparationMode: 'Concentration' as const, rows: template.rows.map((row, index) =>
    ({ ...row, values: {}, ...(index === 1 ? { concentration: '+000.0123000', dissolvedSolid: null } : {}) })) };
}
