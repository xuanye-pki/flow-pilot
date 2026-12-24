import { i18n } from '../../shared/i18n';
import type { components } from '../../infrastructure/http/generated/schema';

export type SampleTemplate = components['schemas']['MethodSampleTemplate'];
export type SampleRow = components['schemas']['MethodSampleTemplateRow'];
export type SampleColumn = components['schemas']['MethodSampleTemplateColumn'];
export type SampleTableFormatSettings = components['schemas']['MethodSampleTableFormatSettings'];
export type SampleDefaultVolumes = components['schemas']['MethodSampleDefaultVolumes'];
export type SampleDefaultVolumeKey = keyof SampleDefaultVolumes;
export type SampleDesignMode = 'Replicates' | 'Measurements';
export type SampleSequenceOrder = 'BySample' | 'ByReplicate';
export type NonQuantPreparationMode =
  | 'None'
  | 'Factor'
  | 'Dilution'
  | 'DissolvedSolid'
  | 'DissolvedAndDilution'
  | 'SubstrateConcentration';
export type SamplePreparationMode = 'Concentration' | 'DissolvedSolid' | 'DissolvedAndDilution';
export const samplePreparationLabels: Record<SamplePreparationMode, string> = {
  get Concentration() { return i18n.t('methods:sampleTemplate.preparation.Concentration'); },
  get DissolvedSolid() { return i18n.t('methods:sampleTemplate.preparation.DissolvedSolid'); },
  get DissolvedAndDilution() { return i18n.t('methods:sampleTemplate.preparation.DissolvedAndDilution'); },
};
export const nonQuantPreparationLabels: Record<NonQuantPreparationMode, string> = {
  get None() { return i18n.t('methods:sampleTemplate.preparation.None'); },
  get Factor() { return i18n.t('methods:sampleTemplate.preparation.Factor'); },
  get Dilution() { return i18n.t('methods:sampleTemplate.preparation.Dilution'); },
  get DissolvedSolid() { return i18n.t('methods:sampleTemplate.preparation.DissolvedSolid'); },
  get DissolvedAndDilution() { return i18n.t('methods:sampleTemplate.preparation.DissolvedAndDilution'); },
  get SubstrateConcentration() { return i18n.t('methods:sampleTemplate.preparation.SubstrateConcentration'); },
};

export function nonQuantPreparationOptions(methodType: string): NonQuantPreparationMode[] {
  if (methodType === 'TimeDrive') return ['None', 'Dilution', 'SubstrateConcentration'];
  return ['Factor', 'None', 'Dilution', 'DissolvedSolid', 'DissolvedAndDilution'];
}

export function defaultVolumeKeys(mode: string | null | undefined): SampleDefaultVolumeKey[] {
  switch (mode) {
    case 'Dilution': return ['aliquotVolumeMl', 'finalVolumeMl'];
    case 'DissolvedSolid': return ['preparationVolumeMl'];
    case 'DissolvedAndDilution': return ['preparationVolumeMl', 'aliquotVolumeMl', 'finalVolumeMl'];
    case 'SubstrateConcentration': return ['startingVolumeMl', 'addedVolumeMl'];
    default: return [];
  }
}

export function sampleDefaultVolume(template: SampleTemplate, columnId: string): string {
  const key = defaultVolumeKeys(template.preparationMode).find(id => id === columnId);
  const value = key && template.formatSettings?.defaultVolumes?.[key];
  return value == null ? '' : String(value);
}

export type SamplePreparationColumnId =
  | 'weightMg'
  | 'preparationVolumeMl'
  | 'aliquotVolumeMl'
  | 'finalVolumeMl'
  | 'substrateConcentration'
  | 'startingVolumeMl'
  | 'addedVolumeMl';

export function defaultPreparationForMethod(methodType: string): string {
  if (isQuant(methodType)) return 'Concentration';
  if (methodType === 'TimeDrive') return 'None';
  return 'Factor';
}

export function effectiveSamplePreparationMode(methodType: string, mode?: string | null): string {
  return mode ?? defaultPreparationForMethod(methodType);
}

