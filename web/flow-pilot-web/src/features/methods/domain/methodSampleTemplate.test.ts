import { describe, expect, it, vi } from 'vitest';
import {
  addSampleRow, appendOrdinarySampleMember, changeSampleGroup, changeSampleRole, countSampleGroups,
  duplicateSampleGroup, editSampleRow, EMPTY_SAMPLE_TEMPLATE, moveSampleGroup, planSampleGroupResize,
  planSampleReplicates, removeSampleColumn, removeSampleGroup, sampleGroupId, type SampleTemplate,
} from './methodSampleTemplate';
import { countFixture, manualCountFixture } from './sampleGroupFixture';

describe('Method sample group count', () => {
  it('appends a fresh template member after the final nonadjacent sibling without copying any input', () => {
    const base = countFixture();
    const template = { ...base, rows: [3, 0, 1, 5, 4, 2].map(i => base.rows[i]!) };
    const selection = template.rows[0]!;
    const output = appendOrdinarySampleMember(template, selection)!;
    expect(output.template.rows).toEqual([...template.rows.slice(0, 4), output.row, ...template.rows.slice(4)]);
    expect(output.template.rows.filter(row => row.id !== output.row.id).every((row, i) => row === template.rows[i])).toBe(true);
    expect(output.template.columns).toBe(template.columns);
    expect(output.row).toEqual({ id: output.row.id, groupId: sampleGroupId(selection), sampleId: selection.sampleId,
      type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: {} });
    expect(countSampleGroups(output.template)).toBe(2);
    expect(new Set(output.template.rows.map(row => row.id)).size).toBe(7);
  });

  it('refuses stale selections, other roles, malformed or mixed groups and generated ID collisions', () => {
    const base = countFixture(), selection = base.rows[3]!, sibling = base.rows[5]!;
    const update = (change: Partial<typeof sibling>) => ({ ...base, rows: base.rows.map(row => row === sibling ? { ...row, ...change } : row) });
    for (const row of [{ ...selection }, base.rows[0]!, base.rows[2]!, base.rows[4]!])
      expect(appendOrdinarySampleMember(base, row)).toBeUndefined();
    const dilutedDormant = { ...base, rows: base.rows.map((row, i) => i === 3 ? {
      ...row, dissolvedSolid: { weightMg: null, preparationVolumeMl: null, dilution: { aliquotVolumeMl: null, finalVolumeMl: null } },
    } : row) };
    expect(appendOrdinarySampleMember(dilutedDormant, dilutedDormant.rows[3]!)).toBeUndefined();
    for (const template of [update({ type: 'Control' }), update({ sampleId: 'Different' }), update({ id: selection.id.toUpperCase() }),
      update({ id: '' }), { ...base, preparationMode: 'DissolvedSolid' }])
      expect(appendOrdinarySampleMember(template, selection)).toBeUndefined();
    for (const sampleId of ['bad\0name', 'x'.repeat(161)]) {
      const rows = base.rows.map(row => sampleGroupId(row) === sampleGroupId(selection) ? { ...row, sampleId } : row);
      expect(appendOrdinarySampleMember({ ...base, rows }, rows[3]!)).toBeUndefined();
    }
    const uuid = vi.spyOn(globalThis.crypto, 'randomUUID').mockReturnValue(selection.id as ReturnType<Crypto['randomUUID']>);
    try { expect(appendOrdinarySampleMember(base, selection)).toBeUndefined(); }
    finally { uuid.mockRestore(); }
  });

  it('counts only Sample UUID groups and plans against whole nonadjacent tails without changing other rows', () => {
    const template = countFixture();
    expect(countSampleGroups(template)).toBe(2);
    expect(planSampleGroupResize(template, 2)).toEqual({ kind: 'noop' });
    for (const bad of [0, -1, 1.2, 1000, NaN, Infinity])
      expect(planSampleGroupResize(template, bad).kind).toBe('invalid');
    const grown = planSampleGroupResize(template, 4);
    if (grown.kind !== 'grow') throw new Error('expected additive resize');
    expect(grown.template.rows.slice(0, 6)).toEqual(template.rows);
    expect(grown.template.rows.slice(6).map((row) => ({ ...row, id: undefined }))).toEqual(
      ['Sample_6', 'Sample_7'].map((sampleId) => ({
        id: undefined, groupId: null, sampleId, type: 'Sample', description: '', comments: '',
        concentration: null, factor: '1', values: {},
      })));
    expect(new Set(grown.template.rows.map((row) => row.id)).size).toBe(8);
    const shrink = planSampleGroupResize(template, 1);
    if (shrink.kind !== 'shrink') throw new Error('expected explicit shrink');
    expect(shrink).toMatchObject({ removedGroups: 1, removedRows: 2 });
    expect(shrink.template.rows).toEqual([0, 1, 2, 4].map((i) => template.rows[i]));
    expect(shrink.template.rows[1]).toBe(template.rows[1]);
    expect(template.rows[5]?.factor).toBe('1.0300');
  });

  it('refuses a mixed-role or unfamiliar shape atomically without deleting a different tail', () => {
    const template = countFixture();
    const altered = (change: Partial<SampleTemplate['rows'][number]>) => ({
      ...template, rows: template.rows.map((row, i) => i === 5 ? { ...row, ...change } : row),
    });
    for (const unsafe of [
      altered({ type: 'Control' }),
      altered({ sampleId: 'Conflicting same-group name' }),
      altered({ id: template.rows[0]!.id }),
      altered({ ...({ sampleStatus: 'Completed' } as Partial<SampleTemplate['rows'][number]>) }),
    ]) {
      const before = JSON.stringify(unsafe);
      expect(planSampleGroupResize(unsafe, 1).kind).toBe('invalid');
      expect(JSON.stringify(unsafe)).toBe(before);
    }
  });

  it.each(['ScanningQuant', 'WavelengthQuant'])('resizes a clean explicit manual %s without rewriting surviving rows', (methodType) => {
    const template = manualCountFixture();
    expect(planSampleGroupResize(template, 2, methodType)).toEqual({ kind: 'noop' });
    const grown = planSampleGroupResize(template, 3, methodType);
    if (grown.kind !== 'grow') throw new Error('expected additive resize');
    expect(grown.template.preparationMode).toBe('Concentration');
    expect(grown.template.columns).toBe(template.columns);
    expect(grown.template.rows.slice(0, 6).every((row, index) => row === template.rows[index])).toBe(true);
    expect(grown.template.rows[6]).toEqual({ id: grown.lastId, groupId: null, sampleId: 'Sample_6',
      type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: {} });
    const shrink = planSampleGroupResize(template, 1, methodType);
    if (shrink.kind !== 'shrink') throw new Error('expected explicit shrink');
    expect(shrink).toMatchObject({ removedGroups: 1, removedRows: 2 });
    expect(shrink.template.rows.every((row, index) => row === template.rows[[0, 1, 2, 4][index]!])).toBe(true);
    expect(shrink.template.rows[1]).toMatchObject({ concentration: '+000.0123000', dissolvedSolid: null });
    expect(template.rows[5]?.factor).toBe('1.0300');
    expect(appendOrdinarySampleMember(template, template.rows[1]!)).toBeUndefined();
  });

  it.each([
    ['Scan', 'None'], ['Scan', 'Factor'], ['Scan', 'Dilution'], ['Scan', 'DissolvedSolid'],
    ['WavelengthProgram', 'DissolvedAndDilution'], ['TimeDrive', 'SubstrateConcentration'],
    ['ScanningQuant', 'DissolvedSolid'], ['WavelengthQuant', 'DissolvedAndDilution'],
    ['WavelengthQuant', 'Concentration'],
  ])('appends groups without rewriting %s %s inputs', (methodType, preparationMode) => {
    const base = manualCountFixture();
    const id = crypto.randomUUID();
    const template: SampleTemplate = { ...base, preparationMode, replicatesPerSample: 2,
      columns: [{ id, name: 'Custom', kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [] }],
      display: { columns: [{ columnId: 'description', hidden: true }] },
      rows: base.rows.map((row, i) => i === 2 ? { ...row, values: { [id]: 'keep' } } : i === 1 && methodType.endsWith('Quant') && preparationMode !== 'Concentration'
        ? { ...row, dissolvedSolid: { weightMg: '1.2300', preparationVolumeMl: '10.00' } } : row),
    };
    const plan = planSampleGroupResize(template, 4, methodType);
    if (plan.kind !== 'grow') throw new Error('expected additive resize');
    expect(plan.template.display).toBe(template.display);
    expect(plan.template.columns).toBe(template.columns);
    expect(countSampleGroups(plan.template)).toBe(4);
    template.rows.forEach((row, i) => expect(plan.template.rows[i]).toBe(row));
    const added = plan.template.rows.slice(template.rows.length);
    expect(added).toHaveLength(4);
    expect(added.every(row => row.type === 'Sample' && row.dissolvedSolid == null && row.concentration == null)).toBe(true);
    expect(planSampleGroupResize(template, 1, methodType).kind).toBe('invalid');
  });

  it('rejects unsupported preparation shapes and conflicting identities', () => {
    const template = manualCountFixture();
    const id = crypto.randomUUID();
    const alter = (change: Partial<SampleTemplate['rows'][number]>) => ({
      ...template, rows: template.rows.map((row, index) => index === 1 ? { ...row, ...change } : row),
    });
    for (const blocked of [
      { ...template, preparationMode: 'Unrecognized' },
      { ...template, ...{ unknown: null } },
      alter({ dissolvedSolid: { weightMg: null, preparationVolumeMl: null } }),
      alter({ values: { [id]: null } }),
      alter({ sipper: {} }),
      alter({ ...({ unknown: null } as Partial<SampleTemplate['rows'][number]>) }),
      alter({ id: 'invalid' }),
      alter({ id: template.rows[0]!.id }),
    ] satisfies SampleTemplate[]) {
      expect(planSampleGroupResize(blocked, 1, 'WavelengthQuant').kind).toBe('invalid');
      expect(planSampleGroupResize(blocked, 3, 'ScanningQuant').kind).toBe('invalid');
    }
    expect(planSampleGroupResize(template, 3, 'Scan').kind).toBe('invalid');
    const collision = vi.spyOn(crypto, 'randomUUID').mockReturnValue(template.rows[0]!.id as ReturnType<Crypto['randomUUID']>);
    try { expect(planSampleGroupResize(template, 3, 'ScanningQuant').kind).toBe('invalid'); }
    finally { collision.mockRestore(); }
  });
});

