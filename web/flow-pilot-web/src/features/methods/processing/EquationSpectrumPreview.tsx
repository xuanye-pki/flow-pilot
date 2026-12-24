import { FormTextField } from '../../../shared/ui/form';
import { useLayoutEffect, useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { createApiClient } from '../../../infrastructure/http/client';
import { requireData } from '../../../infrastructure/http/apiError';
import type { components } from '../../../infrastructure/http/generated/schema';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import { maxSpectrumPreviewBytes, readSpectrumPreviewCsv, type SpectrumPreviewTrace } from './equationSpectrumCsv';

type Result = components['schemas']['EquationPreviewResult'];
type CsvSelection = { state: 'reading' } | { state: 'error'; message: string }
  | { state: 'ready'; name: string; trace: SpectrumPreviewTrace };
type Outcome = { state: 'calculating' } | { state: 'error'; message: string } | { state: 'result'; result: Result };
type Props =
  | { mode: 'inline'; id: string; source: components['schemas']['MethodEquationDefinition'] }
  | { mode: 'studio'; formulaText: string; active: boolean; available: boolean; onFocusFormulaRange?: (start: number, length: number) => void };

const api = createApiClient();
const initialFormula = 'Yval([Spectrum], 520)';

export function EquationSpectrumPreview(props: Props) {
  const studio = props.mode === 'studio';
  const active = !studio || props.active;
  const available = active && (!studio || props.available);
  const source = studio ? undefined : props.source;
  const fileInput = useRef<HTMLInputElement>(null);
  const scratchInput = useRef<HTMLTextAreaElement>(null);
  const csvRead = useRef(0);
  const requestRef = useRef<AbortController | null>(null);
  const [scratchFormula, setScratchFormula] = useState(initialFormula);
  const [csv, setCsv] = useState<CsvSelection>();
  const [preferDiscreteWavelengths, setPreferDiscreteWavelengths] = useState(false);
  const [outcome, setOutcome] = useState<Outcome>();
  const formula = studio ? props.formulaText : scratchFormula;

  // Workbench Activity preserves state on hide, but the temporary source belongs only to this open editor.
  useLayoutEffect(() => {
    if (!active) return;
    return () => {
      csvRead.current += 1;
      setCsv(undefined);
      setScratchFormula(initialFormula);
      setPreferDiscreteWavelengths(false);
    };
  }, [active]);
  useLayoutEffect(() => {
    setOutcome(undefined);
    return () => {
      requestRef.current?.abort();
      requestRef.current = null;
    };
  }, [available, formula, source]);

  function invalidateResult() {
    requestRef.current?.abort();
    requestRef.current = null;
    setOutcome(undefined);
  }

  function removeCsv() {
    csvRead.current += 1;
    setCsv(undefined);
    setPreferDiscreteWavelengths(false);
    invalidateResult();
  }

  async function selectCsv(file: File) {
    if (!available) return;
    const token = ++csvRead.current;
    invalidateResult();
    setPreferDiscreteWavelengths(false);
    setCsv({ state: 'reading' });
    try {
      const trace = await readSpectrumPreviewCsv(file);
      if (csvRead.current === token) setCsv({ state: 'ready', name: file.name, trace });
    } catch (error) {
      if (csvRead.current === token) setCsv({ state: 'error', message: error instanceof Error ? error.message : 'Could not read the CSV.' });
    }
  }

  const running = outcome?.state === 'calculating';
  const canCalculate = available && !running && csv?.state === 'ready' && (!studio || !!formula.trim());
  async function calculate() {
    if (!canCalculate || csv?.state !== 'ready') return;
    const request = new AbortController();
    requestRef.current = request;
    setOutcome({ state: 'calculating' });
    try {
      const body = { formula, operandName: 'Spectrum', ...csv.trace,
        ...(preferDiscreteWavelengths ? { preferDiscreteWavelengths: true } : {}) };
      // JSON.stringify would turn a supplied negative zero ordinate into positive zero.
      const wire = body.points.some(({ y }) => Object.is(y, -0))
        ? `{"formula":${JSON.stringify(body.formula)},"operandName":"Spectrum","yUnit":${JSON.stringify(body.yUnit)}${preferDiscreteWavelengths ? ',"preferDiscreteWavelengths":true' : ''},"points":[${body.points.map(({ x, y }) => `{"x":${x},"y":${Object.is(y, -0) ? '-0.0' : y}}`).join(',')}]}`
        : JSON.stringify(body);
      if (new TextEncoder().encode(wire).byteLength > maxSpectrumPreviewBytes)
        throw new Error('The parsed spectrum is too large for preview. Use fewer points.');
      const { data } = await api.POST('/api/methods/equation-spectrum-preview', { body, bodySerializer: () => wire, signal: request.signal });
      if (requestRef.current === request) setOutcome({ state: 'result', result: requireData(data) });
    } catch (error) {
      if (requestRef.current === request)
        setOutcome({ state: 'error', message: error instanceof Error ? error.message : 'Equation preview failed.' });
    } finally {
      if (requestRef.current === request) requestRef.current = null;
    }
  }

  if (!active) return null;
  const result = outcome?.state === 'result' ? outcome.result : undefined;
  const diagnostic = result?.diagnostic;
  const locate = studio ? props.onFocusFormulaRange : (start: number, length: number) => {
    const field = scratchInput.current;
    field?.focus();
    field?.setSelectionRange(start, start + length);
  };
  const canLocate = available && locate && diagnostic && Number.isSafeInteger(diagnostic.start) && diagnostic.start >= 0 &&
    Number.isSafeInteger(diagnostic.length) && diagnostic.length >= 0;
  const missing = diagnostic?.code === 'MissingNumericValue' || diagnostic?.code === 'MissingSampleValue' ||
    diagnostic?.code === 'MissingReferenceValue';
  const ready = result?.state === 'Ready';

  return <>
    <Stack id={studio ? undefined : props.id} component="fieldset" spacing={studio ? 0.5 : 0.75}
      sx={{ border: '1px solid', borderColor: 'divider', borderRadius: 1, p: studio ? 1 : 1.25, m: 0, minWidth: 0 }}>
      <Typography component="legend" variant="caption">Temporary CSV spectrum</Typography>
      {!studio && <FormTextField fullWidth multiline minRows={2} maxRows={5} size="small" label="Preview formula" inputRef={scratchInput}
        value={scratchFormula} onChange={(event) => setScratchFormula(event.target.value)}
        sx={formControlSx} slotProps={{ htmlInput: { maxLength: 512, spellCheck: false } }} />}
      {(!studio || csv?.state !== 'ready') && <Typography variant="caption" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
        UTF-8 CSV: <code>wavelength_nm,absorbance</code> or <code>wavelength_nm,percent_transmittance</code>. Up to 4,000 points.
      </Typography>}
      <input hidden ref={fileInput} type="file" accept=".csv,text/csv" disabled={!available} onChange={(event) => {
        const file = event.currentTarget.files?.[0];
        event.currentTarget.value = '';
        if (file) void selectCsv(file);
      }} />
      <Stack direction="row" sx={{ gap: 0.5, flexWrap: 'wrap' }}>
        <Button size="small" variant="outlined" disabled={!available} onClick={() => fileInput.current?.click()}>
          {csv?.state === 'ready' ? 'Replace CSV' : 'Choose CSV'}
        </Button>
        {csv && csv.state !== 'error' && <Button size="small" disabled={!available} onClick={removeCsv}>Remove CSV</Button>}
      </Stack>
      <Box aria-live="polite">
        {csv?.state === 'reading' && <Typography variant="caption">Reading CSV…</Typography>}
        {csv?.state === 'error' && <Alert severity="error">{csv.message}</Alert>}
        {csv?.state === 'ready' && <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
          {csv.name} · {csv.trace.points.length} {csv.trace.points.length === 1 ? 'point' : 'points'} · nm / {csv.trace.yUnit}
        </Typography>}
      </Box>
      <FormControlLabel label="Prefer recorded wavelengths within 0.5 nm (Yval and point YShift)"
        slotProps={studio ? { typography: { variant: 'caption' } } : undefined}
        control={<Checkbox size="small" checked={preferDiscreteWavelengths} disabled={!available || csv?.state !== 'ready'}
          onChange={(_, checked) => { invalidateResult(); setPreferDiscreteWavelengths(checked); }} />} />
      <Button size="small" variant="outlined" disabled={!canCalculate} onClick={() => void calculate()}>
        {running ? 'Calculating…' : 'Calculate Spectrum Preview'}
      </Button>
      <Typography variant="caption" color="text.secondary">
        {studio ? <>Calculate sends <code>[Spectrum]</code> points only; nothing is saved.</> :
          'Calculating sends the parsed points for preview only. The CSV and preview formula are not saved.'}
      </Typography>
    </Stack>
    <Stack spacing={0.5} aria-live="polite"
      sx={studio ? { p: 0.75, border: '1px solid', borderColor: 'divider', backgroundColor: 'var(--wb-subtle, transparent)', minWidth: 0 } : undefined}>
      {studio && <Typography variant="body2" sx={{ fontWeight: 600 }}>
        Preview result{ready && result.unit ? ` (${result.unit})` : ''}
      </Typography>}
      {studio && !outcome && <Typography variant="caption" color="text.secondary">Not calculated.</Typography>}
      {outcome?.state === 'error' && <Alert severity="error">{outcome.message}</Alert>}
      {diagnostic && <Alert severity={result?.state === 'Invalid' && !missing ? 'error' : studio ? 'warning' : 'info'}
        sx={studio ? { px: 0.75, py: 0.25,
          '& .MuiAlert-icon': { mr: 0.75 },
          '& .MuiAlert-message': { py: 0.5 },
          '& .MuiAlert-action': { alignItems: 'center', py: 0, pl: 0.5, mr: 0 },
        } : undefined}
        action={canLocate ? <Button color="inherit" size="small" onClick={() => locate(diagnostic.start, diagnostic.length)}>
          {studio ? 'Locate' : 'Go to formula'}
        </Button> : undefined}>{diagnostic.message}</Alert>}
      {ready && <>
        {!studio && <Typography variant="caption">{result.target}{result.unit ? ` · ${result.unit}` : ''}</Typography>}
        {result.scalar != null && <Stack direction="row" sx={{ alignItems: 'baseline', justifyContent: 'space-between' }}>
          {studio && <Typography variant="caption" color="text.secondary">Single trace</Typography>}
          <Typography variant="body2" component="output" sx={{ fontVariantNumeric: 'tabular-nums' }}>
            {Object.is(result.scalar, -0) ? '-0' : result.scalar}
          </Typography>
        </Stack>}
      </>}
    </Stack>
  </>;
}
