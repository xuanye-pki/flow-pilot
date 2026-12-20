import { useId } from 'react';
import { Box, Stack, TextField, Typography } from '@mui/material';
import ArrowRightAltIcon from '@mui/icons-material/ArrowRightAlt';
import { FormField, FormGrid, FormSection } from '../../shared/ui/forms/FormLayout';
import { NumberInput } from '../../shared/ui/inputs/NumberInput';
import { SearchSelect } from '../../shared/ui/inputs/SearchSelect';
import { ScanCollectionCard, ScanEstimateFrame } from './ScanCycleAndPreview';
import { activeQuantWavelengths, quantPaths, quantUnits, type estimateScanningQuantAcquisition,
  type ScanningQuantAcquisitionInputs, type ScanningQuantFields } from './scanningQuantDraft';

type Feedback = {
  inputRef: (path: string) => (node: HTMLElement | null) => void;
  feedback: (path: string) => { error: boolean; helperText?: string };
};

type QuantAcquisitionPlan = ReturnType<typeof estimateScanningQuantAcquisition>;

export function ScanningQuantAcquisition({ fields, value, plan, onChange, onSpeedChange, inputRef, feedback }: Feedback & {
  fields: ScanningQuantAcquisitionInputs;
  value: ScanningQuantFields;
  plan: QuantAcquisitionPlan;
  onChange: (key: 'startWavelengthInput' | 'endWavelengthInput' | 'intervalInput', raw: string) => void;
  onSpeedChange: (raw: string) => void;
}) {
  const titleId = useId();
  const seconds = plan?.seconds;
  return <Stack component="section" aria-labelledby={titleId} spacing={1.5}>
    <Box sx={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 1 }}>
      <Typography id={titleId} component="h2" variant="h2">扫描定量 · 采集参数</Typography>
      <ScanEstimateFrame label="扫描定量估算">
        <Typography variant="body2">预计采点：<strong>{plan ? `${plan.points.toLocaleString('zh-CN')} 点` : '—'}</strong></Typography>
        <Typography variant="body2">预计扫描时间：<strong>{seconds === undefined ? '—'
          : `${seconds < 0.1 || seconds >= 1e6 ? seconds.toExponential(2) : seconds.toFixed(1)} s`}</strong></Typography>
      </ScanEstimateFrame>
    </Box>
    <ScanCollectionCard title="1. 测量范围" meta="190–1100 nm">
      <FormGrid>
        <NumberInput label="起始波长 (nm)" required value={fields.startWavelengthInput} min={190} max={1100}
          inputRef={inputRef(quantPaths.start)} {...feedback(quantPaths.start)} onChange={raw => onChange('startWavelengthInput', raw)} />
        <NumberInput label="结束波长 (nm)" required value={fields.endWavelengthInput} min={190} max={1100}
          inputRef={inputRef(quantPaths.end)} {...feedback(quantPaths.end)} onChange={raw => onChange('endWavelengthInput', raw)} />
      </FormGrid>
    </ScanCollectionCard>
    <ScanCollectionCard title="2. 采集参数">
      <FormGrid>
        <NumberInput label="扫描速度 (nm/min)" required value={value.speedInput}
          inputRef={inputRef(quantPaths.speed)} {...feedback(quantPaths.speed)} onChange={onSpeedChange} />
        <NumberInput label="采点间隔 (nm)" required value={fields.intervalInput}
          inputRef={inputRef(quantPaths.interval)} {...feedback(quantPaths.interval)} onChange={raw => onChange('intervalInput', raw)} />
      </FormGrid>
    </ScanCollectionCard>
  </Stack>;
}

