import { useEffect, useState } from 'react';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import IconButton from '@mui/material/IconButton';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import Tab from '@mui/material/Tab';
import Tabs from '@mui/material/Tabs';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { HelpCircle } from 'lucide-react';
import {
  FormCardGrid,
  FormField,
  FormNumberInput,
  FormSegmented,
  FormSelect,
  FormSwitchRow,
} from '../../../shared/ui/form';
import { shiftDecimal } from '../../../shared/ui/inputs/numberDraft';
import { ProcessingReferenceField, referenceFields, referenceRequired } from './ProcessingReferenceField';
import type { RecordedSpectrumPreviewPorts } from './RecordedSpectrumPreview';
import {
  ABSCISSA_SHORT_UNIT,
  ABSCISSA_UNIT_LABELS,
  CONVERT_Y_ALLOWED_FROM,
  CONVERT_Y_TARGETS,
  DISCRETE_FILTER_WIDTHS,
  ORDINATE_UNIT_LABELS,
  isUnaryArithmeticOperator,
  type ProcessingAxisRange,
  type ProcessingStep,
} from './processingChains';

const timeAxisUnits = ['s', 'min', 'h'] as const;
const scanWavelengthUnits = ['nm', 'cm-1', 'um', 'A'] as const;
export const convertXIntervals: Record<string, string> = {
  'cm-1': '100', um: '0.001', nm: '1', A: '10', h: '0.001', min: '0.1', s: '10',
};

const pairedThresholdFields = [
  { key: 'thresholdA', label: 'Peak threshold (A)', hint: '0.00001–10 A', unit: 'A' },
  { key: 'thresholdT', label: 'Peak threshold (%T)', hint: '0.00001–100 %T', unit: '%T' },
] as const;

const smoothAlgorithmOptions = [
  { value: 'BlockAverage', label: 'Block average' },
  { value: 'Triangular', label: 'Triangular' },
  { value: 'SavitzkyGolay', label: 'Savitzky–Golay' },
];

const arithmeticOperators = [
  { value: '+', label: '+ (Add)' },
  { value: '-', label: '− (Subtract)' },
  { value: '*', label: '× (Multiply)' },
  { value: '/', label: '÷ (Divide)' },
  { value: 'log', label: 'log₁₀(x)' },
  { value: 'ln', label: 'ln(x)' },
  { value: 'sqr', label: 'x² (Square)' },
  { value: 'sqrt', label: '√x (Square Root)' },
];

const peakPrecisionDigits = Array.from({ length: 16 }, (_, index) => ({ value: String(index), label: String(index) }));
const peakSigFigDigits = peakPrecisionDigits.slice(1);
const formattingKeys = new Set([
  'xPrecisionMode', 'yPrecisionMode', 'xDecimals', 'yDecimals', 'xSignificantFigures', 'ySignificantFigures',
]);

function projectExactNumericAlias(key: string, raw: string): string {
  const numericPrecision = /^(x|y)Decimals$/u.test(key)
    || (/^(x|y)SignificantFigures$/u.test(key) && /^[0-9]+$/u.test(raw));
  if (!numericPrecision) return raw;
  const exponent = /[eE]([+-]?\d+)$/u.exec(raw)?.[1];
  const canProject = raw.length <= 100 && raw === raw.trim()
    && (exponent === undefined || Math.abs(Number(exponent)) <= 100);
  return (canProject ? shiftDecimal(raw.replace(/(\d)\.(?=[eE]|$)/u, '$1'), 0) : null) ?? raw;
}

function formatAxisHint(range: ProcessingAxisRange | undefined, unitShort: string): string | undefined {
  if (!range) return undefined;
  return `${range[0]} – ${range[1]} ${unitShort}`;
}

export interface ProcessingStepParamsProps {
  step: ProcessingStep;
  methodType: string;
  activePath: string;
  upstream: { xUnit: string; xShort: string; yUnit: string; isTimeAxis: boolean };
  range?: ProcessingAxisRange;
  precedingHasConvertX: boolean;
  pairedPeak: boolean;
  canEditPeakPair: boolean;
  previewPorts?: RecordedSpectrumPreviewPorts;
  fieldErrors: Record<string, string>;
  focusedSmoothBound?: { stepId: string; key: string };
  onFocusedSmoothBoundChange: (next: { stepId: string; key: string } | undefined) => void;
  locateField?: string;
  onEdit: (changes: Partial<ProcessingStep>) => void;
}

