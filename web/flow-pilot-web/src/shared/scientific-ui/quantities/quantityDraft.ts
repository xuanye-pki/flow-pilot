import { compareNumberDrafts, parseNumberDraft, type NumberRules } from '../../ui/inputs/numberDraft';

export interface QuantityDraft { magnitude: string; unit: string }
export interface UnitOption { id: string; label: string }

export interface QuantityContract {
  quantityKind: string;
  units: readonly UnitOption[];
  convert?: (value: Readonly<QuantityDraft>, toUnit: string) => string | null;
}

export function hasQuantityUnit(unit: string, contract: QuantityContract): boolean {
  return contract.units.some((option) => option.id === unit);
}

export function convertQuantity(value: QuantityDraft, toUnit: string, contract: QuantityContract, rules: NumberRules = {}): QuantityDraft | null {
  if (!hasQuantityUnit(toUnit, contract)) return null;
  if (!value.magnitude) return { magnitude: '', unit: toUnit };
  if (!hasQuantityUnit(value.unit, contract) || parseNumberDraft(value.magnitude, rules).status !== 'valid') return null;
  const magnitude = value.unit === toUnit ? value.magnitude : contract.convert?.(value, toUnit);
  return typeof magnitude === 'string' && parseNumberDraft(magnitude, rules).status === 'valid' ? { magnitude, unit: toUnit } : null;
}

export function compareQuantities(start: QuantityDraft, end: QuantityDraft, contract: QuantityContract, rules: NumberRules = {}) {
  if (!hasQuantityUnit(start.unit, contract) || !hasQuantityUnit(end.unit, contract)) return undefined;
  if (parseNumberDraft(start.magnitude, rules).status !== 'valid' || parseNumberDraft(end.magnitude, rules).status !== 'valid') return undefined;
  const notation = { allowScientificNotation: rules.allowScientificNotation };
  const comparableEnd = convertQuantity(end, start.unit, contract, notation);
  return comparableEnd ? compareNumberDrafts(start.magnitude, comparableEnd.magnitude, notation) : undefined;
}
