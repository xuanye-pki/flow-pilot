import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import { FormGrid } from '../../../shared/ui/forms/FormLayout';
import { SearchSelect, type SelectOption } from '../../../shared/ui/inputs/SearchSelect';

const instrumentTypes: readonly SelectOption<'mid-range' | 'high-end'>[] = [
  { value: 'mid-range', label: 'Mid-range' },
  { value: 'high-end', label: 'High-end', disabled: true },
];
const methods = {
  scan: 'Scan',
  scanningQuant: 'Scanning quant',
  timedrive: 'Timedrive',
  wavelengthQuant: 'Wavelength quant',
  wavelengthProgram: 'Wavelength program',
};
type Method = keyof typeof methods;

// Illustrative registry for the stories. The production capability matrix comes from the owning feature contract.
const models: readonly (SelectOption & { methods: readonly Method[] })[] = [
  { value: 'lambda-35-peak', label: 'Lambda 35 Peak', methods: ['scan', 'scanningQuant', 'timedrive'] },
  { value: 'lambda-365-plus', label: 'Lambda 365(+)', methods: ['scan', 'wavelengthQuant', 'wavelengthProgram'] },
];
const instrumentModels: readonly SelectOption[] = models;
const methodKeys = Object.keys(methods) as Method[];

export interface DemoMethodSelection {
  modelId: string;
  modelLabel: string;
  methodId: Method;
  methodLabel: string;
}

export function NewMethodDemoDialog({ showInstrumentType, onClose, onCreate }: {
  showInstrumentType: boolean;
  onClose: () => void;
  onCreate: (selection: DemoMethodSelection) => void;
}) {
  const { t } = useTranslation('methods');
  const titleId = useId();
  const [instrumentType, setInstrumentType] = useState<'mid-range' | 'high-end' | null>(showInstrumentType ? null : 'mid-range');
  const [modelId, setModel] = useState<string | null>(null);
  const [method, setMethod] = useState<Method | null>(null);
  const [methodCleared, setMethodCleared] = useState(false);
  const model = models.find((option) => option.value === modelId);
  const ready = instrumentType === 'mid-range' && model && method && model.methods.includes(method);
  const typeOptions = instrumentTypes.map((option) => option.disabled
    ? { ...option, disabledReason: t('demo.typeDisabledReason') } : option);
  return <Dialog open onClose={onClose} fullWidth maxWidth="sm" aria-labelledby={titleId}>
    <DialogTitle id={titleId}>{t('demo.dialogTitle')}</DialogTitle>
    <DialogContent dividers>
      <FormGrid columns={1}>
        {showInstrumentType ? <SearchSelect label={t('demo.instrumentType')} options={typeOptions} required value={instrumentType}
          onChange={(type) => {
            setInstrumentType(type);
            if (type !== instrumentType) {
              setModel(null);
              setMethod(null);
              setMethodCleared(false);
            }
          }} /> : null}
        <SearchSelect label={t('demo.instrumentModel')} options={instrumentModels} value={modelId} required
          disabled={instrumentType !== 'mid-range'} onChange={(nextModel) => {
            setModel(nextModel);
            if (method && !models.find(({ value }) => value === nextModel)?.methods.includes(method)) {
              setMethod(null);
              setMethodCleared(true);
            }
          }} />
        <SearchSelect label={t('demo.methodType')} options={methodKeys.map((value) => {
          const enabled = model?.methods.includes(value);
          return { value, label: methods[value], disabled: !enabled, disabledReason: enabled ? undefined : t('demo.comboDisabledReason') };
        })} value={method} disabled={!model} required warning={methodCleared ? t('demo.modelChangedWarning') : undefined}
        onChange={(nextMethod) => { setMethod(nextMethod); setMethodCleared(false); }} />
      </FormGrid>
    </DialogContent>
    <DialogActions>
      <Button type="button" onClick={onClose}>{t('common.cancel')}</Button>
      <Button type="button" variant="contained" disabled={!ready} onClick={() => {
        if (ready) onCreate({ modelId: model.value, modelLabel: model.label, methodId: method, methodLabel: methods[method] });
      }}>{t('demo.createAndOpen')}</Button>
    </DialogActions>
  </Dialog>;
}