describe('sample template row and column edits', () => {
  it('never partially promotes on a generated UUID collision, or expands ordinary unsupported and legacy roles', () => {
    const base = countFixture();
    const selected = base.rows[0]!;
    const template = { ...base, replicatesPerSample: 2 };
    const random = vi.spyOn(crypto, 'randomUUID').mockReturnValue(selected.id as ReturnType<Crypto['randomUUID']>);
    try {
      expect(changeSampleRole(template, selected, 'Sample', 'Scan')).toBeNull();
      expect(template.rows[0]?.type).toBe('Blank');
      expect(changeSampleRole(base, selected, 'Sample', 'Scan')?.rows).toHaveLength(base.rows.length);
      expect(changeSampleRole(template, selected, 'Sample', 'WavelengthQuant')?.rows).toHaveLength(base.rows.length);
      expect(changeSampleRole(template, selected, 'Sample')?.rows).toHaveLength(base.rows.length);
    } finally { random.mockRestore(); }
  });

  it('initializes new quantitative rows with the configured preparation volumes', () => {
    const { row } = addSampleRow({
      ...EMPTY_SAMPLE_TEMPLATE, preparationMode: 'DissolvedAndDilution',
      formatSettings: { defaultVolumes: { preparationVolumeMl: 10, aliquotVolumeMl: 2, finalVolumeMl: 50 } },
    }, 'ScanningQuant');
    expect(row.dissolvedSolid).toEqual({
      weightMg: null, preparationVolumeMl: '10', dilution: { aliquotVolumeMl: '2', finalVolumeMl: '50' },
    });
  });

  it('preserves stable group and sibling identities when making a Blank out of its original anchor', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const grouped = changeSampleGroup(second.template, second.row, first.row);
    expect(grouped.rows[1]?.sampleId).toBe(first.row.sampleId);
    const renamed = editSampleRow(grouped, first.row, { sampleId: 'Sample QC' });
    expect(renamed.rows.map((row) => row.sampleId)).toEqual(['Sample QC', 'Sample QC']);
    const detached = editSampleRow(renamed, renamed.rows[0]!, { type: 'Blank' });
    expect(detached.rows.map((row) => row.id)).toEqual([first.row.id, second.row.id]);
    expect(sampleGroupId(detached.rows[0]!)).not.toBe(sampleGroupId(detached.rows[1]!));
    expect(detached.rows[1]).toEqual(renamed.rows[1]);
  });
  it('retains other template metadata and legacy value keys when removing one column', () => {
    const { template } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const columns = ['drop', 'retain'].map((id) => (
      { id, name: id, kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [] }
    ));
    const preparation = { mode: 'Factor' };
    const withMetadata = { ...template, preparation, columns, rows: template.rows.map((row) => ({
      ...row, values: { drop: 'old', retain: null },
    })) };
    const next = removeSampleColumn(withMetadata, 'drop');
    expect(next).toEqual({ ...withMetadata, columns: [columns[1]], rows: [expect.objectContaining({ values: { retain: null } })] });
    expect(withMetadata.rows[0]?.values).toEqual({ drop: 'old', retain: null });
  });

  it('keeps legacy rows, grows Sample/Standard only, and uses configured size for Add and Copy', () => {
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const blank = { ...addSampleRow(template).row, type: 'Blank' };
    const normal = { ...addSampleRow({ ...template, rows: [row, blank] }).row, type: 'Standard' };
    const manualMember = { ...row, id: crypto.randomUUID(), groupId: row.id, factor: '1.234567890123456789' };
    const before = { ...template, rows: [row, blank, manualMember, normal] };
    expect(before.replicatesPerSample).toBeUndefined();
    const plan = planSampleReplicates(before, 3, 'Scan')!;
    expect(plan).toMatchObject({ removed: 0, added: 3 });
    const after = plan.apply()!;
    expect(after.rows).toHaveLength(7);
    expect(after.rows.slice(0, 3)).toEqual([row, blank, manualMember]);
    expect(after.rows.filter(r => r.type === 'Standard')).toHaveLength(3);
    expect(after.rows.filter(r => r.type === 'Blank')).toEqual([blank]);
    const add = addSampleRow(after);
    const copy = duplicateSampleGroup(add.template, manualMember);
    expect(copy.template.rows.filter(r => sampleGroupId(r) === add.row.id)).toHaveLength(3);
    const copyGroup = copy.template.rows.filter(r => sampleGroupId(r) === copy.row?.id);
    expect(copyGroup).toHaveLength(3);
    expect(copyGroup.map(r => r.factor)).toEqual(['1','1','1']);
    expect(new Set(copy.template.rows.map(r => r.id)).size).toBe(copy.template.rows.length);
    const shrink = planSampleReplicates(after, 1, 'Scan')!;
    expect(shrink.removed).toBe(4);
    expect(shrink.apply()!.rows).toEqual([row, blank, normal]);
    expect(planSampleReplicates(before, 2, 'ThermalDenaturation')).toBeNull();
  });
});

