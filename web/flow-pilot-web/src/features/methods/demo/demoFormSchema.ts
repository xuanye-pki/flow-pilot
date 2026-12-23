import { z } from 'zod';
import { i18n } from '../../../shared/i18n';
import { duplicateWavelengthIds, duplicateWavelengthMessage } from '../../../shared/scientific-ui/wavelength/wavelengthDraft';
import { compareNumberDrafts, numberIssueText, parseNumberDraft, type NumberRules } from '../../../shared/ui/inputs/numberDraft';
import { rangeOrderIssue } from '../../../shared/ui/inputs/rangeDraft';
import type { DemoMethodSelection } from './NewMethodDemoDialog';

export const wavelengthUnits = [{ id: 'nm', label: 'nm' }] as const;
export const timeUnits = [{ id: 's', label: 's' }] as const;
export const wavelengthRules = { min: 200, max: 900, required: true } as const;
export const intervalRules = { min: 0.01, required: true, allowScientificNotation: true } as const;

const quantity = z.object({ magnitude: z.string(), unit: z.string() });
const wavelength = z.object({ id: z.string(), wavelength: z.string() });
const fields = z.object({
  scan: z.object({ range: z.object({ start: quantity, end: quantity }), step: quantity }),
  timedrive: z.object({ wavelength: quantity, interval: quantity }),
  program: z.object({ rows: z.array(wavelength) }),
});
export type DemoFields = z.infer<typeof fields>;
export type DemoSection = keyof DemoFields;

export function demoSection(method: DemoMethodSelection['methodId']): DemoSection {
  if (method === 'scan' || method === 'scanningQuant') return 'scan';
  if (method === 'timedrive') return 'timedrive';
  return 'program';
}

function numberSchema(rules: NumberRules) {
  return z.string().superRefine((text, context) => {
    const result = parseNumberDraft(text, rules);
    if (result.status === 'invalid') context.addIssue({ code: 'custom', message: numberIssueText(result.issue, rules) });
  });
}

function quantitySchema(unit: string, rules: NumberRules) {
  return quantity.superRefine((value, context) => {
    const result = parseNumberDraft(value.magnitude, rules);
    if (result.status === 'invalid') context.addIssue({ code: 'custom', message: numberIssueText(result.issue, rules) });
    if (value.unit !== unit) context.addIssue({ code: 'custom', message: i18n.t('methods:demo.unitMismatch', { unit }) });
  });
}

const wavelengthField = quantitySchema('nm', wavelengthRules);
const sectionSchemas = {
  scan: z.object({
    range: z.object({ start: wavelengthField, end: wavelengthField }).superRefine(({ start, end }, context) => {
      const issue = rangeOrderIssue(compareNumberDrafts(start.magnitude, end.magnitude, wavelengthRules));
      if (issue) context.addIssue({ code: 'custom', path: ['end'], message: issue });
    }),
    step: quantitySchema('nm', intervalRules),
  }),
  timedrive: z.object({
    wavelength: wavelengthField,
    interval: quantitySchema('s', intervalRules),
  }),
  program: z.object({
    rows: z.array(wavelength.extend({ wavelength: numberSchema(wavelengthRules) })).min(1, i18n.t('methods:demo.atLeastOneRow'))
      .superRefine((rows, context) => {
        const duplicates = duplicateWavelengthIds(rows, wavelengthRules);
        rows.forEach((row, index) => {
          if (duplicates.has(row.id)) context.addIssue({ code: 'custom', path: [index, 'wavelength'], message: duplicateWavelengthMessage });
        });
      }),
  }),
};

export function validateDemoProgram(rows: DemoFields['program']['rows']) {
  return sectionSchemas.program.safeParse({ rows }).error?.issues ?? [];
}

export function formSchema(section: DemoSection) {
  return fields.superRefine((data, context) => {
    const result = sectionSchemas[section].safeParse(data[section]);
    if (!result.success) {
      for (const issue of result.error.issues) context.addIssue({ code: 'custom', path: [section, ...issue.path], message: issue.message });
    }
  });
}

export const defaultDemoFields: DemoFields = {
  scan: { range: { start: { magnitude: '400', unit: 'nm' }, end: { magnitude: '700', unit: 'nm' } }, step: { magnitude: '1', unit: 'nm' } },
  timedrive: { wavelength: { magnitude: '520', unit: 'nm' }, interval: { magnitude: '0.5', unit: 's' } },
  program: { rows: [{ id: 'wavelength-1', wavelength: '420' }, { id: 'wavelength-2', wavelength: '520' }] },
};
