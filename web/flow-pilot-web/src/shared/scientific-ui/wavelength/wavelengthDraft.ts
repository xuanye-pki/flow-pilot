import { i18n } from '../../i18n';
import { parseNumberDraft, type NumberRules } from '../../ui/inputs/numberDraft';

export interface WavelengthRow { id: string; wavelength: string }
export type DuplicateWavelengths = 'allow' | 'reject';
export const duplicateWavelengthMessage = i18n.t('common:wavelength.duplicate');

export function duplicateWavelengthIds(rows: readonly WavelengthRow[], rules: NumberRules = {}): ReadonlySet<string> {
  const duplicate = new Set<string>();
  const firstByValue = new Map<string, string>();
  for (const row of rows) {
    const result = parseNumberDraft(row.wavelength, rules);
    if (result.status !== 'valid') continue;
    const { sign, digits, order } = result.decimal;
    const key = `${sign}/${digits}/${order}`;
    const first = firstByValue.get(key);
    if (first !== undefined) {
      duplicate.add(first);
      duplicate.add(row.id);
    } else {
      firstByValue.set(key, row.id);
    }
  }
  return duplicate;
}
