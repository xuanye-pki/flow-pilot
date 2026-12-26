import { i18n } from '../../../shared/i18n';
import { sipperColumnId, sipperPasteValue, sipperRowColumns, sipperRowField, sampleSipperValue, withSipperRowValue } from './methodFluidics';
import { projectSampleColumns } from './sampleTableDisplay';
import { samplerColumnId, samplerPasteValue, samplerRowColumns, samplerRowField, sampleSamplerValue, withSamplerRowValue, type SamplerLayout } from './methodAutoSampler';
import { sampleTargetValue, SAMPLE_TEMPERATURE } from './methodTemperature';
import { parseNumberDraft } from '../../../shared/ui/inputs/numberDraft';
import {
  isDerivedPreparation,
  isRepeatable,
  expandConfiguredSampleGroups,
  samplePreparationInputIds, withPreparationOverride, type SamplePreparationColumnId,
  SAMPLE_TYPES,
  sampleGroupId,
  type SampleRow,
  type SampleTemplate,
} from './methodSampleTemplate';

// Per-paste resource ceiling, independent of the >2,000 saved-row performance warning.
export const SAMPLE_PASTE_MAX_CHARS = 2 * 1024 * 1024;
export const SAMPLE_PASTE_MAX_CELLS = 100_000;
export const SAMPLE_PASTE_MAX_ROWS = 10_000;

export interface SamplePasteAnchor { rowId?: string; columnId?: string }
export interface SamplePasteIssue {
  sourceRow: number;
  sourceColumn: number;
  rowId?: string;
  columnId?: string;
  label: string;
  reason: string;
}

export interface SamplePasteResult {
  template: SampleTemplate;
  issues: SamplePasteIssue[];
  fatal?: string;
  canRetrySampleIdentityAsData?: true;
  lastRowId?: string;
  editedCells: number;
  addedRows: number;
}

const CELL_SLOT_HEADERS = ['Cell', 'Cell Changer Position'];
const getCellSlotTitle = () => i18n.t('methods:samplePaste.cellSlotTitle');

const getSampleTargetTitle = () => i18n.t('methods:temperature.sampleTargetTitle');
const SAMPLE_TARGET_ALIASES = ['Target Temperature', 'Target Temperature C'];

export interface PasteColumn {
  id: string;
  title: string;
  aliases?: string[];
  unit?: string | null;
  custom?: boolean;
  preparation?: boolean;
  overrideField?: SamplePreparationColumnId;
  numeric?: boolean;
  required?: boolean;
  choices?: readonly string[];
  sipper?: boolean;
  sampler?: SamplerLayout;
  maxLength: number;
}

export function samplePreparationColumns(preparationMode?: string | null, quantified = false): PasteColumn[] {
  return samplePreparationInputIds(preparationMode).map((id) => {
    return {
      id,
      title: i18n.t(`methods:samplePaste.columns.${id}`),
      unit: id === 'weightMg' ? 'mg' : id === 'substrateConcentration' ? undefined : 'mL',
      preparation: true,
      overrideField: quantified ? undefined : id,
      numeric: true,
      maxLength: 64,
    };
  });
}

