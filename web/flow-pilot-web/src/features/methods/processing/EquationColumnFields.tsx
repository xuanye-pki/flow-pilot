import Box from '@mui/material/Box';
import IconButton from '@mui/material/IconButton';
import Stack from '@mui/material/Stack';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { useTheme } from '@mui/material/styles';
import { HelpCircle } from 'lucide-react';
import { FormField, FormInput, FormSegmented, FormSelect } from '../../../shared/ui/form';
import {
  DEC_PLACE_OPTIONS,
  defaultEquationResult,
  EQUATION_TEXT_COLORS,
  formatEquationDisplayNumber,
  resolveEquationTextColor,
  SIG_FIG_OPTIONS,
  type EquationDecimalSetting,
  type EquationResultColumn,
} from './equationFormatting';

export interface EquationColumnFieldsProps {
  idPrefix?: string;
  value?: EquationResultColumn | null;
  fallbackName: string;
  targetTable?: string;
  disabled?: boolean;
  onChange: (next: EquationResultColumn) => void;
}

export function EquationColumnFields({
  idPrefix = '',
  value,
  fallbackName,
  targetTable = 'Pending',
  disabled = false,
  onChange,
}: EquationColumnFieldsProps) {
  const theme = useTheme();
  const mode = theme.palette.mode;
  const current = value ?? defaultEquationResult(fallbackName);
  const decimalSetting: EquationDecimalSetting = current.decimalSetting ?? {
    mode: 'DecimalPlace',
    significantFigure: 4,
    decimalPlace: 4,
  };
  const selectedColor = current.color ?? 'default';
  const samplePreview = formatEquationDisplayNumber(1.8642, decimalSetting);

  const patch = (next: Partial<EquationResultColumn>) => onChange({ ...current, ...next });
  const patchDecimal = (next: Partial<EquationDecimalSetting>) =>
    patch({ decimalSetting: { ...decimalSetting, ...next } });

  return (
    <Stack spacing={1.25}>
      <FormInput
        id={`${idPrefix}equation-column-name`}
        label="Column name"
        required
        disabled={disabled}
        maxLength={64}
        value={current.columnName}
        onChange={(event) => patch({ columnName: event.target.value })}
      />

      <FormInput
        id={`${idPrefix}equation-column-unit`}
        label="Units"
        placeholder="e.g., ratio, A"
        disabled={disabled}
        maxLength={24}
        value={current.unit ?? ''}
        onChange={(event) => patch({ unit: event.target.value || null })}
      />

      <FormField label="Text color" disabled={disabled}>
        <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
          {EQUATION_TEXT_COLORS.map((swatch) => {
            const swatchColor = resolveEquationTextColor(swatch.key, mode);
            const selected = selectedColor === swatch.key;
            return (
              <Tooltip key={swatch.key} title={swatch.label}>
                <Box
                  component="button"
                  type="button"
                  disabled={disabled}
                  aria-label={`Set text color ${swatch.label}`}
                  aria-pressed={selected}
                  onClick={() => patch({ color: swatch.key })}
                  sx={{
                    width: 22,
                    height: 22,
                    borderRadius: 'var(--wb-radius)',
                    bgcolor: swatchColor,
                    border: selected ? '2px solid var(--wb-accent)' : '1px solid var(--wb-rule-strong)',
                    cursor: disabled ? 'default' : 'pointer',
                  }}
                />
              </Tooltip>
            );
          })}
          <Typography
            variant="body2"
            className="tabular-nums"
            sx={{ ml: 1, fontWeight: 600, color: resolveEquationTextColor(selectedColor, mode) }}
          >
            {samplePreview}{current.unit ? ` ${current.unit}` : ''}
          </Typography>
        </Stack>
      </FormField>

      <FormSegmented<'SignificantFigure' | 'DecimalPlace'>
        label="Number precision"
        disabled={disabled}
        value={decimalSetting.mode === 'SignificantFigure' ? 'SignificantFigure' : 'DecimalPlace'}
        options={[
          { value: 'SignificantFigure', label: 'Significant figures' },
          { value: 'DecimalPlace', label: 'Decimal places' },
        ]}
        onChange={(nextMode) => patchDecimal({ mode: nextMode })}
      />

      <FormSelect<number>
        label={decimalSetting.mode === 'SignificantFigure' ? 'Significant figures' : 'Decimal places'}
        numeric
        disabled={disabled}
        value={decimalSetting.mode === 'SignificantFigure' ? decimalSetting.significantFigure : decimalSetting.decimalPlace}
        options={decimalSetting.mode === 'SignificantFigure' ? SIG_FIG_OPTIONS : DEC_PLACE_OPTIONS}
        onChange={(val) => patchDecimal(
          decimalSetting.mode === 'SignificantFigure' ? { significantFigure: val } : { decimalPlace: val },
        )}
      />

      <Stack direction="row" spacing={0.5} sx={{ alignItems: 'center' }}>
        <Typography variant="caption" color="text.secondary">
          Target table: <strong>{targetTable}</strong>
        </Typography>
        {targetTable === 'Pending' && (
          <Tooltip title="Resolved by the Server after running Formula Check or Equation Preview.">
            <IconButton size="small" aria-label="About target table" sx={{ p: 0.25, color: 'var(--wb-muted)' }}>
              <HelpCircle size={13} />
            </IconButton>
          </Tooltip>
        )}
      </Stack>
    </Stack>
  );
}
