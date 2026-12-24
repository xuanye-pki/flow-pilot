import Autocomplete from '@mui/material/Autocomplete';
import Box from '@mui/material/Box';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { useTheme } from '@mui/material/styles';
import { FormField, FormInput, FormSelect, FormTextField } from '../../../shared/ui/form';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import {
  CONDITION_ACTION_OPTIONS,
  CONDITION_FILL_TONES,
  CONDITION_OPERATORS,
  defaultEquationCondition,
  normalizeConditionTone,
  resolveConditionAccent,
  resolveConditionSurface,
  type ConditionActionType,
  type ConditionOperator,
  type EquationCondition,
  type EquationConditionAction,
} from './equationFormatting';

function ConditionOperandField({
  id,
  label,
  value,
  options,
  placeholder,
  disabled,
  error,
  onChange,
}: {
  id: string;
  label: string;
  value: string;
  options: readonly string[];
  placeholder?: string;
  disabled: boolean;
  error?: string | false;
  onChange: (value: string) => void;
}) {
  return (
    <FormField label={label} htmlFor={id} disabled={disabled} error={error}>
      <Autocomplete
        id={id}
        freeSolo
        size="small"
        disabled={disabled}
        value={value}
        options={options}
        onChange={(_, next) => onChange(typeof next === 'string' ? next : '')}
        onInputChange={(_, next, reason) => {
          if (reason === 'input') onChange(next);
        }}
        renderInput={(params) => (
          <FormTextField
            {...params}
            error={Boolean(error)}
            placeholder={placeholder}
            sx={formControlSx}
          />
        )}
      />
    </FormField>
  );
}

export interface EquationConditionalFieldsProps {
  idPrefix?: string;
  value?: EquationCondition | null;
  variableOptions: readonly string[];
  disabled?: boolean;
  onChange: (next: EquationCondition) => void;
}