export function samplePreparationInputIds(mode?: string | null): SamplePreparationColumnId[] {
  switch (mode) {
    case 'Dilution': return ['aliquotVolumeMl', 'finalVolumeMl'];
    case 'DissolvedSolid': return ['weightMg', 'preparationVolumeMl'];
    case 'DissolvedAndDilution': return ['weightMg', 'preparationVolumeMl', 'aliquotVolumeMl', 'finalVolumeMl'];
    case 'SubstrateConcentration': return ['substrateConcentration', 'startingVolumeMl', 'addedVolumeMl'];
    default: return [];
  }
}

export function sampleFactorVisible(methodType: string, mode?: string | null): boolean {
  // Backend ValidateDisplay rejects factor display preferences for Quant and TimeDrive.
  if (isQuant(methodType) || methodType === 'TimeDrive') return false;
  const effective = effectiveSamplePreparationMode(methodType, mode);
  return effective === 'Factor' || effective === 'Dilution' || isDerivedPreparation(effective);
}

export function sampleConcentrationVisible(methodType: string, mode?: string | null): boolean {
  return isQuant(methodType) || isDerivedPreparation(mode);
}

export function isMultiSampleTemplate(template: SampleTemplate | null | undefined): boolean {
  if (!template) return false;
  if (template.rows.length > 1) return true;
  if (template.replicatesPerSample != null && template.replicatesPerSample > 1) return true;
  const fmt = template.formatSettings;
  if (fmt && (fmt.controlAtStart === true || fmt.controlAtEnd === true || fmt.controlEveryRows != null)) return true;
  return template.rows.some((row) => row.type === 'Control');
}

export function nextSampleId(rows: readonly SampleRow[], prefix: string): string {
  const used = new Set(rows.map((row) => row.sampleId.trim()));
  let counter = 1;
  while (used.has(`${prefix}${counter}`)) counter++;
  return `${prefix}${counter}`;
}