export function ProcessingStepParams({
  step,
  methodType,
  activePath,
  upstream,
  range,
  precedingHasConvertX,
  pairedPeak,
  canEditPeakPair,
  previewPorts,
  fieldErrors,
  focusedSmoothBound,
  onFocusedSmoothBoundChange,
  locateField,
  onEdit,
}: ProcessingStepParamsProps) {
  const [peakTab, setPeakTab] = useState<'detection' | 'formatting'>(() => {
    if (step.type !== 'PeakTable') return 'detection';
    if (locateField?.startsWith('parameters.') && formattingKeys.has(locateField.slice('parameters.'.length))) {
      return 'formatting';
    }
    if ([...formattingKeys].some((key) => Boolean(fieldErrors[`${activePath}.parameters.${key}`]))) {
      return 'formatting';
    }
    return 'detection';
  });

  useEffect(() => {
    if (step.type !== 'PeakTable') return;
    if (locateField?.startsWith('parameters.')) {
      const key = locateField.slice('parameters.'.length);
      if (formattingKeys.has(key)) setPeakTab('formatting');
      else setPeakTab('detection');
    } else if ([...formattingKeys].some((key) => Boolean(fieldErrors[`${activePath}.parameters.${key}`]))) {
      setPeakTab('formatting');
    }
  }, [activePath, fieldErrors, locateField, step.id, step.type]);

  const params = step.parameters;
  const hasGroupError = Boolean(fieldErrors[`${activePath}.parameters`]);
  const errorFor = (key: string): boolean | string | undefined => {
    const specific = fieldErrors[`${activePath}.parameters.${key}`];
    return specific || (hasGroupError ? true : undefined);
  };
  const setParam = (key: string, value: string) => {
    const next = { ...params, [key]: value };
    if (step.type === 'PeakTable' && key === 'topCount' && value === '') delete next.topCount;
    if (step.type === 'PeakTable' && (key === 'xPrecisionMode' || key === 'yPrecisionMode') && value === 'DecimalPlace') {
      delete next[key];
    }
    if (step.type === 'ConvertX' && key === 'unit') {
      next.delta = convertXIntervals[value] ?? next.delta;
    }
    onEdit({ parameters: next });
  };

  const renderWidthControl = (current: string) => {
    const isPreset = (DISCRETE_FILTER_WIDTHS as readonly string[]).includes(current);
    const error = errorFor('width');
    if (isPreset || !current) {
      return (
        <FormSegmented
          label="Window width (pts)"
          value={current || '9'}
          numeric
          allowNumericWindowPresets
          error={error}
          options={DISCRETE_FILTER_WIDTHS.map((w) => ({ value: w, label: w }))}
          onChange={(val) => setParam('width', val)}
        />
      );
    }
    return (
      <FormSelect
        label="Window width (pts)"
        value={current}
        error={error}
        onChange={(val) => setParam('width', val)}
        selectDisplayProps={{ 'data-processing-field': 'parameters.width' }}
      >
        {DISCRETE_FILTER_WIDTHS.map((w) => <MenuItem key={w} value={w}>{w}</MenuItem>)}
        <MenuItem value={current} disabled>{current} (unsupported)</MenuItem>
      </FormSelect>
    );
  };

  const renderAxisBound = (key: 'start' | 'end' | 'abscissaPoint' | 'manualVal', label: string, repairing = false) => (
    <FormNumberInput
      key={key}
      label={label}
      value={params[key] ?? ''}
      unit={upstream.xShort}
      hint={formatAxisHint(range, upstream.xShort)}
      error={errorFor(key)}
      onValueChange={(val) => setParam(key, val)}
      onFocus={repairing ? () => onFocusedSmoothBoundChange({ stepId: step.id, key }) : undefined}
      onBlur={repairing ? () => onFocusedSmoothBoundChange(
        focusedSmoothBound?.stepId === step.id && focusedSmoothBound.key === key ? undefined : focusedSmoothBound,
      ) : undefined}
      htmlInputProps={{ maxLength: 100, 'data-processing-field': `parameters.${key}` }}
    />
  );

  if (step.type === 'Smooth') {
    const overRange = params.overRange === 'true';
    const showDormant = (key: 'start' | 'end') =>
      !overRange && (
        Boolean(fieldErrors[`${activePath}.parameters.${key}`]) ||
        (focusedSmoothBound?.stepId === step.id && focusedSmoothBound.key === key)
      );
    return (
      <Stack spacing={1.25}>
        <FormSelect
          label="Smoothing algorithm"
          value={params.smoothType ?? 'SavitzkyGolay'}
          error={errorFor('smoothType')}
          options={smoothAlgorithmOptions}
          onChange={(val) => setParam('smoothType', val)}
          selectDisplayProps={{ 'data-processing-field': 'parameters.smoothType' }}
        />
        {renderWidthControl(params.width ?? '9')}
        <FormSwitchRow
          label="Smooth over range"
          checked={overRange}
          onChange={(checked) => setParam('overRange', String(checked))}
        />
        {(overRange || showDormant('start') || showDormant('end')) && (
          <Box sx={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(150px, 1fr))', gap: 1.25 }}>
            {(overRange || showDormant('start')) && renderAxisBound('start', 'Start', showDormant('start'))}
            {(overRange || showDormant('end')) && renderAxisBound('end', 'End', showDormant('end'))}
          </Box>
        )}
      </Stack>
    );
  }

  if (step.type === 'Derivative') {
    return (
      <Stack spacing={1.25}>
        <FormSegmented
          label="Derivative order"
          value={params.order ?? '1'}
          numeric
          error={errorFor('order')}
          options={['1', '2', '3', '4'].map((value) => ({ value, label: value }))}
          onChange={(val) => setParam('order', val)}
        />
        {renderWidthControl(params.width ?? '9')}
      </Stack>
    );
  }

  if (step.type === 'Normalize') {
    const flag = params.flag ?? 'MaximumOrdinate';
    const zeroPoint = params.zeroPoint ?? 'Off';
    return (
      <Stack spacing={1.25}>
        <FormNumberInput
          label="Normalize to"
          value={params.value ?? '1'}
          unit={upstream.yUnit}
          hint="0.001 – 100"
          error={errorFor('value')}
          onValueChange={(val) => setParam('value', val)}
          htmlInputProps={{ maxLength: 100, 'data-processing-field': 'parameters.value' }}
        />
        <FormSegmented
          label="Normalize on"
          value={flag}
          error={errorFor('flag')}
          options={[
            { value: 'MaximumOrdinate', label: 'Maximum ordinate' },
            { value: 'AbscissaPoint', label: 'Abscissa point' },
          ]}
          onChange={(val) => setParam('flag', val)}
        />
        {flag === 'AbscissaPoint' ? (
          renderAxisBound('abscissaPoint', 'Abscissa point')
        ) : (
          <Box sx={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(150px, 1fr))', gap: 1.25 }}>
            {renderAxisBound('start', 'Start')}
            {renderAxisBound('end', 'End')}
          </Box>
        )}
        <FormSegmented
          label="Zero point"
          value={zeroPoint}
          error={errorFor('zeroPoint')}
          options={[
            { value: 'Off', label: 'Off' },
            { value: 'Autozero', label: 'Autozero' },
            { value: 'Manualzero', label: 'Manual zero' },
          ]}
          onChange={(val) => setParam('zeroPoint', val)}
        />
        {zeroPoint === 'Manualzero' && renderAxisBound('manualVal', 'Manual zero position')}
      </Stack>
    );
  }

  if (step.type === 'Arithmetic') {
    const currentOp = params.operator ?? '+';
    const isUnary = isUnaryArithmeticOperator(currentOp);
    const operand = params.operand ?? 'Constant';
    const operators = !isUnary && operand === 'Reference'
      ? arithmeticOperators.filter((item) => item.value === '+' || item.value === '-' || isUnaryArithmeticOperator(item.value))
      : arithmeticOperators;
    const handleOperatorChange = (val: string) => {
      if (isUnaryArithmeticOperator(val)) {
        const next: Record<string, string> = { ...params, operator: val };
        delete next.operand;
        delete next.value;
        for (const key of referenceFields) delete next[key];
        onEdit({ parameters: next });
        return;
      }
      if (isUnary) {
        onEdit({ parameters: { ...params, operator: val, operand: 'Constant', value: params.value || '0.1' } });
        return;
      }
      setParam('operator', val);
    };
    return (
      <Stack spacing={1.25}>
        <FormSelect
          label="Operator"
          value={currentOp}
          error={errorFor('operator')}
          onChange={handleOperatorChange}
          selectDisplayProps={{ 'data-processing-field': 'parameters.operator' }}
        >
          {operators.map((op) => <MenuItem key={op.value} value={op.value}>{op.label}</MenuItem>)}
          {!operators.some((op) => op.value === currentOp) && (
            <MenuItem value={currentOp} disabled>{currentOp} (unsupported)</MenuItem>
          )}
        </FormSelect>
        {!isUnary && (
          <>
            <FormSegmented
              label="Operand source"
              value={operand}
              error={errorFor('operand')}
              options={[
                { value: 'Constant', label: 'Constant' },
                { value: 'Reference', label: 'Reference' },
              ]}
              onChange={(val) => setParam('operand', val)}
            />
            {operand !== 'Reference' ? (
              <FormNumberInput
                label="Constant"
                value={params.value ?? '0.1'}
                error={errorFor('value')}
                onValueChange={(val) => setParam('value', val)}
                htmlInputProps={{ maxLength: 100, 'data-processing-field': 'parameters.value' }}
              />
            ) : previewPorts ? (
              <ProcessingReferenceField
                key={step.id}
                params={params}
                ports={previewPorts}
                error={fieldErrors[`${activePath}.parameters.referenceAcquisitionId`]}
                onPin={(pin) => {
                  const next = { ...params };
                  for (const key of referenceFields) delete next[key];
                  onEdit({ parameters: { ...next, ...pin } });
                }}
              />
            ) : null}
          </>
        )}
      </Stack>
    );
  }

  if (step.type === 'Difference') {
    const autoFactor = params.autoFactor === 'true';
    return (
      <Stack spacing={1.25}>
        {previewPorts && (
          <ProcessingReferenceField
            key={step.id}
            params={params}
            ports={previewPorts}
            error={fieldErrors[`${activePath}.parameters.referenceAcquisitionId`]}
            onPin={(pin) => {
              const next = { ...params };
              for (const key of referenceFields) delete next[key];
              onEdit({ parameters: { ...next, ...pin } });
            }}
          />
        )}
        <FormSegmented
          label="Subtraction factor"
          value={autoFactor ? 'true' : 'false'}
          error={errorFor('autoFactor')}
          options={[
            { value: 'true', label: 'Automatic' },
            { value: 'false', label: 'Manual' },
          ]}
          onChange={(val) => setParam('autoFactor', val)}
        />
        {!autoFactor && (
          <FormNumberInput
            label="Manual scale factor"
            value={params.factor ?? '1'}
            hint="0.0001 – 10000"
            error={errorFor('factor')}
            onValueChange={(val) => setParam('factor', val)}
            htmlInputProps={{ maxLength: 100, 'data-processing-field': 'parameters.factor' }}
          />
        )}
      </Stack>
    );
  }

  if (step.type === 'ConvertX') {
    const allowedUnits: readonly string[] = methodType === 'TimeDrive'
      ? timeAxisUnits
      : methodType === 'Scan'
        ? scanWavelengthUnits
        : ['nm', 'cm-1', 'um', 'A', 's', 'min', 'h'];
    const currentUnit = params.unit ?? (upstream.isTimeAxis ? 'min' : 'cm-1');
    const targetShort = ABSCISSA_SHORT_UNIT[currentUnit] ?? currentUnit;
    return (
      <Stack spacing={1.25}>
        <FormSelect
          label="X unit"
          value={currentUnit}
          error={errorFor('unit')}
          onChange={(val) => setParam('unit', val)}
          selectDisplayProps={{ 'data-processing-field': 'parameters.unit' }}
        >
          {allowedUnits.map((unit) => (
            <MenuItem key={unit} value={unit}>{ABSCISSA_UNIT_LABELS[unit] ?? unit}</MenuItem>
          ))}
          {!allowedUnits.includes(currentUnit) && (
            <MenuItem value={currentUnit} disabled>{currentUnit} (unsupported)</MenuItem>
          )}
        </FormSelect>
        <FormNumberInput
          label="Target unit interval"
          value={params.delta ?? '100'}
          unit={targetShort}
          hint="0.0001 – 10000"
          error={errorFor('delta')}
          onValueChange={(val) => setParam('delta', val)}
          htmlInputProps={{ maxLength: 100, 'data-processing-field': 'parameters.delta' }}
        />
      </Stack>
    );
  }

  if (step.type === 'ConvertY') {
    const allowed = CONVERT_Y_ALLOWED_FROM[upstream.yUnit] ?? CONVERT_Y_TARGETS;
    const currentUnit = params.unit ?? '%T';
    return (
      <Stack spacing={1.25}>
        <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
          <Typography variant="caption" color="text.secondary">
            Upstream ordinate: <strong>{ORDINATE_UNIT_LABELS[upstream.yUnit] ?? upstream.yUnit}</strong>
          </Typography>
          <Tooltip title="Allowed target units depend on the physical ordinate entering this step (A/%T or %R/Kubelka-Munk (K-M)/log(1/R)).">
            <IconButton size="small" aria-label="About ordinate conversion compatibility" sx={{ p: 0.25, color: 'var(--wb-muted)' }}>
              <HelpCircle size={13} />
            </IconButton>
          </Tooltip>
        </Stack>
        <FormSelect
          label="Y unit"
          value={currentUnit}
          error={errorFor('unit')}
          onChange={(val) => setParam('unit', val)}
          selectDisplayProps={{ 'data-processing-field': 'parameters.unit' }}
        >
          {CONVERT_Y_TARGETS.map((unit) => (
            <MenuItem key={unit} value={unit} disabled={!allowed.includes(unit)}>
              {ORDINATE_UNIT_LABELS[unit] ?? unit}
            </MenuItem>
          ))}
          {!CONVERT_Y_TARGETS.some((u) => u === currentUnit) && (
            <MenuItem value={currentUnit} disabled>{currentUnit} (unsupported)</MenuItem>
          )}
        </FormSelect>
      </Stack>
    );
  }

  if (step.type === 'Interpolate') {
    return (
      <Stack spacing={1.25}>
        <Box sx={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(150px, 1fr))', gap: 1.25 }}>
          {renderAxisBound('start', 'Start')}
          {renderAxisBound('end', 'End')}
        </Box>
        <FormNumberInput
          label="Interval"
          value={params.delta ?? '1'}
          unit={upstream.xShort}
          hint="0.01 – 1000"
          error={errorFor('delta')}
          onValueChange={(val) => setParam('delta', val)}
          htmlInputProps={{ maxLength: 100, 'data-processing-field': 'parameters.delta' }}
        />
        {previewPorts && precedingHasConvertX && (
          <Typography variant="caption" color="text.secondary">
            Converted bounds depend on the recorded spectrum. Select the preceding enabled step and calculate an Up to selected step preview before entering Start and End.
          </Typography>
        )}
      </Stack>
    );
  }

  if (step.type === 'PeakTable') {
    const isTopX = params.topCount !== undefined && params.topCount !== '';
    const xMode = params.xPrecisionMode ?? 'DecimalPlace';
    const yMode = params.yPrecisionMode ?? 'DecimalPlace';
    const xDecimals = projectExactNumericAlias('xDecimals', params.xDecimals ?? '1');
    const yDecimals = projectExactNumericAlias('yDecimals', params.yDecimals ?? '4');
    const xSigFigs = projectExactNumericAlias('xSignificantFigures', params.xSignificantFigures ?? '4');
    const ySigFigs = projectExactNumericAlias('ySignificantFigures', params.ySignificantFigures ?? '4');
    const thresholdHint = upstream.yUnit === 'A' ? '0.00001–10 A' : '0.00001–100 %T';
    const hasErr = (key: string) => Boolean(fieldErrors[`${activePath}.parameters.${key}`]);
    const renderPrecisionSelect = (
      key: 'xDecimals' | 'yDecimals' | 'xSignificantFigures' | 'ySignificantFigures',
      label: string,
      value: string,
      options: ReadonlyArray<{ value: string; label: string }>,
    ) => (
      <FormSelect
        key={key}
        label={label}
        value={value}
        numeric
        error={errorFor(key)}
        onChange={(val) => setParam(key, val)}
        selectDisplayProps={{ 'data-processing-field': `parameters.${key}` }}
      >
        {options.map((opt) => <MenuItem key={opt.value} value={opt.value}>{opt.label}</MenuItem>)}
        {value && !options.some((opt) => opt.value === value) && (
          <MenuItem value={value} disabled>{value} (unsupported)</MenuItem>
        )}
      </FormSelect>
    );

    return (
      <Stack spacing={1.25}>
        <Tabs
          value={peakTab}
          onChange={(_, next: 'detection' | 'formatting') => setPeakTab(next)}
          sx={{
            minHeight: 30,
            borderBottom: '1px solid var(--wb-rule)',
            '& .MuiTab-root': { minHeight: 30, py: 0.25, px: 1.25, fontSize: 12, textTransform: 'none' },
          }}
        >
          <Tab value="detection" label="Detection" />
          <Tab value="formatting" label="Formatting" />
        </Tabs>

        {peakTab === 'detection' ? (
          <Stack spacing={1.25}>
            {pairedPeak ? (
              <Stack spacing={1}>
                <FormCardGrid minTwoColWidth={320}>
                  {pairedThresholdFields.map((field) => (
                    <FormNumberInput
                      key={field.key}
                      label={field.label}
                      value={params[field.key] ?? ''}
                      unit={field.unit}
                      readOnly={!canEditPeakPair}
                      hint={fieldErrors[`${activePath}.parameters.${field.key}`] ? undefined : field.hint}
                      error={errorFor(field.key)}
                      onValueChange={(val) => {
                        if (!canEditPeakPair) return;
                        setParam(field.key, val);
                      }}
                      htmlInputProps={{ maxLength: 100, 'data-processing-field': `parameters.${field.key}` }}
                    />
                  ))}
                </FormCardGrid>
                {(Object.hasOwn(params, 'threshold') || fieldErrors[`${activePath}.parameters.threshold`]) && (
                  <FormNumberInput
                    label="Legacy threshold (unused)"
                    value={params.threshold ?? ''}
                    readOnly
                    error={errorFor('threshold')}
                    onValueChange={() => undefined}
                    htmlInputProps={{ maxLength: 100, 'data-processing-field': 'parameters.threshold' }}
                  />
                )}
                {!canEditPeakPair && (
                  <Typography variant="caption" color="text.secondary">
                    Separate thresholds are read-only in this editor.
                  </Typography>
                )}
              </Stack>
            ) : (
              <>
                <FormNumberInput
                  label="Peak threshold"
                  value={params.threshold ?? '0.1'}
                  unit={upstream.yUnit}
                  hint={thresholdHint}
                  error={errorFor('threshold')}
                  onValueChange={(val) => setParam('threshold', val)}
                  htmlInputProps={{ maxLength: 100, 'data-processing-field': 'parameters.threshold' }}
                />
                {canEditPeakPair && (
                  <Button
                    size="small"
                    variant="outlined"
                    color="inherit"
                    sx={{ alignSelf: 'flex-start' }}
                    onClick={() => onEdit({ parameters: { ...params, thresholdA: '0.1', thresholdT: '1' } })}
                  >
                    Use separate A and %T thresholds
                  </Button>
                )}
              </>
            )}

            <Box sx={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(150px, 1fr))', gap: 1.25 }}>
              {renderAxisBound('start', 'Start')}
              {renderAxisBound('end', 'End')}
            </Box>

            <FormField label="Find features" error={errorFor('peaks')}>
              <Stack direction="row" spacing={1.5} useFlexGap sx={{ flexWrap: 'wrap' }}>
                <FormControlLabel
                  label="Find peaks"
                  control={
                    <Checkbox
                      size="small"
                      checked={(params.peaks ?? 'true') === 'true'}
                      slotProps={{ input: { 'data-processing-field': 'parameters.peaks' } as React.HTMLAttributes<HTMLInputElement> }}
                      onChange={(_, checked) => setParam('peaks', String(checked))}
                    />
                  }
                />
                <FormControlLabel
                  label="Find bases"
                  control={
                    <Checkbox
                      size="small"
                      checked={(params.bases ?? 'false') === 'true'}
                      slotProps={{ input: { 'data-processing-field': 'parameters.bases' } as React.HTMLAttributes<HTMLInputElement> }}
                      onChange={(_, checked) => setParam('bases', String(checked))}
                    />
                  }
                />
              </Stack>
            </FormField>

            <FormControlLabel
              label="Estimate between grid points"
              control={
                <Checkbox
                  size="small"
                  checked={(params.refinePosition ?? 'true') === 'true'}
                  slotProps={{ input: { 'data-processing-field': 'parameters.refinePosition' } as React.HTMLAttributes<HTMLInputElement> }}
                  onChange={(_, checked) => setParam('refinePosition', String(checked))}
                />
              }
            />

            <FormSegmented
              label="Display mode"
              value={isTopX ? 'TopX' : 'AllPeaks'}
              options={[
                { value: 'AllPeaks', label: 'All Peaks' },
                { value: 'TopX', label: 'Top X' },
              ]}
              onChange={(mode) => {
                if (mode === 'AllPeaks') {
                  const next = { ...params };
                  delete next.topCount;
                  onEdit({ parameters: next });
                } else {
                  setParam('topCount', params.topCount || '10');
                }
              }}
            />

            {isTopX && (
              <FormNumberInput
                label="Top results"
                value={params.topCount ?? ''}
                integer
                hint="1 – 199"
                error={errorFor('topCount')}
                onValueChange={(val) => setParam('topCount', val)}
                htmlInputProps={{ maxLength: 100, 'data-processing-field': 'parameters.topCount' }}
              />
            )}
          </Stack>
        ) : (
          <Stack spacing={1.25}>
            <FormSegmented
              label={`X precision mode (${upstream.xShort})`}
              value={xMode}
              error={errorFor('xPrecisionMode')}
              options={[
                { value: 'SignificantFigure', label: 'Significant figures' },
                { value: 'DecimalPlace', label: 'Decimal places' },
              ]}
              onChange={(val) => setParam('xPrecisionMode', val)}
            />
            {(xMode === 'DecimalPlace' || hasErr('xDecimals')) &&
              renderPrecisionSelect('xDecimals', 'X decimal places', xDecimals, peakPrecisionDigits)}
            {(xMode === 'SignificantFigure' || hasErr('xSignificantFigures')) &&
              renderPrecisionSelect('xSignificantFigures', 'X significant figures', xSigFigs, peakSigFigDigits)}

            <FormSegmented
              label={`Y precision mode (${upstream.yUnit})`}
              value={yMode}
              error={errorFor('yPrecisionMode')}
              options={[
                { value: 'SignificantFigure', label: 'Significant figures' },
                { value: 'DecimalPlace', label: 'Decimal places' },
              ]}
              onChange={(val) => setParam('yPrecisionMode', val)}
            />
            {(yMode === 'DecimalPlace' || hasErr('yDecimals')) &&
              renderPrecisionSelect('yDecimals', 'Y decimal places', yDecimals, peakPrecisionDigits)}
            {(yMode === 'SignificantFigure' || hasErr('ySignificantFigures')) &&
              renderPrecisionSelect('ySignificantFigures', 'Y significant figures', ySigFigs, peakSigFigDigits)}
          </Stack>
        )}
      </Stack>
    );
  }

  return referenceRequired(step.type, params) && previewPorts ? (
    <ProcessingReferenceField
      key={step.id}
      params={params}
      ports={previewPorts}
      error={fieldErrors[`${activePath}.parameters.referenceAcquisitionId`]}
      onPin={(pin) => {
        const next = { ...params };
        for (const key of referenceFields) delete next[key];
        onEdit({ parameters: { ...next, ...pin } });
      }}
    />
  ) : null;
}
