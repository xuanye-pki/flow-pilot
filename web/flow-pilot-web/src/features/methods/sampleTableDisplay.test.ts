import { describe, expect, it } from 'vitest';
import { displaySampleNumber, projectSampleColumns, reconcileSampleTableDisplay } from './sampleTableDisplay';
import { planSamplePaste, samplePasteColumns } from './methodSamplePaste';
import { addSampleRow, EMPTY_SAMPLE_TEMPLATE, type SampleTemplate } from './methodSampleTemplate';

const numericId = '11111111-1111-4111-a111-111111111111';
const textId = '22222222-2222-4222-a222-222222222222';

function makeTable(): SampleTemplate {
  const { row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
  return {
    rows: [{ ...row, description: 'keep hidden text', values: { [numericId]: '0.0250050000010000', [textId]: null } }],
    columns: [
      { id: numericId, name: 'Path length', kind: 'DataEntry', fieldType: 'Number', unit: 'mm', choices: [], required: false },
      { id: textId, name: 'Notes', kind: 'DataEntry', fieldType: 'Text', unit: null, choices: [], required: false },
    ],
    display: { columns: [
      { columnId: 'sampleId', hidden: true }, { columnId: numericId, precisionMode: 'DecimalPlaces', digits: 2 },
      { columnId: 'description', hidden: true }, { columnId: 'type' },
    ] },
  };
}

describe('sample table presentation', () => {
  it('removes obsolete preparation preferences without altering sample data', () => {
    const template = makeTable();
    template.display!.columns.push({ columnId: 'concentration' }, { columnId: 'factor' });
    const next = reconcileSampleTableDisplay(template, { allowConcentration: false, hasFactor: false });
    expect(next.display).toEqual(makeTable().display);
    expect(next.rows).toBe(template.rows);
    const diluted = { ...next, preparationMode: 'Dilution' };
    const columns = samplePasteColumns(diluted, false, true);
    expect(columns.filter(c => c.preparation).map(c => c.id)).toEqual(['aliquotVolumeMl', 'finalVolumeMl']);
    const plan = planSamplePaste(diluted, '4', columns, { rowId: next.rows[0]!.id, columnId: 'aliquotVolumeMl' });
    expect(plan.issues).toEqual([]);
    expect(plan.template.rows[0]?.preparationOverrides).toEqual({ aliquotVolumeMl: '4' });
    expect(template.rows[0]?.preparationOverrides).toBeUndefined();
  });

  it('projects exact column identities and does not hide required columns or gather undefined data', () => {
    const template = makeTable();
    const definitions = samplePasteColumns(template, false, true, [1, 2]);
    const before = JSON.stringify(template);
    expect(projectSampleColumns(definitions, template.display).map(({ id }) => id)).toEqual([
      'sampleId', 'cell', numericId, 'type', 'factor', textId,
    ]);
    expect(displaySampleNumber(template.rows[0]!.values[numericId]!, template.display!.columns[1])).toBe('0.03');
    expect(displaySampleNumber('', template.display!.columns[1])).toBe('');
    expect(displaySampleNumber('1.00e-4', { columnId: numericId, precisionMode: 'SignificantFigures', digits: 3 })).toBe('0.000100');
    expect(displaySampleNumber('not-a-number', template.display!.columns[1])).toBe('not-a-number');
    expect(JSON.stringify(template)).toBe(before);
  });

  it.each([
    { preferences: [{ columnId: 'concentration', precisionMode: 'DecimalPlaces', digits: 1 }] },
    { preferences: [{ columnId: 'type' }, { columnId: 'concentration' }] },
    { preferences: [{ columnId: 'sampleId' }, { columnId: 'concentration' }] },
  ] satisfies { preferences: NonNullable<SampleTemplate['display']>['columns'] }[])(
    'retains both identity anchors when saved preferences list only part of the layout: %j', ({ preferences }) => {
      const template = { ...makeTable(), display: { columns: preferences } };
      const definitions = samplePasteColumns(template, true, false, [1, 2], 25);
      const original = JSON.stringify(template);
      const displayed = projectSampleColumns(definitions, template.display);
      expect(displayed.map(({ id }) => id).slice(0, 5)).toEqual([
        'sampleId', 'cell', 'targetTemperatureCOverride', 'type', 'concentration',
      ]);
      expect(JSON.stringify(template)).toBe(original);
    },
  );

  it.each([
    ['9007199254740993.125', 3],
    ['-9007199254740993.125', 3],
    ['9007199254740993.125', 2],
    ['9007199254740993', 0],
    ['-9007199254740993', 0],
    ['1000000000000000100', 0],
    ['-1000000000000000100', 0],
    ['79228162514264337593543950335', 9],
    ['-79228162514264337593543950335', 9],
    ['+0009007199254740993.1250', 3],
  ] as const)('preserves raw %s when decimal places %d would misstate its value', (raw, digits) => {
    expect(displaySampleNumber(raw, { columnId: numericId, precisionMode: 'DecimalPlaces', digits })).toBe(raw);
  });

  it.each([
    ['1.005', 2, '1.00'],
    ['-1.005', 2, '-1.00'],
    ['2.6', 0, '3'],
    ['1.e2', 2, '100.00'],
    ['.125', 3, '0.125'],
    ['-0.0000', 3, '0.000'],
    ['1e-28', 9, '0.000000000'],
    ['1000000000000000128', 3, '1000000000000000128.000'],
  ] as const)('keeps ordinary decimal rendering of %s at %d places', (raw, digits, displayed) => {
    expect(displaySampleNumber(raw, { columnId: numericId, precisionMode: 'DecimalPlaces', digits })).toBe(displayed);
  });

  it('keeps automatic, significant figures, missing and invalid display settings unchanged', () => {
    const raw = '+0009007199254740993.1250';
    expect(displaySampleNumber(raw)).toBe(raw);
    expect(displaySampleNumber(raw, { columnId: numericId })).toBe(raw);
    for (const digits of [-1, 10, null, undefined])
      expect(displaySampleNumber(raw, { columnId: numericId, precisionMode: 'DecimalPlaces', digits })).toBe(raw);
    expect(displaySampleNumber('', { columnId: numericId, precisionMode: 'DecimalPlaces', digits: 2 })).toBe('');
    expect(displaySampleNumber('—', { columnId: numericId, precisionMode: 'DecimalPlaces', digits: 2 })).toBe('—');
    expect(displaySampleNumber('123.456', { columnId: numericId, precisionMode: 'SignificantFigures', digits: 3 })).toBe('123');
  });

  it.each([
    ['1.234567894999999999999999999', 9],
    ['1.234567895000000000000000001', 9],
    ['-9.49999999999999999999999999', 1],
    ['1.24999999999999999999999999e-10', 2],
  ] as const)('preserves raw %s when significant figures %d would round an aliased decimal', (raw, digits) => {
    expect(displaySampleNumber(raw, { columnId: numericId, precisionMode: 'SignificantFigures', digits })).toBe(raw);
  });

  it('uses visible order for a positional paste and fails instead of reinterpreting a hidden header', () => {
    const template = makeTable();
    const definitions = samplePasteColumns(template, false, true);
    const anchor = { rowId: template.rows[0]!.id, columnId: numericId };
    const changed = planSamplePaste(template, '0.0012345678901234\tBlank', definitions, anchor);
    expect(changed.issues).toEqual([]);
    expect(changed.template.rows[0]).toMatchObject({ type: 'Blank', description: 'keep hidden text',
      values: { [numericId]: '0.0012345678901234', [textId]: null },
    });
    const header = planSamplePaste(template, 'Description\tSample ID\nnew value\tSample_1', definitions, anchor);
    expect(header.fatal).toMatch(/hidden/u);
    expect(header.template).toBe(template);
  });

  it('does not make Factor optional for paste, or accept that header when hidden by Format Table', () => {
    const original = makeTable();
    const display = { columns: [{ columnId: 'factor', hidden: true }] };
    const template = { ...original, display };
    const definitions = samplePasteColumns(template, false, true);
    expect(definitions.find(({ id }) => id === 'factor')?.required).toBe(true);
    expect(projectSampleColumns(definitions, display).some(({ id }) => id === 'factor')).toBe(false);
    const anchor = { rowId: template.rows[0]!.id, columnId: 'sampleId' };
    const header = planSamplePaste(template, 'Factor\tSample ID\n-1.2500\tSample_1', definitions, anchor);
    expect(header.fatal).toMatch(/hidden/u);
    expect(header.template).toBe(template);
  });

  it('removes a known invalidated display setting without recreating a removed or retyped column', () => {
    const template = makeTable();
    const withoutNumber = reconcileSampleTableDisplay({ ...template, columns: template.columns.slice(1) });
    expect(withoutNumber.display?.columns.some(({ columnId }) => columnId === numericId)).toBe(false);
    const retyped = reconcileSampleTableDisplay({
      ...template, columns: template.columns.map((col) => col.id === numericId ? { ...col, fieldType: 'Text' } : col),
    });
    expect(retyped.display?.columns.find(({ columnId }) => columnId === numericId)).toEqual({ columnId: numericId });
    expect(retyped.rows).toBe(template.rows);
  });
});
