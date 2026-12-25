import { useEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { i18n } from '../../../shared/i18n';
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
import { compareNumberDrafts, shiftDecimal } from '../../../shared/ui/inputs/numberDraft';
import { exactCalibrationNumber, validCalibrationLimit, type CalibrationFields, type CalibrationLimitInput } from '../domain/calibrationDraft';
import type { Lambda35PeakCapabilities } from '../api/methodApi';
import type { SamplerValue } from '../domain/methodAutoSampler';
import type { SipperValue } from '../domain/methodFluidics';
import type { TemperatureField } from '../domain/methodTemperature';
import { cyclePaths, parseCycleDraft } from '../domain/scanCycleDraft';
import { samplePasteColumns } from '../domain/methodSamplePaste';
import { EMPTY_SAMPLE_TEMPLATE, isQuant } from '../domain/methodSampleTemplate';
import { configurableSampleColumn, projectSampleColumns, requiredDisplayColumn } from '../domain/sampleTableDisplay';
import { fieldsFromDetail, type MethodFormFields, type MethodVersionConflict, type EditableMethodDetail } from '../store/methodEditorStore';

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
  return capabilities.speeds.find((item) => item.code === code)?.label ?? i18n.t('methods:conflictDialog.speedCode', { code });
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
    return i18n.t('methods:conflictDialog.cycleCountInvalid', { value: fields.cycleCountInput || i18n.t('methods:common.notFilled') });
  if (!multiple) return i18n.t('methods:conflictDialog.cycleSingle');
  const count = Number(fields.cycleCountInput);
  if (!timed) return i18n.t('methods:conflictDialog.cycleImmediate', { count });
  const invalid = issues.some(issue => issue.field === cyclePaths.interval);
  const raw = fields.cycleIntervalInput;
  const stored = String(settings?.interval ?? raw);
  const interval = invalid ? raw || i18n.t('methods:common.notFilled') : shiftDecimal(stored, 0) ?? stored;
  return i18n.t('methods:conflictDialog.cycleTimed', {
    count, interval, unit: fields.cycleUnit, invalid: invalid ? i18n.t('methods:conflictDialog.invalidSuffix') : '',
  });
}

function formatLampState(enabled: boolean): string {
  return i18n.t(enabled ? 'methods:conflictDialog.enabled' : 'methods:conflictDialog.disabled');
}

function formatLampSwitchValue(fields: MethodFormFields): string {
  const dualLamp = fields.uvLampEnabled && fields.visibleLampEnabled;
  const trimmed = fields.lampSwitchWavelengthInput.trim();
  if (!dualLamp) {
    return trimmed ? i18n.t('methods:conflictDialog.lampSingleInactive', { value: trimmed }) : i18n.t('methods:conflictDialog.lampSingle');
  }
  return trimmed ? `${trimmed} nm` : i18n.t('methods:common.notFilled');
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
  return value === undefined ? '—' : value === '' ? i18n.t('methods:common.emptyText') : value;
}

function sameValue(left: unknown, right: unknown): boolean {
  return Array.isArray(left) && Array.isArray(right)
    ? left.length === right.length && left.every((entry, index) => Object.is(entry, right[index]))
    : Object.is(left, right);
}

