import { useId, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { zodResolver } from '@hookform/resolvers/zod';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { Controller, FormProvider, useForm, useWatch } from 'react-hook-form';
import { QuantityRangeInput } from '../../../shared/scientific-ui/quantities/QuantityRangeInput';
import { WavelengthListEditor } from '../../../shared/scientific-ui/wavelength/WavelengthListEditor';
import { RHFQuantityInput } from '../../../shared/ui/form-adapters/rhf/fields';
import { FormGrid, FormSection } from '../../../shared/ui/forms/FormLayout';
import { ValidationSummary, type FormIssue } from '../../../shared/ui/forms/ValidationSummary';
import { ReadOnlyField } from '../../../shared/ui/inputs/ReadOnlyField';
import { defaultDemoFields, demoSection, formSchema, intervalRules, timeUnits, validateDemoProgram, wavelengthRules, wavelengthUnits,
  type DemoFields } from './demoFormSchema';
import { NewMethodDemoDialog, type DemoMethodSelection } from './NewMethodDemoDialog';

export type DemoSubmission = {
  [Section in keyof DemoFields]: { section: Section; parameters: DemoFields[Section] };
}[keyof DemoFields] & { modelId: string; methodId: DemoMethodSelection['methodId'] };

function MethodDraftEditor({ selection, onSave }: { selection: DemoMethodSelection; onSave: (submission: DemoSubmission) => void }) {
  const { t } = useTranslation('methods');
  const id = useId();
  const section = demoSection(selection.methodId);
  const resolver = useMemo(() => zodResolver(formSchema(section)), [section]);
  const form = useForm<DemoFields>({ defaultValues: defaultDemoFields, resolver, shouldFocusError: false, mode: 'onBlur' });
  const { control, reset, formState: { errors, isDirty, submitCount } } = form;
  const programRows = useWatch({ control, name: 'program.rows', disabled: section !== 'program' });
  const [saved, setSaved] = useState(false);
  const wavelengthInputId = `${id}-wavelength`;
  const scanStartId = `${id}-scan`;
  const rowsId = `${id}-rows`;
  const issues: FormIssue[] = [];
  const rowErrors = new Map<string, string>();

  function addIssue(path: string, message?: string) {
    if (message) issues.push({ path, sectionId: `${id}-parameters`, message, severity: 'error' });
  }

  if (section === 'scan') {
    addIssue(scanStartId, errors.scan?.range?.start?.message);
    addIssue(`${scanStartId}-end`, errors.scan?.range?.end?.message);
    addIssue(`${id}-step`, errors.scan?.step?.message);
  } else if (section === 'timedrive') {
    addIssue(wavelengthInputId, errors.timedrive?.wavelength?.message);
    addIssue(`${id}-interval`, errors.timedrive?.interval?.message);
  } else {
    const programErrors = submitCount ? validateDemoProgram(programRows) : [];
    for (const { path, message } of programErrors) {
      const index = typeof path[1] === 'number' ? path[1] : -1;
      const row = programRows[index];
      if (row) {
        rowErrors.set(row.id, message);
        addIssue(`${rowsId}-${row.id}`, t('demo.rowErrorPrefix', { index: index + 1, message }));
      } else {
        addIssue(rowsId, message);
      }
    }
  }

  function locate({ path, sectionId }: FormIssue) {
    (document.getElementById(path) ?? document.getElementById(sectionId))?.focus();
  }

  const save = form.handleSubmit((data) => {
    const identity = { modelId: selection.modelId, methodId: selection.methodId };
    if (section === 'scan') onSave({ ...identity, section, parameters: data.scan });
    if (section === 'timedrive') onSave({ ...identity, section, parameters: data.timedrive });
    if (section === 'program') onSave({ ...identity, section, parameters: data.program });
    reset(data);
    setSaved(true);
  });

  return <FormProvider {...form}>
    <Stack component="form" noValidate spacing={2} onSubmit={(event) => event.preventDefault()}>
      <FormGrid>
        <ReadOnlyField label={t('demo.instrumentModel')} value={selection.modelLabel} />
        <ReadOnlyField label={t('demo.methodType')} value={selection.methodLabel} />
      </FormGrid>
      <FormSection title={t('demo.parametersTitle')} id={`${id}-parameters`}>
        <FormGrid columns={section === 'program' ? 1 : 2}>
          {section === 'scan' ? <>
            <Box sx={{ gridColumn: '1 / -1' }}>
              <Controller control={control} name="scan.range" render={({ field: { ref, ...field } }) => (
                <QuantityRangeInput {...field} {...wavelengthRules} id={scanStartId} inputRef={ref} label={t('demo.scanRange')}
                  startLabel={t('demo.startWavelength')} endLabel={t('demo.endWavelength')} quantityKind="wavelength" units={wavelengthUnits}
                  startError={errors.scan?.range?.start?.message} endError={errors.scan?.range?.end?.message} />
              )} />
            </Box>
            <RHFQuantityInput control={control} name="scan.step" id={`${id}-step`} label={t('demo.wavelengthStep')}
              quantityKind="wavelength" units={wavelengthUnits} {...intervalRules} />
          </> : null}
          {section === 'timedrive' ? <>
            <RHFQuantityInput control={control} name="timedrive.wavelength" id={wavelengthInputId} label={t('demo.wavelength')}
              quantityKind="wavelength" units={wavelengthUnits} {...wavelengthRules} />
            <RHFQuantityInput control={control} name="timedrive.interval" id={`${id}-interval`} label={t('demo.samplingInterval')}
              quantityKind="time" units={timeUnits} {...intervalRules} />
          </> : null}
          {section === 'program' ? (
            <Box id={rowsId} tabIndex={-1}>
              <Controller control={control} name="program.rows" render={({ field }) => (
                <WavelengthListEditor id={rowsId} label={t('demo.wavelengthProgram')} value={field.value} onBlur={field.onBlur}
                  onChange={field.onChange} errors={rowErrors} duplicatePolicy="reject" {...wavelengthRules} />
              )} />
            </Box>
          ) : null}
        </FormGrid>
      </FormSection>
      {submitCount ? <ValidationSummary issues={issues} onLocate={locate} /> : null}
      <Stack direction="row" spacing={1} useFlexGap sx={{ flexWrap: 'wrap' }}>
        <Button type="button" variant="contained" onClick={() => void save()}>{t('demo.saveDemo')}</Button>
        <Button type="button" onClick={() => reset()}>{t('demo.resetSaved')}</Button>
      </Stack>
      {saved && !isDirty ? <Typography role="status" variant="body2">{t('demo.savedStatus')}</Typography> : null}
    </Stack>
  </FormProvider>;
}

export function MethodControlsDemo({ showInstrumentType, onSave }: {
  showInstrumentType: boolean;
  onSave?: (submission: DemoSubmission) => void;
}) {
  const { t } = useTranslation('methods');
  const [dialogOpen, setDialogOpen] = useState(false);
  const [selection, setSelection] = useState<DemoMethodSelection>();
  const [editorKey, setEditorKey] = useState(0);
  return <Stack spacing={2}>
    <Alert severity="info">{t('demo.notice')}</Alert>
    <Button type="button" variant="outlined" sx={{ alignSelf: 'flex-start' }} onClick={() => setDialogOpen(true)}>{t('demo.newMethodButton')}</Button>
    {dialogOpen ? <NewMethodDemoDialog showInstrumentType={showInstrumentType} onClose={() => setDialogOpen(false)}
      onCreate={(next) => {
        setSelection(next);
        setEditorKey((key) => key + 1);
        setDialogOpen(false);
      }} /> : null}
    {selection ? <MethodDraftEditor key={editorKey} selection={selection} onSave={(submission) => onSave?.(submission)} /> : null}
  </Stack>;
}