export function samplePasteColumns(
  template: SampleTemplate,
  quantified: boolean,
  factorVisible: boolean,
  cellSlots?: readonly number[],
  targetTemperature?: number | null,
  autoSampler?: SamplerLayout,
  sipper = false,
  preparationMode = template.preparationMode,
): PasteColumn[] {
  const showConcentration = quantified || isDerivedPreparation(preparationMode);
  return [
    { id: 'sampleId', title: i18n.t('methods:samplePaste.columns.sampleId'), aliases: ['Sample ID', 'Sample Name'], required: true, maxLength: 160 },
    { id: 'type', title: i18n.t('methods:samplePaste.columns.type'), aliases: ['Type', 'Sample Type'], required: true, choices: SAMPLE_TYPES, maxLength: 20 },
    { id: 'description', title: i18n.t('methods:samplePaste.columns.description'), aliases: ['Description'], maxLength: 1000 },
    ...samplePreparationColumns(preparationMode, quantified),
    ...(showConcentration ? [{ id: 'concentration', title: i18n.t('methods:samplePaste.columns.concentration'), aliases: ['Concentration'], numeric: true, maxLength: 64 }] : []),
    ...(factorVisible ? [{ id: 'factor', title: i18n.t('methods:samplePaste.columns.factor'), aliases: ['Factor'], numeric: true, required: true, maxLength: 64 }] : []),
    ...(cellSlots ? [{ id: 'cell', title: getCellSlotTitle(), aliases: CELL_SLOT_HEADERS,
      choices: cellSlots.map(String), required: true, maxLength: 2 }] : []),
    ...(targetTemperature !== undefined ? [{ id: SAMPLE_TEMPERATURE, title: getSampleTargetTitle(),
      aliases: SAMPLE_TARGET_ALIASES, unit: '°C', numeric: true, maxLength: 64 }] : []),
    ...(autoSampler ? samplerRowColumns.map((column) => ({
      id: samplerColumnId(column.field), title: column.title, aliases: [...column.aliases],
      unit: 'unit' in column ? column.unit : undefined,
      numeric: column.field !== 'returnPosition',
      choices: column.field === 'position' ? autoSampler.positions : (column.field === 'returnPosition' ? autoSampler.returns : undefined),
      required: column.field === 'position', maxLength: 64, sampler: autoSampler,
    })) : []),
    ...(sipper ? sipperRowColumns.map(({ field, title, aliases }) => ({
      id: sipperColumnId(field), title, aliases: [...aliases], unit: 's', numeric: true, maxLength: 64, sipper: true,
    })) : []),
    ...template.columns.map((column, index) => ({
      id: column.id, title: column.name || i18n.t('methods:common.unnamedColumn', { index: index + 1 }), custom: true,
      unit: column.unit, numeric: column.fieldType === 'Number', required: column.required,
      choices: column.fieldType === 'Enum' ? column.choices : undefined, maxLength: 1000,
    })),
  ];
}

function clipboardDelimiter(text: string): ',' | '\t' | undefined {
  let quoted = false;
  let comma = false;
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (ch === '"') {
      if (quoted && text[i + 1] === '"') i++;
      else quoted = !quoted;
    } else if (!quoted && ch === '\t') {
      return '\t';
    } else if (!quoted && ch === ',') comma = true;
  }
  return comma ? ',' : undefined;
}

type TableParse = { rows: string[][]; error?: never } | { rows?: never; error: string };

export function parseSampleClipboard(raw: string): TableParse {
  if (raw.length > SAMPLE_PASTE_MAX_CHARS) return { error: i18n.t('methods:samplePaste.maxCharsError') };
  const text = raw.replace(/^\uFEFF/u, '');
  const delimiter = clipboardDelimiter(text);
  const rows: string[][] = [];
  let row: string[] = [];
  let cell = '';
  let quoted = false;
  let closedQuote = false;
  let count = 0;

  function finishCell() {
    row.push(cell);
    cell = '';
    closedQuote = false;
    return ++count <= SAMPLE_PASTE_MAX_CELLS;
  }

  for (let i = 0; i < text.length; i++) {
    const ch = text[i]!;
    const newline = ch === '\r' || ch === '\n';
    if (quoted) {
      if (ch === '"') {
        if (text[i + 1] === '"') { cell += '"'; i++; }
        else { quoted = false; closedQuote = true; }
      } else if (newline) {
        if (ch === '\r' && text[i + 1] === '\n') i++;
        cell += '\n';
      } else cell += ch;
    } else if (ch === delimiter || newline) {
      if (!finishCell()) return { error: i18n.t('methods:samplePaste.maxCellsError') };
      if (newline) {
        if (ch === '\r' && text[i + 1] === '\n') i++;
        rows.push(row);
        row = [];
      }
    } else if (closedQuote || (ch === '"' && cell.length > 0)) {
      return { error: i18n.t('methods:samplePaste.invalidQuoteFormat', { row: rows.length + 1, column: row.length + 1 }) };
    } else if (ch === '"') quoted = true;
    else cell += ch;
  }

  if (quoted) return { error: i18n.t('methods:samplePaste.unclosedQuote', { row: rows.length + 1, column: row.length + 1 }) };
  if (cell.length || closedQuote || row.length) {
    if (!finishCell()) return { error: i18n.t('methods:samplePaste.maxCellsError') };
    rows.push(row);
  }
  while (rows.at(-1)?.every((value) => value.trim() === '')) rows.pop();
  return { rows };
}

