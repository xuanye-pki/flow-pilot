import { useId, useLayoutEffect, useMemo, useRef, useState, type RefObject } from 'react';
import AddIcon from '@mui/icons-material/Add';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import IconButton from '@mui/material/IconButton';
import Paper from '@mui/material/Paper';
import Popover from '@mui/material/Popover';
import Stack from '@mui/material/Stack';
import Tab from '@mui/material/Tab';
import Tabs from '@mui/material/Tabs';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { useTheme } from '@mui/material/styles';
import { AlertTriangle, CheckCircle2, ChevronDown, Crosshair, FolderSearch, HelpCircle, Info, XCircle } from 'lucide-react';
import { createApiClient } from '../../../infrastructure/http/client';
import { requireData } from '../../../infrastructure/http/apiError';
import type {
  EquationFunctionCapabilitySchema,
  EquationPreviewDiagnosticSchema,
  EquationPreviewOperandValuesSchema,
  EquationPreviewRequestSchema,
  EquationPreviewResultSchema,
  MethodEquationDefinitionSchema,
} from '../api/methodContractTypes';
import { typography } from '../../../shared/tokens/designTokens';
import { FormInput, FormSelect, FormTextField } from '../../../shared/ui/form';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import { EQUATION_OPERATORS, getFunctionMeta } from './equationCatalogMeta';
import {
  evaluateEquationCondition,
  formatEquationDisplayNumber,
  resolveConditionAccent,
  resolveConditionSurface,
  resolveEquationTextColor,
  type ConditionFillTone,
  type EquationCondition,
  type EquationResultColumn,
} from './equationFormatting';
import { catalogFunctionTemplate, insertFunctionTemplate, numericFunctionTemplate } from './equationFunctionInsertion';
import { EquationFunctionPicker } from './EquationFunctionPicker';
import { EquationInputFields } from './EquationInputFields';
import {
  maxMethodEquationOperands,
  maxMethodFormulaLength,
  newEquationOperand,
  type EquationOperand as Operand,
} from './equationOperandCompletion';
import { EquationOperandEditor } from './EquationOperandEditor';
import { EquationSpectrumPreview } from './EquationSpectrumPreview';
import { readPreviewNumber } from './equationSpectrumCsv';
import type { RecordedSpectrumPreviewPorts } from './RecordedSpectrumPreview';
import { ReferenceSpectrumDialog } from './ReferenceSpectrumDialog';

export type EquationFormula = MethodEquationDefinitionSchema;
export type EquationPreviewResult = EquationPreviewResultSchema;
export type EquationPreviewDiagnostic = EquationPreviewDiagnosticSchema;
type Formula = EquationFormula;
type Preview = EquationPreviewResult;
type Diagnostic = EquationPreviewDiagnostic;
type CatalogFunction = EquationFunctionCapabilitySchema;

export type EquationPreviewSnapshot = { key: string; result?: Preview; error?: string };
export type EquationPreviewEntry = {
  values: Record<string, string | undefined>;
  running: boolean;
  preview?: EquationPreviewSnapshot;
};
export const emptyEquationPreviewEntry: EquationPreviewEntry = { values: {}, running: false };

export const isMissingEquationDiagnostic = (diagnostic: Diagnostic) =>
  diagnostic.code === 'MissingNumericValue' ||
  diagnostic.code === 'MissingSampleValue' ||
  diagnostic.code === 'MissingReferenceValue';
const isMissing = isMissingEquationDiagnostic;
type PreviewValues = EquationPreviewOperandValuesSchema;
type PreviewRequest = EquationPreviewRequestSchema;
const api = createApiClient();
export const emptyEquationFormula: Formula = { kind: 'Formula', text: '', operands: [] };
const initialFormula = emptyEquationFormula;
export const equationOperandPreviewKey = (operand: Operand) =>
  JSON.stringify([operand.name, operand.shape, operand.scope, operand.unit ?? null]);
const previewKey = equationOperandPreviewKey;