export function arrangeSampleRows(
  baseRows: readonly SampleRow[],
  options: {
    replicates: number;
    sequenceOrder: SampleSequenceOrder;
    controlAtStart: boolean;
    controlEveryRows: number | null;
    controlAtEnd: boolean;
    defaultVolumes?: SampleDefaultVolumes | null;
    previousVolumes?: SampleDefaultVolumes | null;
    preparationMode?: string | null;
    applyRowVolumes?: boolean;
  },
  makeId: (slotKey: string) => string = () => crypto.randomUUID(),
): {
  rows: SampleRow[];
  added: number;
  removed: number;
  removedRowIds: string[];
  overwrittenVolumeRows: string[];
} {
  const groups = new Map<string, SampleRow[]>();
  const groupOrder: string[] = [];
  for (const row of baseRows) {
    const key = sampleGroupId(row);
    const list = groups.get(key);
    if (list) list.push(row);
    else {
      groups.set(key, [row]);
      groupOrder.push(key);
    }
  }

  const keptIds = new Set<string>();
  const blocks: SampleRow[][] = groupOrder.map((key) => {
    const group = groups.get(key)!;
    const anchor = group[0]!;
    const count = isRepeatable(anchor.type) ? options.replicates : 1;
    const block: SampleRow[] = [];
    for (let i = 0; i < count; i++) {
      const existing = group[i];
      if (existing) {
        keptIds.add(existing.id);
        block.push(existing);
      } else {
        block.push({
          ...anchor,
          id: makeId(`rep:${key}:${i}`),
          groupId: key,
          cell: undefined,
          values: { ...anchor.values },
        });
      }
    }
    return block;
  });

  const ordered = blocks.flat();
  if (options.sequenceOrder === 'ByReplicate') {
    const repeatableEntries: Array<{ row: SampleRow; repeat: number; order: number }> = [];
    const seen = new Map<string, number>();
    let order = 0;
    for (const row of ordered) {
      if (!isRepeatable(row.type)) continue;
      const key = sampleGroupId(row);
      const repeat = (seen.get(key) ?? 0) + 1;
      seen.set(key, repeat);
      repeatableEntries.push({ row, repeat, order: order++ });
    }
    repeatableEntries.sort((a, b) => a.repeat - b.repeat || a.order - b.order);
    let idx = 0;
    for (let i = 0; i < ordered.length; i++) {
      if (isRepeatable(ordered[i]!.type)) ordered[i] = repeatableEntries[idx++]!.row;
    }
  }

  const usedNames = new Set(ordered.map((r) => r.sampleId.trim()));
  let controlCounter = 1;
  const makeControlRow = (slotKey: string): SampleRow => {
    while (usedNames.has(`Control ${controlCounter}`)) controlCounter++;
    const sampleId = `Control ${controlCounter++}`;
    usedNames.add(sampleId);
    const id = makeId(slotKey);
    return {
      id,
      groupId: null,
      sampleId,
      type: 'Control',
      description: '',
      comments: '',
      concentration: null,
      factor: '1',
      values: {},
    };
  };

  const result: SampleRow[] = [];
  if (options.controlAtStart && ordered.length && ordered[0]!.type !== 'Control') {
    result.push(makeControlRow('ctrl:start'));
  }
  const every = options.controlEveryRows;
  ordered.forEach((row, i) => {
    if (
      i > 0 &&
      every !== null &&
      Number.isInteger(every) &&
      every >= 1 &&
      every <= 999 &&
      i % every === 0 &&
      row.type !== 'Control' &&
      ordered[i - 1]!.type !== 'Control'
    ) {
      result.push(makeControlRow(`ctrl:every:${i}`));
    }
    result.push(row);
  });
  if (options.controlAtEnd && ordered.length && result.at(-1)?.type !== 'Control') {
    result.push(makeControlRow('ctrl:end'));
  }

  const volKeys = defaultVolumeKeys(options.preparationMode);
  const overwrittenVolumeRows: string[] = [];
  const nextVolumes = options.defaultVolumes ?? {};
  const prevVolumes = options.previousVolumes ?? {};

  const finalRows = options.applyRowVolumes && volKeys.length > 0
    ? result.map((row) => {
      let prep = row.dissolvedSolid;
      let changed = false;
      let overwritten = false;
      for (const key of volKeys) {
        const val = nextVolumes[key];
        if (val == null || !Number.isFinite(val) || val <= 0) continue;
        const text = String(val);
        const prevDefault = prevVolumes[key];
        if (key === 'preparationVolumeMl') {
          const current = prep?.preparationVolumeMl;
          if (!current || (prevDefault !== val && current !== text)) {
            if (current && current !== text) overwritten = true;
            prep = { weightMg: prep?.weightMg ?? null, preparationVolumeMl: text, ...(prep?.dilution ? { dilution: prep.dilution } : {}) };
            changed = true;
          }
        } else if (key === 'aliquotVolumeMl' || key === 'finalVolumeMl') {
          const current = prep?.dilution?.[key];
          if (!current || (prevDefault !== val && current !== text)) {
            if (current && current !== text) overwritten = true;
            prep = {
              weightMg: prep?.weightMg ?? null,
              preparationVolumeMl: prep?.preparationVolumeMl ?? null,
              dilution: {
                aliquotVolumeMl: key === 'aliquotVolumeMl' ? text : (prep?.dilution?.aliquotVolumeMl ?? null),
                finalVolumeMl: key === 'finalVolumeMl' ? text : (prep?.dilution?.finalVolumeMl ?? null),
              },
            };
            changed = true;
          }
        }
      }
      if (overwritten) overwrittenVolumeRows.push(row.id);
      return changed ? { ...row, dissolvedSolid: prep } : row;
    })
    : result;

  const removedRowIds = baseRows.filter((row) => !keptIds.has(row.id)).map((row) => row.id);
  const baseIds = new Set(baseRows.map((row) => row.id));
  const added = finalRows.filter((row) => !baseIds.has(row.id)).length;

  return {
    rows: finalRows,
    added,
    removed: removedRowIds.length,
    removedRowIds,
    overwrittenVolumeRows,
  };
}
export type EffectiveSampleConcentrations = Readonly<NonNullable<components['schemas']['MethodValidationResult']['effectiveSampleConcentrations']>>;
export const dissolvedSolidUnit = 'mg/mL';
export const samplePreparationCopyUnavailable = i18n.t('methods:sampleTemplate.copyUnavailable');
export function hasSamplePreparation(template: SampleTemplate | null | undefined) {
  return template?.preparationMode != null || template?.rows.some(row => row.dissolvedSolid != null) === true;
}
// An opted-in manual table is copyable only when it has no dormant preparation inputs.
export function isCleanManualConcentration(template: SampleTemplate | null | undefined):
  template is SampleTemplate & { preparationMode: 'Concentration' } {
  return template?.preparationMode === 'Concentration' && Array.isArray(template.rows) &&
    template.rows.every(row => row != null && row.dissolvedSolid == null);
}
export function isManualDormantConcentration(template: SampleTemplate | null | undefined):
    template is SampleTemplate & { preparationMode: 'Concentration' } {
  return template?.preparationMode === 'Concentration' && Array.isArray(template.rows) &&
    template.rows.every(row => row != null) && template.rows.some(row => row.dissolvedSolid != null);
}
export const isDerivedPreparation = (mode: string | null | undefined) => mode === 'DissolvedSolid' || mode === 'DissolvedAndDilution';
export const usesPreparedConcentration = (template: SampleTemplate | null | undefined) => isDerivedPreparation(template?.preparationMode);
export const requiresDilutionPreparation = (template: SampleTemplate | null | undefined) =>
  template?.preparationMode === 'DissolvedAndDilution' || template?.rows.some(row => row.dissolvedSolid?.dilution != null) === true;
