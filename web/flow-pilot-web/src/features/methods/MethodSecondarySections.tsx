import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import Divider from '@mui/material/Divider';
import FormControlLabel from '@mui/material/FormControlLabel';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { useTranslation } from 'react-i18next';
import {
  FormCardGrid,
  FormSectionCard,
  FormSegmented,
  FormSelect,
  FormUnitInput,
} from '../../shared/ui/form';
import type { MethodBaselineCorrectionSettings, MethodOutputOptionsSettings } from './methodApi';
import {
  defaultBaselineCorrection,
  defaultOutputOptions,
  formatOutputNumber,
  isEnergyMode,
  type MethodFormFields,
} from './methodEditorStore';

export interface MethodCorrectionsSectionProps {
  fields: MethodFormFields;
  scan: boolean;
  readOnly: boolean;
  fieldErrors: Record<string, string>;
  inputRef: (field: string) => (el: HTMLElement | null) => void;
  setField: <K extends keyof MethodFormFields>(field: K, value: MethodFormFields[K]) => void;
  applyFields: (patch: Partial<MethodFormFields>) => void;
}

export function MethodCorrectionsSection({
  fields,
  scan,
  readOnly,
  fieldErrors,
  inputRef,
  setField,
  applyFields,
}: MethodCorrectionsSectionProps) {
  const { t } = useTranslation('methods');
  const isEnergy = isEnergyMode(fields.measurementMode);
  const disabled = readOnly || isEnergy;
  const correction: MethodBaselineCorrectionSettings = {
    ...defaultBaselineCorrection,
    ...fields.baselineCorrection,
  };
  const rawDraft = fields.baselineExpirationDraft;
  const expirationError =
    fieldErrors['configuration.baselineCorrection.expireTime'] ??
    (!disabled && !correction.neverExpire && rawDraft !== undefined && !/[eE]/.test(rawDraft)
      ? t('corrections.positiveIntegerError')
      : undefined);

  const updateCorrection = (patch: Partial<MethodBaselineCorrectionSettings>, clearDraft = false) => {
    const next: MethodBaselineCorrectionSettings = { ...correction, ...patch };
    if (clearDraft) {
      applyFields({ baselineCorrection: next, baselineExpirationDraft: undefined });
    } else {
      setField('baselineCorrection', next);
    }
  };

  const handleExpirationChange = (raw: string) => {
    const trimmed = raw.trim();
    const valid = /^\d+$/.test(trimmed) && Number.isSafeInteger(Number(trimmed)) && Number(trimmed) > 0;
    if (valid) {
      applyFields({
        baselineCorrection: { ...correction, expireTime: Number(trimmed) },
        baselineExpirationDraft: undefined,
      });
    } else {
      applyFields({
        baselineCorrection: correction,
        baselineExpirationDraft: raw,
      });
    }
  };

  return (
    <Stack
      component="section"
      aria-label={t('corrections.title')}
      tabIndex={-1}
      ref={inputRef('corrections')}
      spacing={2}
      sx={{ maxWidth: 960 }}
    >
      <Typography variant="h2">{t('corrections.title')}</Typography>

      {!scan ? (
        <Alert severity="info">{t('corrections.unsupported')}</Alert>
      ) : (
        <>
          {isEnergy && (
            <Alert severity="info">
              {t('corrections.energyAlert', { ordinate: fields.measurementMode })}
            </Alert>
          )}

          <FormCardGrid minTwoColWidth={680} sx={{ alignItems: 'start' }}>
            <FormSectionCard title={t('corrections.cardDetermination')} contentSx={{ containerType: 'inline-size' }}>
              <FormSelect
                label={t('corrections.collectionMode')}
                disabled={disabled}
                inputRef={inputRef('configuration.baselineCorrection.collectionType')}
                value={correction.collectionType}
                options={[
                  { value: 'AlwaysTaskStart', label: t('corrections.alwaysStart') },
                  { value: 'AsRequiredTaskStart', label: t('corrections.asRequiredStart') },
                  { value: 'Import', label: t('corrections.importExisting') },
                ]}
                onChange={(collectionType) => updateCorrection({ collectionType })}
              />

              <Divider />

              <Stack sx={{ gap: 1.5, '@container (min-width: 510px)': { flexDirection: 'row', flexWrap: 'wrap' } }}>
                <FormControlLabel
                  control={
                    <Checkbox
                      disabled={disabled}
                      checked={fields.use100Baseline && !isEnergy}
                      slotProps={{ input: { ref: isEnergy ? undefined : inputRef('use100Baseline') } }}
                      onChange={(_, checked) => setField('use100Baseline', checked)}
                    />
                  }
                  label={t('corrections.use100Baseline')}
                />
                <FormControlLabel
                  control={
                    <Checkbox
                      disabled={disabled}
                      checked={fields.use0Baseline && !isEnergy}
                      slotProps={{ input: { ref: isEnergy ? undefined : inputRef('use0Baseline') } }}
                      onChange={(_, checked) => setField('use0Baseline', checked)}
                    />
                  }
                  label={t('corrections.use0Baseline')}
                />
              </Stack>
            </FormSectionCard>

            <FormSectionCard title={t('corrections.cardExpiration')} contentSx={{ containerType: 'inline-size' }}>
              <Box
                sx={{
                  display: 'grid',
                  gap: 1.5,
                  alignItems: 'start',
                  '@container (min-width: 350px)': {
                    gridTemplateColumns: 'auto minmax(0, 240px)',
                    justifyContent: 'start',
                    '& .MuiFormControlLabel-root': {
                      mt: 'calc(18px + var(--wb-label-gap))',
                      minHeight: 'var(--wb-control)',
                    },
                  },
                }}
              >
                <FormControlLabel
                  control={
                    <Checkbox
                      disabled={disabled}
                      checked={correction.neverExpire}
                      slotProps={{ input: { ref: inputRef('configuration.baselineCorrection.neverExpire') } }}
                      onChange={(_, neverExpire) => updateCorrection({ neverExpire }, true)}
                    />
                  }
                  label={t('corrections.neverExpire')}
                />

                <FormUnitInput
                  id="baseline-expiration"
                  label={t('corrections.expiresIn')}
                  disabled={disabled || correction.neverExpire}
                  integer
                  positive
                  min={1}
                  inputRef={inputRef('configuration.baselineCorrection.expireTime')}
                  value={
                    disabled || correction.neverExpire
                      ? correction.expireTime ?? 8
                      : fields.baselineExpirationDraft ?? correction.expireTime ?? 8
                  }
                  error={expirationError}
                  onValueChange={handleExpirationChange}
                  unitValue={correction.expireUnit}
                  onUnitChange={(expireUnit) => updateCorrection({ expireUnit })}
                  unitOptions={[
                    { value: 'hours', label: t('corrections.unitHours') },
                    { value: 'days', label: t('corrections.unitDays') },
                  ]}
                  unitWidth={102}
                  sx={{ maxWidth: 240 }}
                />
              </Box>
            </FormSectionCard>
          </FormCardGrid>
        </>
      )}

      <Alert severity="info">{t('corrections.draftOnlyNote')}</Alert>
    </Stack>
  );
}

