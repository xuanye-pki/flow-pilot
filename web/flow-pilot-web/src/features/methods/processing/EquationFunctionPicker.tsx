import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Divider from '@mui/material/Divider';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { createApiClient } from '../../../infrastructure/http/client';
import { requireData } from '../../../infrastructure/http/apiError';
import type { components } from '../../../infrastructure/http/generated/schema';
import { spacing, typography } from '../../../shared/tokens/designTokens';
import { FormTextField } from '../../../shared/ui/form';
import { formControlSx, formSizes } from '../../../shared/ui/forms/formStyles';
import { getFunctionMeta } from './equationCatalogMeta';
import { catalogFunctionTemplate, insertFunctionTemplate, numericFunctionTemplate } from './equationFunctionInsertion';
import { formulaTextareaOffset, formulaTextareaValue, formulaWireOffset, type FormulaRange } from './equationOperandCompletion';

type Catalog = components['schemas']['EquationFunctionCatalogResponse'];
type FunctionTarget = { text: string; scope: object; field: HTMLTextAreaElement; range?: FormulaRange };
const api = createApiClient();

function argumentCount(min: number, max: number) {
  return min === max ? `${min} ${min === 1 ? 'argument' : 'arguments'}` : `${min}–${max} arguments`;
}

export function EquationFunctionPicker({
  input,
  text,
  scope,
  onInsert,
  onCatalogLoaded,
  available = true,
  allowInsert = true,
  inventoryNote,
  variant = 'popup',
  preferredSeriesOperand,
  secondSeriesOperand,
}: {
  input: RefObject<HTMLTextAreaElement | null>;
  text: string;
  scope: object;
  onInsert: (text: string) => void;
  onCatalogLoaded?: (functions: Catalog['functions']) => void;
  available?: boolean;
  allowInsert?: boolean;
  inventoryNote?: ReactNode;
  variant?: 'popup' | 'inline';
  preferredSeriesOperand?: string | null;
  secondSeriesOperand?: string | null;
}) {
  const functionsTitleId = useId();
  const inline = variant === 'inline';
  const [functionsOpen, setFunctionsOpen] = useState(false);
  const [functionTarget, setFunctionTarget] = useState<FunctionTarget>();
  const [functionSearch, setFunctionSearch] = useState('');
  const [functionCategory, setFunctionCategory] = useState('');
  const [insertionError, setInsertionError] = useState('');
  const [catalog, setCatalog] = useState<Catalog>();
  const [catalogError, setCatalogError] = useState('');
  const catalogRequest = useRef<AbortController | null>(null);
  const onCatalogLoadedRef = useRef(onCatalogLoaded);
  onCatalogLoadedRef.current = onCatalogLoaded;
  const insertedCaret = useRef<{ field: HTMLTextAreaElement; text: string; caret: number } | undefined>(undefined);

  useLayoutEffect(() => () => {
    // Hidden Workbench documents preserve React state, but not a pending insertion or request.
    catalogRequest.current?.abort();
    insertedCaret.current = undefined;
    setFunctionsOpen(false);
    setFunctionTarget(undefined);
  }, [available, inline]);

  useLayoutEffect(() => {
    if (functionTarget && (functionTarget.scope !== scope || functionTarget.text !== text || !allowInsert))
      setFunctionTarget(undefined);
  }, [scope, text, allowInsert, functionTarget]);

  useLayoutEffect(() => {
    if (inline) setInsertionError('');
  }, [inline, scope, text, available, allowInsert]);

  useLayoutEffect(() => {
    const field = input.current;
    if (!inline || !available || !allowInsert || !field) return;
    const rememberTarget = () => {
      if (field.value === formulaTextareaValue(text)) setFunctionTarget({ text, scope, field });
    };
    if (field.ownerDocument.activeElement === field) rememberTarget();
    field.addEventListener('focus', rememberTarget);
    return () => field.removeEventListener('focus', rememberTarget);
  }, [inline, available, allowInsert, input, scope, text]);

  const loadFunctions = useCallback(async () => {
    catalogRequest.current?.abort();
    const request = new AbortController();
    catalogRequest.current = request;
    setCatalogError('');
    try {
      const { data } = await api.GET('/api/methods/equation-functions', { signal: request.signal });
      if (!request.signal.aborted) {
        const loaded = requireData(data);
        setCatalog(loaded);
        onCatalogLoadedRef.current?.(loaded.functions);
      }
    } catch (error) {
      if (!request.signal.aborted) setCatalogError(error instanceof Error ? error.message : 'Could not load the function catalog.');
    }
  }, []);

  useEffect(() => {
    if (inline && available && !catalog) void loadFunctions();
  }, [inline, available, catalog, loadFunctions]);

  function showFunctions() {
    const field = input.current;
    insertedCaret.current = undefined;
    setFunctionTarget(allowInsert && available && field && field.value === text ? {
      text, scope, field, range: { start: field.selectionStart, end: field.selectionEnd },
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

  const currentTarget = functionTarget?.scope === scope && functionTarget.text === text ? functionTarget : undefined;

  function insertFunction(fn: Catalog['functions'][number]) {
    const target = currentTarget;
    const template = catalogFunctionTemplate(fn, preferredSeriesOperand, secondSeriesOperand);
    if (!available || !allowInsert || !target || input.current !== target.field || !target.field.isConnected ||
        target.field.value !== (inline ? formulaTextareaValue(text) : text) || !template) return;
    const range = inline ? {
      start: formulaWireOffset(text, target.field.selectionStart), end: formulaWireOffset(text, target.field.selectionEnd),
    } : target.range;
    const inserted = range && insertFunctionTemplate(text, range, template);
    if (!inserted) {
      setInsertionError('Cannot insert into this selection. The Formula limit is 512 characters.');
      return;
    }
    insertedCaret.current = { ...inserted, field: target.field };
    if (inline) setInsertionError('');
    else closeFunctions();
    if (inserted.text !== text) onInsert(inserted.text);
    else if (inline) focusInsertedFormula();
  }

  const focusInsertedFormula = useCallback(() => {
    const pending = insertedCaret.current;
    insertedCaret.current = undefined;
    if (available && pending && input.current === pending.field && pending.field.isConnected &&
        pending.field.value === (inline ? formulaTextareaValue(pending.text) : pending.text)) {
      const caret = inline ? formulaTextareaOffset(pending.text, pending.caret) : pending.caret;
      pending.field.focus();
      pending.field.setSelectionRange(caret, caret);
    }
  }, [available, input, inline]);

  useLayoutEffect(() => {
    if (inline && allowInsert) focusInsertedFormula();
  }, [inline, allowInsert, text, focusInsertedFormula]);

  const catalogCategories = [...new Set(catalog?.functions.map((item) => item.category))];
  const query = functionSearch.trim().toLowerCase();
  const visibleFunctions = catalog?.functions.filter((item) => (!functionCategory || item.category === functionCategory) &&
    (item.name.toLowerCase().includes(query) || item.category.toLowerCase().includes(query) ||
      (inline && item.previewSignature?.toLowerCase().includes(query)) ||
      (inline && getFunctionMeta(item.name)?.meta.description.toLowerCase().includes(query))));

  if (inline) return <Stack component="section" aria-labelledby={functionsTitleId} spacing={0.75}>
    <Divider />
    <Stack direction="row" useFlexGap spacing={0.75} sx={{ alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap' }}>
      <Typography id={functionsTitleId} component="h3" variant="caption" color="text.secondary" sx={{ fontWeight: 600 }}>
        Function Library{catalog && ` (${visibleFunctions?.length ?? 0} / ${catalog.functions.length})`}
      </Typography>
      {catalog && <FormTextField size="small" placeholder="e.g., Yval, Area" value={functionSearch}
        onChange={(event) => setFunctionSearch(event.target.value)}
        slotProps={{ htmlInput: { 'aria-label': 'Search functions' } }} sx={(theme) => ({ ...formControlSx(theme), width: 165 })} />}
    </Stack>
    {inventoryNote}
    {catalogError && <Alert severity="error" action={<Button color="inherit" disabled={!available} onClick={() => void loadFunctions()}>Retry</Button>}>
      {catalogError}
    </Alert>}
    {available && !catalog && !catalogError && <Typography role="status" variant="caption">Loading functions…</Typography>}
    {catalog && <Stack direction="row" role="group" aria-label="Function categories" spacing={0.5} useFlexGap sx={{ flexWrap: 'wrap' }}>
      {['', ...catalogCategories].map((category) => <Button key={category} size="small"
        variant={category === functionCategory ? 'contained' : 'outlined'} color={category === functionCategory ? 'primary' : 'inherit'}
        aria-pressed={category === functionCategory} onClick={() => setFunctionCategory(category)}
        sx={(theme) => ({ minWidth: 0, minHeight: formSizes(theme).gridRow, py: 0, px: 1 })}>{category || 'All'}</Button>)}
    </Stack>}
    {insertionError && <Alert severity="warning">{insertionError}</Alert>}
    {visibleFunctions?.length === 0 && <Typography role="status" variant="caption">No matching functions.</Typography>}
    {visibleFunctions && visibleFunctions.length > 0 && <Box
      sx={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(min(100%, 112px), 1fr))', gap: `${spacing.xs}px` }}>
      {visibleFunctions.map((item) => {
        const numericTemplate = numericFunctionTemplate(item, preferredSeriesOperand, secondSeriesOperand);
        const template = numericTemplate ?? catalogFunctionTemplate(item, preferredSeriesOperand, secondSeriesOperand);
        const disabled = !available || !allowInsert || !currentTarget || !template;
        const reference = argumentCount(item.spectrumUvMinArguments, item.spectrumUvMaxArguments);
        const preview = item.supportsOfflinePreview && item.previewMaxArguments != null
          ? `Numeric preview: ${item.previewSignature ?? argumentCount(item.spectrumUvMinArguments, item.previewMaxArguments)}`
          : 'CSV / draft template only (not in numeric preview)';
        const reason = !template ? 'No insertion template'
          : !available || !allowInsert ? 'Formula editing is unavailable'
          : !currentTarget ? 'Focus Formula to choose where to insert'
          : item.name === 'Atan2' ? 'Radians; y, then x' : `Insert ${template.text}`;
        const button = <Button size="small" variant="outlined" color="inherit" fullWidth disabled={disabled}
          onClick={() => insertFunction(item)}
          sx={(theme) => ({
            ...typography.code,
            justifyContent: 'flex-start',
            px: 1,
            py: 0,
            minWidth: 0,
            minHeight: formSizes(theme).gridRow,
            borderStyle: numericTemplate ? 'solid' : 'dashed',
          })}>
          {item.name}
        </Button>;
        return <Tooltip key={item.name} describeChild title={`${item.name} (Spectrum UV: ${reference}). ${preview}. ${reason}.`}>
          {disabled ? <span>{button}</span> : button}
        </Tooltip>;
      })}
    </Box>}
  </Stack>;

  return <>
    <Button size="small" disabled={!available} sx={{ alignSelf: 'flex-start' }} onClick={showFunctions}>Functions</Button>
    <Dialog open={available && functionsOpen} onClose={closeFunctions} fullWidth maxWidth="sm"
      aria-labelledby={functionsTitleId} slotProps={{ transition: { onExited: focusInsertedFormula } }}>
      <DialogTitle id={functionsTitleId}>Equation functions</DialogTitle>
      <DialogContent dividers>
        {inventoryNote}
        {catalog?.functions.some((item) => item.name === 'Atan2' && item.supportsOfflinePreview) && <Typography variant="caption" color="text.secondary">
          Trigonometric angles are in radians. Atan2 takes y, then x.
        </Typography>}
        {catalogError && <Alert severity="error" action={<Button color="inherit" onClick={() => void loadFunctions()}>Retry</Button>}>
          {catalogError}
        </Alert>}
        {!catalog && !catalogError && <Typography role="status" variant="body2">Loading functions…</Typography>}
        {catalog && <Stack direction="row" spacing={1} sx={{ my: 1, alignItems: 'center' }}>
          <FormTextField fullWidth size="small" autoFocus label="Search functions" value={functionSearch}
            onChange={(event) => setFunctionSearch(event.target.value)} sx={formControlSx} />
          <FormTextField select size="small" label="Category" value={functionCategory}
            onChange={(event) => setFunctionCategory(event.target.value)} sx={{ ...formControlSx, minWidth: 144 }}>
            <MenuItem value="">All categories</MenuItem>
            {catalogCategories.map((category) => <MenuItem key={category} value={category}>{category}</MenuItem>)}
          </FormTextField>
        </Stack>}
        {catalog && allowInsert && !functionTarget && <Alert severity="info" sx={{ mb: 1 }}>
          Reopen Functions to insert into the current Formula.
        </Alert>}
        {insertionError && <Alert severity="warning" sx={{ mb: 1 }}>{insertionError}</Alert>}
        {visibleFunctions?.length === 0 && <Typography role="status" variant="body2">No matching functions.</Typography>}
        {visibleFunctions && visibleFunctions.length > 0 && <Box component="table" aria-label="Pinned Spectrum UV function inventory" sx={{ width: '100%', textAlign: 'left' }}>
          <thead><tr><th scope="col">Function</th><th scope="col">Category</th><th scope="col">Offline preview</th>
            {allowInsert && <th scope="col">Insert into Formula</th>}
          </tr></thead>
          <tbody>{visibleFunctions.map((item) => {
            const template = catalogFunctionTemplate(item, preferredSeriesOperand, secondSeriesOperand);
            return <tr key={item.name}>
              <th scope="row">{item.name}</th><td>{item.category}</td><td>{
                item.supportsOfflinePreview ? item.previewSignature ?? ((item.spectrumUvMinArguments === item.previewMaxArguments
                  ? item.previewMaxArguments : `${item.spectrumUvMinArguments}–${item.previewMaxArguments}`) + ' arguments')
                  : 'CSV / draft only'
              }</td>
              {allowInsert && <td>{template && <Button size="small" disabled={!functionTarget}
                aria-label={`Insert ${item.name}`} onClick={() => insertFunction(item)}>Insert</Button>}</td>}
            </tr>;
          })}</tbody>
        </Box>}
      </DialogContent>
      <DialogActions><Button onClick={closeFunctions}>Close</Button></DialogActions>
    </Dialog>
  </>;
}
