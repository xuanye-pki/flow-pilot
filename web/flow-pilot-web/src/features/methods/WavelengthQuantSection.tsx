import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { FormField, FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { SearchSelect, type SelectOption } from '../../shared/ui/inputs/SearchSelect';
import { quantUnits } from './scanningQuantDraft';
import { normalizeWavelengthDecimal, type WavelengthDraftRow } from './wavelengthProgram';
import {
  analyticalIdPath, defaultWavelengthQuantSettings, firstBaseline, operandPath, peakOrdinate,
  type WavelengthQuantFields, type WavelengthQuantSettings,
} from './wavelengthQuantDraft';

type Operands = 'signalEndWavelengthId' | 'basePoint1WavelengthId' | 'basePoint2WavelengthId';

export function WavelengthQuantSection({ value, rows, onChange, inputRef, feedback }: {
  value: WavelengthQuantFields;
  rows: readonly WavelengthDraftRow[];
  onChange: (fields: WavelengthQuantFields) => void;
  inputRef: (key: string) => (node: HTMLElement | null) => void;
  feedback: (key: string) => { error: boolean; helperText?: string };
}) {
  const q = value.quant ?? defaultWavelengthQuantSettings;
  const update = <K extends keyof WavelengthQuantSettings>(key: K, next: WavelengthQuantSettings[K]) =>
    onChange({ ...value, quant: { ...q, [key]: next } });
  const options: SelectOption[] = rows.map((row, index) => {
    const nm = normalizeWavelengthDecimal(row.input);
    return { value: row.id, label: `第 ${index + 1} 行 · ${nm ? nm + ' nm' : '待完成波长'}`,
      disabled: !nm, disabledReason: !nm ? '请先填写有效波长。' : undefined };
  });
  const known = new Set(options.map(option => option.value));
  const peak = peakOrdinate(q.ordinateMode);
  const metadataSelect = (key: 'concentrationUnit' | 'ordinateMode' | 'baselineMode', label: string, items: SelectOption[]) =>
    <SearchSelect label={label} value={q[key]} required clearable={false} options={items}
      inputRef={inputRef(operandPath(key))} {...feedback(operandPath(key))}
      onChange={option => { if (option !== null) update(key, option); }} />;
  const operand = (key: Operands | 'primary', label: string, active: boolean) => {
    const primary = key === 'primary';
    const path = primary ? analyticalIdPath : operandPath(key);
    const selected = (primary ? value.analyticalWavelengthId : q[key]) ?? null;
    const missing = selected !== null && !known.has(selected);
    return <SearchSelect label={label} value={selected} required={active} disabled={!active && !missing}
      options={options} inputRef={inputRef(path)} {...feedback(path)}
      selectedOption={missing ? { value: selected, label: '原绑定波长已删除', disabled: true, disabledReason: '请重新选择，或清空未启用的绑定。' } : undefined}
      onChange={id => { if (primary) onChange({ ...value, analyticalWavelengthId: id }); else update(key, id); }} />;
  };
  const nameField = operandPath('componentName');
  return <Stack spacing={1.5}>
    <Typography variant="h2" ref={inputRef('quant')} tabIndex={-1}>比尔定律定量</Typography>
    <FormSection title="分析物与浓度">
      <FormGrid>
        <FormField label="分析物名称" {...feedback(nameField)}>
          {({ id, ...attributes }) => <TextField id={id} size="small" fullWidth value={q.componentName}
            inputRef={inputRef(nameField)} onChange={event => update('componentName', event.target.value)}
            error={feedback(nameField).error} slotProps={{ htmlInput: { ...attributes, maxLength: 200 } }} />}
        </FormField>
        {metadataSelect('concentrationUnit', '浓度单位', quantUnits.map(unit => ({ value: unit, label: unit })))}
      </FormGrid>
    </FormSection>
    <FormSection title="定量信号">
      <FormGrid>
        {metadataSelect('ordinateMode', '信号类型', [{ value: 'Wavelength', label: '单波长' },
          { value: 'PeakHeight', label: '峰高' }, { value: 'PeakArea', label: '峰面积' }])}
        {operand('primary', peak ? '信号起始波长' : '定量波长', true)}
        {operand('signalEndWavelengthId', '信号结束波长', peak)}
      </FormGrid>
    </FormSection>
    <FormSection title="信号基线">
      <FormGrid>
        {metadataSelect('baselineMode', '基线模式', [{ value: 'None', label: '无' },
          { value: 'OnePoint', label: '单点基线' }, { value: 'TwoPoint', label: '双点基线' }])}
        {operand('basePoint1WavelengthId', '基线点 1', firstBaseline(q.baselineMode))}
        {operand('basePoint2WavelengthId', '基线点 2', q.baselineMode === 'TwoPoint')}
      </FormGrid>
    </FormSection>
  </Stack>;
}
