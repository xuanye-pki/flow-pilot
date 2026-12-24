import type { ReactNode, RefObject } from 'react';
import DeleteIcon from '@mui/icons-material/Delete';
import { Box, Checkbox, FormControlLabel, IconButton, MenuItem, Stack, Typography } from '@mui/material';
import { FormTextField, FormGrid } from '../../../shared/ui/form';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import type { EquationOperand, EquationOperandIssue } from './equationOperandCompletion';

export function EquationInputFields({ operand, index, onChange, onRemove, children, disabled = false, issue, issueInput }: {
  operand: EquationOperand;
  index: number;
  onChange: (change: Partial<EquationOperand>) => void;
  onRemove: () => void;
  children?: ReactNode;
  disabled?: boolean;
  issue?: EquationOperandIssue;
  issueInput?: RefObject<HTMLInputElement | null>;
}) {
  const series = operand.shape === 'NumericSeries';
  const suffix = ` · ${index + 1}`;
  return <Box component="fieldset" sx={{ border: '1px solid var(--wb-rule)', m: 0, p: 1, minWidth: 0, borderRadius: 1 }}>
    <Typography component="legend" variant="caption">Input {index + 1}</Typography>
    <Stack spacing={1}>
      <Stack direction="row" sx={{ alignItems: 'center', gap: 0.5 }}>
        <FormTextField fullWidth size="small" label={`Name${suffix}`} value={operand.name} sx={formControlSx}
          disabled={disabled} inputRef={issue?.field === 'name' ? issueInput : undefined}
          error={issue?.field === 'name'} helperText={issue?.field === 'name' ? issue.message : undefined}
          onChange={(event) => onChange({ name: event.target.value })}
          slotProps={{ htmlInput: { maxLength: 48, placeholder: '[Name] in the formula' } }} />
        <IconButton size="small" aria-label={`Remove input ${index + 1}`} disabled={disabled} onClick={onRemove}><DeleteIcon fontSize="small" /></IconButton>
      </Stack>
      <FormGrid>
        <FormTextField size="small" select disabled={disabled} label={`Shape${suffix}`} value={operand.shape} sx={formControlSx}
          onChange={(event) => onChange({ shape: event.target.value,
            ...(event.target.value === 'Scalar' ? { scope: operand.scope === 'Standard' ? 'Standard' : 'Sample', isResult: false } : {}),
          })}>
          <MenuItem value="Scalar">Scalar</MenuItem><MenuItem value="NumericSeries">Numeric series</MenuItem>
        </FormTextField>
        <FormTextField size="small" select disabled={disabled} label={`Scope${suffix}`} value={operand.scope} sx={formControlSx}
          onChange={(event) => onChange({ scope: event.target.value })}>
          {(series ? ['Sample', 'Standard', 'All', 'Blank', 'Control'] : ['Sample', 'Standard']).map((scope) =>
            <MenuItem key={scope} value={scope}>{scope}</MenuItem>)}
        </FormTextField>
        <FormTextField size="small" label={`Unit${suffix}`} value={operand.unit ?? ''} sx={formControlSx}
          disabled={disabled} inputRef={issue?.field === 'unit' ? issueInput : undefined}
          error={issue?.field === 'unit'} helperText={issue?.field === 'unit' ? issue.message : undefined}
          onChange={(event) => onChange({ unit: event.target.value || null })}
          slotProps={{ htmlInput: { maxLength: 24 } }} />
        {series && <FormControlLabel label="Result series" control={<Checkbox size="small" disabled={disabled}
          checked={Boolean(operand.isResult)} onChange={(_, isResult) => onChange({ isResult })} />} />}
      </FormGrid>
      {children}
    </Stack>
  </Box>;
}
