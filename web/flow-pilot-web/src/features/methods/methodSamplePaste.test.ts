import { describe, expect, it } from 'vitest';
import {
  parseSampleClipboard, planSamplePaste, samplePasteColumns,
  SAMPLE_PASTE_MAX_CHARS, SAMPLE_PASTE_MAX_ROWS,
} from './methodSamplePaste';
import { removeSampleColumn, type SampleRow, type SampleTemplate } from './methodSampleTemplate';

const sample = (id: string, sampleId: string, patch?: Partial<SampleRow>): SampleRow => ({
  id, groupId: null, sampleId, type: 'Sample', description: '', comments: '',
  concentration: null, factor: '1', values: {}, ...patch,
});

function setup() {
  const template: SampleTemplate = {
    rows: [sample('existing', 'Base', { values: { batch: 'Routine' } })],
    columns: [
      { id: 'batch', name: 'Batch', kind: 'SampleTag', fieldType: 'Enum', choices: ['QC', 'Routine'], required: false, unit: null },
      { id: 'path', name: 'Path length', kind: 'DataEntry', fieldType: 'Number', choices: [], required: false, unit: 'mm' },
    ],
  };
  let id = 100;
  return { template, columns: samplePasteColumns(template, false, true), makeId: () => String(id++) };
}

describe('explicit sample identity paste recovery', () => {
  const raw = 'Factor\tSample\nUnknown-01\tBlank';
  const anchor = { rowId: 'existing', columnId: 'sampleId' };
  const confirmed = { interpretSampleIdentityAsData: true };

  it('keeps the automatic header refusal atomic, and only reinterprets after opt-in', () => {
    const { template, columns, makeId } = setup();
    template.rows[0]!.factor = '-1.2500';
    const rejected = planSamplePaste(template, raw, columns, anchor, makeId);
    expect(rejected).toMatchObject({ fatal: expect.stringContaining('表头未知'), canRetrySampleIdentityAsData: true,
      template, editedCells: 0, addedRows: 0 });
    expect(rejected.template).toBe(template);
    const applied = planSamplePaste(template, raw, columns, anchor, makeId, confirmed);
    expect(applied.fatal).toBeUndefined();
    expect(applied.issues).toEqual([]);
    expect(applied.template.rows.map(({ id, sampleId, type, factor }) => [id, sampleId, type, factor])).toEqual([
      ['existing', 'Factor', 'Sample', '-1.2500'], ['100', 'Unknown-01', 'Blank', '1'],
    ]);
    expect(applied.template.rows[0]?.values).toBe(template.rows[0]?.values);
  });

  it.each([
    'Factor\tType\n1.25\tBlank',
    'Factor\tUnknown header\n1.25\tSample',
    'Factor\tFactor\n1.25\tSample',
    'Sample Name\tSample\nUnknown-01\tBlank',
    'Factor *\tSample\nUnknown-01\tBlank',
    'Factor\tSample\nUnknown-01\tUnknown type',
    'Factor\tSample\nUnknown-01\tBlank\tUnmapped',
    'Factor\tSample\n\tBlank',
    'Factor\tSample\n"Unknown-01\tBlank',
  ])('does not offer or run recovery for %j', (invalid) => {
    const { template, columns, makeId } = setup();
    expect(planSamplePaste(template, invalid, columns, anchor, makeId).canRetrySampleIdentityAsData).toBeFalsy();
    const forced = planSamplePaste(template, invalid, columns, anchor, makeId, confirmed);
    expect(forced.fatal).toBeDefined();
    expect(forced.template).toBe(template);
  });

  it('never treats an ambiguous second header with normalized aliases as a Type data cell', () => {
    const { template, makeId } = setup();
    const custom = { ...template.columns[1]!, id: 'custom-a', name: 'Sample', unit: null };
    const ambiguous = { ...template, columns: [...template.columns, custom, { ...custom, id: 'custom-b', name: 'Sample *' }] };
    const columns = samplePasteColumns(ambiguous, false, true);
    const rejected = planSamplePaste(ambiguous, raw, columns, anchor, makeId);
    expect(rejected.fatal).toContain('表头未知');
    expect(rejected.canRetrySampleIdentityAsData).toBeFalsy();
    expect(planSamplePaste(ambiguous, raw, columns, anchor, makeId, confirmed).template).toBe(ambiguous);
  });

  it('requires the original visible anchored name/type positions and a visible unique Factor alias', () => {
    const { template, columns, makeId } = setup();
    for (const wrongAnchor of [{}, { rowId: 'missing', columnId: 'sampleId' }, { ...anchor, columnId: 'sequence' }]) {
      expect(planSamplePaste(template, raw, columns, wrongAnchor, makeId).canRetrySampleIdentityAsData).toBeFalsy();
      expect(planSamplePaste(template, raw, columns, wrongAnchor, makeId, confirmed).template).toBe(template);
    }
    for (const unavailable of [
      { ...template, display: { columns: [{ columnId: 'factor', hidden: true }] } },
      { ...template, display: { columns: [{ columnId: 'sampleId' }, { columnId: 'description' }, { columnId: 'type' }] } },
    ]) expect(planSamplePaste(unavailable, raw, columns, anchor, makeId, confirmed).template).toBe(unavailable);

    const ambiguous = { ...template, columns: [...template.columns,
      { ...template.columns[0]!, id: 'different', name: 'Factor' }] };
    expect(planSamplePaste(ambiguous, raw, samplePasteColumns(ambiguous, false, true), anchor, makeId, confirmed).template).toBe(ambiguous);
  });
});

