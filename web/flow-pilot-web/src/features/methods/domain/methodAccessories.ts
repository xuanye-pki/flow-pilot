import type { components } from '../../../infrastructure/http/generated/schema';
import type { SampleTemplate } from './methodSampleTemplate';

export type MethodAccessories = components['schemas']['MethodAccessories'];
export type LinearCellChanger = components['schemas']['LinearCellChangerSettings'];
export const CELL_CHANGER_PATH = 'configuration.accessories.linearCellChanger';

export function physicalSlots(count: number) {
  return Array.from({ length: count }, (_, index) => index + 1);
}

export function defaultCellChanger(counts: readonly number[]): LinearCellChanger {
  const slotCount = counts.includes(8) ? 8 : counts[0] ?? 0;
  return { enabled: false, slotCount, enabledSlots: physicalSlots(slotCount), autozeroEveryCell: true, autozeroCell: 1 };
}

export function assignSampleCells(
  template: SampleTemplate | null | undefined,
  changer: LinearCellChanger | null | undefined,
  mode: 'remap' | 'added',
  previous?: SampleTemplate | null,
) {
  const slots = changer?.enabledSlots;
  if (!template || !changer?.enabled || !slots?.length) return template;

  const oldRows = mode === 'added' ? new Set(previous?.rows.map((row) => row.id)) : undefined;
  const enabled = new Set(slots);
  const rows = template.rows.map((row, index) =>
    (oldRows?.has(row.id) || (row.cell != null && enabled.has(row.cell)))
      ? row : { ...row, cell: slots[index % slots.length]! });
  return rows.every((row, index) => row === template.rows[index]) ? template : { ...template, rows };
}