function sameAccessoryValue(left: unknown, right: unknown): boolean {
  return sameValue(left ?? undefined, right ?? undefined);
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

  addValue('accessories.linearCellChanger.enabled', i18n.t('methods:conflictDialog.labels.accChangerEnabled'), f => f.accessories?.linearCellChanger?.enabled);
  addValue('accessories.linearCellChanger.slotCount', i18n.t('methods:conflictDialog.labels.accChangerSlotCount'), f => f.accessories?.linearCellChanger?.slotCount, true);
  addValue('accessories.linearCellChanger.enabledSlots', i18n.t('methods:conflictDialog.labels.accChangerEnabledSlots'), f => f.accessories?.linearCellChanger?.enabledSlots);
  addValue('accessories.linearCellChanger.autozeroEveryCell', i18n.t('methods:conflictDialog.labels.accChangerAutozeroEvery'), f => f.accessories?.linearCellChanger?.autozeroEveryCell);
  addValue('accessories.linearCellChanger.autozeroCell', i18n.t('methods:conflictDialog.labels.accChangerAutozeroCell'), f => f.accessories?.linearCellChanger?.autozeroCell, true);
  addValue('accessories.linearCellChanger.description', i18n.t('methods:conflictDialog.labels.accChangerDescription'), f => f.accessories?.linearCellChanger?.description);

  addValue('accessories.legacyAutoSampler.enabled', i18n.t('methods:conflictDialog.labels.accSamplerEnabled'), f => f.accessories?.legacyAutoSampler?.enabled);
  addValue('accessories.legacyAutoSampler.model', i18n.t('methods:conflictDialog.labels.accSamplerModel'), f => f.accessories?.legacyAutoSampler?.model);
  addValue('accessories.legacyAutoSampler.trayPositions', i18n.t('methods:conflictDialog.labels.accSamplerTrayPositions'), f => f.accessories?.legacyAutoSampler?.trayPositions, true);
  addValue('accessories.legacyAutoSampler.autozeroPosition', i18n.t('methods:conflictDialog.labels.accSamplerAutozeroPosition'), f => f.accessories?.legacyAutoSampler?.autozeroPosition, true);
  addDraft('accessories.legacyAutoSampler.probeDepthMm', i18n.t('methods:conflictDialog.labels.accSamplerProbeDepth'), f => readSamplerDraftValue(f, 'probeDepthMm'));
  addValue('accessories.legacyAutoSampler.flush', i18n.t('methods:conflictDialog.labels.accSamplerFlush'), f => f.accessories?.legacyAutoSampler?.flush);
  addDraft('accessories.legacyAutoSampler.fillSeconds', i18n.t('methods:conflictDialog.labels.accSamplerFillSeconds'), f => readSamplerDraftValue(f, 'fillSeconds'));
  addDraft('accessories.legacyAutoSampler.purgeSeconds', i18n.t('methods:conflictDialog.labels.accSamplerPurgeSeconds'), f => readSamplerDraftValue(f, 'purgeSeconds'));
  addDraft('accessories.legacyAutoSampler.delaySeconds', i18n.t('methods:conflictDialog.labels.accSamplerDelaySeconds'), f => readSamplerDraftValue(f, 'delaySeconds'));
  addValue('accessories.legacyAutoSampler.description', i18n.t('methods:conflictDialog.labels.accSamplerDescription'), f => f.accessories?.legacyAutoSampler?.description);

  addValue('accessories.peltier.enabled', i18n.t('methods:conflictDialog.labels.accPeltierEnabled'), f => f.accessories?.peltier?.enabled);
  addValue('accessories.peltier.kind', i18n.t('methods:conflictDialog.labels.accPeltierKind'), f => f.accessories?.peltier?.kind);
  addDraft('accessories.peltier.targetTemperatureC', i18n.t('methods:conflictDialog.labels.accPeltierTargetTemp'), f => readPeltierDraftValue(f, 'targetTemperatureC'));
  addValue('accessories.peltier.description', i18n.t('methods:conflictDialog.labels.accPeltierDescription'), f => f.accessories?.peltier?.description);
  addValue('accessories.peltier.routine.temperatureControl', i18n.t('methods:conflictDialog.labels.accPeltierRoutineControl'), f => f.accessories?.peltier?.routine?.temperatureControl);
  addValue('accessories.peltier.routine.externalProbe', i18n.t('methods:conflictDialog.labels.accPeltierRoutineProbe'), f => f.accessories?.peltier?.routine?.externalProbe);
  addDraft('accessories.peltier.ptck.errorRangeC', i18n.t('methods:conflictDialog.labels.accPeltierPtckError'), f => readPeltierDraftValue(f, 'ptck.errorRangeC'));
  addValue('accessories.peltier.ptck.monitor', i18n.t('methods:conflictDialog.labels.accPeltierPtckMonitor'), f => f.accessories?.peltier?.ptck?.monitor);
  addValue('accessories.peltier.ptck.displayBlock', i18n.t('methods:conflictDialog.labels.accPeltierPtckDisplayBlock'), f => f.accessories?.peltier?.ptck?.displayBlock);
  addValue('accessories.peltier.ptck.displayProbe1', i18n.t('methods:conflictDialog.labels.accPeltierPtckDisplayProbe1'), f => f.accessories?.peltier?.ptck?.displayProbe1);
  addValue('accessories.peltier.ptck.displayProbe2', i18n.t('methods:conflictDialog.labels.accPeltierPtckDisplayProbe2'), f => f.accessories?.peltier?.ptck?.displayProbe2);
  addValue('accessories.peltier.ptck.predicted', i18n.t('methods:conflictDialog.labels.accPeltierPtckPredicted'), f => f.accessories?.peltier?.ptck?.predicted);
  addDraft('accessories.peltier.ptck.correction.startC', i18n.t('methods:conflictDialog.labels.accPeltierCorrStart'), f => readPeltierDraftValue(f, 'ptck.correction.startC'));
  addDraft('accessories.peltier.ptck.correction.endC', i18n.t('methods:conflictDialog.labels.accPeltierCorrEnd'), f => readPeltierDraftValue(f, 'ptck.correction.endC'));
  addDraft('accessories.peltier.ptck.correction.intervalC', i18n.t('methods:conflictDialog.labels.accPeltierCorrInterval'), f => readPeltierDraftValue(f, 'ptck.correction.intervalC'));
  addDraft('accessories.peltier.ptck.correction.errorRangeC', i18n.t('methods:conflictDialog.labels.accPeltierCorrError'), f => readPeltierDraftValue(f, 'ptck.correction.errorRangeC'));
  addValue('accessories.peltier.ptck.correction.probe', i18n.t('methods:conflictDialog.labels.accPeltierCorrProbe'), f => f.accessories?.peltier?.ptck?.correction?.probe);
  addValue('accessories.peltier.ptck.correction.precise', i18n.t('methods:conflictDialog.labels.accPeltierCorrPrecise'), f => f.accessories?.peltier?.ptck?.correction?.precise);
  addDraft('accessories.peltier.ptck.correction.rateCPerMin', i18n.t('methods:conflictDialog.labels.accPeltierCorrRate'), f => readPeltierDraftValue(f, 'ptck.correction.rateCPerMin'));
  addDraft('accessories.peltier.ptck.correction.holdMinutes', i18n.t('methods:conflictDialog.labels.accPeltierCorrHold'), f => readPeltierDraftValue(f, 'ptck.correction.holdMinutes'));
  addDraft('accessories.peltier.ptck.correction.waitMinutes', i18n.t('methods:conflictDialog.labels.accPeltierCorrWait'), f => readPeltierDraftValue(f, 'ptck.correction.waitMinutes'));

  addValue('accessories.sipper.enabled', i18n.t('methods:conflictDialog.labels.accSipperEnabled'), f => f.accessories?.sipper?.enabled);
  addValue('accessories.sipper.flush', i18n.t('methods:conflictDialog.labels.accSipperFlush'), f => f.accessories?.sipper?.flush);
  addValue('accessories.sipper.promptBeforeFlushing', i18n.t('methods:conflictDialog.labels.accSipperPrompt'), f => f.accessories?.sipper?.promptBeforeFlushing);
  addDraft('accessories.sipper.fillSeconds', i18n.t('methods:conflictDialog.labels.accSipperFillSeconds'), f => readSipperDraftValue(f, 'fillSeconds'));
  addDraft('accessories.sipper.purgeSeconds', i18n.t('methods:conflictDialog.labels.accSipperPurgeSeconds'), f => readSipperDraftValue(f, 'purgeSeconds'));
  addDraft('accessories.sipper.delaySeconds', i18n.t('methods:conflictDialog.labels.accSipperDelaySeconds'), f => readSipperDraftValue(f, 'delaySeconds'));
  addDraft('accessories.sipper.pumpSpeedRpm', i18n.t('methods:conflictDialog.labels.accSipperPumpSpeed'), f => readSipperDraftValue(f, 'pumpSpeedRpm'), true);
  addValue('accessories.sipper.description', i18n.t('methods:conflictDialog.labels.accSipperDescription'), f => f.accessories?.sipper?.description);

  addValue('accessories.stirrer.enabled', i18n.t('methods:conflictDialog.labels.accStirrerEnabled'), f => f.accessories?.stirrer?.enabled);
  addValue('accessories.stirrer.speed', i18n.t('methods:conflictDialog.labels.accStirrerSpeed'), f => f.accessories?.stirrer?.speed);
  addValue('accessories.stirrer.description', i18n.t('methods:conflictDialog.labels.accStirrerDescription'), f => f.accessories?.stirrer?.description);

  return rows;
}