describe('sample paste', () => {
  it('maps the active physical slot column, rejecting numbers outside the enabled mask', () => {
    const { template, makeId } = setup();
    const columns = samplePasteColumns(template, false, true, [3, 8]);
    const plan = planSamplePaste(template, 'Sample ID,Cell\nPrimary,8\nSecondary,2\nOmitted\nExplicit blank,',
      columns, {}, makeId);
    expect(plan.issues).toEqual([
      expect.objectContaining({ sourceRow: 3, sourceColumn: 2, columnId: 'cell', reason: expect.stringContaining('未粘贴此行') }),
      expect.objectContaining({ sourceRow: 5, sourceColumn: 2, columnId: 'cell' }),
    ]);
    expect(plan.template.rows.map(({ sampleId, cell }) => [sampleId, cell])).toEqual([
      ['Base', undefined], ['Primary', 8], ['Omitted', undefined],
    ]);
    const inactive = samplePasteColumns(template, false, true);
    expect(planSamplePaste(template, 'Cell\n8', inactive).fatal).toContain('表头未知');
  });

  it('does not change any fields of an existing row when its explicitly pasted physical slot is rejected', () => {
    const { template, makeId } = setup();
    const before = { ...template, rows: [sample('existing', 'Base', { cell: 3, description: 'original' })] };
    const columns = samplePasteColumns(before, false, true, [3, 8]);
    const plan = planSamplePaste(before, 'Sample ID,Cell,Description\nChanged,9,Replacement\nAccepted,8,good',
      columns, { rowId: 'existing' }, makeId);
    expect(plan.template.rows[0]).toBe(before.rows[0]);
    expect(plan.template.rows[1]).toMatchObject({ sampleId: 'Accepted', cell: 8, description: 'good' });
    expect(plan.issues).toEqual([expect.objectContaining({ sourceRow: 2, sourceColumn: 2, rowId: 'existing', columnId: 'cell' })]);
  });

  it('keeps group-wide metadata from an accepted sibling without changing the rejected sample slot', () => {
    const template: SampleTemplate = {
      columns: [], rows: [sample('a', 'Grouped', { groupId: 'group', cell: 3, description: 'unchanged' }),
        sample('b', 'Grouped', { groupId: 'group', cell: 8 })],
    };
    const columns = samplePasteColumns(template, false, true, [3, 8]);
    const plan = planSamplePaste(template, 'Sample ID,Cell,Description\nRejected name,9,bad\nUpdated group,8,accepted',
      columns, { rowId: 'a' });
    expect(plan.template.rows).toEqual([
      expect.objectContaining({ sampleId: 'Updated group', cell: 3, description: 'unchanged' }),
      expect.objectContaining({ sampleId: 'Updated group', cell: 8, description: 'accepted' }),
    ]);
    expect(plan.issues).toEqual([expect.objectContaining({ rowId: 'a', columnId: 'cell' })]);
  });

  it('maps active Routine temperatures, distinguishes zero and inheritance and rejects an invalid row', () => {
    const { template, makeId } = setup();
    const columns = samplePasteColumns(template, false, true, undefined, 25);
    const ready = ['Exact,37.1234000', 'Zero,0', 'Default sample,Default', 'Lower,-0.5000000000000000000000000000e1',
      'Upper,1.000000000000000000000000000000e2', 'Inside,-4.99999999999999999999999999999'];
    const rejected = ['Too cold,-5.000000000000000000000000000001',
      'Too warm,1.000000000000000000000000000001e2', 'Invalid,101'];
    const plan = planSamplePaste(template, ['Sample ID,Target Temperature (°C)', ...ready, ...rejected].join('\n'),
      columns, {}, makeId);
    expect(plan.template.rows.map(({ sampleId, targetTemperatureCOverride }) => [sampleId, targetTemperatureCOverride])).toEqual([
      ['Base', undefined], ['Exact', '37.1234000'], ['Zero', '0'], ['Default sample', undefined],
      ['Lower', '-0.5000000000000000000000000000e1'], ['Upper', '1.000000000000000000000000000000e2'],
      ['Inside', '-4.99999999999999999999999999999'],
    ]);
    expect(plan.issues).toEqual([8, 9, 10].map(sourceRow =>
      expect.objectContaining({ columnId: 'targetTemperatureCOverride', sourceRow })));
  });

  it('never treats a hidden Routine temperature header as a sample name', () => {
    const { template, columns } = setup();
    const anchor = { rowId: 'existing', columnId: 'sampleId' };
    for (const header of ['targetTemperatureCOverride', '  TARGETTEMPERATURECOVERRIDE (°C) * ', 'Target Temperature (°C)']) {
      const plan = planSamplePaste(template, `${header}\n37`, columns, anchor);
      expect(plan.fatal).toContain('表头未知');
      expect(plan.template).toBe(template);
      expect(plan.editedCells).toBe(0);
    }
    const active = samplePasteColumns(template, false, true, undefined, 25);
    const plan = planSamplePaste(template, 'targetTemperatureCOverride\n37', active, anchor);
    expect(plan.template.rows[0]).toMatchObject({ sampleId: 'Base', targetTemperatureCOverride: '37' });
  });

  it('parses BOM, CRLF and quoted Excel fields without losing a trailing explicit empty cell', () => {
    expect(parseSampleClipboard('\uFEFFSample ID\tComments\tFactor\r\nA\t"one\r\ntwo ""Q"""\t\r\n')).toEqual({
      rows: [['Sample ID', 'Comments', 'Factor'], ['A', 'one\ntwo "Q"', '']],
    });
    expect(parseSampleClipboard('A,"x,y",1.0500\n')).toEqual({ rows: [['A', 'x,y', '1.0500']] });
    expect(parseSampleClipboard('A,"broken').error).toContain('引号未闭合');
    expect(parseSampleClipboard('A,"closed"junk').error).toContain('引号格式无效');
  });

  it('maps headers by unique names, preserves exact numbers, skips bad cells and extends rows once', () => {
    const { template, columns, makeId } = setup();
    const text = 'Batch,Factor,Sample ID,Path length (mm),Comments\nqc,nope,Base,1.0500,"note, with comma"\nRoutine,1.2500,Second,2.00,';
    const plan = planSamplePaste(template, text, columns, { rowId: 'existing', columnId: 'factor' }, makeId);
    expect(plan.issues).toEqual([expect.objectContaining({ sourceRow: 2, sourceColumn: 2, rowId: 'existing', columnId: 'factor' })]);
    expect(plan.template.rows).toEqual([
      sample('existing', 'Base', { comments: 'note, with comma', values: { batch: 'QC', path: '1.0500' } }),
      sample('100', 'Second', { factor: '1.2500', values: { batch: 'Routine', path: '2.00' } }),
    ]);
    expect(plan.addedRows).toBe(1);
    expect(template.rows[0]?.values).toEqual({ batch: 'Routine' });
  });

  it('maps headerless data from the focused UUID and column; explicit empty clears but does not synthesize missing values', () => {
    const { template, columns, makeId } = setup();
    const plan = planSamplePaste(template, '1.030\tquoted note\t\n1.2500\tnew row', columns,
      { rowId: 'existing', columnId: 'factor' }, makeId);
    expect(plan.template.rows).toEqual([
      sample('existing', 'Base', { factor: '1.030', comments: 'quoted note', values: { batch: null } }),
      sample('100', 'Sample_1', { factor: '1.2500', comments: 'new row' }),
    ]);
  });

  it('rejects mixed, duplicate or ambiguous headers, stale targets and resource overflows before applying anything', () => {
    const { template, columns, makeId } = setup();
    for (const raw of [
      'Sample ID,Unknown\nRenamed,9',
      'Sample ID,sampleId\nRenamed,9',
      'Path length (cm)\n3',
      'Sample ID,Factor\nRenamed,"unclosed',
      'a'.repeat(SAMPLE_PASTE_MAX_CHARS + 1),
      'x\n'.repeat(SAMPLE_PASTE_MAX_ROWS + 1),
      ','.repeat(100_001),
    ]) {
      const plan = planSamplePaste(template, raw, columns, { rowId: 'existing' }, makeId);
      expect(plan.fatal).toBeTruthy();
      expect(plan.template).toBe(template);
      expect(plan.editedCells).toBe(0);
    }
    const stale = planSamplePaste(template, '1.0', columns, { rowId: 'deleted', columnId: 'factor' });
    expect(stale.fatal).toBeTruthy();
    expect(stale.template).toBe(template);
  });


  it('rejects a removed focused column for positional data without overriding explicit mapped headers', () => {
    const { template } = setup();
    const withoutBatch = removeSampleColumn(template, 'batch');
    const cols = samplePasteColumns(withoutBatch, false, true);
    const stale = { rowId: 'existing', columnId: 'batch' };
    const rejected = planSamplePaste(withoutBatch, 'Overwritten', cols, stale);
    expect(rejected.fatal).toContain('原目标列已移除或隐藏');
    expect(rejected.template).toBe(withoutBatch);
    expect(rejected.editedCells).toBe(0);
    const mapped = planSamplePaste(withoutBatch, 'Factor\n1.0500', cols, stale);
    expect(mapped.template.rows[0]).toMatchObject({ sampleId: 'Base', factor: '1.0500' });
    const deliberate = planSamplePaste(withoutBatch, 'New name', cols, { rowId: 'existing', columnId: 'sequence' });
    expect(deliberate.template.rows[0]?.sampleId).toBe('New name');
  });

  it('attaches a bad cell to a new row if another pasted value created that row', () => {
    const { template, columns, makeId } = setup();
    const plan = planSamplePaste(template, 'Sample ID,Factor\nAppended,NaN', columns, {}, makeId);
    expect(plan.template.rows.at(-1)).toMatchObject({ id: '100', sampleId: 'Appended', factor: '1' });
    expect(plan.issues[0]).toMatchObject({ rowId: '100', columnId: 'factor' });
  });

  it('does not append rows containing only invalid values or overwrite an existing UUID', () => {
    const { template, columns, makeId } = setup();
    const plan = planSamplePaste(template, 'Factor\nOops\nNaN', columns, {}, makeId);
    expect(plan.issues).toHaveLength(2);
    expect(plan.template).toBe(template);
    expect(plan.addedRows).toBe(0);
  });

  it('shares repeat-group identity, reports conflicting names, and moves no unrelated rows', () => {
    const { template, columns, makeId } = setup();
    template.rows.push(sample('another', 'Other'), sample('repeat', 'Base', { groupId: 'existing' }));
    const plan = planSamplePaste(template, 'Sample ID,Comments\nNew group,first\nOther,ordinary\nConflicting,second', columns,
      { rowId: 'existing' }, makeId);
    expect(plan.template.rows.map((row) => [row.id, row.sampleId, row.comments])).toEqual([
      ['existing', 'New group', 'first'], ['another', 'Other', 'ordinary'], ['repeat', 'New group', 'second'],
    ]);
    expect(plan.issues[0]).toMatchObject({ rowId: 'repeat', columnId: 'sampleId' });
  });

  it('accepts 2,001 rows losslessly (warn threshold is not a parser cap)', () => {
    const { template, columns, makeId } = setup();
    const csv = 'Sample ID,Factor\n' + Array.from({ length: 2001 }, (_, i) => `Batch_${i},1.0500`).join('\n');
    const plan = planSamplePaste({ ...template, rows: [] }, csv, columns, {}, makeId);
    expect(plan.issues).toEqual([]);
    expect(plan.addedRows).toBe(2001);
    expect(plan.template.rows.at(-1)).toMatchObject({ sampleId: 'Batch_2000', factor: '1.0500' });
  });
});

