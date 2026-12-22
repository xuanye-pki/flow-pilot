import { sipperColumnId, sipperPasteValue, sipperRowColumns, sipperRowField, sampleSipperValue, withSipperRowValue } from './methodFluidics';
import { projectSampleColumns } from './sampleTableDisplay';
import { samplerColumnId, samplerPasteValue, samplerRowColumns, samplerRowField, sampleSamplerValue, withSamplerRowValue, type SamplerLayout } from './methodAutoSampler';
import { sampleTargetValue, SAMPLE_TEMPERATURE } from './methodTemperature';
import { parseNumberDraft } from '../../shared/ui/inputs/numberDraft';
import { isRepeatable, expandConfiguredSampleGroups, SAMPLE_TYPES, sampleGroupId, type SampleRow, type SampleTemplate } from './methodSampleTemplate';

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
const CELL_SLOT_TITLE = '池架槽位';

const SAMPLE_TARGET_TITLE = '样品目标温度';
const SAMPLE_TARGET_ALIASES = ['Target Temperature', 'Target Temperature C'];

export interface PasteColumn {
  id: string;
  title: string;
  aliases?: string[];
  unit?: string | null;
  custom?: boolean;
  numeric?: boolean;
  required?: boolean;
  choices?: readonly string[];
  sipper?: boolean;
  sampler?: SamplerLayout;
  maxLength: number;
}

