import { i18n } from '../../../shared/i18n';
import { parseNumberDraft, shiftDecimal } from '../../../shared/ui/inputs/numberDraft';
import type { CreateMethodPayload, MethodValidationIssue } from '../api/methodApi';

export type WavelengthProgramConfiguration = Extract<CreateMethodPayload['configuration'], { methodType: 'WavelengthProgram' }>;
export type WavelengthRow = { id: string; wavelengthNm: number };
export type WavelengthDraftRow = { id: string; input: string };
export type WavelengthDecimalText = { id: string; text: string };

// Spectrum UV 95cca4f defines this same discrete range for all four editor-supported models.
export const discreteWavelengthLimits = { min: 190, max: 1100, count: 1000 } as const;
export const wavelengthPath = 'configuration.wavelengths';
export const wavelengthRowPath = (index: number) => `${wavelengthPath}[${index}].wavelengthNm`;
export const defaultWavelengthProgramRows = () => [260, 280, 320].map(wavelengthNm => ({ id: crypto.randomUUID(), wavelengthNm }));

export function normalizeWavelengthDecimal(input: string): string | undefined {
  const result = parseNumberDraft(input.trim(), { required: true, allowScientificNotation: true,
    min: discreteWavelengthLimits.min, max: discreteWavelengthLimits.max });
  if (result.status !== 'valid') return undefined;
  const canonical = shiftDecimal(input.trim(), 0);
  if (!canonical) return undefined;
  // Keep values within the C# decimal coefficient instead of narrowing the user's text to binary64.
  const coefficient = canonical.replace('.', '');
  if (coefficient.length > 29 ||
      (coefficient.length === 29 && coefficient > '79228162514264337593543950335')) return undefined;
  return canonical;
}

export function readWavelengthDraft(rows: readonly WavelengthDraftRow[]): { values: WavelengthRow[]; issues: MethodValidationIssue[]; decimalText: WavelengthDecimalText[] } {
  const values: WavelengthRow[] = [];
  const issues: MethodValidationIssue[] = [];
  const decimalText: WavelengthDecimalText[] = [];
  if (!rows.length || rows.length > discreteWavelengthLimits.count)
    issues.push({ severity: 'error', field: wavelengthPath, code: 'InvalidWavelengthCount', message: i18n.t('methods:wavelengthProgram.draft.invalidCount') });
  rows.forEach(({ id, input }, index) => {
    const exact = normalizeWavelengthDecimal(input);
    if (exact === undefined) {
      issues.push({ severity: 'error', field: wavelengthRowPath(index), code: 'InvalidDiscreteWavelength',
        message: i18n.t('methods:wavelengthProgram.draft.invalidRow', { index: index + 1 }) });
    } else {
      const wavelengthNm = Number(exact);
      values.push({ id, wavelengthNm });
      if (String(wavelengthNm) !== exact) decimalText.push({ id, text: exact });
    }
  });
  return { values, issues, decimalText };
}

export function readWavelengthBatch(input: string, rows: readonly WavelengthDraftRow[]): {
  values: string[]; skipped: number; error?: string;
} {
  const tokens = input.trim().split(/[,，\s]+/u).filter(Boolean);
  if (!tokens.length) return { values: [], skipped: 0, error: i18n.t('methods:wavelengthProgram.draft.batchEmpty') };
  if (tokens.length > discreteWavelengthLimits.count)
    return { values: [], skipped: 0, error: i18n.t('methods:wavelengthProgram.draft.batchMax') };
  const seen = new Set(rows.map(row => normalizeWavelengthDecimal(row.input)));
  const values: string[] = [];
  let skipped = 0;
  for (const [index, token] of tokens.entries()) {
    const value = normalizeWavelengthDecimal(token);
    if (value === undefined) return { values: [], skipped: 0,
      error: i18n.t('methods:wavelengthProgram.draft.batchInvalidToken', { index: index + 1, token: token.slice(0, 32) }) };
    if (seen.has(value)) { skipped += 1; continue; }
    seen.add(value);
    values.push(value);
  }
  if (rows.length + values.length > discreteWavelengthLimits.count)
    return { values: [], skipped: 0, error: i18n.t('methods:wavelengthProgram.draft.batchOverflow') };
  return { values, skipped };
}