export function equationPreviewKey(
  formula: Formula | null | undefined,
  values: Record<string, string | undefined>,
): string {
  return JSON.stringify([formula ?? initialFormula, values]);
}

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
export const formatEquationNumeric = (value: number) => isNegativeZero(value) ? '-0' : String(value);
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

export async function requestEquationPreview(
  definition: Formula,
  values: Record<string, string | undefined>,
): Promise<Preview> {
  const body = {
    equation: definition,
    values: definition.operands.flatMap((operand) => operandValues(operand, values[previewKey(operand)])),
  };
  const signedZero = body.values.some(({ scalar, rows }) =>
    isNegativeZero(scalar) || rows?.some((row) => isNegativeZero(row.value)));
  const { data } = await api.POST('/api/methods/equation-preview',
    signedZero ? { body, bodySerializer: serializeSignedZeroPreview } : { body });
  return requireData(data);
}

function ResultToneIcon({ tone, mode }: { tone: ConditionFillTone; mode: 'light' | 'dark' }) {
  if (!tone || tone === 'neutral') return null;
  const color = resolveConditionAccent(tone, mode);
  const style = { color, flexShrink: 0, verticalAlign: 'middle' };
  if (tone === 'positive') return <CheckCircle2 size={12} style={style} aria-hidden="true" />;
  if (tone === 'caution') return <AlertTriangle size={12} style={style} aria-hidden="true" />;
  if (tone === 'negative') return <XCircle size={12} style={style} aria-hidden="true" />;
  return <Info size={12} style={style} aria-hidden="true" />;
}

export function EquationPreviewResultView({
  displayed,
  onLocateIssue,
  equationResult,
  condition,
  variableName,
}: {
  displayed?: EquationPreviewSnapshot;
  onLocateIssue: (issue: Diagnostic) => void;
  equationResult?: EquationResultColumn | null;
  condition?: EquationCondition | null;
  variableName?: string;
}) {
  const theme = useTheme();
  const mode = theme.palette.mode;
  const diagnostic = displayed?.result?.diagnostic;
  const textColor = resolveEquationTextColor(equationResult?.color, mode);
  const displayUnit = equationResult?.unit?.trim() || displayed?.result?.unit || undefined;

  const formatCell = (value: number) => {
    const base = equationResult?.decimalSetting
      ? formatEquationDisplayNumber(value, equationResult.decimalSetting)
      : formatEquationNumeric(value);
    const evalResult = evaluateEquationCondition(condition, base, value, variableName);
    const fillBg = resolveConditionSurface(evalResult.fillTone, mode);
    const accent = resolveConditionAccent(evalResult.fillTone, mode);
    return {
      text: evalResult.text,
      fillBg,
      color: evalResult.active && accent ? accent : textColor,
      tone: evalResult.fillTone,
      active: evalResult.active,
      applyToRow: evalResult.applyToRow,
    };
  };

  const scalarFormatted = displayed?.result?.state === 'Ready' && displayed.result.scalar != null
    ? formatCell(displayed.result.scalar)
    : undefined;

  return (
    <Box aria-live="polite">
      {displayed?.error && <Alert severity="error">{displayed.error}</Alert>}
      {diagnostic && <Alert severity={displayed?.result?.state === 'Invalid' && !isMissing(diagnostic) ? 'error' : 'info'} action={
        <Button color="inherit" size="small" onClick={() => onLocateIssue(diagnostic)}>Go to formula</Button>
      }>{diagnostic.message}</Alert>}
      {displayed?.result?.state === 'Ready' && <Stack spacing={0.5}>
        <Typography variant="caption">{displayed.result.target}{displayUnit ? ` · ${displayUnit}` : ''}</Typography>
        {scalarFormatted && (
          <Box
            component="output"
            className="tabular-nums"
            sx={{
              display: 'inline-flex',
              alignItems: 'center',
              gap: 0.5,
              alignSelf: 'flex-start',
              px: scalarFormatted.fillBg ? 0.75 : 0,
              py: scalarFormatted.fillBg ? 0.25 : 0,
              borderRadius: 'var(--wb-radius)',
              bgcolor: scalarFormatted.fillBg || undefined,
              color: scalarFormatted.color,
              fontSize: typography.bodyMd.fontSize,
              fontWeight: scalarFormatted.active || equationResult?.color ? 600 : 400,
            }}
          >
            {scalarFormatted.active && <ResultToneIcon tone={scalarFormatted.tone} mode={mode} />}
            {scalarFormatted.text}
          </Box>
        )}
        {displayed.result.rows && <Box component="table" aria-label="Offline Equation rows" sx={{ width: '100%', textAlign: 'left', tableLayout: 'fixed', overflowWrap: 'anywhere' }}>
          <thead><tr><th scope="col">Sample ID</th><th scope="col">Value</th></tr></thead>
          <tbody>{displayed.result.rows.map((row) => {
            const issue = row.diagnostic;
            const missing = issue && isMissing(issue);
            const cell = row.value == null ? undefined : formatCell(row.value);
            return <Box component="tr" key={row.sampleId} sx={{ bgcolor: cell?.applyToRow ? cell.fillBg : undefined }}>
              <td>{row.sampleId}</td>
              <td className="tabular-nums">
                {cell ? (
                  <Box
                    component="span"
                    sx={{
                      display: 'inline-flex',
                      alignItems: 'center',
                      gap: 0.35,
                      px: !cell.applyToRow && cell.fillBg ? 0.5 : 0,
                      borderRadius: '2px',
                      bgcolor: !cell.applyToRow ? (cell.fillBg || undefined) : undefined,
                      color: cell.color,
                      fontWeight: cell.active ? 600 : undefined,
                    }}
                  >
                    {cell.active && <ResultToneIcon tone={cell.tone} mode={mode} />}
                    <span>{cell.text}</span>
                  </Box>
                ) : '—'}
                {issue && (missing
                  ? <Typography component="span" variant="caption" color="text.secondary" title={issue.message}> · Missing</Typography>
                  : <Stack spacing={0.25} sx={{ alignItems: 'flex-start' }}>
                    <Typography variant="caption" color="error">{issue.message}</Typography>
                    <Button size="small" color="error" aria-label={`Go to ${row.sampleId} formula issue`}
                      onClick={() => onLocateIssue(issue)}>Go to formula</Button>
                  </Stack>)}
              </td>
            </Box>;
          })}</tbody>
        </Box>}
      </Stack>}
    </Box>
  );
}

