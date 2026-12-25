import type { components } from '../../../infrastructure/http/generated/schema';
import { compareNumberDrafts, parseNumberDraft } from '../../../shared/ui/inputs/numberDraft';
import type { SampleTemplate } from './methodSampleTemplate';

export type SampleColumnDisplay = components['schemas']['MethodSampleColumnDisplay'];
export type SampleTableDisplay = components['schemas']['MethodSampleTableDisplay'];

const fixedDisplayIds = new Set(['sampleId', 'type', 'description', 'concentration', 'factor']);
const decimalDisplayRules = { allowScientificNotation: true };
type DisplayColumn = { id: string; custom?: boolean; numeric?: boolean; required?: boolean };

export function configurableSampleColumn(column: DisplayColumn) {
  return column.custom || fixedDisplayIds.has(column.id);
}

export function requiredDisplayColumn(column: DisplayColumn) {
  return column.id !== 'factor' && (column.required || column.id === 'concentration');
}

export function projectSampleColumns<T extends DisplayColumn>(
  columns: readonly T[], display?: SampleTableDisplay | null, includeHidden = false,
): T[] {
  if (!display?.columns.length) return [...columns];
  const configurable = columns.filter(configurableSampleColumn);
  const available = new Map(configurable.map((column) => [column.id, column]));
  const ranked: T[] = [];
  const hidden = new Set<string>();
  // A partial preference list may specify formatting without an explicit layout.
  // Keep the identity anchors in that case, but honor explicit legacy layouts.
  const identityIds = ['sampleId', 'type'];
  if (identityIds.some((id) => !display.columns.some((preference) => preference.columnId === id))) {
    for (const id of identityIds) {
      const column = available.get(id);
      if (!column) continue;
      ranked.push(column);
      available.delete(id);
    }
  }
  for (const preference of display.columns) {
    const column = available.get(preference.columnId);
    if (!column) continue;
    available.delete(column.id);
    ranked.push(column);
    if (preference.hidden && !requiredDisplayColumn(column)) hidden.add(column.id);
  }
  ranked.push(...available.values());
  let index = 0;
  return columns.map((column) => configurableSampleColumn(column) ? ranked[index++]! : column)
    .filter((column) => includeHidden || !hidden.has(column.id));
}

export function displaySampleNumber(raw: string, preference?: SampleColumnDisplay): string {
  if (!preference?.precisionMode || !/^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?$/u.test(raw)) return raw;
  const number = Number(raw);
  const { precisionMode, digits } = preference;
  if (!Number.isFinite(number) || !Number.isInteger(digits) || digits == null || digits > 9) return raw;
  const literal = raw.replace(/\.(?=[eE]|$)/u, ''); // Also accept the renderer's existing "1." and "1.e2".
  if (precisionMode === 'DecimalPlaces' && digits >= 0) {
    const fixed = number.toFixed(digits);
    const parsed = parseNumberDraft(literal, decimalDisplayRules);
    if (parsed.status !== 'valid') return raw;
    // If no significant digits are removed, the rendered value itself must be exact.
    // Otherwise keep legacy rounding only when the JS value round-trips to the supplied decimal.
    const noRounding = parsed.decimal.digits.length <= parsed.decimal.order + digits + 1;
    return compareNumberDrafts(literal, noRounding ? fixed : String(number), decimalDisplayRules) === 0 ? fixed : raw;
  }
  // Do not round the aliased Number when its decimal round-trip differs from the input.
  if (precisionMode === 'SignificantFigures' && digits >= 1 &&
      compareNumberDrafts(literal, String(number), decimalDisplayRules) === 0) return number.toPrecision(digits);
  return raw;
}

// Deliberately removing/changing a column cannot leave a stale preference behind.
// Its draft undo restores the original template and its display together.
export function reconcileSampleTableDisplay(
  template: SampleTemplate,
  options?: { allowConcentration?: boolean; hasFactor?: boolean },
): SampleTemplate {
  if (!template.display) return template;
  const allowConcentration = options?.allowConcentration ?? true;
  const hasFactor = options?.hasFactor ?? true;
  const columns = new Map(template.columns.map((column) => [column.id, column]));
  const preferences = template.display.columns.flatMap((item) => {
    if (item.columnId === 'concentration' && !allowConcentration) return [];
    if (item.columnId === 'factor' && !hasFactor) return [];
    if (fixedDisplayIds.has(item.columnId)) return [item];
    const column = columns.get(item.columnId);
    if (!column) return [];
    const next = { ...item };
    if (column.required) delete next.hidden;
    if (column.fieldType !== 'Number') {
      delete next.precisionMode;
      delete next.digits;
    }
    return [next];
  });
  if (JSON.stringify(preferences) === JSON.stringify(template.display.columns)) return template;
  return { ...template, display: preferences.length ? { columns: preferences } : undefined };
}