export const supportsDilutionPreparation = (capabilities: components['schemas']['Lambda35PeakCapabilities'] | null | undefined) =>
  capabilities?.quantDissolvedSolidPreparationVersion === 1 && capabilities.quantDissolvedAndDilutionPreparationVersion === 1;

export const SAMPLE_TYPES = ['Blank', 'Standard', 'Sample', 'Control'] as const;
export const COLUMN_KINDS = [
  { value: 'DataEntry', get label() { return i18n.t('methods:sampleTemplate.columnKinds.DataEntry'); } },
  { value: 'TextSelection', get label() { return i18n.t('methods:sampleTemplate.columnKinds.TextSelection'); } },
  { value: 'SampleTag', get label() { return i18n.t('methods:sampleTemplate.columnKinds.SampleTag'); } },
] as const;
export const SAMPLE_PATH = 'configuration.sampleTemplate';
export const MAX_SAMPLE_GROUP_COUNT = 999;
const MAX_REPLICATE_TEMPLATE_ROWS = MAX_SAMPLE_GROUP_COUNT * 9;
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

function newSampleRow(sampleId: string, id: string = crypto.randomUUID()): SampleRow {
  return {
    id, groupId: null, sampleId,
    type: 'Sample', description: '', comments: '', concentration: null, factor: '1', values: {},
  };
}

function newReplicateRows(row: SampleRow, count?: number | null, makeId: () => string = () => crypto.randomUUID()): SampleRow[] {
  return !isRepeatable(row.type) || !validReplicateCount(count) || count === 1 ? [row] :
    [row, ...Array.from({ length: count - 1 }, () => ({
      ...row, id: makeId(), groupId: sampleGroupId(row), cell: undefined, values: { ...row.values },
    }))];
}

export function validReplicateCount(count: number | null | undefined): count is number {
  return typeof count === 'number' && Number.isInteger(count) && count >= 1 && count <= 9;
}

export function canConfigureSampleReplicates(template: SampleTemplate, methodType: string) {
  return ['Scan', 'WavelengthProgram', 'TimeDrive'].includes(methodType) && !hasSamplePreparation(template) &&
    hasKnownResizeShape(template, false) && template.rows.every(row =>
      row.autoSampler == null && row.sipper == null && row.targetTemperatureCOverride == null && row.cell == null);
}

