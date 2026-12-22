import { useEffect, useMemo, useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Chip from '@mui/material/Chip';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableContainer from '@mui/material/TableContainer';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import Typography from '@mui/material/Typography';
import { alpha } from '@mui/material/styles';
import MergeTypeOutlinedIcon from '@mui/icons-material/MergeTypeOutlined';
import ShieldOutlinedIcon from '@mui/icons-material/ShieldOutlined';
import { typography } from '../../shared/tokens/designTokens';
import { compareNumberDrafts, shiftDecimal } from '../../shared/ui/inputs/numberDraft';
import { exactCalibrationNumber, validCalibrationLimit, type CalibrationFields, type CalibrationLimitInput } from './calibrationDraft';
import type { Lambda35PeakCapabilities } from './methodApi';
import type { SamplerValue } from './methodAutoSampler';
import type { SipperValue } from './methodFluidics';
import type { TemperatureField } from './methodTemperature';
import { cyclePaths, parseCycleDraft } from './scanCycleDraft';
import { samplePasteColumns } from './methodSamplePaste';
import { EMPTY_SAMPLE_TEMPLATE, isQuant } from './methodSampleTemplate';
import { configurableSampleColumn, projectSampleColumns, requiredDisplayColumn } from './sampleTableDisplay';
import { fieldsFromDetail, type MethodFormFields, type MethodVersionConflict, type EditableMethodDetail } from './methodEditorStore';

interface ConflictComparisonRow {
  key: string;
  label: string;
  baseValue: string;
  serverValue: string;
  workingValue: string;
  serverChanged: boolean;
  workingChanged: boolean;
  hasDiff: boolean;
  numeric?: boolean;
}

function formatOptionalText(value: string): string {
  const trimmed = value.trim();
  return trimmed ? trimmed : '—';
}

function formatWavelengthValue(raw: string): string {
  if (!raw.trim()) return '—';
  const exact = shiftDecimal(raw, 0);
  return exact === null ? raw : `${exact} nm`;
}

function formatSpeedValue(code: number, capabilities: Lambda35PeakCapabilities): string {
  return capabilities.speeds.find((item) => item.code === code)?.label ?? `速度码 ${code}`;
}

function formatMeasurementMode(mode: string, capabilities: Lambda35PeakCapabilities): string {
  return capabilities.measurementModes.find((item) => item.value === mode)?.label ?? mode;
}

function formatSlitValue(slitNm: number): string {
  return `${slitNm} nm`;
}

function formatScanCycle(fields: MethodFormFields): string {
  const { multiple, timed, issues, settings } = parseCycleDraft(fields);
  if (issues.some(issue => issue.field === cyclePaths.count))
    return `扫描次数：${fields.cycleCountInput || '未填写'}（无效）`;
  if (!multiple) return '1 次（单次扫描）';
  const count = Number(fields.cycleCountInput);
  if (!timed) return `${count} 次 · 连续扫描`;
  const invalid = issues.some(issue => issue.field === cyclePaths.interval);
  const raw = fields.cycleIntervalInput;
  const stored = String(settings?.interval ?? raw);
  const interval = invalid ? raw || '未填写' : shiftDecimal(stored, 0) ?? stored;
  return `${count} 次 · 定时间隔 · ${interval} ${fields.cycleUnit}${invalid ? '（无效）' : ''}`;
}

function formatLampState(enabled: boolean): string {
  return enabled ? '启用' : '停用';
}

function formatLampSwitchValue(fields: MethodFormFields): string {
  const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
  const trimmed = fields.lampSwitchWavelengthInput.trim();
  if (!dualLamp) {
    return trimmed ? `${trimmed} nm（单灯不生效）` : '单灯模式下不生效';
  }
  return trimmed ? `${trimmed} nm` : '未填写';
}

function readSipperDraftValue(fields: MethodFormFields, field: SipperValue): string | undefined {
  const stored = fields.accessories?.sipper?.[field];
  return fields.sipperDrafts?.[field] ?? fields.sipperDecimalText?.[field] ?? (stored == null ? undefined : String(stored));
}

function readSamplerDraftValue(fields: MethodFormFields, field: SamplerValue): string | undefined {
  const stored = fields.accessories?.legacyAutoSampler?.[field];
  return fields.samplerDraftInputs?.[field] ?? fields.autoSamplerDecimalText?.[field] ?? (stored == null ? undefined : String(stored));
}

function readPeltierDraftValue(fields: MethodFormFields, field: TemperatureField): string | undefined {
  const peltier = fields.accessories?.peltier;
  const correction = peltier?.ptck?.correction;
  let stored: number | null | undefined;
  switch (field) {
    case 'targetTemperatureC': stored = peltier?.targetTemperatureC; break;
    case 'ptck.errorRangeC': stored = peltier?.ptck?.errorRangeC; break;
    case 'ptck.correction.startC': stored = correction?.startC; break;
    case 'ptck.correction.endC': stored = correction?.endC; break;
    case 'ptck.correction.intervalC': stored = correction?.intervalC; break;
    case 'ptck.correction.errorRangeC': stored = correction?.errorRangeC; break;
    case 'ptck.correction.rateCPerMin': stored = correction?.rateCPerMin; break;
    case 'ptck.correction.holdMinutes': stored = correction?.holdMinutes; break;
    case 'ptck.correction.waitMinutes': stored = correction?.waitMinutes; break;
  }
  return fields.temperatureDraftInputs?.[field] ?? fields.temperatureDecimalInputs?.[field] ?? (stored == null ? undefined : String(stored));
}

function sameNumericDraft(left: string | undefined, right: string | undefined): boolean {
  return left === right || (left !== undefined && right !== undefined
    && compareNumberDrafts(left, right, { allowScientificNotation: true }) === 0);
}

function formatAccessoryDraft(value: string | undefined): string {
  return value === undefined ? '—' : value === '' ? '未填写' : value;
}

function sameAccessoryValue(left: unknown, right: unknown): boolean {
  const normLeft = left ?? undefined;
  const normRight = right ?? undefined;
  if (Array.isArray(normLeft) && Array.isArray(normRight)) {
    return normLeft.length === normRight.length && normLeft.every((entry, index) => Object.is(entry, normRight[index]));
  }
  return Object.is(normLeft, normRight);
}

function accessoryComparisonRows(versions: [MethodFormFields, MethodFormFields, MethodFormFields]): ConflictComparisonRow[] {
  const rows: ConflictComparisonRow[] = [];
  const addValue = (key: string, label: string, select: (f: MethodFormFields) => unknown, numeric = false) => {
    const [base, server, working] = versions.map(select) as [unknown, unknown, unknown];
    const serverChanged = !sameAccessoryValue(server, base);
    const workingChanged = !sameAccessoryValue(working, base);
    if (!serverChanged && !workingChanged) return;
    rows.push({
      key, label, numeric,
      baseValue: displayValue(base), serverValue: displayValue(server), workingValue: displayValue(working),
      serverChanged, workingChanged, hasDiff: true,
    });
  };
  const addDraft = (key: string, label: string, select: (f: MethodFormFields) => string | undefined, alwaysEmit = false) => {
    const [base, server, working] = versions.map(select) as [string | undefined, string | undefined, string | undefined];
    if (base === undefined && server === undefined && working === undefined) return;
    const serverChanged = !sameNumericDraft(server, base);
    const workingChanged = !sameNumericDraft(working, base);
    if (!alwaysEmit && !serverChanged && !workingChanged) return;
    rows.push({
      key, label, numeric: true,
      baseValue: formatAccessoryDraft(base), serverValue: formatAccessoryDraft(server), workingValue: formatAccessoryDraft(working),
      serverChanged, workingChanged, hasDiff: serverChanged || workingChanged,
    });
  };

  addValue('accessories.linearCellChanger.enabled', 'Cell Changer · 启用', f => f.accessories?.linearCellChanger?.enabled);
  addValue('accessories.linearCellChanger.slotCount', 'Cell Changer · 槽位数', f => f.accessories?.linearCellChanger?.slotCount, true);
  addValue('accessories.linearCellChanger.enabledSlots', 'Cell Changer · 启用槽位', f => f.accessories?.linearCellChanger?.enabledSlots);
  addValue('accessories.linearCellChanger.autozeroEveryCell', 'Cell Changer · 逐槽调零', f => f.accessories?.linearCellChanger?.autozeroEveryCell);
  addValue('accessories.linearCellChanger.autozeroCell', 'Cell Changer · 调零槽位', f => f.accessories?.linearCellChanger?.autozeroCell, true);
  addValue('accessories.linearCellChanger.description', 'Cell Changer · 说明', f => f.accessories?.linearCellChanger?.description);

  addValue('accessories.legacyAutoSampler.enabled', 'AutoSampler · 启用', f => f.accessories?.legacyAutoSampler?.enabled);
  addValue('accessories.legacyAutoSampler.model', 'AutoSampler · 型号', f => f.accessories?.legacyAutoSampler?.model);
  addValue('accessories.legacyAutoSampler.trayPositions', 'AutoSampler · 托盘位数', f => f.accessories?.legacyAutoSampler?.trayPositions, true);
  addValue('accessories.legacyAutoSampler.autozeroPosition', 'AutoSampler · 调零位置', f => f.accessories?.legacyAutoSampler?.autozeroPosition, true);
  addDraft('accessories.legacyAutoSampler.probeDepthMm', 'AutoSampler · 进样针深度 (mm)', f => readSamplerDraftValue(f, 'probeDepthMm'));
  addValue('accessories.legacyAutoSampler.flush', 'AutoSampler · 进样后冲洗', f => f.accessories?.legacyAutoSampler?.flush);
  addDraft('accessories.legacyAutoSampler.fillSeconds', 'AutoSampler · 吸样时间 (s)', f => readSamplerDraftValue(f, 'fillSeconds'));
  addDraft('accessories.legacyAutoSampler.purgeSeconds', 'AutoSampler · 冲洗/归位时间 (s)', f => readSamplerDraftValue(f, 'purgeSeconds'));
  addDraft('accessories.legacyAutoSampler.delaySeconds', 'AutoSampler · 延迟时间 (s)', f => readSamplerDraftValue(f, 'delaySeconds'));
  addValue('accessories.legacyAutoSampler.description', 'AutoSampler · 说明', f => f.accessories?.legacyAutoSampler?.description);

  addValue('accessories.peltier.enabled', 'Peltier · 启用', f => f.accessories?.peltier?.enabled);
  addValue('accessories.peltier.kind', 'Peltier · 控制器类型', f => f.accessories?.peltier?.kind);
  addDraft('accessories.peltier.targetTemperatureC', 'Peltier · 目标温度 (°C)', f => readPeltierDraftValue(f, 'targetTemperatureC'));
  addValue('accessories.peltier.description', 'Peltier · 说明', f => f.accessories?.peltier?.description);
  addValue('accessories.peltier.routine.temperatureControl', 'Peltier · 常规温控', f => f.accessories?.peltier?.routine?.temperatureControl);
  addValue('accessories.peltier.routine.externalProbe', 'Peltier · 常规外部探头', f => f.accessories?.peltier?.routine?.externalProbe);
  addDraft('accessories.peltier.ptck.errorRangeC', 'Peltier · PTCK 容差 (°C)', f => readPeltierDraftValue(f, 'ptck.errorRangeC'));
  addValue('accessories.peltier.ptck.monitor', 'Peltier · PTCK 监测', f => f.accessories?.peltier?.ptck?.monitor);
  addValue('accessories.peltier.ptck.displayBlock', 'Peltier · PTCK 显示温控块', f => f.accessories?.peltier?.ptck?.displayBlock);
  addValue('accessories.peltier.ptck.displayProbe1', 'Peltier · PTCK 显示探头 1', f => f.accessories?.peltier?.ptck?.displayProbe1);
  addValue('accessories.peltier.ptck.displayProbe2', 'Peltier · PTCK 显示探头 2', f => f.accessories?.peltier?.ptck?.displayProbe2);
  addValue('accessories.peltier.ptck.predicted', 'Peltier · PTCK 预测模式', f => f.accessories?.peltier?.ptck?.predicted);
  addDraft('accessories.peltier.ptck.correction.startC', 'Peltier · 校准起始温度 (°C)', f => readPeltierDraftValue(f, 'ptck.correction.startC'));
  addDraft('accessories.peltier.ptck.correction.endC', 'Peltier · 校准结束温度 (°C)', f => readPeltierDraftValue(f, 'ptck.correction.endC'));
  addDraft('accessories.peltier.ptck.correction.intervalC', 'Peltier · 校准间隔温度 (°C)', f => readPeltierDraftValue(f, 'ptck.correction.intervalC'));
  addDraft('accessories.peltier.ptck.correction.errorRangeC', 'Peltier · 校准容差 (°C)', f => readPeltierDraftValue(f, 'ptck.correction.errorRangeC'));
  addValue('accessories.peltier.ptck.correction.probe', 'Peltier · 校准探头', f => f.accessories?.peltier?.ptck?.correction?.probe);
  addValue('accessories.peltier.ptck.correction.precise', 'Peltier · 校准精确模式', f => f.accessories?.peltier?.ptck?.correction?.precise);
  addDraft('accessories.peltier.ptck.correction.rateCPerMin', 'Peltier · 校准升温速率 (°C/min)', f => readPeltierDraftValue(f, 'ptck.correction.rateCPerMin'));
  addDraft('accessories.peltier.ptck.correction.holdMinutes', 'Peltier · 校准保持时间 (min)', f => readPeltierDraftValue(f, 'ptck.correction.holdMinutes'));
  addDraft('accessories.peltier.ptck.correction.waitMinutes', 'Peltier · 校准等待时间 (min)', f => readPeltierDraftValue(f, 'ptck.correction.waitMinutes'));

  addValue('accessories.sipper.enabled', 'Sipper · 启用', f => f.accessories?.sipper?.enabled);
  addValue('accessories.sipper.flush', 'Sipper · 进样后冲洗', f => f.accessories?.sipper?.flush);
  addValue('accessories.sipper.promptBeforeFlushing', 'Sipper · 冲洗前提示', f => f.accessories?.sipper?.promptBeforeFlushing);
  addDraft('accessories.sipper.fillSeconds', 'Sipper · 吸样时间 (s)', f => readSipperDraftValue(f, 'fillSeconds'));
  addDraft('accessories.sipper.purgeSeconds', 'Sipper · 冲洗/归位时间 (s)', f => readSipperDraftValue(f, 'purgeSeconds'));
  addDraft('accessories.sipper.delaySeconds', 'Sipper · 延迟时间 (s)', f => readSipperDraftValue(f, 'delaySeconds'));
  addDraft('accessories.sipper.pumpSpeedRpm', 'Sipper 泵速 (rpm)', f => readSipperDraftValue(f, 'pumpSpeedRpm'), true);
  addValue('accessories.sipper.description', 'Sipper · 说明', f => f.accessories?.sipper?.description);

  addValue('accessories.stirrer.enabled', 'Stirrer · 启用', f => f.accessories?.stirrer?.enabled);
  addValue('accessories.stirrer.speed', 'Stirrer · 转速', f => f.accessories?.stirrer?.speed);
  addValue('accessories.stirrer.description', 'Stirrer · 说明', f => f.accessories?.stirrer?.description);

  return rows;
}

type ConflictItem = { id: string; label: string; fields: Record<string, unknown>; defaults?: Record<string, unknown> };

function displayValue(value: unknown): string {
  if (value == null) return '—';
  if (value === '') return '（空文本）';
  if (typeof value === 'boolean') return value ? '启用' : '停用';
  if (Array.isArray(value)) return JSON.stringify(value);
  return String(value);
}

function flattenFields(record: Record<string, unknown>, parent = ''): Map<string, unknown> {
  const fields = new Map<string, unknown>();
  for (const [key, value] of Object.entries(record)) {
    const path = parent ? `${parent}.${key}` : key;
    if (value && typeof value === 'object' && !Array.isArray(value)) {
      for (const entry of flattenFields(value as Record<string, unknown>, path)) fields.set(...entry);
    } else {
      fields.set(path, value);
    }
  }
  return fields;
}

function collectionComparison(
  key: string, label: string, versions: [ConflictItem[], ConflictItem[], ConflictItem[]], compareMembership = true,
): ConflictComparisonRow[] {
  const [base, server, local] = versions.map((items) => new Map(items.map((item, index) => [item.id, { ...item, index }])));
  const ids = new Set([...base.keys(), ...server.keys(), ...local.keys()]);
  const rows: ConflictComparisonRow[] = [];
  let omittedServer = 0;
  let omittedLocal = 0;
  function add(path: string, title: string, [base, remote, local]: [unknown, unknown, unknown],
    compareServer = true, compareWorking = true) {
    const equivalent = (left: unknown, right: unknown): boolean =>
      Array.isArray(left) && Array.isArray(right)
        ? left.length === right.length && left.every((entry, index) => Object.is(entry, right[index]))
        : Object.is(left, right);
    const serverChanged = compareServer && !equivalent(remote, base);
    const workingChanged = compareWorking && !equivalent(local, base);
    const [baseValue, serverValue, workingValue] = [base, remote, local].map(displayValue) as [string, string, string];
    if (!serverChanged && !workingChanged) return;
    if (rows.length < 12) {
      rows.push({ key: `${key}.${path}`, label: `${label} · ${title}`,
        baseValue, serverValue, workingValue, serverChanged, workingChanged, hasDiff: true });
    } else {
      omittedServer += Number(serverChanged);
      omittedLocal += Number(workingChanged);
    }
  }

  // Inserting a row must not show every later row as reordered. Compare relative order of shared IDs.
  function orderChange(items: ConflictItem[], baseline: ConflictItem[]) {
    const present = new Set(items.map(({ id }) => id));
    const ordered = baseline.filter(({ id }) => present.has(id));
    const prevIds = new Set(baseline.map(({ id }) => id));
    const next = items.filter(({ id }) => prevIds.has(id));
    return ordered.some(({ id }, index) => id !== next[index]?.id);
  }
  add('order', '顺序', ['原顺序',
    orderChange(versions[1], versions[0]) ? '已重新排序' : '原顺序',
    orderChange(versions[2], versions[0]) ? '已重新排序' : '原顺序']);

  for (const id of ids) {
    const entities = [base.get(id), server.get(id), local.get(id)] as const;
    const item = entities.find((value) => value !== undefined)!;
    // The position disambiguates replicates with the same sample ID.
    const title = `${item.label} (#${item.index + 1})`;
    if (entities.some((entity) => entity === undefined)) {
      if (compareMembership) {
        add(id, title, entities.map((entity) => entity?.label ?? '—') as [string, string, string]);
        continue;
      }
    }
    const fields = entities.map((entity) => entity && flattenFields(entity.fields));
    const paths = new Set(fields.flatMap((values) => values ? [...values.keys()] : []));
    for (const path of paths) {
      // A new column appears in the schema list; show its format here only when it is not the default.
      const shouldCompare = (side: 1 | 2) => !!entities[side]
        && (!!entities[0] || !Object.is(fields[side]?.get(path), entities[side]?.defaults?.[path]));
      add(`${id}.${path}`, `${title} · ${path}`,
        fields.map((values) => values?.get(path)) as [unknown, unknown, unknown], shouldCompare(1), shouldCompare(2));
    }
  }
  if (omittedServer || omittedLocal) {
    rows.push({ key: `${key}.more`, label: `${label} · 其余字段`, baseValue: '—',
      serverValue: `${omittedServer} 项变更`, workingValue: `${omittedLocal} 项变更`,
      serverChanged: omittedServer > 0, workingChanged: omittedLocal > 0, hasDiff: true });
  }
  return rows;
}

function sampleDisplayItems(fields: MethodFormFields, methodType: string): ConflictItem[] {
  const template = fields.sampleTemplate ?? EMPTY_SAMPLE_TEMPLATE;
  const quantified = isQuant(methodType);
  // Attachment columns are not configurable in Format Table.
  const columns = samplePasteColumns(template, quantified, !quantified && methodType !== 'TimeDrive');
  const options = new Map(template.display?.columns.map(option => [option.columnId, option]));
  return projectSampleColumns(columns, template.display, true).filter(configurableSampleColumn).map(column => {
    const saved = options.get(column.id);
    const visibility = saved?.hidden && !requiredDisplayColumn(column) ? '隐藏' : '显示';
    const digits = saved?.digits;
    let precision = '';
    if (column.numeric) {
      precision = ' · 自动（原样）';
      if (digits != null && Number.isInteger(digits) && digits <= 9) {
        if (saved?.precisionMode === 'DecimalPlaces' && digits >= 0) precision = ` · ${digits} 位小数`;
        if (saved?.precisionMode === 'SignificantFigures' && digits >= 1) precision = ` · ${digits} 位有效数字`;
      }
    }
    const defaultFormat = column.numeric ? '显示 · 自动（原样）' : '显示';
    return { id: column.id, label: column.title, fields: { 配置: visibility + precision }, defaults: { 配置: defaultFormat } };
  });
}

type CalibrationValue = string | boolean | undefined;
type CalibrationValues = [CalibrationValue, CalibrationValue, CalibrationValue];

const calibrationScalars = [
  ['type', '校准类型'], ['curveType', '曲线拟合'], ['forceZero', '强制过原点'],
  ['forceRecalibration', '强制定期重校准'], ['recalDaysInput', '重校准周期 (天)', true],
  ['checkR2', '检查决定系数 (R²)'], ['r2Limit', 'R² 阈值', true],
  ['checkStandardTolerance', '检查标准容差'], ['standardTolerance', '标准容差 (%)', true],
  ['checkControlTolerance', '检查质控容差'], ['controlTolerance', '质控容差 (%)', true],
  ['allowExtrapolation', '允许外推'], ['standardLevel', '标准水平', true],
  ['factor', '校准因子', true], ['slope', '斜率', true], ['intercept', '截距', true],
] as const satisfies readonly (readonly [Exclude<keyof CalibrationFields, 'standards'>, string, true?])[];

function calibrationDeltaRow(
  key: string, label: string, values: CalibrationValues, numeric = false, limit?: CalibrationLimitInput,
): ConflictComparisonRow | undefined {
  const exact = (value: CalibrationValue) => numeric && typeof value === 'string' &&
    (!limit || validCalibrationLimit(limit, value)) ? exactCalibrationNumber(value) : null;
  const originals = values.map(exact);
  const changed = (index: 1 | 2) => values[index] !== values[0] &&
    (originals[0] == null || originals[index] == null || compareNumberDrafts(originals[0], originals[index]) !== 0);
  const serverChanged = changed(1);
  const workingChanged = changed(2);
  if (!serverChanged && !workingChanged) return undefined;
  const [base, server, working] = values;
  return { key, label, baseValue: displayValue(base), serverValue: displayValue(server), workingValue: displayValue(working),
    numeric, serverChanged, workingChanged, hasDiff: true };
}

function calibrationStandards(fields: MethodFormFields) {
  const standardRows = (fields.sampleTemplate?.rows ?? []).filter((row) => row.type === 'Standard');
  const entries = new Map((fields.calibration?.standards ?? []).map((entry) => [entry.rowId, entry]));
  const totals = new Map<string, number>();
  const seen = new Map<string, number>();
  for (const { sampleId } of standardRows) totals.set(sampleId, (totals.get(sampleId) ?? 0) + 1);
  return new Map(standardRows.map(({ id, sampleId }) => {
    const count = (seen.get(sampleId) ?? 0) + 1;
    seen.set(sampleId, count);
    const total = totals.get(sampleId) ?? 1;
    const standard = entries.get(id);
    return [id, { label: total > 1 ? `${sampleId} (${count}/${total})` : sampleId, standard }] as const;
  }));
}

function calibrationComparison(versions: [MethodFormFields, MethodFormFields, MethodFormFields]) {
  const settings = versions.map((fields) => fields.calibration);
  if (settings.every((value) => value === undefined)) return [];
  const results: ConflictComparisonRow[] = [];
  const addScalar = (row: ConflictComparisonRow | undefined) => { if (row) results.push(row); };
  addScalar(calibrationDeltaRow('calibration.present', '校准配置',
    settings.map((setting) => setting ? '已配置' : undefined) as CalibrationValues));
  for (const [key, label, numeric] of calibrationScalars) {
    const limit = key === 'recalDaysInput' || key === 'r2Limit' || key === 'standardTolerance' || key === 'controlTolerance'
      ? key : undefined;
    addScalar(calibrationDeltaRow(`calibration.${key}`, `校准 · ${label}`,
      settings.map((setting) => setting?.[key]) as CalibrationValues, numeric, limit));
  }

  // Sample identities come from each snapshot, not calibration array order, names or row indexes.
  const versionsById = versions.map(calibrationStandards);
  const ids = new Set(versionsById.flatMap((items) => [...items.keys()]));
  let shown = 0, omittedServer = 0, omittedLocal = 0;
  function addStandard(row: ConflictComparisonRow | undefined) {
    if (!row) return;
    if (shown < 12) { results.push(row); shown += 1; }
    else { omittedServer += Number(row.serverChanged); omittedLocal += Number(row.workingChanged); }
  }
  for (const id of ids) {
    const samples = versionsById.map((items) => items.get(id));
    if (samples.every((entry) => !entry?.standard)) continue;
    const label = samples.find((entry) => entry !== undefined)!.label;
    const key = `calibration.standards.${id}`;
    addStandard(calibrationDeltaRow(`${key}.response`, `校准 · ${label} · 响应`,
      samples.map((entry) => entry?.standard?.response ?? undefined) as CalibrationValues, true));
    // An absent response entry for an existing standard is not an exclusion change.
    addStandard(calibrationDeltaRow(`${key}.excluded`, `校准 · ${label} · 排除`,
      samples.map((entry) => entry?.standard?.excluded ?? false) as CalibrationValues));
  }
  if (omittedServer || omittedLocal) {
    results.push({ key: 'calibration.standards.more', label: '校准 · 其余标准字段', baseValue: '—',
      serverValue: `${omittedServer} 项变更`, workingValue: `${omittedLocal} 项变更`,
      serverChanged: omittedServer > 0, workingChanged: omittedLocal > 0, hasDiff: true });
  }
  return results;
}

export function buildConflictComparisonRows(
  localBase: EditableMethodDetail,
  serverDraft: EditableMethodDetail,
  workingFields: MethodFormFields,
  capabilities: Lambda35PeakCapabilities,
): ConflictComparisonRow[] {
  const baseFields = fieldsFromDetail(localBase);
  const serverFields = fieldsFromDetail(serverDraft);
  const isReference = localBase.configuration.methodType === 'Scan' && Boolean(localBase.configuration.referenceAcquisition);

  const specs: Array<{
    key: string;
    label: string;
    numeric?: boolean;
    format: (fields: MethodFormFields) => string;
  }> = [
    { key: 'name', label: '方法名称', format: (f: MethodFormFields) => formatOptionalText(f.name) },
    { key: 'description', label: '方法说明', format: (f: MethodFormFields) => formatOptionalText(f.description) },
    ...([baseFields, serverFields, workingFields].some(f => f.sampleTemplate?.preparationMode) ? [{
      key: 'preparationMode', label: '样品制备方式',
      format: (f: MethodFormFields) => f.sampleTemplate?.preparationMode === 'DissolvedAndDilution' ? '溶解固体加稀释' :
        f.sampleTemplate?.preparationMode === 'DissolvedSolid' ? '溶解固体' :
        f.sampleTemplate?.preparationMode === 'Concentration' ? '手工浓度（保留制备配置）' : '手工浓度',
    }] : []),
    ...([baseFields, serverFields, workingFields].some(f => f.sampleTemplate?.replicatesPerSample != null) ? [{
      key: 'replicatesPerSample', label: '每样品重复次数', numeric: true,
      format: (f: MethodFormFields) => f.sampleTemplate?.replicatesPerSample == null
        ? '—' : String(f.sampleTemplate.replicatesPerSample),
    }] : []),
    ...(localBase.configuration.methodType === 'ScanningQuant' || localBase.configuration.methodType === 'WavelengthProgram' || localBase.configuration.methodType === 'WavelengthQuant' ? [] : localBase.configuration.methodType === 'ThermalDenaturation' ? [{
      key: 'thermalWavelength', label: '采集波长', numeric: true,
      format: (f: MethodFormFields) => formatWavelengthValue(f.thermalWavelengthInput ?? ''),
    }] : localBase.configuration.methodType === 'TimeDrive' ? [
      { key: 'wavelengthNm', label: '波长 (nm)', format: (f: MethodFormFields) => f.timeDrive?.values.wavelengthNm ?? '—' },
      { key: 'durationSeconds', label: '时长 (s)', format: (f: MethodFormFields) => f.timeDrive?.values.durationSeconds ?? '—' },
      { key: 'durationDisplayUnit', label: '时长单位', format: (f: MethodFormFields) => f.timeDrive?.durationDisplayUnit ?? 's' },
      { key: 'intervalSeconds', label: '采样间隔 (s)', format: (f: MethodFormFields) => f.timeDrive?.values.intervalSeconds ?? '—' },
      { key: 'responseSeconds', label: '响应时间 (s)', format: (f: MethodFormFields) => f.timeDrive?.values.responseSeconds ?? '—' },
      { key: 'rateMode', label: '速率分析模式', format: (f: MethodFormFields) => f.timeDrive?.rateMode ?? 'None' },
      { key: 'rateEndpoint', label: '终点模式与时间', format: (f: MethodFormFields) => {
        const time = f.timeDrive;
        return time?.rateMode === 'Endpoint' ? `${time.endpointMode ?? 'Automatic'} · ${time.values['rate.endpointSeconds']}` : '—';
      } },
      { key: 'rateSlope', label: '斜率区间 (s)', format: (f: MethodFormFields) => f.timeDrive?.rateMode === 'Slope'
        ? `${f.timeDrive.values['rate.startSeconds']} → ${f.timeDrive.values['rate.endSeconds']}` : '—' },
      { key: 'rateBaseline', label: '基线区间 (s)', format: (f: MethodFormFields) => f.timeDrive &&
        (f.timeDrive.useBaseline || f.timeDrive.endpointMode === 'BaselineCorrected')
        ? `${f.timeDrive.values['rate.baselineStartSeconds']} → ${f.timeDrive.values['rate.baselineEndSeconds']}` : '—' },
      { key: 'rateEnzyme', label: '酶活性', format: (f: MethodFormFields) => f.timeDrive?.calculateEnzyme
        ? `${f.timeDrive.enzymeName} · ${f.timeDrive.enzymeUnit} · ${f.timeDrive.values['rate.enzymeFactor']}` : '—' },
      { key: 'rateSubstrate', label: '底物浓度', format: (f: MethodFormFields) => f.timeDrive?.calculateSubstrate
        ? `${f.timeDrive.substrateName} · ${f.timeDrive.substrateUnit} · ${f.timeDrive.values['rate.substrateMolarMass']} / ${f.timeDrive.values['rate.substratePathLengthCm']} / ${f.timeDrive.values['rate.substrateExtinction']}` : '—' },
    ] : [
    { key: 'startWavelengthNm', label: '起始波长', numeric: true, format: (f: MethodFormFields) => formatWavelengthValue(f.startWavelengthInput) },
    { key: 'endWavelengthNm', label: '结束波长', numeric: true, format: (f: MethodFormFields) => formatWavelengthValue(f.endWavelengthInput) },
    { key: 'intervalNm', label: '采点间隔', numeric: true, format: (f: MethodFormFields) => formatWavelengthValue(f.intervalInput) },
    { key: 'scanSpeedCode', label: '扫描速度', numeric: true, format: (f: MethodFormFields) => isReference ? `${f.scanSpeedCode} nm/min` : formatSpeedValue(f.scanSpeedCode, capabilities) },
    { key: 'measurementMode', label: '测量模式', format: (f: MethodFormFields) => formatMeasurementMode(f.measurementMode, capabilities) },
    { key: 'slitBandwidthNm', label: '狭缝带宽', numeric: true, format: (f: MethodFormFields) => formatSlitValue(f.slitBandwidthNm) },
    { key: 'uvLampEnabled', label: 'UV 灯', format: (f: MethodFormFields) => formatLampState(f.uvLampEnabled) },
    { key: 'visibleLampEnabled', label: '可见光灯', format: (f: MethodFormFields) => formatLampState(f.visibleLampEnabled) },
    { key: 'lampSwitchWavelengthNm', label: '灯切换波长', numeric: true, format: formatLampSwitchValue },
    ]),
  ];

  if (localBase.configuration.methodType === 'ScanningQuant') {
    for (const [key, label] of [
      ['startWavelengthInput', '起始波长 (nm)'], ['endWavelengthInput', '结束波长 (nm)'], ['intervalInput', '采点间隔 (nm)'],
    ] as const) specs.push({ key, label, numeric: true, format: f => formatOptionalText(f[key]) });
    for (const [key, label] of [
      ['speedInput', '扫描速度 (nm/min)'], ['componentName', '分析物名称'], ['concentrationUnit', '浓度单位'],
      ['ordinateMode', '信号类型'], ['signalStartNm', '信号起始波长'], ['signalEndNm', '信号结束波长'],
      ['baselineMode', '基线模式'], ['basePoint1Nm', '基线点 1'], ['basePoint2Nm', '基线点 2'],
    ] as const) specs.push({ key, label, format: f => formatOptionalText(f.scanningQuant?.[key] ?? '') });
  } else if (localBase.configuration.methodType === 'WavelengthQuant') {
    for (const [key, label] of [
      ['componentName', '分析物名称'], ['concentrationUnit', '浓度单位'],
      ['ordinateMode', '信号类型'], ['baselineMode', '基线模式'],
    ] as const) specs.push({ key, label, format: f => formatOptionalText(f.wavelengthQuant?.quant?.[key] ?? '') });
    const boundText = (f: MethodFormFields, id?: string | null) => {
      if (!id) return '—';
      const row = f.wavelengthRows?.find(row => row.id === id);
      return row ? `${formatWavelengthValue(row.input)} (${id})` : `引用不可用 (${id})`;
    };
    specs.push({ key: 'analyticalWavelengthId', label: '定量波长绑定',
      format: f => boundText(f, f.wavelengthQuant?.analyticalWavelengthId) });
    for (const [key, label] of [['signalEndWavelengthId', '信号结束波长绑定'],
      ['basePoint1WavelengthId', '基线点 1 绑定'], ['basePoint2WavelengthId', '基线点 2 绑定']] as const)
      specs.push({ key, label, format: f => boundText(f, f.wavelengthQuant?.quant?.[key]) });
  }
  if (localBase.configuration.methodType === 'Scan') specs.push(
    { key: 'cycles', label: '扫描周期', format: formatScanCycle },
    { key: 'use100Baseline', label: '100%T / 0A 基线', format: (f) => formatLampState(f.use100Baseline) },
    { key: 'use0Baseline', label: '0%T 基线', format: (f) => formatLampState(f.use0Baseline) },
  );
  const rows: ConflictComparisonRow[] = specs.map((spec) => {
    const baseValue = spec.format(baseFields);
    const serverValue = spec.format(serverFields);
    const workingValue = spec.format(workingFields);
    const serverChanged = serverValue !== baseValue;
    const workingChanged = workingValue !== baseValue;
    return {
      key: spec.key,
      label: spec.label,
      baseValue,
      serverValue,
      workingValue,
      serverChanged,
      workingChanged,
      hasDiff: serverChanged || workingChanged || serverValue !== workingValue,
      numeric: spec.numeric,
    };
  });
  const compareAcross = <T,>(select: (fields: MethodFormFields) => T): [T, T, T] =>
    [select(baseFields), select(serverFields), select(workingFields)];
  rows.push(...accessoryComparisonRows([baseFields, serverFields, workingFields]));
  return [
    ...(localBase.configuration.methodType === 'ScanningQuant' || localBase.configuration.methodType === 'WavelengthQuant'
      ? calibrationComparison([baseFields, serverFields, workingFields]) : []),
    ...rows,
    ...((localBase.configuration.methodType === 'WavelengthProgram' || localBase.configuration.methodType === 'WavelengthQuant')
      ? collectionComparison('wavelengthRows', '离散波长', compareAcross((f) => (f.wavelengthRows ?? [])
        .map(({ id, input }) => ({ id, label: formatWavelengthValue(input), fields: { 波长: formatWavelengthValue(input) } }))))
      : []),
    ...collectionComparison('thermalRamp', '温度阶段', compareAcross((f) => (f.thermalRows ?? [])
      .map(({ id, savedSeconds: _savedSeconds, ...fields }, index) => ({ id, label: String(index + 1), fields })))),
    ...collectionComparison('sampleColumns', '样品列', compareAcross((f) => (f.sampleTemplate?.columns ?? [])
      .map(({ id, name, ...fields }) => ({ id, label: name, fields: { name, ...fields } })))),
    // Sample-column membership is already shown by the schema comparison.
    ...collectionComparison('sampleDisplay', '列显示格式',
      compareAcross((f) => sampleDisplayItems(f, localBase.configuration.methodType)), false),
    ...collectionComparison('sampleRows', '样品行', compareAcross((f) => (f.sampleTemplate?.rows ?? [])
      .map(({ id, sampleId, ...fields }) => ({ id, label: sampleId, fields: { sampleId, ...fields } })))),
    ...(['preProcessChain', 'postProcessChain'] as const).flatMap((key) => collectionComparison(
      key, key === 'preProcessChain' ? '预处理' : '后处理',
      compareAcross((f) => (f.processing?.[key] ?? []).map(({ id, type, ...fields }) =>
        ({ id, label: type, fields: { type, ...fields } }))))),
  ];
}

export interface MethodVersionConflictDialogProps {
  open: boolean;
  conflict: MethodVersionConflict | null;
  workingFields: MethodFormFields;
  capabilities: Lambda35PeakCapabilities;
  busy: 'save' | 'validate' | 'publish' | 'reload' | 'saveAsNew' | null;
  actionError: string;
  copyUnavailable?: string;
  onCancelAndKeep: () => void;
  onConfirmReload: (reviewedVersion: number) => void;
  onSaveAsNewDraft: () => void;
  onExited?: () => void;
}

export function MethodVersionConflictDialog({
  open,
  conflict,
  workingFields,
  capabilities,
  busy,
  actionError,
  copyUnavailable,
  onCancelAndKeep,
  onConfirmReload,
  onSaveAsNewDraft,
  onExited,
}: MethodVersionConflictDialogProps) {
  const [reloadVersion, setReloadVersion] = useState<number | null>(null);
  const reloadButton = useRef<HTMLButtonElement>(null);
  const confirmingReload = reloadVersion !== null && reloadVersion === conflict?.serverDraft.draftVersion;
  const isResolving = busy === 'reload' || busy === 'saveAsNew';

  useEffect(() => {
    if (!open) {
      setReloadVersion(null);
    } else if (reloadVersion !== null && !confirmingReload && !isResolving) {
      setReloadVersion(null);
      reloadButton.current?.focus();
    }
  }, [open, reloadVersion, confirmingReload, isResolving]);

  const rows = useMemo(() => {
    if (!conflict) return [];
    return buildConflictComparisonRows(conflict.localBase, conflict.serverDraft, workingFields, capabilities);
  }, [conflict, workingFields, capabilities]);

  const changedCount = rows.filter((row) => row.hasDiff).length;

  if (!conflict) {
    return null;
  }

  const { localBase, serverDraft, operation } = conflict;
  const operationLabel = operation === 'publish' ? '发布冲突' : '保存冲突';
  const latestPublished = serverDraft.latestPublishedRevision
    ? `V${serverDraft.latestPublishedRevision.revisionNumber}`
    : '尚未发布';

  return (
    <Dialog
      open={open}
      onClose={() => { if (!isResolving) onCancelAndKeep(); }}
      fullWidth
      maxWidth={false}
      disableRestoreFocus
      aria-labelledby="method-version-conflict-title"
      slotProps={{
        paper: {
          sx: {
            maxWidth: 620,
            border: '1px solid var(--wb-rule-strong)',
          },
        },
        transition: {
          onExited,
        },
      }}
    >
      <DialogTitle
        id="method-version-conflict-title"
        sx={{ display: 'flex', alignItems: 'flex-start', gap: 1.25 }}
      >
        <MergeTypeOutlinedIcon color="error" fontSize="small" sx={{ mt: 0.35 }} />
        <Box>
          <Typography component="span" variant="h2" sx={{ display: 'block' }}>
            {operationLabel}：服务端草稿版本已更新
          </Typography>
          <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
            方法{' '}
            <Box
              component="code"
              sx={{
                ...typography.code,
                px: 0.5,
                py: 0.125,
                bgcolor: 'var(--wb-subtle)',
                border: '1px solid var(--wb-rule)',
                borderRadius: '2px',
              }}
            >
              {serverDraft.methodCode} · {serverDraft.name}
            </Box>{' '}
            在您编辑期间已被更新至{' '}
            <Box component="strong" sx={{ color: 'text.primary' }}>
              v{serverDraft.draftVersion}
            </Box>
            （本地基准为 v{localBase.draftVersion} · 最新发布 {latestPublished}）。
          </Typography>
        </Box>
      </DialogTitle>

      <DialogContent>
        <Stack spacing={1.5}>
          <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 1 }}>
            <Typography variant="caption" color="text.secondary">
              字段级对比（共 {rows.length} 项，其中 {changedCount} 项存在差异）
            </Typography>
            <Stack direction="row" spacing={1}>
              <Chip size="small" variant="outlined" color="warning" label="服务端已更新" />
              <Chip size="small" variant="outlined" color="primary" label="工作副本已修改" />
            </Stack>
          </Box>

          <TableContainer
            sx={{
              maxHeight: 320,
              border: '1px solid var(--wb-rule)',
              borderRadius: '2px',
            }}
          >
            <Table size="small" stickyHeader aria-label="版本冲突字段对比">
              <TableHead>
                <TableRow>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>参数</TableCell>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>
                    本地基准 (v{localBase.draftVersion})
                  </TableCell>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>
                    服务端最新 (v{serverDraft.draftVersion})
                  </TableCell>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>
                    当前工作副本
                  </TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {rows.map((row) => (
                  <TableRow
                    key={row.key}
                    data-changed={row.hasDiff ? 'true' : 'false'}
                    sx={(theme) => ({
                      bgcolor: row.hasDiff ? alpha(theme.palette.action.selected, 0.25) : undefined,
                    })}
                  >
                    <TableCell sx={{ fontWeight: row.hasDiff ? 600 : 400, overflowWrap: 'anywhere' }}>
                      <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
                        <span>{row.label}</span>
                        {row.hasDiff && (
                          <Chip
                            size="small"
                            variant="outlined"
                            color={row.serverChanged && row.workingChanged ? 'error' : row.serverChanged ? 'warning' : 'primary'}
                            label={row.serverChanged && row.workingChanged ? '双向差异' : row.serverChanged ? '服务端变更' : '本地修改'}
                            sx={{ height: 22, fontSize: 12 }}
                          />
                        )}
                      </Stack>
                    </TableCell>
                    <TableCell
                      sx={{
                        color: 'text.secondary',
                        ...(row.numeric ? { fontVariantNumeric: 'tabular-nums', overflowWrap: 'anywhere' } : {}),
                      }}
                    >
                      {row.baseValue}
                    </TableCell>
                    <TableCell
                      sx={(theme) => ({
                        ...(row.numeric ? { fontVariantNumeric: 'tabular-nums', overflowWrap: 'anywhere' } : {}),
                        ...(row.serverChanged
                          ? {
                              bgcolor: alpha(theme.palette.warning.main, 0.12),
                              borderInlineStart: `2px solid ${theme.palette.warning.main}`,
                              fontWeight: 600,
                            }
                          : {}),
                      })}
                    >
                      {row.serverValue}
                    </TableCell>
                    <TableCell
                      sx={{
                        ...(row.numeric ? { fontVariantNumeric: 'tabular-nums', overflowWrap: 'anywhere' } : {}),
                        ...(row.workingChanged
                          ? {
                              bgcolor: 'var(--wb-selection)',
                              borderInlineStart: '2px solid var(--wb-accent)',
                              fontWeight: 600,
                            }
                          : {}),
                      }}
                    >
                      {row.workingValue}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </TableContainer>

          <Box
            sx={{
              p: 1.25,
              bgcolor: 'var(--wb-subtle)',
              border: '1px solid var(--wb-rule)',
              borderRadius: '2px',
              display: 'flex',
              alignItems: 'center',
              gap: 1,
            }}
          >
            <ShieldOutlinedIcon color="warning" fontSize="small" />
            <Typography variant="body2" color="text.secondary">
              系统不会静默覆盖服务端 v{serverDraft.draftVersion} 或丢弃您的当前工作副本；请显式选择处置方式。
            </Typography>
          </Box>

          {confirmingReload && (
            <Alert
              severity="warning"
              action={
                <Stack direction="row" spacing={1}>
                  <Button
                    size="small"
                    color="inherit"
                    disabled={isResolving}
                    onClick={() => setReloadVersion(null)}
                  >
                    返回
                  </Button>
                  <Button
                    size="small"
                    variant="contained"
                    color="warning"
                    disabled={isResolving}
                    onClick={() => onConfirmReload(serverDraft.draftVersion)}
                  >
                    {busy === 'reload' ? '重载中…' : '确认重载服务端版本'}
                  </Button>
                </Stack>
              }
            >
              确认放弃当前工作副本中的未保存修改，并重载服务端草稿版本 v{serverDraft.draftVersion}？
            </Alert>
          )}

          {actionError && <Alert severity="error">{actionError}</Alert>}
        </Stack>
      </DialogContent>

      <DialogActions sx={{ justifyContent: 'space-between', flexWrap: 'wrap', gap: 1 }}>
        <Button
          variant="outlined"
          ref={reloadButton}
          disabled={isResolving || confirmingReload}
          onClick={() => setReloadVersion(serverDraft.draftVersion)}
        >
          重载服务端版本
        </Button>

        <Stack direction="row" spacing={1}>
          <Button
            variant="outlined"
            disabled={isResolving}
            onClick={onCancelAndKeep}
          >
            取消并保留
          </Button>
          <Button
            variant="contained"
            disabled={isResolving || !!copyUnavailable}
            title={copyUnavailable}
            onClick={onSaveAsNewDraft}
          >
            {busy === 'saveAsNew' ? '另存中…' : '另存为新草稿'}
          </Button>
        </Stack>
      </DialogActions>
    </Dialog>
  );
}
