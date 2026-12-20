import { useId, useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from 'react';
import { Alert, Box, Button, Dialog, DialogActions, DialogContent, DialogTitle, MenuItem, Stack, TextField, Typography } from '@mui/material';
import { createApiClient } from '../../../infrastructure/http/client';
import { requireData } from '../../../infrastructure/http/apiError';
import type { components } from '../../../infrastructure/http/generated/schema';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import { insertFunctionTemplate, numericFunctionTemplate } from './equationFunctionInsertion';
import type { FormulaRange } from './equationOperandCompletion';

type Catalog = components['schemas']['EquationFunctionCatalogResponse'];
type FunctionTarget = { text: string; scope: object; field: HTMLTextAreaElement; range: FormulaRange };
const api = createApiClient();

export function EquationFunctionPicker({ input, text, scope, onInsert, available = true, allowInsert = true, inventoryNote }: {
  input: RefObject<HTMLTextAreaElement | null>;
  text: string;
  scope: object;
  onInsert: (text: string) => void;
  available?: boolean;
  allowInsert?: boolean;
  inventoryNote?: ReactNode;
}) {
  const functionsTitleId = useId();
  const [functionsOpen, setFunctionsOpen] = useState(false);
  const [functionTarget, setFunctionTarget] = useState<FunctionTarget>();
  const [functionSearch, setFunctionSearch] = useState('');
  const [functionCategory, setFunctionCategory] = useState('');
  const [insertionError, setInsertionError] = useState('');
  const [catalog, setCatalog] = useState<Catalog>();
  const [catalogError, setCatalogError] = useState('');
  const catalogRequest = useRef<AbortController | null>(null);
  const insertedCaret = useRef<{ field: HTMLTextAreaElement; text: string; caret: number } | undefined>(undefined);

  useLayoutEffect(() => () => {
    // Hidden Workbench documents preserve React state, but not a pending insertion or request.
    catalogRequest.current?.abort();
    insertedCaret.current = undefined;
    setFunctionsOpen(false);
    setFunctionTarget(undefined);
  }, [available]);

  useLayoutEffect(() => {
    if (functionTarget && (functionTarget.scope !== scope || functionTarget.text !== text || !allowInsert))
      setFunctionTarget(undefined);
  }, [scope, text, allowInsert, functionTarget]);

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

  function insertFunction(fn: Catalog['functions'][number]) {
    const target = functionTarget;
    const template = numericFunctionTemplate(fn);
    if (!available || !allowInsert || !target || target.scope !== scope || target.text !== text || input.current !== target.field ||
        !target.field.isConnected || target.field.value !== text || !template) return;
    const inserted = insertFunctionTemplate(text, target.range, template);
    if (!inserted) {
      setInsertionError('Cannot insert into this selection. The Formula limit is 512 characters.');
      return;
    }
    insertedCaret.current = { ...inserted, field: target.field };
    closeFunctions();
    if (inserted.text !== text) onInsert(inserted.text);
  }

  function focusInsertedFormula() {
    const pending = insertedCaret.current;
    insertedCaret.current = undefined;
    if (available && pending && input.current === pending.field && pending.field.isConnected && pending.field.value === pending.text) {
      pending.field.focus();
      pending.field.setSelectionRange(pending.caret, pending.caret);
    }
  }

  const catalogCategories = [...new Set(catalog?.functions.map((item) => item.category))];
  const query = functionSearch.trim().toLowerCase();
  const visibleFunctions = catalog?.functions.filter((item) => (!functionCategory || item.category === functionCategory) &&
    (item.name.toLowerCase().includes(query) || item.category.toLowerCase().includes(query)));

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
          <TextField fullWidth size="small" autoFocus label="Search functions" value={functionSearch}
            onChange={(event) => setFunctionSearch(event.target.value)} sx={formControlSx} />
          <TextField select size="small" label="Category" value={functionCategory}
            onChange={(event) => setFunctionCategory(event.target.value)} sx={{ ...formControlSx, minWidth: 144 }}>
            <MenuItem value="">All categories</MenuItem>
            {catalogCategories.map((category) => <MenuItem key={category} value={category}>{category}</MenuItem>)}
          </TextField>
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
          <tbody>{visibleFunctions.map((item) => <tr key={item.name}>
            <th scope="row">{item.name}</th><td>{item.category}</td><td>{
              item.supportsOfflinePreview ? item.previewSignature ?? ((item.spectrumUvMinArguments === item.previewMaxArguments
                ? item.previewMaxArguments : `${item.spectrumUvMinArguments}–${item.previewMaxArguments}`) + ' arguments')
                : 'Not available'
            }</td>
            {allowInsert && <td>{numericFunctionTemplate(item) && <Button size="small" disabled={!functionTarget}
              aria-label={`Insert ${item.name}`} onClick={() => insertFunction(item)}>Insert</Button>}</td>}
          </tr>)}</tbody>
        </Box>}
      </DialogContent>
      <DialogActions><Button onClick={closeFunctions}>Close</Button></DialogActions>
    </Dialog>
  </>;
}