describe('configured role promotion by paste', () => {
  const A = '00000000-0000-4000-8000-000000000001';
  const B = '00000000-0000-4000-8000-000000000002';
  const C = '00000000-0000-4000-8000-000000000003';
  const A2 = '00000000-0000-4000-8000-000000000011';
  const B2 = '00000000-0000-4000-8000-000000000012';
  function paste(makeId: () => string, methodType = 'Scan') {
    const {template} = setup();
    template.rows = [
      sample(A, 'Blank A', {type:'Blank', factor:'1.25', values:{batch:null,path:'1.10'}}),
      sample(B, 'Control B', {type:'Control', factor:'1.5', values:{path:'1.20'}}),
      sample(C, 'Other C'),
    ];
    template.replicatesPerSample = 2;
    const result = planSamplePaste(template, 'Type\tFactor\tPath length\nSample\t3.25\t2.001\nStandard\t3.050000000000000000003\t4.0200',
      samplePasteColumns(template, false, true), {rowId:A, columnId:'type'}, makeId, {methodType});
    return {template,result};
  }
  it('maps edits to original rows and gives repeats final Factor but pre-paste row-local values', () => {
    const ids = [A2,B2];
    const {template,result} = paste(() => ids.shift()!);
    expect(result.fatal).toBeUndefined();
    expect(result.issues).toEqual([]);
    expect(result.addedRows).toBe(2);
    expect(result.editedCells).toBe(6);
    expect(result.lastRowId).toBe(B);
    expect(result.template.rows.map(({id,groupId,type,factor,values}) => [id,groupId,type,factor,values])).toEqual([
      [A,null,'Sample','3.25',{batch:null,path:'2.001'}],
      [A2,A,'Sample','3.25',{batch:null,path:'1.10'}],
      [B,null,'Standard','3.050000000000000000003',{path:'4.0200'}],
      [B2,B,'Standard','3.050000000000000000003',{path:'1.20'}],
      [C,null,'Sample','1',{}],
    ]);
    expect(result.template.rows.at(-1)).toBe(template.rows.at(-1));
  });
  it('rolls back the entire paste on a replica identity collision', () => {
    const {template,result} = paste(() => A2);
    expect(result.fatal).toBeDefined();
    expect(result.template).toBe(template);
    expect(result).toMatchObject({editedCells:0,addedRows:0,issues:[]});
    expect(result.lastRowId).toBeUndefined();
  });
  it('does not expand unsupported method types', () => {
    const {result} = paste(() => {throw new Error('unexpected UUID');}, 'WavelengthQuant');
    expect(result.template.rows.map(({id}) => id)).toEqual([A,B,C]);
    expect(result.addedRows).toBe(0);
  });
});