export function EquationConditionalFields({
  idPrefix = '',
  value,
  variableOptions,
  disabled = false,
  onChange,
}: EquationConditionalFieldsProps) {
  const theme = useTheme();
  const mode = theme.palette.mode;
  const current = value ?? defaultEquationCondition();
  const needsSecond = current.operator === 'Between' || current.operator === 'NotBetween';
  const patch = (next: Partial<EquationCondition>) => onChange({ ...current, ...next });

  const renderBranch = (branch: 'trueAction' | 'falseAction', title: string) => {
    const action: EquationConditionAction = current[branch];
    const activeTone = normalizeConditionTone(action.fillColor);
    const hideText = action.actionType === 'None' || action.actionType === 'StyleChangeOnly';

    const patchAction = (changes: Partial<EquationConditionAction>) => {
      const next: EquationConditionAction = { ...action, ...changes };
      if (next.actionType === 'None' || next.actionType === 'StyleChangeOnly') next.extra = null;
      patch({ [branch]: next });
    };

    return (
      <Paper variant="outlined" sx={{ p: 1.25, borderColor: 'var(--wb-rule)', display: 'flex', flexDirection: 'column', gap: 1 }}>
        <Typography variant="caption" color="text.secondary" sx={{ fontWeight: 600 }}>{title}</Typography>

        <FormSelect<ConditionActionType>
          label="Action"
          disabled={disabled}
          value={(action.actionType as ConditionActionType) ?? 'None'}
          options={CONDITION_ACTION_OPTIONS.map((opt) => ({ value: opt.value, label: opt.label }))}
          onChange={(actionType) => patchAction({ actionType })}
        />

        {!hideText && (
          <FormInput
            id={`${idPrefix}condition-${branch}-extra`}
            label={action.actionType === 'ReplaceWithText' ? 'Replacement text' : 'Appended text'}
            placeholder="e.g., (Pass)"
            disabled={disabled}
            maxLength={64}
            value={action.extra ?? ''}
            onChange={(event) => patchAction({ extra: event.target.value || null })}
          />
        )}

        {action.actionType !== 'None' && (
          <>
            <FormField label="Semantic highlight" disabled={disabled}>
              <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
                {CONDITION_FILL_TONES.map((swatch) => {
                  const selected = activeTone === swatch.tone;
                  const bg = resolveConditionSurface(swatch.tone, mode) || 'var(--wb-surface)';
                  return (
                    <Tooltip key={swatch.label} title={swatch.label}>
                      <Box
                        component="button"
                        type="button"
                        disabled={disabled}
                        aria-label={`${title} highlight ${swatch.label}`}
                        aria-pressed={selected}
                        onClick={() => patchAction({ fillColor: swatch.tone })}
                        sx={{
                          width: 22,
                          height: 22,
                          borderRadius: 'var(--wb-radius)',
                          bgcolor: bg,
                          border: selected ? '2px solid var(--wb-accent)' : '1px solid var(--wb-rule-strong)',
                          cursor: disabled ? 'default' : 'pointer',
                        }}
                      />
                    </Tooltip>
                  );
                })}
                <Box
                  component="span"
                  className="tabular-nums"
                  sx={{
                    ml: 0.5,
                    px: 1,
                    py: 0.25,
                    fontSize: 12,
                    fontWeight: 600,
                    borderRadius: 'var(--wb-radius)',
                    border: '1px solid var(--wb-rule)',
                    bgcolor: resolveConditionSurface(activeTone, mode) || 'var(--wb-surface)',
                    color: resolveConditionAccent(activeTone, mode) || 'var(--wb-text)',
                  }}
                >
                  {action.actionType === 'ReplaceWithText'
                    ? (action.extra || 'Pass')
                    : action.actionType === 'AddText'
                      ? `1.86 ${action.extra ?? ''}`.trim()
                      : '1.86'}
                </Box>
              </Stack>
            </FormField>

            <FormControlLabel
              control={
                <Checkbox
                  size="small"
                  disabled={disabled}
                  checked={Boolean(action.applyToRow)}
                  onChange={(_, checked) => patchAction({ applyToRow: checked })}
                />
              }
              label="Apply to entire row"
            />
          </>
        )}
      </Paper>
    );
  };

  return (
    <Stack spacing={1.25}>
      <Paper variant="outlined" sx={{ p: 1.25, borderColor: 'var(--wb-rule)', display: 'flex', flexDirection: 'column', gap: 1 }}>
        <Typography variant="caption" color="text.secondary" sx={{ fontWeight: 600 }}>IF</Typography>

        <ConditionOperandField
          id={`${idPrefix}condition-target`}
          label="Target variable"
          disabled={disabled}
          value={current.targetVariable ?? ''}
          options={variableOptions}
          onChange={(targetVariable) => patch({ targetVariable })}
        />

        <FormSelect<ConditionOperator>
          label="Operator"
          disabled={disabled}
          value={(current.operator as ConditionOperator) ?? '<>'}
          options={CONDITION_OPERATORS.map((opt) => ({ value: opt.value, label: opt.label }))}
          onChange={(operator) => patch({ operator })}
        />

        <Box sx={{ display: 'grid', gridTemplateColumns: needsSecond ? 'repeat(auto-fit, minmax(140px, 1fr))' : '1fr', gap: 1 }}>
          <ConditionOperandField
            id={`${idPrefix}condition-v1`}
            label={needsSecond ? 'Value 1' : 'Value'}
            placeholder="e.g., 1.80"
            disabled={disabled}
            value={current.value1 ?? ''}
            options={variableOptions}
            onChange={(value1) => patch({ value1 })}
          />
          {needsSecond && (
            <ConditionOperandField
              id={`${idPrefix}condition-v2`}
              label="Value 2"
              placeholder="e.g., 2.00"
              disabled={disabled}
              value={current.value2 ?? ''}
              options={variableOptions}
              onChange={(value2) => patch({ value2: value2 || null })}
            />
          )}
        </Box>
      </Paper>

      {renderBranch('trueAction', 'THEN')}
      {renderBranch('falseAction', 'ELSE')}
    </Stack>
  );
}
