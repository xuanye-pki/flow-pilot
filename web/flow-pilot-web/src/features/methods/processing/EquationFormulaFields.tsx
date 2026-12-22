import { useId, useLayoutEffect, useRef, useState } from 'react';
import AddIcon from '@mui/icons-material/Add';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { createApiClient } from '../../../infrastructure/http/client';
import { requireData } from '../../../infrastructure/http/apiError';
import type { components } from '../../../infrastructure/http/generated/schema';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import { EquationInputFields } from './EquationInputFields';
import { maxMethodEquationOperands, newEquationOperand, type EquationOperand as Operand } from './equationOperandCompletion';
import { EquationOperandEditor } from './EquationOperandEditor';
import { EquationFunctionPicker } from './EquationFunctionPicker';
import { EquationSpectrumPreview } from './EquationSpectrumPreview';
import { readPreviewNumber } from './equationSpectrumCsv';

type Formula = components['schemas']['MethodEquationDefinition'];
type Preview = components['schemas']['EquationPreviewResult'];
type Diagnostic = components['schemas']['EquationPreviewDiagnostic'];
const isMissing = (diagnostic: Diagnostic) => diagnostic.code === 'MissingNumericValue' ||
  diagnostic.code === 'MissingSampleValue' || diagnostic.code === 'MissingReferenceValue';
type PreviewValues = components['schemas']['EquationPreviewOperandValues'];
type PreviewRequest = components['schemas']['EquationPreviewRequest'];
const api = createApiClient();
const initialFormula: Formula = { kind: 'Formula', text: '', operands: [] };
const previewKey = (operand: Operand) => JSON.stringify([operand.name, operand.shape, operand.scope, operand.unit ?? null]);

function operandValues(operand: Operand, raw: string | undefined): PreviewValues[] {
  if (raw === undefined || !raw.trim()) return [];
  if (operand.shape === 'Scalar') return [{ name: operand.name, scalar: readPreviewNumber(raw), rows: null }];
  const rows = raw.split(/\r?\n/u).filter((line) => line.trim()).map((line) => {
    const [sampleId, value, ...extra] = line.split(',');
    if (!sampleId.trim() || value === undefined || extra.length > 0)
      throw new Error(`Use one sample ID and one number per line for [${operand.name}].`);
    return { sampleId: sampleId.trim(), value: readPreviewNumber(value) };
  });
  return [{ name: operand.name, scalar: null, rows }];
}

const isNegativeZero = (value: number | null) => Object.is(value, -0);
const displayNumeric = (value: number) => isNegativeZero(value) ? '-0' : value;
const wireNumber = (value: number | null) => isNegativeZero(value) ? '-0.0' : JSON.stringify(value);

function serializeSignedZeroPreview({ equation, values }: PreviewRequest): string {
  // JSON.stringify(-0) writes 0; the sign changes Atan2 on the negative x-axis.
  const operands = values.map(({ name, scalar, rows }) => {
    const wireRows = rows === null ? 'null' : `[${rows.map(({ sampleId, value }) =>
      `{"sampleId":${JSON.stringify(sampleId)},"value":${wireNumber(value)}}`).join(',')}]`;
    return `{"name":${JSON.stringify(name)},"scalar":${wireNumber(scalar)},"rows":${wireRows}}`;
  });
  return `{"equation":${JSON.stringify(equation)},"values":[${operands.join(',')}]}`;
}