type ConflictItem = { id: string; label: string; fields: Record<string, unknown>; defaults?: Record<string, unknown> };

function displayValue(value: unknown): string {
  if (value == null) return '—';
  if (value === '') return i18n.t('methods:common.emptyText');
  if (typeof value === 'boolean') return i18n.t(value ? 'methods:conflictDialog.enabled' : 'methods:conflictDialog.disabled');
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
    const serverChanged = compareServer && !sameValue(remote, base);
    const workingChanged = compareWorking && !sameValue(local, base);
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
  const originalOrder = i18n.t('methods:conflictDialog.originalOrder');
  const reordered = i18n.t('methods:conflictDialog.reordered');
  add('order', i18n.t('methods:conflictDialog.orderField'), [originalOrder,
    orderChange(versions[1], versions[0]) ? reordered : originalOrder,
    orderChange(versions[2], versions[0]) ? reordered : originalOrder]);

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
    rows.push({ key: `${key}.more`, label: `${label} · ${i18n.t('methods:conflictDialog.remainingFields')}`, baseValue: '—',
      serverValue: i18n.t('methods:conflictDialog.moreChanges', { count: omittedServer }), workingValue: i18n.t('methods:conflictDialog.moreChanges', { count: omittedLocal }),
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
  const configField = i18n.t('methods:conflictDialog.configField');
  return projectSampleColumns(columns, template.display, true).filter(configurableSampleColumn).map(column => {
    const saved = options.get(column.id);
    const visibility = saved?.hidden && !requiredDisplayColumn(column) ? i18n.t('methods:conflictDialog.formatHidden') : i18n.t('methods:conflictDialog.formatVisible');
    const digits = saved?.digits;
    let precision = '';
    if (column.numeric) {
      precision = i18n.t('methods:conflictDialog.formatAuto');
      if (digits != null && Number.isInteger(digits) && digits <= 9) {
        if (saved?.precisionMode === 'DecimalPlaces' && digits >= 0) precision = i18n.t('methods:conflictDialog.formatDecimals', { digits });
        if (saved?.precisionMode === 'SignificantFigures' && digits >= 1) precision = i18n.t('methods:conflictDialog.formatSigFigs', { digits });
      }
    }
    const defaultFormat = column.numeric ? i18n.t('methods:conflictDialog.formatDefaultNumeric') : i18n.t('methods:conflictDialog.formatDefault');
    return { id: column.id, label: column.title, fields: { [configField]: visibility + precision }, defaults: { [configField]: defaultFormat } };
  });
}

type CalibrationValue = string | boolean | undefined;
type CalibrationValues = [CalibrationValue, CalibrationValue, CalibrationValue];

const calibrationScalarKeys = [
  ['type', 'methods:conflictDialog.labels.calType'], ['curveType', 'methods:conflictDialog.labels.calCurveType'], ['forceZero', 'methods:conflictDialog.labels.calForceZero'],
  ['forceRecalibration', 'methods:conflictDialog.labels.calForceRecalibration'], ['recalDaysInput', 'methods:conflictDialog.labels.calRecalDays', true],
  ['checkR2', 'methods:conflictDialog.labels.calCheckR2'], ['r2Limit', 'methods:conflictDialog.labels.calR2Limit', true],
  ['checkStandardTolerance', 'methods:conflictDialog.labels.calCheckStandardTolerance'], ['standardTolerance', 'methods:conflictDialog.labels.calStandardTolerance', true],
  ['checkControlTolerance', 'methods:conflictDialog.labels.calCheckControlTolerance'], ['controlTolerance', 'methods:conflictDialog.labels.calControlTolerance', true],
  ['allowExtrapolation', 'methods:conflictDialog.labels.calAllowExtrapolation'], ['standardLevel', 'methods:conflictDialog.labels.calStandardLevel', true],
  ['factor', 'methods:conflictDialog.labels.calFactor', true], ['slope', 'methods:conflictDialog.labels.calSlope', true], ['intercept', 'methods:conflictDialog.labels.calIntercept', true],
] as const satisfies readonly (readonly [Exclude<keyof CalibrationFields, 'standards'>, `methods:conflictDialog.labels.${string}`, true?])[];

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
  addScalar(calibrationDeltaRow('calibration.present', i18n.t('methods:conflictDialog.labels.calibrationPresent'),
    settings.map((setting) => setting ? i18n.t('methods:conflictDialog.configured') : undefined) as CalibrationValues));
  for (const [key, labelKey, numeric] of calibrationScalarKeys) {
    const limit = key === 'recalDaysInput' || key === 'r2Limit' || key === 'standardTolerance' || key === 'controlTolerance'
      ? key : undefined;
    addScalar(calibrationDeltaRow(`calibration.${key}`, i18n.t('methods:conflictDialog.labels.calibrationPrefix', { label: i18n.t(labelKey) }),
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
    addStandard(calibrationDeltaRow(`${key}.response`, i18n.t('methods:conflictDialog.labels.calibrationStandardResponse', { label }),
      samples.map((entry) => entry?.standard?.response ?? undefined) as CalibrationValues, true));
    // An absent response entry for an existing standard is not an exclusion change.
    addStandard(calibrationDeltaRow(`${key}.excluded`, i18n.t('methods:conflictDialog.labels.calibrationStandardExcluded', { label }),
      samples.map((entry) => entry?.standard?.excluded ?? false) as CalibrationValues));
  }
  if (omittedServer || omittedLocal) {
    results.push({ key: 'calibration.standards.more', label: i18n.t('methods:conflictDialog.remainingStandards'), baseValue: '—',
      serverValue: i18n.t('methods:conflictDialog.moreChanges', { count: omittedServer }), workingValue: i18n.t('methods:conflictDialog.moreChanges', { count: omittedLocal }),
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
    { key: 'name', label: i18n.t('methods:conflictDialog.labels.name'), format: (f: MethodFormFields) => formatOptionalText(f.name) },
    { key: 'description', label: i18n.t('methods:conflictDialog.labels.description'), format: (f: MethodFormFields) => formatOptionalText(f.description) },
    ...([baseFields, serverFields, workingFields].some(f => f.sampleTemplate?.preparationMode) ? [{
      key: 'preparationMode', label: i18n.t('methods:conflictDialog.labels.preparationMode'),
      format: (f: MethodFormFields) => i18n.t(
        f.sampleTemplate?.preparationMode === 'DissolvedAndDilution' ? 'methods:conflictDialog.prepDilution' :
        f.sampleTemplate?.preparationMode === 'DissolvedSolid' ? 'methods:conflictDialog.prepDissolved' :
        f.sampleTemplate?.preparationMode === 'Concentration' ? 'methods:conflictDialog.prepManualPreserved' : 'methods:conflictDialog.prepManual',
      ),
    }] : []),
    ...([baseFields, serverFields, workingFields].some(f => f.sampleTemplate?.replicatesPerSample != null) ? [{
      key: 'replicatesPerSample', label: i18n.t('methods:conflictDialog.labels.replicatesPerSample'), numeric: true,
      format: (f: MethodFormFields) => f.sampleTemplate?.replicatesPerSample == null
        ? '—' : String(f.sampleTemplate.replicatesPerSample),
    }] : []),
    ...(localBase.configuration.methodType === 'ScanningQuant' || localBase.configuration.methodType === 'WavelengthProgram' || localBase.configuration.methodType === 'WavelengthQuant' ? [] : localBase.configuration.methodType === 'ThermalDenaturation' ? [{
      key: 'thermalWavelength', label: i18n.t('methods:conflictDialog.labels.thermalWavelength'), numeric: true,
      format: (f: MethodFormFields) => formatWavelengthValue(f.thermalWavelengthInput ?? ''),
    }] : localBase.configuration.methodType === 'TimeDrive' ? [
      { key: 'wavelengthNm', label: i18n.t('methods:conflictDialog.labels.wavelengthNm'), format: (f: MethodFormFields) => f.timeDrive?.values.wavelengthNm ?? '—' },
      { key: 'durationSeconds', label: i18n.t('methods:conflictDialog.labels.durationSeconds'), format: (f: MethodFormFields) => f.timeDrive?.values.durationSeconds ?? '—' },
      { key: 'durationDisplayUnit', label: i18n.t('methods:conflictDialog.labels.durationDisplayUnit'), format: (f: MethodFormFields) => f.timeDrive?.durationDisplayUnit ?? 's' },
      { key: 'intervalSeconds', label: i18n.t('methods:conflictDialog.labels.intervalSeconds'), format: (f: MethodFormFields) => f.timeDrive?.values.intervalSeconds ?? '—' },
      { key: 'responseSeconds', label: i18n.t('methods:conflictDialog.labels.responseSeconds'), format: (f: MethodFormFields) => f.timeDrive?.values.responseSeconds ?? '—' },
      { key: 'rateMode', label: i18n.t('methods:conflictDialog.labels.rateMode'), format: (f: MethodFormFields) => f.timeDrive?.rateMode ?? 'None' },
      { key: 'rateEndpoint', label: i18n.t('methods:conflictDialog.labels.rateEndpoint'), format: (f: MethodFormFields) => {
        const time = f.timeDrive;
        return time?.rateMode === 'Endpoint' ? `${time.endpointMode ?? 'Automatic'} · ${time.values['rate.endpointSeconds']}` : '—';
      } },
      { key: 'rateSlope', label: i18n.t('methods:conflictDialog.labels.rateSlope'), format: (f: MethodFormFields) => f.timeDrive?.rateMode === 'Slope'
        ? `${f.timeDrive.values['rate.startSeconds']} → ${f.timeDrive.values['rate.endSeconds']}` : '—' },
      { key: 'rateBaseline', label: i18n.t('methods:conflictDialog.labels.rateBaseline'), format: (f: MethodFormFields) => f.timeDrive &&
        (f.timeDrive.useBaseline || f.timeDrive.endpointMode === 'BaselineCorrected')
        ? `${f.timeDrive.values['rate.baselineStartSeconds']} → ${f.timeDrive.values['rate.baselineEndSeconds']}` : '—' },
      { key: 'rateEnzyme', label: i18n.t('methods:conflictDialog.labels.rateEnzyme'), format: (f: MethodFormFields) => f.timeDrive?.calculateEnzyme
        ? `${f.timeDrive.enzymeName} · ${f.timeDrive.enzymeUnit} · ${f.timeDrive.values['rate.enzymeFactor']}` : '—' },
      { key: 'rateSubstrate', label: i18n.t('methods:conflictDialog.labels.rateSubstrate'), format: (f: MethodFormFields) => f.timeDrive?.calculateSubstrate
        ? `${f.timeDrive.substrateName} · ${f.timeDrive.substrateUnit} · ${f.timeDrive.values['rate.substrateMolarMass']} / ${f.timeDrive.values['rate.substratePathLengthCm']} / ${f.timeDrive.values['rate.substrateExtinction']}` : '—' },
    ] : [
    { key: 'startWavelengthNm', label: i18n.t('methods:conflictDialog.labels.startWavelengthNm'), numeric: true, format: (f: MethodFormFields) => formatWavelengthValue(f.startWavelengthInput) },
    { key: 'endWavelengthNm', label: i18n.t('methods:conflictDialog.labels.endWavelengthNm'), numeric: true, format: (f: MethodFormFields) => formatWavelengthValue(f.endWavelengthInput) },
    { key: 'intervalNm', label: i18n.t('methods:conflictDialog.labels.intervalNm'), numeric: true, format: (f: MethodFormFields) => formatWavelengthValue(f.intervalInput) },
    { key: 'scanSpeedCode', label: i18n.t('methods:conflictDialog.labels.scanSpeedCode'), numeric: true, format: (f: MethodFormFields) => isReference ? `${f.scanSpeedCode} nm/min` : formatSpeedValue(f.scanSpeedCode, capabilities) },
    { key: 'measurementMode', label: i18n.t('methods:conflictDialog.labels.measurementMode'), format: (f: MethodFormFields) => formatMeasurementMode(f.measurementMode, capabilities) },
    { key: 'slitBandwidthNm', label: i18n.t('methods:conflictDialog.labels.slitBandwidthNm'), numeric: true, format: (f: MethodFormFields) => formatSlitValue(f.slitBandwidthNm) },
    { key: 'uvLampEnabled', label: i18n.t('methods:conflictDialog.labels.uvLampEnabled'), format: (f: MethodFormFields) => formatLampState(f.uvLampEnabled) },
    { key: 'visibleLampEnabled', label: i18n.t('methods:conflictDialog.labels.visibleLampEnabled'), format: (f: MethodFormFields) => formatLampState(f.visibleLampEnabled) },
    { key: 'lampSwitchWavelengthNm', label: i18n.t('methods:conflictDialog.labels.lampSwitchWavelengthNm'), numeric: true, format: formatLampSwitchValue },
    ]),
  ];

  if (localBase.configuration.methodType === 'ScanningQuant') {
    for (const [key, labelKey] of [
      ['startWavelengthInput', 'methods:conflictDialog.labels.startWavelengthInput'],
      ['endWavelengthInput', 'methods:conflictDialog.labels.endWavelengthInput'],
      ['intervalInput', 'methods:conflictDialog.labels.intervalInput'],
    ] as const) specs.push({ key, label: i18n.t(labelKey), numeric: true, format: f => formatOptionalText(f[key]) });
    for (const [key, labelKey] of [
      ['speedInput', 'methods:conflictDialog.labels.speedInput'],
      ['componentName', 'methods:conflictDialog.labels.componentName'],
      ['concentrationUnit', 'methods:conflictDialog.labels.concentrationUnit'],
      ['ordinateMode', 'methods:conflictDialog.labels.ordinateMode'],
      ['signalStartNm', 'methods:conflictDialog.labels.signalStartNm'],
      ['signalEndNm', 'methods:conflictDialog.labels.signalEndNm'],
      ['baselineMode', 'methods:conflictDialog.labels.baselineMode'],
      ['basePoint1Nm', 'methods:conflictDialog.labels.basePoint1Nm'],
      ['basePoint2Nm', 'methods:conflictDialog.labels.basePoint2Nm'],
    ] as const) specs.push({ key, label: i18n.t(labelKey), format: f => formatOptionalText(f.scanningQuant?.[key] ?? '') });
  } else if (localBase.configuration.methodType === 'WavelengthQuant') {
    for (const [key, labelKey] of [
      ['componentName', 'methods:conflictDialog.labels.componentName'],
      ['concentrationUnit', 'methods:conflictDialog.labels.concentrationUnit'],
      ['ordinateMode', 'methods:conflictDialog.labels.ordinateMode'],
      ['baselineMode', 'methods:conflictDialog.labels.baselineMode'],
    ] as const) specs.push({ key, label: i18n.t(labelKey), format: f => formatOptionalText(f.wavelengthQuant?.quant?.[key] ?? '') });
    const boundText = (f: MethodFormFields, id?: string | null) => {
      if (!id) return '—';
      const row = f.wavelengthRows?.find(row => row.id === id);
      return row ? `${formatWavelengthValue(row.input)} (${id})` : i18n.t('methods:conflictDialog.refUnavailable', { id });
    };
    specs.push({ key: 'analyticalWavelengthId', label: i18n.t('methods:conflictDialog.labels.analyticalWavelengthId'),
      format: f => boundText(f, f.wavelengthQuant?.analyticalWavelengthId) });
    for (const [key, labelKey] of [
      ['signalEndWavelengthId', 'methods:conflictDialog.labels.signalEndWavelengthId'],
      ['basePoint1WavelengthId', 'methods:conflictDialog.labels.basePoint1WavelengthId'],
      ['basePoint2WavelengthId', 'methods:conflictDialog.labels.basePoint2WavelengthId'],
    ] as const)
      specs.push({ key, label: i18n.t(labelKey), format: f => boundText(f, f.wavelengthQuant?.quant?.[key]) });
  }
  if (localBase.configuration.methodType === 'Scan') specs.push(
    { key: 'cycles', label: i18n.t('methods:conflictDialog.labels.cycles'), format: formatScanCycle },
    { key: 'use100Baseline', label: i18n.t('methods:conflictDialog.labels.use100Baseline'), format: (f) => formatLampState(f.use100Baseline) },
    { key: 'use0Baseline', label: i18n.t('methods:conflictDialog.labels.use0Baseline'), format: (f) => formatLampState(f.use0Baseline) },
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
  const wavelengthField = i18n.t('methods:conflictDialog.wavelengthField');
  return [
    ...(localBase.configuration.methodType === 'ScanningQuant' || localBase.configuration.methodType === 'WavelengthQuant'
      ? calibrationComparison([baseFields, serverFields, workingFields]) : []),
    ...rows,
    ...((localBase.configuration.methodType === 'WavelengthProgram' || localBase.configuration.methodType === 'WavelengthQuant')
      ? collectionComparison('wavelengthRows', i18n.t('methods:conflictDialog.labels.discreteWavelengths'), compareAcross((f) => (f.wavelengthRows ?? [])
        .map(({ id, input }) => ({ id, label: formatWavelengthValue(input), fields: { [wavelengthField]: formatWavelengthValue(input) } }))))
      : []),
    ...collectionComparison('thermalRamp', i18n.t('methods:conflictDialog.labels.thermalRamp'), compareAcross((f) => (f.thermalRows ?? [])
      .map(({ id, savedSeconds: _savedSeconds, ...fields }, index) => ({ id, label: String(index + 1), fields })))),
    ...collectionComparison('sampleColumns', i18n.t('methods:conflictDialog.labels.sampleColumns'), compareAcross((f) => (f.sampleTemplate?.columns ?? [])
      .map(({ id, name, ...fields }) => ({ id, label: name, fields: { name, ...fields } })))),
    // Sample-column membership is already shown by the schema comparison.
    ...collectionComparison('sampleDisplay', i18n.t('methods:conflictDialog.labels.sampleDisplay'),
      compareAcross((f) => sampleDisplayItems(f, localBase.configuration.methodType)), false),
    ...collectionComparison('sampleRows', i18n.t('methods:conflictDialog.labels.sampleRows'), compareAcross((f) => (f.sampleTemplate?.rows ?? [])
      .map(({ id, sampleId, ...fields }) => ({ id, label: sampleId, fields: { sampleId, ...fields } })))),
    ...(['preProcessChain', 'postProcessChain'] as const).flatMap((key) => collectionComparison(
      key, i18n.t(key === 'preProcessChain' ? 'methods:conflictDialog.preProcess' : 'methods:conflictDialog.postProcess'),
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
  const { t } = useTranslation('methods');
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
  const operationLabel = t(operation === 'publish' ? 'conflictDialog.publishConflict' : 'conflictDialog.saveConflict');
  const latestPublished = serverDraft.latestPublishedRevision
    ? `V${serverDraft.latestPublishedRevision.revisionNumber}`
    : t('conflictDialog.notPublished');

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
            {t('conflictDialog.title', { operation: operationLabel })}
          </Typography>
          <Typography variant="body2" color="text.secondary" sx={{ mt: 0.5 }}>
            {t('conflictDialog.summary', {
              code: serverDraft.methodCode,
              name: serverDraft.name,
              serverVersion: serverDraft.draftVersion,
              baseVersion: localBase.draftVersion,
              published: latestPublished,
            })}
          </Typography>
        </Box>
      </DialogTitle>

      <DialogContent>
        <Stack spacing={1.5}>
          <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: 1 }}>
            <Typography variant="caption" color="text.secondary">
              {t('conflictDialog.diffSummary', { total: rows.length, changed: changedCount })}
            </Typography>
            <Stack direction="row" spacing={1}>
              <Chip size="small" variant="outlined" color="warning" label={t('conflictDialog.legendServer')} />
              <Chip size="small" variant="outlined" color="primary" label={t('conflictDialog.legendLocal')} />
            </Stack>
          </Box>

          <TableContainer
            sx={{
              maxHeight: 320,
              border: '1px solid var(--wb-rule)',
              borderRadius: '2px',
            }}
          >
            <Table size="small" stickyHeader aria-label={t('conflictDialog.tableAria')}>
              <TableHead>
                <TableRow>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>{t('conflictDialog.colParam')}</TableCell>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>
                    {t('conflictDialog.colBase', { version: localBase.draftVersion })}
                  </TableCell>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>
                    {t('conflictDialog.colServer', { version: serverDraft.draftVersion })}
                  </TableCell>
                  <TableCell sx={{ bgcolor: 'background.default', fontWeight: 600 }}>
                    {t('conflictDialog.colWorking')}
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
                            label={t(row.serverChanged && row.workingChanged ? 'conflictDialog.diffBoth' : row.serverChanged ? 'conflictDialog.diffServer' : 'conflictDialog.diffLocal')}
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
              {t('conflictDialog.safetyNotice', { version: serverDraft.draftVersion })}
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
                    {t('common.back')}
                  </Button>
                  <Button
                    size="small"
                    variant="contained"
                    color="warning"
                    disabled={isResolving}
                    onClick={() => onConfirmReload(serverDraft.draftVersion)}
                  >
                    {busy === 'reload' ? t('common.reloading') : t('conflictDialog.confirmReloadBtn')}
                  </Button>
                </Stack>
              }
            >
              {t('conflictDialog.confirmReloadPrompt', { version: serverDraft.draftVersion })}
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
          {t('conflictDialog.reloadBtn')}
        </Button>

        <Stack direction="row" spacing={1}>
          <Button
            variant="outlined"
            disabled={isResolving}
            onClick={onCancelAndKeep}
          >
            {t('conflictDialog.cancelAndKeep')}
          </Button>
          <Button
            variant="contained"
            disabled={isResolving || !!copyUnavailable}
            title={copyUnavailable}
            onClick={onSaveAsNewDraft}
          >
            {busy === 'saveAsNew' ? t('conflictDialog.savingAsNew') : t('conflictDialog.saveAsNewDraft')}
          </Button>
        </Stack>
      </DialogActions>
    </Dialog>
  );
}
