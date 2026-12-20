import type { components } from '../../infrastructure/http/generated/schema';

export type SampleTemplate = components['schemas']['MethodSampleTemplate'];
export type SampleRow = components['schemas']['MethodSampleTemplateRow'];
export type SampleColumn = components['schemas']['MethodSampleTemplateColumn'];
export type SamplePreparationMode = 'Concentration' | 'DissolvedSolid';
export type EffectiveSampleConcentrations = Readonly<NonNullable<components['schemas']['MethodValidationResult']['effectiveSampleConcentrations']>>;
export const dissolvedSolidUnit = 'mg/mL';
export const samplePreparationCopyUnavailable = '本版本不支持克隆或另存为包含样品制备的定量方法。';
export function hasSamplePreparation(template: SampleTemplate | null | undefined) {
  return template?.preparationMode != null || template?.rows.some(row => row.dissolvedSolid != null) === true;
}
export const usesDissolvedSolid = (template: SampleTemplate | null | undefined) => template?.preparationMode === 'DissolvedSolid';

export const SAMPLE_TYPES = ['Blank', 'Standard', 'Sample', 'Control'] as const;
export const COLUMN_KINDS = [
  { value: 'DataEntry', label: '数据录入' },
  { value: 'TextSelection', label: '文本选择' },
  { value: 'SampleTag', label: '样品标签' },
] as const;
export const SAMPLE_PATH = 'configuration.sampleTemplate';
export const MAX_SAMPLE_GROUP_COUNT = 999;
export const EMPTY_SAMPLE_TEMPLATE: SampleTemplate = { rows: [], columns: [] };

export const sampleGroupId = (row: SampleRow) => row.groupId ?? row.id;
export const isRepeatable = (type: string) => type === 'Sample' || type === 'Standard';
// The concentration column exists only for Quant methods; only these two roles require a value.
export const sampleRoleRequiresConcentration = (type: string) => type === 'Standard' || type === 'Control';
export const sampleConcentrationMissing = (row: SampleRow) =>
  sampleRoleRequiresConcentration(row.type) && !row.concentration?.trim();
export const isQuant = (methodType: string) => methodType === 'ScanningQuant' || methodType === 'WavelengthQuant';

function sampleNameSequence(rows: SampleRow[]) {
  const names = new Set(rows.map((row) => row.sampleId.trim()));
  let counter = 1;
  const name = () => 'Sample_' + counter;
  return () => {
    while (names.has(name())) counter++;
    const next = name();
    counter++;
    return next;
  };
}

const nextSampleName = (rows: SampleRow[]) => sampleNameSequence(rows)();

function newSampleRow(sampleId: string): SampleRow {
  return {
    id: crypto.randomUUID(), groupId: null, sampleId,
    type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: {},
  };
}

export function addSampleRow(template: SampleTemplate) {
  const row = newSampleRow(nextSampleName(template.rows));
  return { row, template: { ...template, rows: [...template.rows, row] } };
}

const ordinarySampleGroups = (rows: readonly SampleRow[]) =>
  new Set(rows.filter(({ type }) => type === 'Sample').map(sampleGroupId));
export const countSampleGroups = (template: SampleTemplate) => ordinarySampleGroups(template.rows).size;

const knownRowFields: ReadonlySet<string> = new Set([
  'id', 'groupId', 'sampleId', 'type', 'description', 'comments', 'concentration', 'factor', 'values',
  'cell', 'targetTemperatureCOverride', 'autoSampler', 'sipper',
] satisfies (keyof SampleRow)[]);

type SampleGroupResizePlan =
  | { kind: 'invalid'; message: string }
  | { kind: 'noop' }
  | { kind: 'grow'; template: SampleTemplate; lastId: string }
  | { kind: 'shrink'; template: SampleTemplate; removedGroups: number; removedRows: number };

export function planSampleGroupResize(template: SampleTemplate, desired: number): SampleGroupResizePlan {
  if (!Number.isInteger(desired) || desired < 1 || desired > MAX_SAMPLE_GROUP_COUNT)
    return { kind: 'invalid', message: '请输入 1–999 的整数样品组数量。' };

  const groupIds = ordinarySampleGroups(template.rows);
  if (desired === groupIds.size) return { kind: 'noop' };

  // Methods owns editable templates only. Do not guess how unfamiliar runtime or protected row data should be rewritten.
  if (Object.keys(template).some((key) => key !== 'rows' && key !== 'columns' && key !== 'display') ||
      template.rows.some((row) => Object.keys(row).some((field) => !knownRowFields.has(field))))
    return { kind: 'invalid', message: '样品模板包含不受支持的行或表属性，未调整数量。' };

  const names = new Map<string, string>();
  const ids = new Set<string>();
  for (const row of template.rows) {
    if (!row.id || ids.has(row.id))
      return { kind: 'invalid', message: '存在重复或缺失的行标识，未调整数量。' };
    ids.add(row.id);
    const groupId = sampleGroupId(row);
    if (!groupIds.has(groupId)) continue;
    const name = row.sampleId.trim();
    if (row.type !== 'Sample' || names.has(groupId) && names.get(groupId) !== name)
      return { kind: 'invalid', message: '样品组混用了类型或名称。请修复分组后再调整数量。' };
    names.set(groupId, name);
  }

  if (desired > groupIds.size) {
    const name = sampleNameSequence(template.rows);
    const added = Array.from({ length: desired - groupIds.size }, () => newSampleRow(name()));
    return { kind: 'grow', template: { ...template, rows: [...template.rows, ...added] }, lastId: added.at(-1)!.id };
  }

  const tail = new Set([...groupIds].slice(desired));
  const rows = template.rows.filter((row) => !tail.has(sampleGroupId(row)));
  return {
    kind: 'shrink', template: { ...template, rows },
    removedGroups: tail.size, removedRows: template.rows.length - rows.length,
  };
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
