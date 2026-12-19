import { useRef, useState } from 'react';
import AddIcon from '@mui/icons-material/Add';
import DeleteIcon from '@mui/icons-material/Delete';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import FormControlLabel from '@mui/material/FormControlLabel';
import IconButton from '@mui/material/IconButton';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { createApiClient } from '../../../infrastructure/http/client';
import { requireData } from '../../../infrastructure/http/apiError';
import type { components } from '../../../infrastructure/http/generated/schema';
import { FormGrid } from '../../../shared/ui/forms/FormLayout';
import { formControlSx } from '../../../shared/ui/forms/formStyles';

type Formula = components['schemas']['MethodEquationDefinition'];
type Operand = components['schemas']['MethodEquationOperand'];
type Preview = components['schemas']['EquationPreviewResult'];
type Diagnostic = components['schemas']['EquationPreviewDiagnostic'];
const isMissing = (diagnostic: Diagnostic) => diagnostic.code === 'MissingNumericValue' ||
  diagnostic.code === 'MissingSampleValue' || diagnostic.code === 'MissingReferenceValue';
type PreviewValues = components['schemas']['EquationPreviewOperandValues'];
type PreviewRequest = components['schemas']['EquationPreviewRequest'];
type Catalog = components['schemas']['EquationFunctionCatalogResponse'];
const api = createApiClient();
const initialFormula: Formula = { kind: 'Formula', text: '', operands: [] };

const previewKey = (operand: Operand) => JSON.stringify([operand.name, operand.shape, operand.scope, operand.unit ?? null]);

function numeric(text: string): number | null {
  const trimmed = text.trim();
  if (!trimmed) return null;
  if (!/^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?$/u.test(trimmed) ||
    !Number.isFinite(Number(trimmed))) throw new Error('Enter a finite number with a decimal point.');
  return Number(trimmed);
}

function operandValues(operand: Operand, raw: string | undefined): PreviewValues[] {
  if (raw === undefined || !raw.trim()) return [];
  if (operand.shape === 'Scalar') return [{ name: operand.name, scalar: numeric(raw), rows: null }];
  const rows = raw.split(/\r?\n/u).filter((line) => line.trim()).map((line) => {
    const [sampleId, value, ...extra] = line.split(',');
    if (!sampleId.trim() || value === undefined || extra.length > 0)
      throw new Error(`Use one sample ID and one number per line for [${operand.name}].`);
    return { sampleId: sampleId.trim(), value: numeric(value) };
  });
  return [{ name: operand.name, scalar: null, rows }];
}

const isNegativeZero = (value: number | null) => Object.is(value, -0);
const displayNumeric = (value: number) => isNegativeZero(value) ? '-0' : value;

function serializeSignedZeroPreview({ equation, values }: PreviewRequest): string {
  // JSON.stringify(-0) writes 0; the sign changes Atan2 on the negative x-axis.
  const number = (value: number | null) => isNegativeZero(value) ? '-0.0' : JSON.stringify(value);
  const operands = values.map(({ name, scalar, rows }) => {
    const wireRows = rows === null ? 'null' : `[${rows.map(({ sampleId, value }) =>
      `{"sampleId":${JSON.stringify(sampleId)},"value":${number(value)}}`).join(',')}]`;
    return `{"name":${JSON.stringify(name)},"scalar":${number(scalar)},"rows":${wireRows}}`;
  });
  return `{"equation":${JSON.stringify(equation)},"values":[${operands.join(',')}]}`;
}

