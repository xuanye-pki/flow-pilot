import { i18n } from '../../i18n';

export interface RangeDraft<T = string> { start: T; end: T }
export type RangeOrder = 'ascending' | 'ascending-or-equal' | 'descending' | 'descending-or-equal';

export function rangeOrderIssue(comparison: number | undefined, order: RangeOrder = 'ascending'): string | undefined {
  if (comparison === undefined) return undefined;
  switch (order) {
    case 'ascending': return comparison < 0 ? undefined : i18n.t('common:range.ascending');
    case 'ascending-or-equal': return comparison <= 0 ? undefined : i18n.t('common:range.ascendingOrEqual');
    case 'descending': return comparison > 0 ? undefined : i18n.t('common:range.descending');
    case 'descending-or-equal': return comparison >= 0 ? undefined : i18n.t('common:range.descendingOrEqual');
  }
}