describe('sample group ordering and selection', () => {
  it('copies a group anchor as an independent row and moves a whole group without renumbering other rows', () => {
    const first = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const second = addSampleRow(first.template);
    const third = addSampleRow(second.template);
    const fourth = addSampleRow(third.template);
    // Existing groups may have non-adjacent members. Moving one block must not reorder unrelated rows.
    const grouped = changeSampleGroup(fourth.template, third.row, first.row);
    const renamed = editSampleRow(grouped, grouped.rows[0]!, { description: 'anchor', values: { custom: null } });
    const duplicate = duplicateSampleGroup(renamed, renamed.rows[2]!);
    expect(duplicate.row).toMatchObject({ groupId: null, description: 'anchor', values: { custom: null } });
    expect(duplicate.row?.id).not.toBe(first.row.id);
    expect(duplicate.row?.sampleId).not.toBe(first.row.sampleId);
    expect(duplicate.template.rows.map((row) => row.id)).toEqual([
      first.row.id, second.row.id, third.row.id, duplicate.row?.id, fourth.row.id,
    ]);

    expect(moveSampleGroup(renamed, first.row.id, first.row.id)).toBe(renamed);
    const moved = moveSampleGroup(renamed, first.row.id, fourth.row.id);
    expect(moved.rows.map((row) => row.id)).toEqual([second.row.id, fourth.row.id, first.row.id, third.row.id]);
    expect(sampleGroupId(moved.rows.at(-1)!)).toBe(first.row.id);
    const removed = removeSampleGroup(moved, first.row.id);
    expect(removed.template.rows.map((row) => row.id)).toEqual([second.row.id, fourth.row.id]);
    expect(removed.row?.id).toBe(fourth.row.id);
  });

  it.each([
    { title: 'first down to interleaved middle', order: ['A1', 'B1', 'C1', 'B2'],
      from: 'A', to: 'B', expected: ['B1', 'A1', 'C1', 'B2'] },
    { title: 'middle down without crossing the next group', order: ['A1', 'B1', 'C1', 'B2', 'D1', 'C2'],
      from: 'B', to: 'C', expected: ['A1', 'C1', 'B1', 'B2', 'D1', 'C2'] },
    { title: 'last up to interleaved middle', order: ['A1', 'B1', 'C1', 'B2', 'D1', 'C2'],
      from: 'D', to: 'B', expected: ['A1', 'D1', 'B1', 'C1', 'B2', 'C2'] },
    { title: 'first down to the end', order: ['A1', 'B1', 'C1', 'B2', 'D1', 'C2'],
      from: 'A', to: 'D', expected: ['B1', 'C1', 'B2', 'D1', 'C2', 'A1'] },
  ])('moves the logical group $title without changing any row object or relative survivor order', ({ order, from, to, expected }) => {
    const { row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const rows = order.map(id => {
      const values: SampleTemplate['rows'][number]['values'] = {};
      if (id.endsWith('2')) values.note = null;
      return { ...row, id, sampleId: id[0]!, groupId: id[0]!, factor: '1.0300', values };
    });
    const template = { ...EMPTY_SAMPLE_TEMPLATE, rows };

    const moved = moveSampleGroup(template, from, to);
    expect(moved.rows.map(row => row.id)).toEqual(expected);
    for (const [index, id] of expected.entries())
      expect(moved.rows[index]).toBe(rows.find(row => row.id === id));
    expect(moved.rows.filter(row => sampleGroupId(row) !== from))
      .toEqual(rows.filter(row => sampleGroupId(row) !== from));
    expect(moved.columns).toBe(template.columns);
  });

  it('keeps the same template for empty, stale and same-group moves', () => {
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    expect(moveSampleGroup(template, 'missing', sampleGroupId(row))).toBe(template);
    expect(moveSampleGroup(template, sampleGroupId(row), 'missing')).toBe(template);
    expect(moveSampleGroup(template, sampleGroupId(row), sampleGroupId(row))).toBe(template);
    expect(moveSampleGroup(EMPTY_SAMPLE_TEMPLATE, 'missing', 'also missing')).toBe(EMPTY_SAMPLE_TEMPLATE);
  });

  it.each([
    { order: ['A1', 'B1', 'C1', 'A2', 'B2', 'C2'], selected: 'C2', neighbor: 'B1' },
    { order: ['A1', 'B1', 'C1', 'A2', 'B2', 'C2'], selected: 'B2', neighbor: 'C1' },
    { order: ['A1', 'A2', 'B1', 'B2'], selected: 'B1', neighbor: 'A1' },
    { order: ['A1', 'X1', 'A2', 'B1', 'B2'], selected: 'B2', neighbor: 'X1' },
    { order: ['X1', 'Y1', 'Z1'], selected: 'Y1', neighbor: 'Z1' },
    { order: ['X1', 'Y1', 'Z1'], selected: 'Z1', neighbor: 'Y1' },
    { order: ['A1', 'A2'], selected: 'A2', neighbor: undefined },
    { order: ['X1'], selected: 'X1', neighbor: undefined },
  ])('deletes $selected from $order without touching physical order and selects $neighbor', ({ order, selected, neighbor }) => {
    const { row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const rows = order.map(label => ({ ...row, id: label, sampleId: label[0]!,
      groupId: /^[ABC]/u.test(label) ? label[0]! : null, description: label,
      factor: '-0.0250050000010000000001', values: { optional: null },
    }));
    const source = { ...EMPTY_SAMPLE_TEMPLATE, rows };
    const selectedRow = rows.find(item => item.id === selected)!;
    const group = sampleGroupId(selectedRow);
    const remaining = rows.filter(entry => sampleGroupId(entry) !== group);
    const removed = removeSampleGroup(source, group);
    expect(removed.template.rows.map(entry => entry.id)).toEqual(remaining.map(entry => entry.id));
    removed.template.rows.forEach((entry, index) => expect(entry).toBe(remaining[index]));
    expect(removed.row?.id).toBe(neighbor);
    expect(source.rows).toBe(rows);
    expect(removeSampleGroup(source, 'not-a-group').template).toBe(source);
  });
});