export function EquationFormulaFields({ formula, onChange, fieldError }: {
  formula?: Formula | null; onChange: (formula: Formula) => void; fieldError?: string;
}) {
  const definition = formula ?? initialFormula;
  const input = useRef<HTMLTextAreaElement>(null);
  const generation = useRef(0);
  const [values, setValues] = useState<Record<string, string | undefined>>({});
  const [preview, setPreview] = useState<{ key: string; result?: Preview; error?: string }>();
  const [running, setRunning] = useState(false);
  const [functionsOpen, setFunctionsOpen] = useState(false);
  const [catalog, setCatalog] = useState<Catalog>();
  const [catalogError, setCatalogError] = useState('');
  const key = JSON.stringify([definition, values]);
  const displayed = preview?.key === key ? preview : undefined;

  function resetPreview() {
    generation.current += 1;
    setPreview(undefined);
    setRunning(false);
  }

  function edit(next: Formula) {
    resetPreview();
    onChange(next);
  }

  function editOperand(index: number, change: Partial<Operand>) {
    if ('name' in change || 'shape' in change || 'scope' in change || 'unit' in change)
      setValues((current) => ({ ...current, [previewKey(definition.operands[index])]: undefined }));
    edit({ ...definition, operands: definition.operands.map((operand, i) => i === index ? { ...operand, ...change } : operand) });
  }

  async function calculate() {
    const token = ++generation.current;
    setRunning(true);
    setPreview(undefined);
    try {
      const body = { equation: definition, values: definition.operands.flatMap((operand) => operandValues(operand, values[previewKey(operand)])) };
      const signedZero = body.values.some(({ scalar, rows }) => isNegativeZero(scalar) || rows?.some((row) => isNegativeZero(row.value)));
      const { data } = await api.POST('/api/methods/equation-preview',
        signedZero ? { body, bodySerializer: serializeSignedZeroPreview } : { body });
      if (generation.current === token) setPreview({ key, result: requireData(data) });
    } catch (error) {
      if (generation.current === token) setPreview({ key, error: error instanceof Error ? error.message : 'Equation preview failed.' });
    } finally {
      if (generation.current === token) setRunning(false);
    }
  }

  async function showFunctions() {
    setFunctionsOpen(true);
    if (catalog) return;
    setCatalogError('');
    try {
      const { data } = await api.GET('/api/methods/equation-functions');
      setCatalog(requireData(data));
    } catch (error) {
      setCatalogError(error instanceof Error ? error.message : 'Could not load the function catalog.');
    }
  }

  const diagnostic = displayed?.result?.diagnostic;
  function locateIssue(issue: Diagnostic) {
    input.current?.focus();
    input.current?.setSelectionRange(issue.start, issue.start + issue.length);
  }

  return <Stack spacing={1.25}>
    <TextField fullWidth multiline minRows={3} maxRows={8} size="small" label="Formula" inputRef={input}
      value={definition.text} onChange={(event) => edit({ ...definition, text: event.target.value })}
      error={Boolean(fieldError)} helperText={fieldError} sx={formControlSx}
      slotProps={{ htmlInput: { maxLength: 512, spellCheck: false, 'data-processing-field': 'equation' } }} />
    <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 0.5, flexWrap: 'wrap' }}>
      <Button size="small" variant="outlined" startIcon={<AddIcon />} disabled={definition.operands.length >= 12}
        onClick={() => edit({ ...definition, operands: [
          ...definition.operands, { name: '', shape: 'Scalar', scope: 'Sample' },
        ] })}>Add input</Button>
      <Button size="small" onClick={() => void showFunctions()}>Functions</Button>
    </Stack>
    {definition.operands.map((operand, index) => {
      const series = operand.shape === 'NumericSeries';
      const caption = operand.name || String(index + 1);
      const suffix = ` · ${index + 1}`;
      return <Box key={index} component="fieldset" sx={{ border: '1px solid var(--wb-rule)', m: 0, p: 1, minWidth: 0, borderRadius: 1 }}>
        <Typography component="legend" variant="caption">Input {index + 1}</Typography>
        <Stack spacing={1}>
          <Stack direction="row" sx={{ alignItems: 'center', gap: 0.5 }}>
            <TextField fullWidth size="small" label={`Name${suffix}`} value={operand.name} sx={formControlSx}
              onChange={(event) => editOperand(index, { name: event.target.value })}
              slotProps={{ htmlInput: { maxLength: 48, placeholder: '[Name] in the formula' } }} />
            <IconButton size="small" aria-label={`Remove input ${index + 1}`} onClick={() => {
              setValues((current) => ({ ...current, [previewKey(operand)]: undefined }));
              edit({ ...definition, operands: definition.operands.filter((_, i) => i !== index) });
            }}><DeleteIcon fontSize="small" /></IconButton>
          </Stack>
          <FormGrid>
            <TextField size="small" select label={`Shape${suffix}`} value={operand.shape} sx={formControlSx}
              onChange={(event) => editOperand(index, { shape: event.target.value,
                ...(event.target.value === 'Scalar' ? { scope: operand.scope === 'Standard' ? 'Standard' : 'Sample', isResult: false } : {}),
              })}>
              <MenuItem value="Scalar">Scalar</MenuItem><MenuItem value="NumericSeries">Numeric series</MenuItem>
            </TextField>
            <TextField size="small" select label={`Scope${suffix}`} value={operand.scope} sx={formControlSx}
              onChange={(event) => editOperand(index, { scope: event.target.value })}>
              {(series ? ['Sample', 'Standard', 'All', 'Blank', 'Control'] : ['Sample', 'Standard']).map((scope) =>
                <MenuItem key={scope} value={scope}>{scope}</MenuItem>)}
            </TextField>
            <TextField size="small" label={`Unit${suffix}`} value={operand.unit ?? ''} sx={formControlSx}
              onChange={(event) => editOperand(index, { unit: event.target.value || null })}
              slotProps={{ htmlInput: { maxLength: 24 } }} />
            {series && <FormControlLabel label="Result series" control={<Checkbox size="small"
              checked={Boolean(operand.isResult)} onChange={(_, isResult) => editOperand(index, { isResult })} />} />}
          </FormGrid>
          <TextField size="small" label={`Preview value: ${caption}`} multiline={series}
            minRows={series ? 2 : undefined} maxRows={series ? 5 : undefined}
            placeholder={series ? 'S01,12.5\nS02,' : '12.5'} value={values[previewKey(operand)] ?? ''} sx={formControlSx}
            onChange={(event) => {
              const value = event.target.value;
              resetPreview();
              setValues((current) => ({ ...current, [previewKey(operand)]: value }));
            }}
            slotProps={{ htmlInput: { maxLength: series ? 12288 : 80 } }} />
        </Stack>
      </Box>;
    })}
    <Stack spacing={0.55}>
      <Button size="small" variant="outlined" disabled={running} onClick={() => void calculate()}>
        {running ? 'Calculating…' : 'Calculate Equation Preview'}
      </Button>
      <Typography variant="caption" color="text.secondary">Preview values are not saved. This is not a formal result.</Typography>
      <Box aria-live="polite">
        {displayed?.error && <Alert severity="error">{displayed.error}</Alert>}
        {diagnostic && <Alert severity={displayed?.result?.state === 'Invalid' && !isMissing(diagnostic) ? 'error' : 'info'} action={
          <Button color="inherit" size="small" onClick={() => locateIssue(diagnostic)}>Go to formula</Button>
        }>{diagnostic.message}</Alert>}
        {displayed?.result?.state === 'Ready' && <Stack spacing={0.5}>
          <Typography variant="caption">{displayed.result.target}{displayed.result.unit ? ` · ${displayed.result.unit}` : ''}</Typography>
          {displayed.result.scalar != null && <Typography variant="body2" component="output">{displayNumeric(displayed.result.scalar)}</Typography>}
          {displayed.result.rows && <Box component="table" aria-label="Offline Equation rows" sx={{ width: '100%', textAlign: 'left', tableLayout: 'fixed', overflowWrap: 'anywhere' }}>
            <thead><tr><th scope="col">Sample ID</th><th scope="col">Value</th></tr></thead>
            <tbody>{displayed.result.rows.map((row) => {
              const issue = row.diagnostic;
              const missing = issue && isMissing(issue);
              return <tr key={row.sampleId}>
                <td>{row.sampleId}</td><td>{row.value == null ? '—' : displayNumeric(row.value)}{issue && (missing
                  ? <Typography component="span" variant="caption" color="text.secondary" title={issue.message}> · Missing</Typography>
                  : <Stack spacing={0.25} sx={{ alignItems: 'flex-start' }}>
                    <Typography variant="caption" color="error">{issue.message}</Typography>
                    <Button size="small" color="error" aria-label={`Go to ${row.sampleId} formula issue`}
                      onClick={() => locateIssue(issue)}>Go to formula</Button>
                  </Stack>)}</td>
              </tr>;
            })}</tbody>
          </Box>}
        </Stack>}
      </Box>
    </Stack>
    <Dialog open={functionsOpen} onClose={() => setFunctionsOpen(false)} fullWidth maxWidth="sm"
      aria-labelledby="equation-functions-title">
      <DialogTitle id="equation-functions-title">Equation functions</DialogTitle>
      <DialogContent dividers>
        {catalog?.functions.some((item) => item.name === 'Atan2' && item.supportsOfflinePreview) && <Typography variant="caption" color="text.secondary">
          Trigonometric angles are in radians. Atan2 takes y, then x.
        </Typography>}
        {catalogError && <Alert severity="error">{catalogError}</Alert>}
        {!catalog && !catalogError && <Typography variant="body2">Loading…</Typography>}
        {catalog && <Box component="table" aria-label="Pinned Spectrum UV function inventory" sx={{ width: '100%', textAlign: 'left' }}>
          <thead><tr><th scope="col">Function</th><th scope="col">Category</th><th scope="col">Offline preview</th></tr></thead>
          <tbody>{catalog.functions.map((item) => <tr key={item.name}>
            <th scope="row">{item.name}</th><td>{item.category}</td><td>{
              item.supportsOfflinePreview ? item.previewSignature ?? ((item.spectrumUvMinArguments === item.previewMaxArguments
                ? item.previewMaxArguments : `${item.spectrumUvMinArguments}–${item.previewMaxArguments}`) + ' arguments')
                : 'Not available'
            }</td>
          </tr>)}</tbody>
        </Box>}
      </DialogContent>
      <DialogActions><Button onClick={() => setFunctionsOpen(false)}>Close</Button></DialogActions>
    </Dialog>
  </Stack>;
}