export interface MethodOutputOptionsSectionProps {
  fields: MethodFormFields;
  readOnly: boolean;
  setField: <K extends keyof MethodFormFields>(field: K, value: MethodFormFields[K]) => void;
}

export function MethodOutputOptionsSection({ fields, readOnly, setField }: MethodOutputOptionsSectionProps) {
  const { t } = useTranslation('methods');
  const options: MethodOutputOptionsSettings = {
    ...defaultOutputOptions,
    ...fields.outputOptions,
  };
  const decimal = options.precisionMode === 'Decimal';
  const digits = decimal ? options.decimalPlaces : options.sigFigs;
  const example = formatOutputNumber(12.3456789, options);

  const updateOptions = (patch: Partial<MethodOutputOptionsSettings>) => {
    setField('outputOptions', { ...options, ...patch });
  };

  return (
    <Stack component="section" aria-label={t('outputOptions.title')} spacing={2} sx={{ maxWidth: 960 }}>
      <Typography variant="h2">{t('outputOptions.title')}</Typography>

      <FormCardGrid minTwoColWidth={680} sx={{ alignItems: 'start' }}>
        <FormSectionCard title={t('outputOptions.cardReport')} contentSx={{ containerType: 'inline-size' }}>
          <Box
            sx={{
              display: 'grid',
              gap: 'var(--wb-field-gap)',
              '@container (min-width: 500px)': { gridTemplateColumns: 'minmax(0, 1.2fr) minmax(0, 1fr)' },
            }}
          >
            <FormSelect
              label={t('outputOptions.reportTemplate')}
              disabled={readOnly}
              value={options.reportTemplate}
              options={[
                { value: 'Standard_Quant_Report_v2', label: 'Standard_Quant_Report (rev. 2)' },
                { value: 'USP_UV_Compliance_Report', label: 'USP_UV_Compliance_Report' },
                { value: 'Compact_Summary_A4', label: 'Compact_Summary_A4' },
              ]}
              onChange={(reportTemplate) => updateOptions({ reportTemplate })}
            />

            <FormSelect
              label={t('outputOptions.printFreq')}
              disabled={readOnly}
              value={options.printFreq}
              options={[
                { value: 'OnDemand', label: t('outputOptions.freqOnDemand') },
                { value: 'AfterEachSample', label: t('outputOptions.freqAfterSample') },
                { value: 'WhenTaskCompleted', label: t('outputOptions.freqTaskCompleted') },
              ]}
              onChange={(printFreq) => updateOptions({ printFreq })}
            />
          </Box>

          <Divider />

          <FormControlLabel
            control={
              <Checkbox
                disabled={readOnly}
                checked={options.saveToDb}
                onChange={(_, saveToDb) => updateOptions({ saveToDb })}
              />
            }
            label={t('outputOptions.saveToDb')}
          />
        </FormSectionCard>

        <FormSectionCard title={t('outputOptions.cardPrecision')} contentSx={{ containerType: 'inline-size' }}>
          <Box
            sx={{
              display: 'grid',
              gridTemplateColumns: 'minmax(0, 1fr)',
              '@container (min-width: 355px)': { gridTemplateColumns: 'minmax(0, 1fr) 92px' },
              gap: 1.25,
              alignItems: 'start',
            }}
          >
            <FormSegmented
              label={t('outputOptions.precisionMode')}
              disabled={readOnly}
              value={options.precisionMode}
              options={[
                { value: 'Decimal', label: t('outputOptions.decimalPlaces') },
                { value: 'SigFigs', label: t('outputOptions.sigFigs') },
              ]}
              onChange={(precisionMode) => updateOptions({ precisionMode })}
            />

            <FormSelect<number>
              label={t('outputOptions.digits')}
              numeric
              disabled={readOnly}
              value={digits}
              options={Array.from({ length: decimal ? 10 : 9 }, (_, i) => {
                const value = decimal ? i : i + 1;
                return { value, label: String(value) };
              })}
              onChange={(value) =>
                updateOptions(decimal ? { decimalPlaces: value } : { sigFigs: value })
              }
            />
          </Box>

          <Typography className="tabular-nums" sx={{ textAlign: 'right' }} aria-live="polite">
            12.3456789 → {example}
          </Typography>

          <Divider />

          <FormControlLabel
            control={
              <Checkbox
                disabled={readOnly}
                checked={options.linearInterpolation}
                onChange={(_, linearInterpolation) => updateOptions({ linearInterpolation })}
              />
            }
            label={t('outputOptions.linearInterpolation')}
          />
        </FormSectionCard>
      </FormCardGrid>

      <Alert severity="info" role="status">
        {t('outputOptions.draftOnlyNote')}
      </Alert>
    </Stack>
  );
}