export function planSampleReplicates(template: SampleTemplate, count: number, methodType: string) {
  if (!validReplicateCount(count) || !canConfigureSampleReplicates(template, methodType)) return null;
  const groups = new Map<string, { anchor: SampleRow; count: number; last: number }>();
  const ids = new Set<string>();
  const occupied = new Set<string>();
  for (const [index, row] of template.rows.entries()) {
    const key = sampleGroupId(row);
    if (!validTemplateUuid(row.id) || row.id !== row.id.toLowerCase() || ids.has(row.id) ||
        !validTemplateUuid(key) || key !== key.toLowerCase()) return null;
    ids.add(row.id);
    occupied.add(row.id);
    occupied.add(key);
    const group = groups.get(key);
    if (group) {
      if (!isRepeatable(row.type) || group.anchor.type !== row.type ||
          group.anchor.sampleId.trim() !== row.sampleId.trim()) return null;
      group.count++;
      group.last = index;
    } else {
      groups.set(key, { anchor: row, count: 1, last: index });
    }
  }
  const repeatable = [...groups.values()].filter(group => isRepeatable(group.anchor.type));
  const removed = repeatable.reduce((total, group) => total + Math.max(0, group.count - count), 0);
  const added = repeatable.reduce((total, group) => total + Math.max(0, count - group.count), 0);
  if (added > 0 && template.rows.length - removed + added > MAX_REPLICATE_TEMPLATE_ROWS) return null;
  return {
    added, removed,
    apply(): SampleTemplate | null {
      const rows: SampleRow[] = [];
      const seen = new Map<string, number>();
      const used = new Set(occupied);
      for (const [index, row] of template.rows.entries()) {
        const key = sampleGroupId(row);
        const group = groups.get(key)!;
        if (!isRepeatable(row.type)) { rows.push(row); continue; }
        const ordinal = (seen.get(key) ?? 0) + 1;
        seen.set(key, ordinal);
        if (ordinal <= count) rows.push(row);
        if (index !== group.last) continue;
        for (let missing = group.count; missing < count; missing++) {
          const id = crypto.randomUUID();
          if (!validTemplateUuid(id) || used.has(id)) return null;
          used.add(id);
          rows.push({ ...group.anchor, id, groupId: key, values: { ...group.anchor.values } });
        }
      }
      return { ...template, rows, replicatesPerSample: count };
    },
  };
}

export function exceedsReplicateCapacity(template: SampleTemplate, methodType: string, type = 'Sample') {
  const count = defaultReplicateSize(template, methodType);
  return isRepeatable(type) && count > 1 && template.rows.length + count > MAX_REPLICATE_TEMPLATE_ROWS;
}

function defaultReplicateSize(template: SampleTemplate, methodType: string) {
  return canConfigureSampleReplicates(template, methodType) && validReplicateCount(template.replicatesPerSample)
    ? template.replicatesPerSample : 1;
}

export function addSampleRow(template: SampleTemplate, methodType = 'Scan') {
  const row = newSampleRow(nextSampleName(template.rows));
  const count = defaultReplicateSize(template, methodType);
  return { row, template: { ...template, rows: [...template.rows, ...newReplicateRows(row, count)] } };
}

const templateUuid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const emptyUuid = '00000000-0000-0000-0000-000000000000';
const validTemplateUuid = (id: unknown): id is string =>
  typeof id === 'string' && templateUuid.test(id) && id !== emptyUuid;

