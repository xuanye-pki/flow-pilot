import { parseNumberDraft, shiftDecimal } from '../../../shared/ui/inputs/numberDraft';

export function accessoryDefaultText(raw: string, min?: number, max?: number): string | undefined {
  if (raw.length > 64 || parseNumberDraft(raw, { min, max, allowScientificNotation: true }).status !== 'valid') return;
  const canonical = shiftDecimal(raw, 0);
  if (!canonical) return;
  const [whole, fractional = ''] = canonical.replace(/^-/, '').split('.');
  const coefficient = (whole + fractional).replace(/^0+/u, '');
  if (fractional.length > 28 || coefficient.length > 29 ||
      (coefficient.length === 29 && coefficient > '79228162514264337593543950335')) return;
  return canonical;
}