const normalizeHeader = (label: string) => label.trim().replace(/\s*\*$/u, '').trim().toLowerCase();

function mapHeaders(firstRow: string[], columns: PasteColumn[]) {
  const labels = new Map<string, Set<PasteColumn>>();
  for (const col of columns) {
    const names = [col.id, col.title, ...(col.aliases ?? [])];
    for (const name of names.flatMap((label) => col.unit ? [label, `${label} (${col.unit})`] : [label])) {
      const key = normalizeHeader(name);
      const present = labels.get(key);
      if (present) present.add(col);
      else labels.set(key, new Set([col]));
    }
  }
  const normalized = firstRow.map(normalizeHeader);
  // Hidden accessory headers (including ids) or wrong units must not become positional data.
  const accessoryHeaders = [
    getCellSlotTitle(), ...CELL_SLOT_HEADERS, SAMPLE_TEMPERATURE, getSampleTargetTitle(), ...SAMPLE_TARGET_ALIASES,
    ...sipperRowColumns.flatMap(({ field, title, aliases }) => [sipperColumnId(field), title, ...aliases]),
    ...samplerRowColumns.flatMap(({ field, title, aliases }) => [samplerColumnId(field), title, ...aliases]),
  ].map(normalizeHeader);
  const recognized = normalized.map((label) => {
    const unqualified = label.replace(/\s*\([^)]*\)$/u, '').trim();
    return labels.has(label) || labels.has(unqualified) || accessoryHeaders.includes(unqualified);
  });
  if (!recognized.some(Boolean)) return undefined;
  const used = new Set<string>();
  const mapping = normalized.map((label) => {
    if (!label) return undefined;
    const matches = labels.get(label);
    if (matches?.size !== 1) return null;
    const [col] = matches;
    if (!col || used.has(col.id)) return null;
    used.add(col.id);
    return col;
  });
  return { mapping, recognized };
}

function validValue(raw: string, column: PasteColumn, concentrationRequired: boolean): { value?: string; reason?: string } {
  const value = raw.trim();
  if (column.sipper) {
    const parsed = sipperPasteValue(raw);
    return parsed === undefined ? { reason: i18n.t('methods:samplePaste.invalidSipperValue') } : { value: parsed };
  }
  const samplerField = samplerRowField(column.id);
  if (samplerField && column.sampler) {
    const parsed = samplerPasteValue(samplerField, raw, column.sampler);
    return parsed === undefined ? { reason: i18n.t('methods:samplePaste.invalidSamplerValue') } : { value: parsed };
  }
  if (column.id === SAMPLE_TEMPERATURE) {
    const temperature = sampleTargetValue(value);
    return temperature === undefined ? { reason: i18n.t('methods:samplePaste.invalidTemperatureValue') } : { value: temperature ?? '' };
  }
  if (value.length > column.maxLength || value.includes('\u0000')) return { reason: i18n.t('methods:samplePaste.tooLongOrInvalid') };
  if (!value && (column.required || concentrationRequired)) return { reason: i18n.t('methods:samplePaste.requiredEmpty') };
  if (!value) return { value };
  if (column.choices) {
    const exact = column.choices.includes(value) ? value : undefined;
    const matches = column.choices.filter((choice) => choice.toLowerCase() === value.toLowerCase());
    if (!exact && matches.length !== 1) return { reason: i18n.t('methods:samplePaste.invalidChoice') };
    return { value: exact ?? matches[0] };
  }
  if (column.numeric) {
    const number = parseNumberDraft(value.replace(/\.(?=[eE]|$)/u, '.0'), { allowScientificNotation: true });
    if (column.overrideField && (Number(value) <= 0 || (column.unit === 'mL' && Number(value) > 999999.99)))
      return { reason: i18n.t('methods:samplePaste.invalidNumber') };
    if (number.status !== 'valid' || number.decimal.order > 28 ||
        (number.decimal.order === 28 && number.decimal.digits.padEnd(29, '0') > '79228162514264337593543950335'))
      return { reason: i18n.t('methods:samplePaste.invalidNumber') };
  }
  return { value };
}

