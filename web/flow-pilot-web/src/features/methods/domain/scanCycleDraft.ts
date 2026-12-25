import { i18n } from '../../../shared/i18n';
import { parseNumberDraft, shiftDecimal } from '../../../shared/ui/inputs/numberDraft';
import type { MethodValidationIssue, ScanCycleSettings } from '../api/methodApi';

export const cyclePaths = {
  count: 'configuration.cycles.count', mode: 'configuration.cycles.mode',
  interval: 'configuration.cycles.interval', unit: 'configuration.cycles.unit',
} as const;

export interface ScanCycleDraftFields {
  cycleCountInput: string;
  cycleMode: 'Immediate' | 'Timed';
  cycleIntervalInput: string;
  cycleUnit: 's' | 'min';
}

export const defaultCycleFields: ScanCycleDraftFields = {
  cycleCountInput: '1', cycleMode: 'Immediate', cycleIntervalInput: '10', cycleUnit: 's',
};

export function cycleFieldsFromSettings(value: ScanCycleSettings | null | undefined): ScanCycleDraftFields {
  return value ? {
    cycleCountInput: String(value.count),
    cycleMode: value.mode === 'Timed' ? 'Timed' : 'Immediate',
    // JSON numbers may arrive in exponential notation; the editor accepts plain decimal.
    cycleIntervalInput: value.interval == null ? defaultCycleFields.cycleIntervalInput
      : shiftDecimal(String(value.interval), 0) ?? String(value.interval),
    cycleUnit: value.unit === 'min' ? 'min' : 's',
  } : defaultCycleFields;
}

export function parseCycleDraft(fields: ScanCycleDraftFields): {
  settings?: ScanCycleSettings;
  issues: MethodValidationIssue[];
  multiple: boolean;
  timed: boolean;
} {
  const { cycleCountInput, cycleMode, cycleIntervalInput, cycleUnit } = fields;
  const count = parseNumberDraft(cycleCountInput, { integer: true, min: 1, max: 999 }).status === 'valid'
    ? Number(cycleCountInput) : undefined;
  const multiple = count !== undefined && count > 1;
  const timed = multiple && cycleMode === 'Timed';
  const interval = parseNumberDraft(cycleIntervalInput, { min: 1 }).status === 'valid' ? Number(cycleIntervalInput) : undefined;
  const issues: MethodValidationIssue[] = [];
  if (count === undefined) issues.push({
    severity: 'error', field: cyclePaths.count, code: 'InvalidCycleCount', message: i18n.t('methods:scanCycle.invalidCount'),
  });
  if (timed && (interval === undefined || !Number.isFinite(interval * (cycleUnit === 'min' ? 60 : 1) * (count! - 1)))) issues.push({
    severity: 'error', field: cyclePaths.interval, code: 'InvalidCycleInterval',
    message: i18n.t('methods:scanCycle.invalidInterval'),
  });
  if (count === undefined || issues.length > 0) return { issues, multiple, timed };

  const legacy = count === 1 && cycleMode === 'Immediate' && cycleUnit === 's' && (interval === 10 || interval === undefined);
  return { issues, multiple, timed, settings: legacy ? undefined : { count, mode: cycleMode, interval, unit: cycleUnit } };
}