export function ScanningQuantAcquisitionPreview({ plan, analyte, concentrationUnit }: {
  plan: QuantAcquisitionPlan;
  analyte: string;
  concentrationUnit?: string;
}) {
  return <Box component="section" aria-label="扫描定量预览" sx={{ mb: 1.5, pb: 1.25, borderBottom: '1px solid var(--wb-rule)' }}>
    <Stack spacing={0.75}>
      <Typography variant="body2" component="h2" sx={{ fontWeight: 600 }}>扫描范围</Typography>
      {plan ? <>
        <Box role="group" aria-label="扫描方向（起始到结束）"
          sx={{ display: 'grid', gridTemplateColumns: 'minmax(0, 1fr) auto minmax(0, 1fr)',
            alignItems: 'center', gap: 1, p: 0.75, border: '1px solid var(--wb-rule)',
            borderRadius: 'var(--wb-radius)', bgcolor: 'background.paper', overflowWrap: 'anywhere',
            fontVariantNumeric: 'tabular-nums' }}>
          <Box>
            <Typography variant="caption" component="div" color="text.secondary">起始波长</Typography>
            <Typography variant="body2">{plan.start} nm</Typography>
          </Box>
          <ArrowRightAltIcon aria-hidden="true" fontSize="small" color="primary" />
          <Box sx={{ textAlign: 'end' }}>
            <Typography variant="caption" component="div" color="text.secondary">结束波长</Typography>
            <Typography variant="body2">{plan.end} nm</Typography>
          </Box>
        </Box>
        {analyte && <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
          分析物：{analyte}{concentrationUnit ? ` (${concentrationUnit})` : ''}
        </Typography>}
        <Typography variant="caption" color="text.secondary">草稿估算，不含仪器额外耗时，不代表实测数据或可执行性。</Typography>
      </> : <Typography variant="caption" color="text.secondary">暂无预览。请核对当前采集参数。</Typography>}
    </Stack>
  </Box>;
}

export function ScanningQuantSection({ value, range, onChange, inputRef, feedback }: Feedback & {
  value: ScanningQuantFields; range?: string;
  onChange: (key: keyof ScanningQuantFields, raw: string) => void;
}) {
  const active = activeQuantWavelengths(value);
  const select = (key: 'concentrationUnit' | 'ordinateMode' | 'baselineMode', label: string, options: { value: string; label: string }[]) =>
    <SearchSelect label={label} required clearable={false} value={value[key]} options={options}
      inputRef={inputRef(quantPaths[key])} {...feedback(quantPaths[key])}
      onChange={item => { if (item !== null) onChange(key, item); }} />;
  const wave = (key: keyof typeof active, label: string) =>
    <NumberInput label={label + ' (nm)'} disabled={!active[key]} required={active[key]} value={value[key]} min={190} max={1100}
      inputRef={inputRef(quantPaths[key])} {...feedback(quantPaths[key])} onChange={raw => onChange(key, raw)} />;
  return <Stack spacing={1.5}>
    <Typography variant="h2" ref={inputRef('quant')} tabIndex={-1}>比尔定律定量</Typography>
    {range && <Typography variant="body2" color="text.secondary">当前采集范围：{range} nm。信号和启用的基线波长必须在该范围内。</Typography>}
    <FormSection title="分析物与浓度">
      <FormGrid>
        <FormField label="分析物名称" {...feedback(quantPaths.componentName)}>
          {({ id, ...attributes }) => <TextField id={id} size="small" fullWidth value={value.componentName}
            inputRef={inputRef(quantPaths.componentName)} onChange={event => onChange('componentName', event.target.value)}
            error={feedback(quantPaths.componentName).error} slotProps={{ htmlInput: { ...attributes, maxLength: 200 } }} />}
        </FormField>
        {select('concentrationUnit', '浓度单位', quantUnits.map(unit => ({ value: unit, label: unit })))}
      </FormGrid>
    </FormSection>
    <FormSection title="定量信号">
      <FormGrid>
        {select('ordinateMode', '信号类型', [{ value: 'Wavelength', label: '单波长' },
          { value: 'PeakHeight', label: '峰高' }, { value: 'PeakArea', label: '峰面积' }])}
        {wave('signalStartNm', active.signalEndNm ? '信号起始波长' : '定量波长')}
        {wave('signalEndNm', '信号结束波长')}
      </FormGrid>
    </FormSection>
    <FormSection title="信号基线">
      <FormGrid>
        {select('baselineMode', '基线模式', [{ value: 'None', label: '无' },
          { value: 'OnePoint', label: '单点基线' }, { value: 'TwoPoint', label: '双点基线' }])}
        {wave('basePoint1Nm', '基线点 1')}
        {wave('basePoint2Nm', '基线点 2')}
      </FormGrid>
    </FormSection>
  </Stack>;
}
