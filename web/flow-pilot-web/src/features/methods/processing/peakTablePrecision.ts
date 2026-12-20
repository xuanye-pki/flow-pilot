// Match the pinned peak-table formatter; this string must never be used as a curve coordinate.
export function formatPeakNumber(value: number, decimals: number, significantFigures?: number | null): string {
  if (!Number.isFinite(value)) return '—';
  return significantFigures == null ? value.toFixed(decimals) : Number(value.toPrecision(significantFigures)).toString();
}