export function appendOrdinarySampleMember(template: SampleTemplate, selected: SampleRow) {
  if (hasSamplePreparation(template) || selected.type !== 'Sample' || !template.rows.includes(selected)
      || typeof selected.sampleId !== 'string' || !selected.sampleId.trim()
      || selected.sampleId.length > 160 || selected.sampleId.includes('\0')) return;
  const key = sampleGroupId(selected);
  if (!validTemplateUuid(key)) return;
  const groupKey = key.toLowerCase();
  const name = selected.sampleId.trim();
  const ids = new Set<string>();
  const occupied = new Set<string>();
  let last = -1;
  for (const [index, row] of template.rows.entries()) {
    const groupId = sampleGroupId(row);
    if (!validTemplateUuid(row.id) || !validTemplateUuid(groupId) || typeof row.sampleId !== 'string') return;
    const rowId = row.id.toLowerCase();
    if (ids.has(rowId)) return;
    ids.add(rowId);
    occupied.add(rowId);
    occupied.add(groupId.toLowerCase());
    if (groupId.toLowerCase() === groupKey) {
      // Mixed-case aliases would look like separate groups in the editor but not on the Server.
      if (groupId !== key || row.type !== 'Sample' || row.sampleId.trim() !== name) return;
      last = index;
    } else if (row.sampleId.trim() === name) return;
  }
  const row = { ...newSampleRow(selected.sampleId), groupId: key };
  if (last < 0 || !validTemplateUuid(row.id) || occupied.has(row.id.toLowerCase())) return;
  return { row, template: { ...template, rows: [...template.rows.slice(0, last + 1), row, ...template.rows.slice(last + 1)] } };
}

const ordinarySampleGroups = (rows: readonly SampleRow[]) =>
  new Set(rows.filter(({ type }) => type === 'Sample').map(sampleGroupId));
export const countSampleGroups = (template: SampleTemplate) => ordinarySampleGroups(template.rows).size;

const knownRowFields: ReadonlySet<string> = new Set([
  'id', 'groupId', 'sampleId', 'type', 'description', 'comments', 'concentration', 'factor', 'values',
  'cell', 'targetTemperatureCOverride', 'autoSampler', 'sipper',
] satisfies (keyof SampleRow)[]);

function hasKnownResizeShape(template: SampleTemplate, prepared: boolean) {
  return Object.keys(template).every(key => key === 'rows' || key === 'columns' || key === 'display' || key === 'replicatesPerSample' ||
    key === 'formatSettings' || prepared && key === 'preparationMode') &&
    template.rows.every(row => Object.keys(row).every(key => knownRowFields.has(key) ||
      prepared && key === 'dissolvedSolid'));
}

export function canGrowPreparedSampleGroups(template: SampleTemplate | null | undefined, methodType: string) {
  const mode = template?.preparationMode;
  if (!template || !mode || !hasKnownResizeShape(template, true)) return false;
  if (isQuant(methodType)) {
    if (isDerivedPreparation(mode)) return true;
    if (!isCleanManualConcentration(template) || !Array.isArray(template.columns)) return false;
    const columnIds = new Set(template.columns.map(column => column.id));
    return template.rows.every(row => validManualResizeRow(row) &&
      Object.keys(row.values).every(id => columnIds.has(id)));
  }
  return nonQuantPreparationOptions(methodType).some(option => option === mode) &&
    template.rows.every(row => row.dissolvedSolid == null);
}

export const manualSampleResizeUnavailable = i18n.t('methods:sampleTemplate.manualResizeUnavailable');

export function canResizeCleanManualSampleGroups(template: SampleTemplate | null | undefined, methodType: string) {
  if (!isQuant(methodType) || !isCleanManualConcentration(template) || !Array.isArray(template.columns) ||
      template.columns.length || template.display != null || !hasKnownResizeShape(template, true)) return false;
  return template.rows.every(row => validManualResizeRow(row) && !Object.keys(row.values).length);
}

function validManualResizeRow(row: SampleRow) {
  // Saved ordinary rows use canonical UUIDs; do not treat a casing alias as a second group.
  const canonicalUuid = (id: unknown) => validTemplateUuid(id) && id === id.toLowerCase();
  return canonicalUuid(row.id) && (row.groupId == null || canonicalUuid(row.groupId)) &&
    SAMPLE_TYPES.some(type => row.type === type) && typeof row.sampleId === 'string' &&
    row.sampleId.trim() !== '' && row.sampleId.length <= 160 && !row.sampleId.includes('\0') &&
    row.values != null && typeof row.values === 'object' && !Array.isArray(row.values) &&
    row.cell == null && row.targetTemperatureCOverride == null && row.autoSampler == null && row.sipper == null;
}

