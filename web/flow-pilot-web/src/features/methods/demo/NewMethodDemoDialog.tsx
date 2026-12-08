import { useId, useState } from 'react';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import { FormGrid } from '../../../shared/ui/forms/FormLayout';
import { SearchSelect, type SelectOption } from '../../../shared/ui/inputs/SearchSelect';

const instrumentTypes: readonly SelectOption<'mid-range' | 'high-end'>[] = [
  { value: 'mid-range', label: 'Mid-range' },
  { value: 'high-end', label: 'High-end', disabled: true, disabledReason: '示例未配置此仪器类型' },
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
  const titleId = useId();
  const [instrumentType, setInstrumentType] = useState<'mid-range' | 'high-end' | null>(showInstrumentType ? null : 'mid-range');
  const [modelId, setModel] = useState<string | null>(null);
  const [method, setMethod] = useState<Method | null>(null);
  const [methodCleared, setMethodCleared] = useState(false);
  const model = models.find((option) => option.value === modelId);
  const ready = instrumentType === 'mid-range' && model && method && model.methods.includes(method);
  return <Dialog open onClose={onClose} fullWidth maxWidth="sm" aria-labelledby={titleId}>
    <DialogTitle id={titleId}>新建方法示例</DialogTitle>
    <DialogContent dividers>
      <FormGrid columns={1}>
        {showInstrumentType ? <SearchSelect label="仪器类型" options={instrumentTypes} required value={instrumentType}
          onChange={(type) => {
            setInstrumentType(type);
            if (type !== instrumentType) {
              setModel(null);
              setMethod(null);
              setMethodCleared(false);
            }
          }} /> : null}
        <SearchSelect label="仪器型号" options={instrumentModels} value={modelId} required
          disabled={instrumentType !== 'mid-range'} onChange={(nextModel) => {
            setModel(nextModel);
            if (method && !models.find(({ value }) => value === nextModel)?.methods.includes(method)) {
              setMethod(null);
              setMethodCleared(true);
            }
          }} />
        <SearchSelect label="方法类型" options={methodKeys.map((value) => {
          const enabled = model?.methods.includes(value);
          return { value, label: methods[value], disabled: !enabled, disabledReason: enabled ? undefined : '示例未配置此组合' };
        })} value={method} disabled={!model} required warning={methodCleared ? '仪器型号已变更，请重新选择方法类型。' : undefined}
        onChange={(nextMethod) => { setMethod(nextMethod); setMethodCleared(false); }} />
      </FormGrid>
    </DialogContent>
    <DialogActions>
      <Button type="button" onClick={onClose}>取消</Button>
      <Button type="button" variant="contained" disabled={!ready} onClick={() => {
        if (ready) onCreate({ modelId: model.value, modelLabel: model.label, methodId: method, methodLabel: methods[method] });
      }}>创建并打开编辑器</Button>
    </DialogActions>
  </Dialog>;
}
