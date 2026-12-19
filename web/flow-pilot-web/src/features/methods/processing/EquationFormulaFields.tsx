import { useId, useLayoutEffect, useRef, useState } from 'react';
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
import { EquationOperandEditor } from './EquationOperandEditor';
import { insertFunctionTemplate, numericFunctionTemplate } from './equationFunctionInsertion';
import type { FormulaRange } from './equationOperandCompletion';
import { maxSpectrumPreviewBytes, readPreviewNumber, readSpectrumPreviewCsv, type SpectrumPreviewTrace } from './equationSpectrumCsv';

type Formula = components['schemas']['MethodEquationDefinition'];
type Operand = components['schemas']['MethodEquationOperand'];
type Preview = components['schemas']['EquationPreviewResult'];
type Diagnostic = components['schemas']['EquationPreviewDiagnostic'];
const isMissing = (diagnostic: Diagnostic) => diagnostic.code === 'MissingNumericValue' ||
  diagnostic.code === 'MissingSampleValue' || diagnostic.code === 'MissingReferenceValue';
type PreviewValues = components['schemas']['EquationPreviewOperandValues'];
type PreviewRequest = components['schemas']['EquationPreviewRequest'];
type Catalog = components['schemas']['EquationFunctionCatalogResponse'];
type FunctionTarget = { definition: Formula; field: HTMLTextAreaElement; range: FormulaRange };
const api = createApiClient();
const initialFormula: Formula = { kind: 'Formula', text: '', operands: [] };
const initialSpectrumFormula = 'Yval([Spectrum], 520)';
type CsvSelection = { state: 'reading' } | { state: 'error'; message: string }
  | { state: 'ready'; name: string; trace: SpectrumPreviewTrace };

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
  const spectrumInput = useRef<HTMLTextAreaElement>(null);
  const fileInput = useRef<HTMLInputElement>(null);
  const spectrumPanelId = useId();
  const functionsTitleId = useId();
  const generation = useRef(0);
  const csvGeneration = useRef(0);
  const spectrumRequest = useRef<AbortController | null>(null);
  const [values, setValues] = useState<Record<string, string | undefined>>({});
  const [preview, setPreview] = useState<{ key: string; result?: Preview; error?: string }>();
  const [running, setRunning] = useState(false);
  const [spectrumOpen, setSpectrumOpen] = useState(false);
  const [spectrumFormula, setSpectrumFormula] = useState(initialSpectrumFormula);
  const [csv, setCsv] = useState<CsvSelection>();
  const [functionsOpen, setFunctionsOpen] = useState(false);
  const [functionTarget, setFunctionTarget] = useState<FunctionTarget>();
  const [functionSearch, setFunctionSearch] = useState('');
  const [functionCategory, setFunctionCategory] = useState('');
  const [insertionError, setInsertionError] = useState('');
  const [catalog, setCatalog] = useState<Catalog>();
  const [catalogError, setCatalogError] = useState('');
  const catalogRequest = useRef<AbortController | null>(null);
  const insertedCaret = useRef<{ field: HTMLTextAreaElement; text: string; caret: number } | undefined>(undefined);
  const key = spectrumOpen ? spectrumFormula : JSON.stringify([definition, values]);
  const displayed = preview?.key === key ? preview : undefined;

  useLayoutEffect(() => {
    if (!spectrumOpen) return;
    // The Workbench hides live document tabs with Activity, which otherwise preserves local state.
    return () => {
      generation.current += 1;
      csvGeneration.current += 1;
      spectrumRequest.current?.abort();
      spectrumRequest.current = null;
      setSpectrumOpen(false);
      setSpectrumFormula(initialSpectrumFormula);
      setCsv(undefined);
      setPreview(undefined);
      setRunning(false);
    };
  }, [spectrumOpen]);

  useLayoutEffect(() => () => {
    // A document hidden by Workbench Activity keeps React state, but not a pending insertion target.
    catalogRequest.current?.abort();
    insertedCaret.current = undefined;
    setFunctionsOpen(false);
    setFunctionTarget(undefined);
  }, []);

  useLayoutEffect(() => {
    if (functionTarget && functionTarget.definition !== definition) setFunctionTarget(undefined);
  }, [definition, functionTarget]);

  function resetPreview() {
    generation.current += 1;
    spectrumRequest.current?.abort();
    spectrumRequest.current = null;
    setPreview(undefined);
    setRunning(false);
  }

  function clearCsv() {
    csvGeneration.current += 1;
    setCsv(undefined);
    resetPreview();
  }

  async function selectCsv(file: File) {
    const token = ++csvGeneration.current;
    resetPreview();
    setCsv({ state: 'reading' });
    try {
      const trace = await readSpectrumPreviewCsv(file);
      if (csvGeneration.current === token) setCsv({ state: 'ready', name: file.name, trace });
    } catch (error) {
      if (csvGeneration.current === token) setCsv({ state: 'error', message: error instanceof Error ? error.message : 'Could not read the CSV.' });
    }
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
    if (spectrumOpen && csv?.state !== 'ready') return;
    const token = ++generation.current;
    setRunning(true);
    setPreview(undefined);
    try {
      let data: Preview | undefined;
      if (spectrumOpen && csv?.state === 'ready') {
        const body = { formula: spectrumFormula, operandName: 'Spectrum', ...csv.trace };
        const signedZero = body.points.some(({ y }) => isNegativeZero(y));
        const wire = signedZero
          ? `{"formula":${JSON.stringify(body.formula)},"operandName":"Spectrum","yUnit":${JSON.stringify(body.yUnit)},"points":[${body.points.map(({ x, y }) => `{"x":${wireNumber(x)},"y":${wireNumber(y)}}`).join(',')}]}`
          : JSON.stringify(body);
        if (new TextEncoder().encode(wire).byteLength > maxSpectrumPreviewBytes)
          throw new Error('The parsed spectrum is too large for preview. Use fewer points.');
        const request = new AbortController();
        spectrumRequest.current = request;
        ({ data } = await api.POST('/api/methods/equation-spectrum-preview', { body, bodySerializer: () => wire, signal: request.signal }));
      } else {
        const body = { equation: definition, values: definition.operands.flatMap((operand) => operandValues(operand, values[previewKey(operand)])) };
        const signedZero = body.values.some(({ scalar, rows }) => isNegativeZero(scalar) || rows?.some((row) => isNegativeZero(row.value)));
        ({ data } = await api.POST('/api/methods/equation-preview',
          signedZero ? { body, bodySerializer: serializeSignedZeroPreview } : { body }));
      }
      if (generation.current === token) setPreview({ key, result: requireData(data) });
    } catch (error) {
      if (generation.current === token) setPreview({ key, error: error instanceof Error ? error.message : 'Equation preview failed.' });
    } finally {
      if (generation.current === token) {
        spectrumRequest.current = null;
        setRunning(false);
      }
    }
  }

  async function loadFunctions() {
    catalogRequest.current?.abort();
    const request = new AbortController();
    catalogRequest.current = request;
    setCatalogError('');
    try {
      const { data } = await api.GET('/api/methods/equation-functions', { signal: request.signal });
      if (!request.signal.aborted) setCatalog(requireData(data));
    } catch (error) {
      if (!request.signal.aborted) setCatalogError(error instanceof Error ? error.message : 'Could not load the function catalog.');
    }
  }

  function showFunctions() {
    const field = input.current;
    insertedCaret.current = undefined;
    setFunctionTarget(!spectrumOpen && field && field.value === definition.text ? {
      definition, field, range: { start: field.selectionStart, end: field.selectionEnd },
    } : undefined);
    setFunctionSearch('');
    setFunctionCategory('');
    setInsertionError('');
    setFunctionsOpen(true);
    if (!catalog) void loadFunctions();
  }

  function closeFunctions() {
    catalogRequest.current?.abort();
    setFunctionsOpen(false);
    setFunctionTarget(undefined);
  }

  function insertFunction(fn: Catalog['functions'][number]) {
    const target = functionTarget;
    const template = numericFunctionTemplate(fn);
    if (spectrumOpen || !target || target.definition !== definition || input.current !== target.field ||
        !target.field.isConnected || target.field.value !== definition.text || !template) return;
    const inserted = insertFunctionTemplate(definition.text, target.range, template);
    if (!inserted) {
      setInsertionError('Cannot insert into this selection. The Formula limit is 512 characters.');
      return;
    }
    insertedCaret.current = { ...inserted, field: target.field };
    closeFunctions();
    if (inserted.text !== definition.text) edit({ ...definition, text: inserted.text });
  }

  function focusInsertedFormula() {
    const pending = insertedCaret.current;
    insertedCaret.current = undefined;
    if (pending && input.current === pending.field && pending.field.isConnected && pending.field.value === pending.text) {
      pending.field.focus();
      pending.field.setSelectionRange(pending.caret, pending.caret);
    }
  }

  const catalogCategories = [...new Set(catalog?.functions.map((item) => item.category))];
  const query = functionSearch.trim().toLowerCase();
  const visibleFunctions = catalog?.functions.filter((item) => (!functionCategory || item.category === functionCategory) &&
    (item.name.toLowerCase().includes(query) || item.category.toLowerCase().includes(query)));

  const diagnostic = displayed?.result?.diagnostic;
  function locateIssue(issue: Diagnostic) {
    const field = spectrumOpen ? spectrumInput.current : input.current;
    field?.focus();
    field?.setSelectionRange(issue.start, issue.start + issue.length);
  }

  return <Stack spacing={1.25}>
    <EquationOperandEditor text={definition.text} operands={definition.operands} input={input}
      fieldError={fieldError} onChange={(text) => edit({ ...definition, text })} />
    <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 0.5, flexWrap: 'wrap' }}>
      <Button size="small" variant="outlined" startIcon={<AddIcon />} disabled={definition.operands.length >= 12}
        onClick={() => edit({ ...definition, operands: [
          ...definition.operands, { name: '', shape: 'Scalar', scope: 'Sample' },
        ] })}>Add input</Button>
      <Button size="small" onClick={showFunctions}>Functions</Button>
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
      {!spectrumOpen && <Button size="small" variant="outlined" disabled={running} onClick={() => void calculate()}>
        {running ? 'Calculating…' : 'Calculate Equation Preview'}
      </Button>}
      <Button size="small" sx={{ alignSelf: 'flex-start' }} aria-expanded={spectrumOpen} aria-controls={spectrumOpen ? spectrumPanelId : undefined}
        onClick={() => { clearCsv(); setSpectrumFormula(initialSpectrumFormula); setSpectrumOpen(!spectrumOpen); }}>
        {spectrumOpen ? 'Close CSV preview' : 'Preview a CSV spectrum'}
      </Button>
      {spectrumOpen ? <Stack id={spectrumPanelId} component="fieldset" spacing={0.75}
        sx={{ border: '1px solid var(--wb-rule)', borderRadius: 1, p: 1.25, m: 0, minWidth: 0 }}>
        <Typography component="legend" variant="caption">Temporary CSV spectrum</Typography>
        <TextField fullWidth multiline minRows={2} maxRows={5} size="small" label="Preview formula" inputRef={spectrumInput}
          value={spectrumFormula} onChange={(event) => { resetPreview(); setSpectrumFormula(event.target.value); }}
          sx={formControlSx} slotProps={{ htmlInput: { maxLength: 512, spellCheck: false } }} />
        <Typography variant="caption" color="text.secondary">
          UTF-8 CSV: <code>wavelength_nm,absorbance</code> or <code>wavelength_nm,percent_transmittance</code>. Up to 4,000 points.
        </Typography>
        <input hidden ref={fileInput} type="file" accept=".csv,text/csv" onChange={(event) => {
          const file = event.currentTarget.files?.[0];
          event.currentTarget.value = '';
          if (file) void selectCsv(file);
        }} />
        <Stack direction="row" sx={{ gap: 0.5, flexWrap: 'wrap' }}>
          <Button size="small" variant="outlined" onClick={() => fileInput.current?.click()}>
            {csv?.state === 'ready' ? 'Replace CSV' : 'Choose CSV'}
          </Button>
          {csv && csv.state !== 'error' && <Button size="small" onClick={clearCsv}>Remove CSV</Button>}
        </Stack>
        <Box aria-live="polite">
          {csv?.state === 'reading' && <Typography variant="caption">Reading CSV…</Typography>}
          {csv?.state === 'error' && <Alert severity="error">{csv.message}</Alert>}
          {csv?.state === 'ready' && <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
            {csv.name} · {csv.trace.points.length} {csv.trace.points.length === 1 ? 'point' : 'points'} · nm / {csv.trace.yUnit}
          </Typography>}
        </Box>
        <Button size="small" variant="outlined" disabled={running || csv?.state !== 'ready'} onClick={() => void calculate()}>
          {running ? 'Calculating…' : 'Calculate Spectrum Preview'}
        </Button>
        <Typography variant="caption" color="text.secondary">
          Calculating sends the parsed points for preview only. The CSV and preview formula are not saved.
        </Typography>
      </Stack> : <Typography variant="caption" color="text.secondary">Preview values are not saved. This is not a formal result.</Typography>}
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
    <Dialog open={functionsOpen} onClose={closeFunctions} fullWidth maxWidth="sm"
      aria-labelledby={functionsTitleId} slotProps={{ transition: { onExited: focusInsertedFormula } }}>
      <DialogTitle id={functionsTitleId}>Equation functions</DialogTitle>
      <DialogContent dividers>
        {spectrumOpen && <Alert severity="info" sx={{ mb: 1.25 }}>
          CSV preview supports one call with <code>[Spectrum]</code>: Npts, Start, End, Interval, Yval, Ymax, Ymin, XYmax, XYmin,
          Area (zero, one or two baseline anchors), Xval (default mode), Height, MaxHt, Trend, RCoeff, YShift (local ordinate or mean), Mean (optional range), SD or RMS (whole trace). <code>MetaD([Spectrum], "npts")</code> also accepts
          "start", "end" or "interval", from CSV points only. The list below describes numeric preview only.
        </Alert>}
        {catalog?.functions.some((item) => item.name === 'Atan2' && item.supportsOfflinePreview) && <Typography variant="caption" color="text.secondary">
          Trigonometric angles are in radians. Atan2 takes y, then x.
        </Typography>}
        {catalogError && <Alert severity="error" action={<Button color="inherit" onClick={() => void loadFunctions()}>Retry</Button>}>
          {catalogError}
        </Alert>}
        {!catalog && !catalogError && <Typography role="status" variant="body2">Loading functions…</Typography>}
        {catalog && <Stack direction="row" spacing={1} sx={{ my: 1, alignItems: 'center' }}>
          <TextField fullWidth size="small" autoFocus label="Search functions" value={functionSearch}
            onChange={(event) => setFunctionSearch(event.target.value)} sx={formControlSx} />
          <TextField select size="small" label="Category" value={functionCategory}
            onChange={(event) => setFunctionCategory(event.target.value)} sx={{ ...formControlSx, minWidth: 144 }}>
            <MenuItem value="">All categories</MenuItem>
            {catalogCategories.map((category) => <MenuItem key={category} value={category}>{category}</MenuItem>)}
          </TextField>
        </Stack>}
        {catalog && !spectrumOpen && !functionTarget && <Alert severity="info" sx={{ mb: 1 }}>
          Reopen Functions to insert into the current Formula.
        </Alert>}
        {insertionError && <Alert severity="warning" sx={{ mb: 1 }}>{insertionError}</Alert>}
        {visibleFunctions?.length === 0 && <Typography role="status" variant="body2">No matching functions.</Typography>}
        {visibleFunctions && visibleFunctions.length > 0 && <Box component="table" aria-label="Pinned Spectrum UV function inventory" sx={{ width: '100%', textAlign: 'left' }}>
          <thead><tr><th scope="col">Function</th><th scope="col">Category</th><th scope="col">Offline preview</th>
            {!spectrumOpen && <th scope="col">Insert into Formula</th>}
          </tr></thead>
          <tbody>{visibleFunctions.map((item) => <tr key={item.name}>
            <th scope="row">{item.name}</th><td>{item.category}</td><td>{
              item.supportsOfflinePreview ? item.previewSignature ?? ((item.spectrumUvMinArguments === item.previewMaxArguments
                ? item.previewMaxArguments : `${item.spectrumUvMinArguments}–${item.previewMaxArguments}`) + ' arguments')
                : 'Not available'
            }</td>
            {!spectrumOpen && <td>{numericFunctionTemplate(item) && <Button size="small" disabled={!functionTarget}
              aria-label={`Insert ${item.name}`} onClick={() => insertFunction(item)}>Insert</Button>}</td>}
          </tr>)}</tbody>
        </Box>}
      </DialogContent>
      <DialogActions><Button onClick={closeFunctions}>Close</Button></DialogActions>
    </Dialog>
  </Stack>;
}