type AcceptedCell = { sourceRow: number; sourceColumn: number; column: PasteColumn; value: string };

export function planSamplePaste(
  template: SampleTemplate, raw: string, columns: PasteColumn[], anchor: SamplePasteAnchor = {},
  makeId: () => string = () => crypto.randomUUID(),
  { interpretSampleIdentityAsData = false, methodType }: { interpretSampleIdentityAsData?: boolean; methodType?: string } = {},
): SamplePasteResult {
  const result: SamplePasteResult = { template, issues: [], editedCells: 0, addedRows: 0 };
  const parsed = parseSampleClipboard(raw);
  if (parsed.error !== undefined) return { ...result, fatal: parsed.error };
  const table = parsed.rows;
  if (!table.length) return result;

  const start = anchor.rowId ? template.rows.findIndex((row) => row.id === anchor.rowId) : template.rows.length;
  if (start < 0) return { ...result, fatal: i18n.t('methods:samplePaste.anchorMissing') };
  const visibleColumns = projectSampleColumns(columns, template.display);
  const focusedColumn = visibleColumns.findIndex(({ id }) => id === anchor.columnId);
  const inferredHeader = table.length > 1 ? mapHeaders(table[0]!, columns) : undefined;
  const headers = inferredHeader?.mapping;
  const badHeader = headers?.findIndex((column) => column === null || (column && !visibleColumns.includes(column))) ?? -1;
  const nameColumn = visibleColumns[focusedColumn];
  const typeColumn = visibleColumns[focusedColumn + 1];
  // A literal sample named "Factor" collides with the real header. Require the
  // proven two-column shape and an exact anchor before offering an explicit retry.
  const canRetry = badHeader === 1 && headers?.length === 2 && table[0]?.[0] === 'Factor' &&
    headers[0]?.id === 'factor' && inferredHeader?.recognized[1] === false && !!anchor.rowId &&
    nameColumn?.id === 'sampleId' && typeColumn?.id === 'type' && table.length <= SAMPLE_PASTE_MAX_ROWS &&
    table.every(([name, type, ...extra]) => name !== undefined && type !== undefined && extra.length === 0 &&
      validValue(name, nameColumn, false).value !== undefined && validValue(type, typeColumn, false).value !== undefined);
  if (interpretSampleIdentityAsData && !canRetry)
    return { ...result, fatal: i18n.t('methods:samplePaste.cannotRetryIdentity') };
  if (badHeader >= 0 && !interpretSampleIdentityAsData)
    return { ...result, fatal: i18n.t('methods:samplePaste.unknownHeader', { column: badHeader + 1 }),
      ...(canRetry ? { canRetrySampleIdentityAsData: true } : {}) };
  const mapping = interpretSampleIdentityAsData ? undefined : headers;
  if (!mapping && anchor.columnId && anchor.columnId !== 'sequence' && focusedColumn < 0)
    return { ...result, fatal: i18n.t('methods:samplePaste.anchorColumnMissing') };
  const offset = Math.max(0, focusedColumn);

  const rows = [...template.rows];
  const groupMembers = new Map<string, number[]>();
  const nameOwners = new Map<string, Set<string>>();
  const groupEdits = new Map<string, string>();
  function addName(name: string, group: string) {
    const key = name.trim();
    const owners = nameOwners.get(key);
    if (owners) owners.add(group);
    else nameOwners.set(key, new Set([group]));
  }

  for (const [index, row] of rows.entries()) {
    const group = sampleGroupId(row);
    const members = groupMembers.get(group);
    if (members) members.push(index);
    else groupMembers.set(group, [index]);
    addName(row.sampleId, group);
  }

  let next = 1;
  function defaultName() {
    while (nameOwners.get(`Sample_${next}`)?.size) next++;
    return `Sample_${next++}`;
  }

  function issue(sourceRow: number, sourceColumn: number, reason: string, row?: SampleRow, column?: PasteColumn) {
    result.issues.push({
      sourceRow, sourceColumn, reason, rowId: row?.id, columnId: column?.id,
      label: column?.title ?? i18n.t('methods:samplePaste.columnLabel', { column: sourceColumn }),
    });
  }

  const first = mapping ? 1 : 0;
  if (table.length - first > SAMPLE_PASTE_MAX_ROWS)
    return { ...result, fatal: i18n.t('methods:samplePaste.maxRowsError') };
  const existing = rows.length;
  for (let r = first; r < table.length; r++) {
    const values = table[r]!;
    if (values.every((value) => !value.trim())) continue;
    const target = start + r - first;
    const idRow = target < existing ? rows[target] : undefined;
    const accepted: AcceptedCell[] = [];
    const firstIssue = result.issues.length;
    let rejectedPlacement = false;
    const rawTypeIndex = values.findIndex((_, index) => (mapping ? mapping[index] : visibleColumns[offset + index])?.id === 'type');
    const intendedType = rawTypeIndex >= 0 ? values[rawTypeIndex]?.trim().toLowerCase() : idRow?.type.toLowerCase();

    for (const [c, rawValue] of values.entries()) {
      const column = mapping ? mapping[c] : visibleColumns[offset + c];
      if (!column || (column.preparation && !column.overrideField) || (column.id === 'concentration' && isDerivedPreparation(template.preparationMode))) {
        if (rawValue.trim()) issue(r + 1, c + 1, i18n.t('methods:samplePaste.noEditableColumn'), idRow);
        continue;
      }
      const candidate = validValue(rawValue, column,
        column.id === 'concentration' && (intendedType === 'standard' || intendedType === 'control'));
      if (candidate.value === undefined) {
        if (column.id === 'cell') {
          rejectedPlacement = true;
          issue(r + 1, c + 1, i18n.t('methods:samplePaste.invalidCellRow'), idRow, column);
        } else if (column.sipper) {
          rejectedPlacement = true;
          issue(r + 1, c + 1, i18n.t('methods:samplePaste.invalidSipperRow'), idRow, column);
        } else if (column.sampler) {
          rejectedPlacement = true;
          issue(r + 1, c + 1, i18n.t('methods:samplePaste.invalidSamplerRow'), idRow, column);
        } else if (column.id === SAMPLE_TEMPERATURE) {
          rejectedPlacement = true;
          issue(r + 1, c + 1, i18n.t('methods:samplePaste.invalidTemperatureRow'), idRow, column);
        } else issue(r + 1, c + 1, candidate.reason ?? i18n.t('methods:samplePaste.invalidValue'), idRow, column);
      } else accepted.push({ sourceRow: r + 1, sourceColumn: c + 1, column, value: candidate.value });
    }
    if (rejectedPlacement || !accepted.length) continue;

    let row: SampleRow = idRow ?? {
      id: '', groupId: null, sampleId: '', type: 'Sample',
      description: '', comments: '', concentration: null, factor: '1', values: {},
    };
    let group = sampleGroupId(row);
    let members = groupMembers.get(group) ?? [];
    const type = accepted.find(({ column }) => column.id === 'type');
    const isDetaching = !!idRow && members.length > 1 && !!type && type.value !== row.type && !isRepeatable(type.value);
    if (isDetaching) {
      groupMembers.set(group, members.filter((index) => index !== target));
      group = makeId();
      members = [target];
      row = { ...row, groupId: group, sampleId: defaultName() };
      addName(row.sampleId, group);
    }

    let changed = 0;
    for (const edit of accepted) {
      const { column, value, sourceRow, sourceColumn } = edit;
      const key = column.id;
      if (key === 'sampleId' || key === 'type') {
        const groupKey = `${group}:${key}`;
        const previous = groupEdits.get(groupKey);
        if (idRow && members.length > 1 && previous !== undefined && value !== previous) {
          issue(sourceRow, sourceColumn, i18n.t('methods:samplePaste.conflictingGroupIdentity'), idRow, column);
          continue;
        }
        if (value === row[key]) {
          if (idRow && members.length > 1) groupEdits.set(groupKey, value);
          continue;
        }
        if (key === 'sampleId') {
          if ([...nameOwners.get(value) ?? []].some((owner) => owner !== group)) {
            issue(sourceRow, sourceColumn, i18n.t('methods:samplePaste.duplicateGroupName'), idRow, column);
            continue;
          }
          nameOwners.get(row.sampleId.trim())?.delete(group);
          addName(value, group);
        }
        if (idRow && members.length > 1) {
          groupEdits.set(groupKey, value);
          for (const index of members) {
            if (index !== target) rows[index] = { ...rows[index]!, [key]: value };
          }
        }
        row = { ...row, [key]: value };
      } else if (key === 'cell') {
        if (row.cell === Number(value)) continue;
        row = { ...row, cell: Number(value) };
      } else if (key === SAMPLE_TEMPERATURE) {
        if ((row.targetTemperatureCOverride ?? '') === value) continue;
        row = { ...row, targetTemperatureCOverride: value || null };
      } else if (column.sipper) {
        const field = sipperRowField(key);
        if (!field || sampleSipperValue(row, field) === value) continue;
        row = { ...row, sipper: withSipperRowValue(row, field, value) };
      } else if (column.sampler) {
        const field = samplerRowField(key);
        if (!field || sampleSamplerValue(row, field) === value) continue;
        row = { ...row, autoSampler: withSamplerRowValue(row, field, value) };
      } else if (column.overrideField) {
        if ((row.preparationOverrides?.[column.overrideField] ?? '') === value) continue;
        row = { ...row, preparationOverrides: withPreparationOverride(row, column.overrideField, value) };
      } else if (column.custom) {
        if ((row.values[key] ?? '') === value) continue;
        row = { ...row, values: { ...row.values, [key]: value || null } };
      } else if (key === 'description' || key === 'comments' || key === 'concentration' || key === 'factor') {
        if ((row[key] ?? '') === value) continue;
        row = { ...row, [key]: key === 'concentration' || key === 'factor' ? value || null : value };
      }
      changed++;
    }

    if (idRow && !changed && !isDetaching) continue;
    if (!idRow) {
      if (!changed && !accepted.some(({ value }) => value)) continue;
      const id = makeId();
      if (!row.sampleId) row = { ...row, sampleId: defaultName() };
      else nameOwners.get(row.sampleId)?.delete('');
      row = { ...row, id };
      addName(row.sampleId, id);
      rows.push(row);
      for (let index = firstIssue; index < result.issues.length; index++) {
        const item = result.issues[index]!;
        if (item.columnId) item.rowId = id;
      }
      result.addedRows++;
    } else rows[target] = row;
    result.editedCells += changed;
    result.lastRowId = row.id;
  }

  if (result.lastRowId) {
    const expanded = expandConfiguredSampleGroups(template, rows, methodType, makeId);
    if (!expanded) return { template, issues: [], editedCells: 0, addedRows: 0, fatal: i18n.t('methods:samplePaste.expandReplicatesFailed') };
    result.template = { ...template, rows: expanded };
    result.addedRows += expanded.length - rows.length;
  }
  return result;
}