type SampleGroupResizePlan =
  | { kind: 'invalid'; message: string }
  | { kind: 'noop' }
  | { kind: 'grow'; template: SampleTemplate; lastId: string }
  | { kind: 'shrink'; template: SampleTemplate; removedGroups: number; removedRows: number };

export function planSampleGroupResize(template: SampleTemplate, desired: number, methodType = ''): SampleGroupResizePlan {
  if (!Number.isInteger(desired) || desired < 1 || desired > MAX_SAMPLE_GROUP_COUNT)
    return { kind: 'invalid', message: i18n.t('methods:sampleTemplate.resizeInvalidRange') };

  const groupIds = ordinarySampleGroups(template.rows);
  const prepared = hasSamplePreparation(template);
  if (prepared) {
    if (!canGrowPreparedSampleGroups(template, methodType))
      return { kind: 'invalid', message: i18n.t('methods:sampleTemplate.resizePreparationUnsupported') };
    if (desired < groupIds.size && !canResizeCleanManualSampleGroups(template, methodType))
      return { kind: 'invalid', message: i18n.t('methods:sampleTemplate.resizePreparationShrink') };
  } else if (!hasKnownResizeShape(template, false)) {
    return { kind: 'invalid', message: i18n.t('methods:sampleTemplate.resizeUnsupportedShape') };
  }
  if (desired === groupIds.size) return { kind: 'noop' };

  const names = new Map<string, string>();
  const ids = new Set<string>();
  for (const row of template.rows) {
    if (!row.id || ids.has(row.id))
      return { kind: 'invalid', message: i18n.t('methods:sampleTemplate.resizeInvalidIds') };
    ids.add(row.id);
    const groupId = sampleGroupId(row);
    if (!groupIds.has(groupId)) continue;
    const name = row.sampleId.trim();
    if (row.type !== 'Sample' || names.has(groupId) && names.get(groupId) !== name)
      return { kind: 'invalid', message: i18n.t('methods:sampleTemplate.resizeMixedGroups') };
    names.set(groupId, name);
  }

  if (desired > groupIds.size) {
    const name = sampleNameSequence(template.rows);
    const added = Array.from({ length: desired - groupIds.size }, () => newSampleRow(name()));
    const count = prepared && validReplicateCount(template.replicatesPerSample)
      ? template.replicatesPerSample : defaultReplicateSize(template, methodType);
    if (count > 1 && template.rows.length + count * added.length > MAX_REPLICATE_TEMPLATE_ROWS)
      return { kind: 'invalid', message: i18n.t('methods:sampleTemplate.resizeReplicateCapacity') };
    const newRows = added.flatMap(row => newReplicateRows(row, count));
    if (prepared) {
      const used = new Set(template.rows.flatMap(row => [row.id, sampleGroupId(row)]));
      for (const { id } of newRows) {
        if (!validTemplateUuid(id) || id !== id.toLowerCase() || used.has(id))
          return { kind: 'invalid', message: i18n.t('methods:sampleTemplate.resizeUniqueIdFailed') };
        used.add(id);
      }
    }
    return { kind: 'grow', template: { ...template, rows: [...template.rows, ...newRows] }, lastId: added.at(-1)!.id };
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

// Expand only after paste targets have been mapped to the original row indices.
export function expandConfiguredSampleGroups(template: SampleTemplate, rows: SampleRow[], methodType?: string, makeId?: () => string) {
  const count = methodType ? defaultReplicateSize(template, methodType) : 1;
  if (count === 1) return rows;
  const candidates = new Set<number>();
  for (const [i, row] of rows.entries()) {
    const before = template.rows[i];
    if (isRepeatable(row.type) && (!before || before.id === row.id &&
        (before.type === 'Blank' || before.type === 'Control'))) candidates.add(i);
  }
  if (!candidates.size) return rows;
  if (rows.length + candidates.size * (count - 1) > MAX_REPLICATE_TEMPLATE_ROWS) return null;

  const groupCounts = (list: SampleRow[]) => {
    const counts = new Map<string, number>();
    for (const row of list) {
      const key = sampleGroupId(row).toLowerCase();
      counts.set(key, (counts.get(key) ?? 0) + 1);
    }
    return counts;
  };
  const beforeCounts = groupCounts(template.rows);
  const afterCounts = groupCounts(rows);
  const originalIds = new Set(template.rows.flatMap(row => [row.id.toLowerCase(), sampleGroupId(row).toLowerCase()]));
  const occupied = new Set([...originalIds, ...rows.flatMap(row => [row.id.toLowerCase(), sampleGroupId(row).toLowerCase()])]);
  const result: SampleRow[] = [];
  for (const [i, row] of rows.entries()) {
    if (!candidates.has(i)) { result.push(row); continue; }
    const before = template.rows[i];
    const group = sampleGroupId(row);
    const key = group.toLowerCase();
    if (!validTemplateUuid(row.id) || !validTemplateUuid(group) || afterCounts.get(key) !== 1 ||
        (before ? sampleGroupId(before) !== group || beforeCounts.get(key) !== 1
          : group !== row.id || originalIds.has(key))) return null;
    // Pinned paste starts repeats with pre-paste row values; only existing-role promotion inherits the pasted Factor.
    const seed = before ? { ...before, type: row.type, sampleId: row.sampleId, factor: row.factor }
      : { ...newSampleRow(row.sampleId, row.id), type: row.type };
    const created = newReplicateRows(seed, count, makeId).slice(1);
    for (const { id } of created) {
      if (!validTemplateUuid(id) || occupied.has(id.toLowerCase())) return null;
      occupied.add(id.toLowerCase());
    }
    result.push(row, ...created);
  }
  return result;
}

export function changeSampleRole(template: SampleTemplate, selected: SampleRow, type: string, methodType?: string) {
  if (!template.rows.includes(selected) || selected.type === type) return template;
  const next = editSampleRow(template, selected, { type });
  const rows = expandConfiguredSampleGroups(template, next.rows, methodType);
  return rows ? { ...next, rows } : null;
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

export function duplicateSampleGroup(template: SampleTemplate, selected: SampleRow, methodType = 'Scan') {
  const groupId = sampleGroupId(selected);
  const anchor = template.rows.find((row) => sampleGroupId(row) === groupId);
  if (!anchor) return { template };
  const row: SampleRow = {
    ...anchor, id: crypto.randomUUID(), groupId: null, cell: undefined, sampleId: nextSampleName(template.rows), values: { ...anchor.values },
  };
  const count = defaultReplicateSize(template, methodType);
  const after = sampleGroupIndex(template, groupId, true) + 1;
  return { row, template: { ...template, rows: [...template.rows.slice(0, after), ...newReplicateRows(row, count), ...template.rows.slice(after)] } };
}

export function moveSampleGroup(template: SampleTemplate, fromId: string, toId: string): SampleTemplate {
  const groups = [...new Set(template.rows.map(sampleGroupId))];
  const from = groups.indexOf(fromId);
  const to = groups.indexOf(toId);
  if (from < 0 || to < 0 || from === to) return template;
  const moving = template.rows.filter((row) => sampleGroupId(row) === fromId);
  const remainder = template.rows.filter((row) => sampleGroupId(row) !== fromId);
  // Anchor on the next logical group, not the target's last possibly interleaved row.
  const before = groups[from < to ? to + 1 : to];
  const insertAt = before === undefined ? remainder.length : remainder.findIndex((row) => sampleGroupId(row) === before);
  return { ...template, rows: [...remainder.slice(0, insertAt), ...moving, ...remainder.slice(insertAt)] };
}

export function removeSampleGroup(template: SampleTemplate, groupId: string) {
  const groups = [...new Set(template.rows.map(sampleGroupId))];
  const index = groups.indexOf(groupId);
  if (index < 0) return { template };
  const rows = template.rows.filter((row) => sampleGroupId(row) !== groupId);
  // Repeats can be interleaved. Choose the adjacent logical group's first member without rearranging survivors.
  const neighbor = groups[index + 1] ?? groups[index - 1];
  return { template: { ...template, rows }, row: rows.find((row) => sampleGroupId(row) === neighbor) };
}
