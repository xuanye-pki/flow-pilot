import type { components } from '../../infrastructure/http/generated/schema';

export type SampleTemplate = components['schemas']['MethodSampleTemplate'];
export type SampleRow = components['schemas']['MethodSampleTemplateRow'];
export type SampleColumn = components['schemas']['MethodSampleTemplateColumn'];

export const SAMPLE_TYPES = ['Blank', 'Standard', 'Sample', 'Control'] as const;
export const COLUMN_KINDS = [
  { value: 'DataEntry', label: '数据录入' },
  { value: 'TextSelection', label: '文本选择' },
  { value: 'SampleTag', label: '样品标签' },
] as const;
export const SAMPLE_PATH = 'configuration.sampleTemplate';
export const EMPTY_SAMPLE_TEMPLATE: SampleTemplate = { rows: [], columns: [] };

export const sampleGroupId = (row: SampleRow) => row.groupId ?? row.id;
export const isRepeatable = (type: string) => type === 'Sample' || type === 'Standard';
// The concentration column exists only for Quant methods; only these two roles require a value.
export const sampleRoleRequiresConcentration = (type: string) => type === 'Standard' || type === 'Control';
export const sampleConcentrationMissing = (row: SampleRow) =>
  sampleRoleRequiresConcentration(row.type) && !row.concentration?.trim();
export const isQuant = (methodType: string) => methodType === 'ScanningQuant' || methodType === 'WavelengthQuant';

function nextSampleName(rows: SampleRow[]) {
  const names = new Set(rows.map((row) => row.sampleId.trim()));
  let counter = 1;
  while (names.has(`Sample_${counter}`)) counter++;
  return `Sample_${counter}`;
}

export function addSampleRow(template: SampleTemplate) {
  const row: SampleRow = {
    id: crypto.randomUUID(), groupId: null, sampleId: nextSampleName(template.rows),
    type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: {},
  };
  return { row, template: { ...template, rows: [...template.rows, row] } };
}

export function editSampleRow(template: SampleTemplate, selected: SampleRow, update: Partial<SampleRow>) {
  const groupId = sampleGroupId(selected);
  const isGrouped = template.rows.some((row) => row.id !== selected.id && sampleGroupId(row) === groupId);
  // Never throw away siblings or their measurements when changing one template row to Blank/Control.
  if (update.type && !isRepeatable(update.type) && isGrouped)
    update = { ...update, groupId: crypto.randomUUID(), sampleId: nextSampleName(template.rows) };

  const groupUpdate = !('groupId' in update) && (update.type !== undefined || update.sampleId !== undefined)
    ? { type: update.type ?? selected.type, sampleId: update.sampleId ?? selected.sampleId }
    : undefined;
  return {
    ...template,
    rows: template.rows.map((row) => row.id === selected.id ? { ...row, ...update }
      : groupUpdate && sampleGroupId(row) === groupId ? { ...row, ...groupUpdate } : row),
  };
}

export function changeSampleGroup(template: SampleTemplate, selected: SampleRow, anchor?: SampleRow) {
  if (!isRepeatable(selected.type) || anchor && (anchor.id === selected.id || anchor.type !== selected.type)) return template;
  if (!anchor && !template.rows.some((row) => row.id !== selected.id && sampleGroupId(row) === sampleGroupId(selected)))
    return selected.groupId == null ? template : editSampleRow(template, selected, { groupId: null });
  return editSampleRow(template, selected, anchor
    ? { groupId: sampleGroupId(anchor), sampleId: anchor.sampleId }
    : { groupId: crypto.randomUUID(), sampleId: nextSampleName(template.rows) });
}

export function removeSampleColumn(template: SampleTemplate, id: string): SampleTemplate {
  return {
    ...template,
    columns: template.columns.filter((column) => column.id !== id),
    rows: template.rows.map((row) => {
      if (!(id in row.values)) return row;
      const values = { ...row.values };
      delete values[id];
      return { ...row, values };
    }),
  };
}

function sampleGroupIndex(template: SampleTemplate, groupId: string, last = false) {
  const match = (row: SampleRow) => sampleGroupId(row) === groupId;
  if (!last) return template.rows.findIndex(match);
  for (let index = template.rows.length - 1; index >= 0; index--)
    if (match(template.rows[index]!)) return index;
  return -1;
}

export function duplicateSampleGroup(template: SampleTemplate, selected: SampleRow) {
  const groupId = sampleGroupId(selected);
  const anchor = template.rows.find((row) => sampleGroupId(row) === groupId);
  if (!anchor) return { template };
  const row: SampleRow = {
    ...anchor, id: crypto.randomUUID(), groupId: null, cell: undefined, sampleId: nextSampleName(template.rows), values: { ...anchor.values },
  };
  const after = sampleGroupIndex(template, groupId, true) + 1;
  return { row, template: { ...template, rows: [...template.rows.slice(0, after), row, ...template.rows.slice(after)] } };
}

export function moveSampleGroup(template: SampleTemplate, fromId: string, toId: string): SampleTemplate {
  const from = sampleGroupIndex(template, fromId);
  const to = sampleGroupIndex(template, toId);
  if (from < 0 || to < 0 || from === to) return template;
  const moving = template.rows.filter((row) => sampleGroupId(row) === fromId);
  const remainder = template.rows.filter((row) => sampleGroupId(row) !== fromId);
  const target = { ...template, rows: remainder };
  const after = from < to;
  const insertAt = sampleGroupIndex(target, toId, after) + Number(after);
  return { ...template, rows: [...remainder.slice(0, insertAt), ...moving, ...remainder.slice(insertAt)] };
}

export function removeSampleGroup(template: SampleTemplate, groupId: string) {
  const index = sampleGroupIndex(template, groupId);
  if (index < 0) return { template };
  const rows = template.rows.filter((row) => sampleGroupId(row) !== groupId);
  return { template: { ...template, rows }, row: rows[Math.min(index, rows.length - 1)] };
}