export function EquationFormulaFields({
  formula,
  onChange,
  fieldError,
  inputRef,
  previewEntry,
  onValuesChange,
  onRequestResetPreview,
  onCalculatePreview,
  spectrumOpen: controlledSpectrumOpen,
  onSpectrumOpenChange,
  showResult = true,
  previewPorts,
  discreteWavelengths,
  axisUnitShort = 'nm',
  axisRange,
  variableName,
}: {
  formula?: Formula | null;
  onChange: (formula: Formula) => void;
  fieldError?: string;
  inputRef?: RefObject<HTMLTextAreaElement | null>;
  previewEntry?: EquationPreviewEntry;
  onValuesChange?: (updater: (current: Record<string, string | undefined>) => Record<string, string | undefined>) => void;
  onRequestResetPreview?: () => void;
  onCalculatePreview?: (values: Record<string, string | undefined>) => void;
  spectrumOpen?: boolean;
  onSpectrumOpenChange?: (open: boolean) => void;
  showResult?: boolean;
  previewPorts?: RecordedSpectrumPreviewPorts;
  discreteWavelengths?: readonly number[];
  axisUnitShort?: string;
  axisRange?: readonly [number | string, number | string];
  variableName?: string;
}) {
  const definition = formula ?? initialFormula;
  const localInput = useRef<HTMLTextAreaElement>(null);
  const input = inputRef ?? localInput;
  const spectrumPanelId = useId();
  const generation = useRef(0);
  const checkRequestRef = useRef<AbortController | null>(null);
  const [localValues, setLocalValues] = useState<Record<string, string | undefined>>({});
  const [localPreview, setLocalPreview] = useState<EquationPreviewSnapshot>();
  const [localRunning, setLocalRunning] = useState(false);
  const [localSpectrumOpen, setLocalSpectrumOpen] = useState(false);
  const [catalogFunctions, setCatalogFunctions] = useState<CatalogFunction[]>([]);

  const [yvalOpen, setYvalOpen] = useState(false);
  const [yvalTarget, setYvalTarget] = useState('');
  const [yvalCoord, setYvalCoord] = useState('');
  const [yvalError, setYvalError] = useState('');
  const [refDialogOpen, setRefDialogOpen] = useState(false);
  const [insertAnchor, setInsertAnchor] = useState<HTMLElement | null>(null);
  const [insertTab, setInsertTab] = useState<'variables' | 'functions' | 'operators' | 'favorites'>('variables');
  const [fnSearch, setFnSearch] = useState('');
  const [checking, setChecking] = useState(false);
  const [checkFeedback, setCheckFeedback] = useState<{ severity: 'success' | 'warning' | 'error' | 'info'; message: string; diagnostic?: Diagnostic }>();

  const values = previewEntry ? previewEntry.values : localValues;
  const running = previewEntry ? previewEntry.running : localRunning;
  const preview = previewEntry ? previewEntry.preview : localPreview;
  const spectrumOpen = controlledSpectrumOpen ?? localSpectrumOpen;
  const setSpectrumOpen = onSpectrumOpenChange ?? setLocalSpectrumOpen;
  const key = equationPreviewKey(definition, values);
  const displayed = !spectrumOpen && preview?.key === key ? preview : undefined;

  const seriesOperands = useMemo(
    () => definition.operands.filter((op) => op.shape === 'NumericSeries' && op.name.trim()).map((op) => op.name.trim()),
    [definition.operands],
  );
  const defaultSeries = seriesOperands[0] ?? 'Spectrum';

  useLayoutEffect(() => () => {
    generation.current += 1;
    checkRequestRef.current?.abort();
  }, []);

  useLayoutEffect(() => {
    if (spectrumOpen) return () => setSpectrumOpen(false);
  }, [setSpectrumOpen, spectrumOpen]);

  function resetPreview() {
    generation.current += 1;
    setCheckFeedback(undefined);
    if (onRequestResetPreview) {
      onRequestResetPreview();
    } else {
      setLocalPreview(undefined);
      setLocalRunning(false);
    }
  }

  function updateValues(updater: (current: Record<string, string | undefined>) => Record<string, string | undefined>) {
    if (onValuesChange) onValuesChange(updater);
    else setLocalValues(updater);
  }

  function edit(next: Formula) {
    resetPreview();
    onChange(next);
  }

  function editOperand(index: number, change: Partial<Operand>) {
    if ('name' in change || 'shape' in change || 'scope' in change || 'unit' in change)
      updateValues((current) => ({ ...current, [previewKey(definition.operands[index])]: undefined }));
    edit({ ...definition, operands: definition.operands.map((operand, i) => i === index ? { ...operand, ...change } : operand) });
  }

  function insertAtCaret(snippet: string, caretOffsetFromEnd = 0) {
    const field = input.current;
    const start = field ? field.selectionStart : definition.text.length;
    const end = field ? field.selectionEnd : definition.text.length;
    const next = definition.text.slice(0, start) + snippet + definition.text.slice(end);
    if (next.length > maxMethodFormulaLength) {
      setCheckFeedback({ severity: 'warning', message: 'The Formula limit is 512 characters.' });
      return;
    }
    const caret = start + snippet.length - caretOffsetFromEnd;
    edit({ ...definition, text: next });
    requestAnimationFrame(() => {
      const target = input.current;
      if (target) {
        target.focus();
        target.setSelectionRange(caret, caret);
      }
    });
  }

  function handleInsertYval() {
    const num = Number(yvalCoord.trim());
    if (!yvalCoord.trim() || !Number.isFinite(num)) {
      setYvalError(`Enter a valid position in ${axisUnitShort}.`);
      return;
    }
    const target = yvalTarget.trim() || defaultSeries;
    insertAtCaret(`Yval([${target}], ${yvalCoord.trim()})`);
    setYvalCoord('');
    setYvalError('');
    setYvalOpen(false);
  }

  async function runCheck() {
    checkRequestRef.current?.abort();
    if (!definition.text.trim()) {
      setCheckFeedback({ severity: 'warning', message: 'Enter a formula to check.' });
      input.current?.focus();
      return;
    }
    const request = new AbortController();
    checkRequestRef.current = request;
    setChecking(true);
    try {
      const { data } = await api.POST('/api/methods/equation-preview', {
        body: { equation: { kind: 'Formula', text: definition.text, operands: definition.operands }, values: [] },
        signal: request.signal,
      });
      if (request.signal.aborted) return;
      const result = requireData(data);
      if (result.diagnostic) {
        const missing = isMissing(result.diagnostic);
        setCheckFeedback({
          severity: result.state === 'Invalid' && !missing ? 'error' : 'info',
          message: result.diagnostic.message,
          diagnostic: result.diagnostic,
        });
      } else {
        setCheckFeedback({
          severity: result.state === 'Ready' ? 'success' : 'info',
          message: result.state === 'Ready' ? 'No diagnostic reported.' : 'Check incomplete without preview values.',
        });
      }
    } catch (error) {
      if (!request.signal.aborted) {
        setCheckFeedback({
          severity: 'error',
          message: error instanceof Error ? error.message : 'Formula check could not finish.',
        });
      }
    } finally {
      if (checkRequestRef.current === request) {
        checkRequestRef.current = null;
        setChecking(false);
      }
    }
  }

  async function calculate() {
    if (spectrumOpen || running) return;
    if (onCalculatePreview) {
      onCalculatePreview(values);
      return;
    }
    const token = ++generation.current;
    setLocalRunning(true);
    setLocalPreview(undefined);
    try {
      const result = await requestEquationPreview(definition, values);
      if (generation.current === token) setLocalPreview({ key, result });
    } catch (error) {
      if (generation.current === token) setLocalPreview({ key, error: error instanceof Error ? error.message : 'Equation preview failed.' });
    } finally {
      if (generation.current === token) setLocalRunning(false);
    }
  }

  function locateIssue(issue: Diagnostic) {
    const field = input.current;
    field?.focus();
    field?.setSelectionRange(issue.start, issue.start + issue.length);
  }

  const filteredPopoverFunctions = catalogFunctions.filter((item) => {
    const q = fnSearch.trim().toLowerCase();
    if (!q) return true;
    return item.name.toLowerCase().includes(q) ||
      item.category.toLowerCase().includes(q) ||
      (getFunctionMeta(item.name)?.meta.description.toLowerCase().includes(q) ?? false);
  });

  return <Stack spacing={1.25}>
    <Stack direction="row" spacing={0.5} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
      <Button
        size="small"
        variant={yvalOpen ? 'contained' : 'outlined'}
        color={yvalOpen ? 'primary' : 'inherit'}
        startIcon={<Crosshair size={13} />}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => { setYvalOpen((open) => !open); setYvalError(''); }}
        sx={{ px: 0.75, minWidth: 0 }}
      >
        Yval
      </Button>
      {previewPorts && (
        <Button
          size="small"
          variant="outlined"
          color="inherit"
          startIcon={<FolderSearch size={13} />}
          onMouseDown={(event) => event.preventDefault()}
          onClick={() => setRefDialogOpen(true)}
          sx={{ px: 0.75, minWidth: 0 }}
        >
          Spectrum
        </Button>
      )}
      <Button
        size="small"
        variant={insertAnchor ? 'contained' : 'outlined'}
        color={insertAnchor ? 'primary' : 'inherit'}
        endIcon={<ChevronDown size={13} />}
        onMouseDown={(event) => event.preventDefault()}
        onClick={(event) => setInsertAnchor(insertAnchor ? null : event.currentTarget)}
        sx={{ px: 0.75, minWidth: 0 }}
      >
        Insert
      </Button>
      <Box sx={{ flex: 1, minWidth: 4 }} />
      <Tooltip title="Type [ to autocomplete declared inputs. Use Tab/Enter to accept, Escape to dismiss.">
        <IconButton size="small" aria-label="Formula shortcuts" sx={{ p: 0.35, color: 'var(--wb-muted)' }}>
          <HelpCircle size={14} />
        </IconButton>
      </Tooltip>
      <Button
        size="small"
        variant="outlined"
        color="inherit"
        disabled={checking || spectrumOpen}
        startIcon={<CheckCircle2 size={13} />}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => void runCheck()}
        sx={{ px: 0.75, minWidth: 0 }}
      >
        {checking ? 'Checking…' : 'Check'}
      </Button>
    </Stack>

    {yvalOpen && (
      <Paper variant="outlined" sx={{ p: 1, borderStyle: 'dashed', borderColor: 'var(--wb-rule-strong)', bgcolor: 'var(--wb-subtle)' }}>
        <Stack spacing={0.75}>
          <Stack direction="row" spacing={0.75} useFlexGap sx={{ alignItems: 'flex-end', flexWrap: 'wrap' }}>
            <Box sx={{ width: 132 }}>
              <FormSelect
                label="Target"
                value={yvalTarget || defaultSeries}
                options={[...new Set([...seriesOperands, 'Spectrum'])].map((name) => ({ value: name, label: `[${name}]` }))}
                onChange={setYvalTarget}
              />
            </Box>
            <Box sx={{ flex: 1, minWidth: 110 }}>
              <FormInput
                label={`Position (${axisUnitShort})`}
                placeholder={axisRange ? `e.g., ${Math.round((Number(axisRange[0]) + Number(axisRange[1])) / 2)}` : 'e.g., 260'}
                value={yvalCoord}
                error={yvalError || undefined}
                onChange={(event) => { setYvalCoord(event.target.value); setYvalError(''); }}
                onKeyDown={(event) => {
                  if (event.key === 'Enter') {
                    event.preventDefault();
                    handleInsertYval();
                  }
                }}
              />
            </Box>
            <Button size="small" variant="contained" onClick={handleInsertYval}>Insert</Button>
            <Button size="small" variant="outlined" color="inherit" onClick={() => setYvalOpen(false)}>Cancel</Button>
          </Stack>
          {discreteWavelengths && discreteWavelengths.length > 0 && (
            <Stack direction="row" spacing={0.5} useFlexGap sx={{ flexWrap: 'wrap', alignItems: 'center' }}>
              <Typography variant="caption" color="text.secondary">Wavelengths:</Typography>
              {discreteWavelengths.map((wl) => (
                <Button
                  key={wl}
                  size="small"
                  variant="outlined"
                  color="inherit"
                  className="tabular-nums"
                  sx={{ minWidth: 0, px: 0.75, py: 0, fontSize: 12 }}
                  onClick={() => {
                    const target = yvalTarget.trim() || defaultSeries;
                    insertAtCaret(`Yval([${target}], ${wl})`);
                    setYvalOpen(false);
                  }}
                >
                  {wl} nm
                </Button>
              ))}
            </Stack>
          )}
        </Stack>
      </Paper>
    )}

    <EquationOperandEditor
      text={definition.text}
      operands={definition.operands}
      functions={spectrumOpen ? undefined : catalogFunctions}
      input={input}
      fieldError={fieldError}
      onChange={(text) => edit({ ...definition, text })}
    />

    {checkFeedback && (
      <Alert
        severity={checkFeedback.severity}
        sx={{ py: 0, px: 1, '& .MuiAlert-icon': { py: 0.5 }, '& .MuiAlert-message': { py: 0.5 } }}
        action={checkFeedback.diagnostic ? (
          <Button size="small" color="inherit" onClick={() => locateIssue(checkFeedback.diagnostic!)}>Locate</Button>
        ) : undefined}
      >
        {checkFeedback.message}
      </Alert>
    )}

    <Stack direction="row" sx={{ justifyContent: 'space-between', gap: 0.5, flexWrap: 'wrap' }}>
      <Button size="small" variant="outlined" startIcon={<AddIcon />} disabled={definition.operands.length >= maxMethodEquationOperands}
        onClick={() => edit({ ...definition, operands: [...definition.operands, newEquationOperand()] })}>
        Add input
      </Button>
      <EquationFunctionPicker
        input={input}
        text={definition.text}
        scope={definition}
        allowInsert={!spectrumOpen}
        preferredSeriesOperand={seriesOperands[0]}
        secondSeriesOperand={seriesOperands[1] ?? seriesOperands[0]}
        onCatalogLoaded={setCatalogFunctions}
        onInsert={(text) => edit({ ...definition, text })}
        inventoryNote={spectrumOpen && <Alert severity="info" sx={{ mb: 1.25 }}>
          CSV preview uses one supplied trace with <code>[Spectrum]</code>: Npts, Start, End, Interval, Yval (wavelength),
          Index (one-based stored point position), Ymax, Ymin, XYmax, XYmin,
          Area (zero, one or two baseline anchors), Xval (both limits enable the optional reverse flag: 1), PeakX (whole spectrum or both limits, optional threshold; baseline flag 1 selects the minimum), Height, MaxHt, Trend, RCoeff, YShift (local ordinate or mean), Mean (optional range), SD or RMS (whole trace),
          Tcalc or Ri (two wavelengths in nm, refractive index or thickness in µm, fringe count, optional angle in degrees). <code>MetaD([Spectrum], "npts")</code> also accepts
          "start", "end" or "interval", from CSV points only. Combine scalar calls with +, -, *, /, Mean, SD or RMS,
          for example <code>Ymax([Spectrum]) - Ymin([Spectrum])</code>.
        </Alert>}
      />
    </Stack>

    {definition.operands.map((operand, index) => {
      const series = operand.shape === 'NumericSeries';
      const caption = operand.name || String(index + 1);
      return <EquationInputFields key={index} operand={operand} index={index}
        onChange={(change) => editOperand(index, change)} onRemove={() => {
          updateValues((current) => ({ ...current, [previewKey(operand)]: undefined }));
          edit({ ...definition, operands: definition.operands.filter((_, i) => i !== index) });
        }}>
        <FormTextField size="small" label={`Preview value: ${caption}`} multiline={series}
          minRows={series ? 2 : undefined} maxRows={series ? 5 : undefined}
          placeholder={series ? 'S01,12.5\nS02,' : '12.5'} value={values[previewKey(operand)] ?? ''} sx={formControlSx}
          onChange={(event) => {
            const value = event.target.value;
            resetPreview();
            updateValues((current) => ({ ...current, [previewKey(operand)]: value }));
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
        {showResult && (
          <EquationPreviewResultView
            displayed={displayed}
            onLocateIssue={locateIssue}
            equationResult={definition.equationResult}
            condition={definition.condition}
            variableName={variableName}
          />
        )}
      </>}
    </Stack>

    <Popover
      open={Boolean(insertAnchor)}
      anchorEl={insertAnchor}
      onClose={() => setInsertAnchor(null)}
      anchorOrigin={{ vertical: 'bottom', horizontal: 'left' }}
      transformOrigin={{ vertical: 'top', horizontal: 'left' }}
      slotProps={{ paper: { sx: { width: 'min(360px, 90vw)', p: 1, display: 'flex', flexDirection: 'column', gap: 0.75, border: '1px solid var(--wb-rule-strong)' } } }}
    >
      <Tabs
        value={insertTab}
        variant="fullWidth"
        onChange={(_, next: 'variables' | 'functions' | 'operators' | 'favorites') => setInsertTab(next)}
        sx={{ minHeight: 28, borderBottom: '1px solid var(--wb-rule)', '& .MuiTab-root': { minHeight: 28, minWidth: 0, py: 0.25, px: 0.5, fontSize: 12, textTransform: 'none' } }}
      >
        <Tab value="variables" label="Variables" />
        <Tab value="functions" label="Functions" />
        <Tab value="operators" label="Operators" />
        <Tab value="favorites" label="Favorites" />
      </Tabs>

      {insertTab === 'variables' && (
        <Stack spacing={0.5} sx={{ maxHeight: 220, overflowY: 'auto' }}>
          {definition.operands.filter((op) => op.name.trim()).length > 0 ? (
            definition.operands.filter((op) => op.name.trim()).map((op, index) => (
              <Button
                key={`${op.name}-${index}`}
                size="small"
                variant="outlined"
                color="inherit"
                sx={{ justifyContent: 'space-between', fontFamily: 'var(--wb-mono-font)', textTransform: 'none' }}
                onClick={() => {
                  insertAtCaret(`[${op.name.trim()}]`);
                  setInsertAnchor(null);
                }}
              >
                <span>[{op.name.trim()}]</span>
                <Typography component="span" variant="caption" color="text.secondary">{op.shape}</Typography>
              </Button>
            ))
          ) : (
            <Typography variant="caption" color="text.secondary">No declared inputs yet.</Typography>
          )}
        </Stack>
      )}

      {insertTab === 'functions' && (
        <Stack spacing={0.75}>
          <FormInput
            ariaLabel="Search functions"
            placeholder="e.g., Yval, Sqrt"
            value={fnSearch}
            onChange={(event) => setFnSearch(event.target.value)}
          />
          <Box sx={{ maxHeight: 200, overflowY: 'auto', display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(105px, 1fr))', gap: 0.5 }}>
            {filteredPopoverFunctions.map((fn) => {
              const numeric = numericFunctionTemplate(fn, seriesOperands[0], seriesOperands[1] ?? seriesOperands[0]);
              const template = numeric ?? catalogFunctionTemplate(fn, seriesOperands[0], seriesOperands[1] ?? seriesOperands[0]);
              if (!template) return null;
              return (
                <Tooltip key={fn.name} title={`${getFunctionMeta(fn.name)?.meta.description ?? fn.name}${numeric ? '' : ' (CSV / draft template only)'}`}>
                  <Button
                    size="small"
                    variant="outlined"
                    color="inherit"
                    sx={{ justifyContent: 'flex-start', fontFamily: 'var(--wb-mono-font)', borderStyle: numeric ? 'solid' : 'dashed', px: 0.75, py: 0.25 }}
                    onClick={() => {
                      const inserted = insertFunctionTemplate(definition.text, { start: 0, end: 0 }, template);
                      if (inserted) {
                        insertAtCaret(template.text, template.offsetFromEnd);
                        setInsertAnchor(null);
                      }
                    }}
                  >
                    {fn.name}
                  </Button>
                </Tooltip>
              );
            })}
            {catalogFunctions.length === 0 && (
              <Typography variant="caption" color="text.secondary" sx={{ gridColumn: '1 / -1' }}>
                Open Functions to load the catalog.
              </Typography>
            )}
          </Box>
        </Stack>
      )}

      {insertTab === 'operators' && (
        <Stack direction="row" spacing={0.5} useFlexGap sx={{ flexWrap: 'wrap' }}>
          {EQUATION_OPERATORS.map((op) => (
            <Tooltip key={op.token} title={op.description}>
              <Button
                size="small"
                variant="outlined"
                color="inherit"
                sx={{
                  minWidth: 34,
                  px: 0.75,
                  fontFamily: 'var(--wb-mono-font)',
                  borderStyle: op.publishSupported ? 'solid' : 'dashed',
                }}
                onClick={() => {
                  const snippet = ['And', 'Or', 'Not'].includes(op.token) ? ` ${op.token} ` : op.token;
                  insertAtCaret(snippet);
                  setInsertAnchor(null);
                }}
              >
                {op.display}
              </Button>
            </Tooltip>
          ))}
        </Stack>
      )}

      {insertTab === 'favorites' && (
        <Typography variant="caption" color="text.secondary">
          Personal Equation favorites are not connected.
        </Typography>
      )}
    </Popover>

    {previewPorts && (
      <ReferenceSpectrumDialog
        open={refDialogOpen}
        mode="insert"
        multiple
        ports={previewPorts}
        onClose={() => setRefDialogOpen(false)}
        onConfirm={(_, sources) => {
          if (sources.length === 0) return;
          const names = sources.map((source) => `"${source.label}"`).join(', ');
          insertAtCaret(names);
        }}
      />
    )}
  </Stack>;
}