export function EquationFormulaFields({ formula, onChange, fieldError }: {
  formula?: Formula | null; onChange: (formula: Formula) => void; fieldError?: string;
}) {
  const definition = formula ?? initialFormula;
  const input = useRef<HTMLTextAreaElement>(null);
  const spectrumPanelId = useId();
  const generation = useRef(0);
  const [values, setValues] = useState<Record<string, string | undefined>>({});
  const [preview, setPreview] = useState<{ key: string; result?: Preview; error?: string }>();
  const [running, setRunning] = useState(false);
  const [spectrumOpen, setSpectrumOpen] = useState(false);
  const [catalogFunctions, setCatalogFunctions] = useState<components['schemas']['EquationFunctionCapability'][]>([]);
  const key = JSON.stringify([definition, values]);
  const displayed = !spectrumOpen && preview?.key === key ? preview : undefined;

  useLayoutEffect(() => {
    if (spectrumOpen) return () => setSpectrumOpen(false);
  }, [spectrumOpen]);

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
    if (spectrumOpen || running) return;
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

  const diagnostic = displayed?.result?.diagnostic;
  function locateIssue(issue: Diagnostic) {
    const field = input.current;
    field?.focus();
    field?.setSelectionRange(issue.start, issue.start + issue.length);
  }

  return <Stack spacing={1.25}>
    <EquationOperandEditor text={definition.text} operands={definition.operands}
      functions={spectrumOpen ? undefined : catalogFunctions} input={input}
      fieldError={fieldError} onChange={(text) => edit({ ...definition, text })} />
    <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 0.5, flexWrap: 'wrap' }}>
      <Button size="small" variant="outlined" startIcon={<AddIcon />} disabled={definition.operands.length >= maxMethodEquationOperands}
        onClick={() => edit({ ...definition, operands: [
          ...definition.operands, newEquationOperand(),
        ] })}>Add input</Button>
      <EquationFunctionPicker input={input} text={definition.text} scope={definition} allowInsert={!spectrumOpen}
        onCatalogLoaded={setCatalogFunctions}
        onInsert={(text) => edit({ ...definition, text })}
        inventoryNote={spectrumOpen && <Alert severity="info" sx={{ mb: 1.25 }}>
          CSV preview uses one supplied trace with <code>[Spectrum]</code>: Npts, Start, End, Interval, Yval (wavelength),
          Index (one-based stored point position), Ymax, Ymin, XYmax, XYmin,
          Area (zero, one or two baseline anchors), Xval (both limits enable the optional reverse flag: 1), PeakX (whole spectrum or both limits, optional threshold; baseline flag 1 selects the minimum), Height, MaxHt, Trend, RCoeff, YShift (local ordinate or mean), Mean (optional range), SD or RMS (whole trace),
          Tcalc or Ri (two wavelengths in nm, refractive index or thickness in µm, fringe count, optional angle in degrees). <code>MetaD([Spectrum], "npts")</code> also accepts
          "start", "end" or "interval", from CSV points only. Combine scalar calls with +, -, *, /, Mean, SD or RMS,
          for example <code>Ymax([Spectrum]) - Ymin([Spectrum])</code>. Units still have to agree where required.
          The list below describes numeric preview only.
        </Alert>} />
    </Stack>
    {definition.operands.map((operand, index) => {
      const series = operand.shape === 'NumericSeries';
      const caption = operand.name || String(index + 1);
      return <EquationInputFields key={index} operand={operand} index={index}
        onChange={(change) => editOperand(index, change)} onRemove={() => {
          setValues((current) => ({ ...current, [previewKey(operand)]: undefined }));
          edit({ ...definition, operands: definition.operands.filter((_, i) => i !== index) });
        }}>
        <TextField size="small" label={`Preview value: ${caption}`} multiline={series}
          minRows={series ? 2 : undefined} maxRows={series ? 5 : undefined}
          placeholder={series ? 'S01,12.5\nS02,' : '12.5'} value={values[previewKey(operand)] ?? ''} sx={formControlSx}
          onChange={(event) => {
            const value = event.target.value;
            resetPreview();
            setValues((current) => ({ ...current, [previewKey(operand)]: value }));
          }}
          slotProps={{ htmlInput: { maxLength: series ? 12288 : 80 } }} />
      </EquationInputFields>;
    })}
    <Stack spacing={0.55}>
      {!spectrumOpen && <Button size="small" variant="outlined" disabled={running} onClick={() => void calculate()}>
        {running ? 'Calculating…' : 'Calculate Equation Preview'}
      </Button>}
      <Button size="small" sx={{ alignSelf: 'flex-start' }} aria-expanded={spectrumOpen} aria-controls={spectrumOpen ? spectrumPanelId : undefined}
        onClick={() => { resetPreview(); setSpectrumOpen(!spectrumOpen); }}>
        {spectrumOpen ? 'Close CSV preview' : 'Preview a CSV spectrum'}
      </Button>
      {spectrumOpen ? <EquationSpectrumPreview mode="inline" id={spectrumPanelId} source={definition} /> : <>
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
      </>}
    </Stack>
  </Stack>;
}
