export interface RangeDraft<T = string> { start: T; end: T }
export type RangeOrder = 'ascending' | 'ascending-or-equal' | 'descending' | 'descending-or-equal';

export function rangeOrderIssue(comparison: number | undefined, order: RangeOrder = 'ascending'): string | undefined {
  if (comparison === undefined) return undefined;
  switch (order) {
    case 'ascending': return comparison < 0 ? undefined : '结束值必须大于起始值。';
    case 'ascending-or-equal': return comparison <= 0 ? undefined : '结束值不能小于起始值。';
    case 'descending': return comparison > 0 ? undefined : '结束值必须小于起始值。';
    case 'descending-or-equal': return comparison >= 0 ? undefined : '结束值不能大于起始值。';
  }
}