export function samplePasteColumns(template: SampleTemplate, quantified: boolean, factorVisible: boolean, cellSlots?: readonly number[], targetTemperature?: number | null, autoSampler?: SamplerLayout, sipper = false): PasteColumn[] {
  return [
    { id: 'sampleId', title: '样品名称', aliases: ['Sample ID', 'Sample Name'], required: true, maxLength: 160 },
    ...(cellSlots ? [{ id: 'cell', title: CELL_SLOT_TITLE, aliases: CELL_SLOT_HEADERS,
      choices: cellSlots.map(String), required: true, maxLength: 2 }] : []),
    ...(targetTemperature !== undefined ? [{ id: SAMPLE_TEMPERATURE, title: SAMPLE_TARGET_TITLE,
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
    { id: 'type', title: '类型', aliases: ['Type', 'Sample Type', '样品类型'], required: true, choices: SAMPLE_TYPES, maxLength: 20 },
    { id: 'description', title: '说明', aliases: ['Description', '样品说明'], maxLength: 1000 },
    ...(quantified ? [{ id: 'concentration', title: '浓度', aliases: ['Concentration'], numeric: true, maxLength: 64 }] : []),
    ...(factorVisible ? [{ id: 'factor', title: '因子', aliases: ['Factor'], numeric: true, required: true, maxLength: 64 }] : []),
    { id: 'comments', title: '备注', aliases: ['Comments'], maxLength: 1000 },
    ...template.columns.map((column, index) => ({
      id: column.id, title: column.name || `未命名列 ${index + 1}`, custom: true,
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
  if (raw.length > SAMPLE_PASTE_MAX_CHARS) return { error: '一次粘贴最多支持 2 Mi 个字符。' };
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
      if (!finishCell()) return { error: '一次粘贴最多支持 100,000 个单元格。' };
      if (newline) {
        if (ch === '\r' && text[i + 1] === '\n') i++;
        rows.push(row);
        row = [];
      }
    } else if (closedQuote || (ch === '"' && cell.length > 0)) {
      return { error: `粘贴第 ${rows.length + 1} 行、第 ${row.length + 1} 列的引号格式无效。` };
    } else if (ch === '"') quoted = true;
    else cell += ch;
  }

  if (quoted) return { error: `粘贴第 ${rows.length + 1} 行、第 ${row.length + 1} 列的引号未闭合。` };
  if (cell.length || closedQuote || row.length) {
    if (!finishCell()) return { error: '一次粘贴最多支持 100,000 个单元格。' };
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
    CELL_SLOT_TITLE, ...CELL_SLOT_HEADERS, SAMPLE_TEMPERATURE, SAMPLE_TARGET_TITLE, ...SAMPLE_TARGET_ALIASES,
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
    return parsed === undefined ? { reason: 'Sipper 时间须使用方法默认值，或 0 至 9999 s。' } : { value: parsed };
  }
  const samplerField = samplerRowField(column.id);
  if (samplerField && column.sampler) {
    const parsed = samplerPasteValue(samplerField, raw, column.sampler);
    return parsed === undefined ? { reason: '自动进样器的值与托盘、归位选项或有效范围不符。' } : { value: parsed };
  }
  if (column.id === SAMPLE_TEMPERATURE) {
    const temperature = sampleTargetValue(value);
    return temperature === undefined ? { reason: '目标温度应为默认值，或 −5 至 100 °C。' } : { value: temperature ?? '' };
  }
  if (value.length > column.maxLength || value.includes('\u0000')) return { reason: '值过长或含无效字符。' };
  if (!value && (column.required || concentrationRequired)) return { reason: '此列不能为空。' };
  if (!value) return { value };
  if (column.choices) {
    const exact = column.choices.includes(value) ? value : undefined;
    const matches = column.choices.filter((choice) => choice.toLowerCase() === value.toLowerCase());
    if (!exact && matches.length !== 1) return { reason: '请选择此列定义的选项。' };
    return { value: exact ?? matches[0] };
  }
  if (column.numeric) {
    const number = parseNumberDraft(value.replace(/\.(?=[eE]|$)/u, '.0'), { allowScientificNotation: true });
    if (number.status !== 'valid' || number.decimal.order > 28 ||
        (number.decimal.order === 28 && number.decimal.digits.padEnd(29, '0') > '79228162514264337593543950335'))
      return { reason: '请输入有效数值。' };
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
  if (start < 0) return { ...result, fatal: '原目标样品行已不在表格中，请重新定位后粘贴。' };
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
    return { ...result, fatal: '无法从当前行按样品名称和类型粘贴，请重新定位后粘贴。' };
  if (badHeader >= 0 && !interpretSampleIdentityAsData)
    return { ...result, fatal: `第 ${badHeader + 1} 列的表头未知、已隐藏、重复或有歧义，请使用可见列的唯一名称后再粘贴。`,
      ...(canRetry ? { canRetrySampleIdentityAsData: true } : {}) };
  const mapping = interpretSampleIdentityAsData ? undefined : headers;
  if (!mapping && anchor.columnId && anchor.columnId !== 'sequence' && focusedColumn < 0)
    return { ...result, fatal: '原目标列已移除或隐藏。请重新选择目标单元格，或使用明确的表头。' };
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
      label: column?.title ?? `第 ${sourceColumn} 列`,
    });
  }

  const first = mapping ? 1 : 0;
  if (table.length - first > SAMPLE_PASTE_MAX_ROWS)
    return { ...result, fatal: '一次粘贴最多支持 10,000 个数据行。' };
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
      if (!column) {
        if (rawValue.trim()) issue(r + 1, c + 1, '没有对应的可编辑列。', idRow);
        continue;
      }
      const candidate = validValue(rawValue, column,
        column.id === 'concentration' && (intendedType === 'standard' || intendedType === 'control'));
      if (candidate.value === undefined) {
        if (column.id === 'cell') {
          rejectedPlacement = true;
          issue(r + 1, c + 1, '槽位无效，未粘贴此行。请选择已启用的槽位。', idRow, column);
        } else if (column.sipper) {
          rejectedPlacement = true;
          issue(r + 1, c + 1, 'Sipper 时间无效，未粘贴此行。', idRow, column);
        } else if (column.sampler) {
          rejectedPlacement = true;
          issue(r + 1, c + 1, '自动进样器设置无效，未粘贴此行。', idRow, column);
        } else if (column.id === SAMPLE_TEMPERATURE) {
          rejectedPlacement = true;
          issue(r + 1, c + 1, '目标温度无效，未粘贴此行。请输入默认值或 −5 至 100 °C。', idRow, column);
        } else issue(r + 1, c + 1, candidate.reason ?? '值无效。', idRow, column);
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
          issue(sourceRow, sourceColumn, '同一重复组不能粘贴互相冲突的名称或类型。', idRow, column);
          continue;
        }
        if (value === row[key]) {
          if (idRow && members.length > 1) groupEdits.set(groupKey, value);
          continue;
        }
        if (key === 'sampleId') {
          if ([...nameOwners.get(value) ?? []].some((owner) => owner !== group)) {
            issue(sourceRow, sourceColumn, '不同样品组不能使用相同的名称。', idRow, column);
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
    if (!expanded) return { template, issues: [], editedCells: 0, addedRows: 0, fatal: '无法生成重复样品行，未应用此次粘贴。' };
    result.template = { ...template, rows: expanded };
    result.addedRows += expanded.length - rows.length;
  }
  return result;
}
