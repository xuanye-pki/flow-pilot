import { useLayoutEffect, useRef, useState, type RefObject } from 'react';
import { Alert, Button, Stack, Typography } from '@mui/material';
import { requireData } from '../../../infrastructure/http/apiError';
import { createApiClient } from '../../../infrastructure/http/client';
import type { components } from '../../../infrastructure/http/generated/schema';
import type { EquationTextDraft } from '../methodEditorStore';
import { formulaTextareaValue } from './equationOperandCompletion';

type Result = components['schemas']['EquationPreviewResult'];
type Outcome = { draft: EquationTextDraft } & (
  { state: 'checking' } | { state: 'empty' } | { state: 'error'; message: string } | { state: 'response'; result: Result }
);
const api = createApiClient();
const missingValues = new Set(['MissingNumericValue', 'MissingSampleValue', 'MissingReferenceValue']);

export function EquationFormulaCheck({ draft, available, input }: {
  draft: EquationTextDraft;
  available: boolean;
  input: RefObject<HTMLTextAreaElement | null>;
}) {
  const requestRef = useRef<AbortController | null>(null);
  const [outcome, setOutcome] = useState<Outcome>();
  const visible = available && outcome?.draft === draft ? outcome : undefined;
  const result = visible?.state === 'response' ? visible.result : undefined;
  const diagnostic = result?.diagnostic;
  const incomplete = result?.state === 'Pending' || !!diagnostic && missingValues.has(diagnostic.code);
  const canLocate = diagnostic && Number.isSafeInteger(diagnostic.start) && diagnostic.start >= 0 &&
    Number.isSafeInteger(diagnostic.length) && diagnostic.length >= 0;

  useLayoutEffect(() => {
    setOutcome(undefined);
    // Workbench Activity may hide this document without unmounting its state.
    // An old response must not show up when identical text or a document is restored.
    return () => {
      requestRef.current?.abort();
      requestRef.current = null;
    };
  }, [available, draft]);

  async function check() {
    if (!available) return;
    requestRef.current?.abort();
    requestRef.current = null;
    if (!draft.text.trim()) {
      setOutcome({ draft, state: 'empty' });
      input.current?.focus();
      return;
    }

    const request = new AbortController();
    requestRef.current = request;
    setOutcome({ draft, state: 'checking' });
    try {
      const original = draft.step.equation;
      const equation = { kind: original?.kind ?? 'Formula', operands: original?.operands ?? [], text: draft.text };
      const { data } = await api.POST('/api/methods/equation-preview', {
        body: { equation, values: [] }, signal: request.signal,
      });
      if (requestRef.current === request && !request.signal.aborted)
        setOutcome({ draft, state: 'response', result: requireData(data) });
    } catch (error) {
      if (requestRef.current === request && !request.signal.aborted)
        setOutcome({ draft, state: 'error', message: error instanceof Error ? error.message : 'Formula check could not finish.' });
    } finally {
      if (requestRef.current === request) requestRef.current = null;
    }
  }

  function locate() {
    const field = input.current;
    if (!available || !diagnostic || !canLocate || !field?.isConnected || field.value !== formulaTextareaValue(draft.text)) return;
    // Server offsets refer to the exact wire text. Textareas normalize CRLF/CR even in saved drafts
    // that have never been edited here, so project only the diagnostic range to the DOM text.
    const start = Math.min(draft.text.length, diagnostic.start);
    const end = start + Math.min(draft.text.length - start, diagnostic.length);
    field.focus();
    field.setSelectionRange(formulaTextareaValue(draft.text.slice(0, start)).length, formulaTextareaValue(draft.text.slice(0, end)).length);
  }

  return <Stack spacing={0.5} sx={{ alignItems: 'flex-start' }}>
    <Button size="small" disabled={!available || visible?.state === 'checking'} onClick={() => void check()}>
      {visible?.state === 'checking' ? 'Checking Formula…' : 'Check Formula'}
    </Button>
    <Typography variant="caption" color="text.secondary">No sample values are sent. Checking does not save or run the method.</Typography>
    {visible?.state === 'empty' && <Alert severity="warning">Enter a formula to check.</Alert>}
    {visible?.state === 'error' && <Alert severity="error">{visible.message}</Alert>}
    {result && <Alert severity={result.state === 'Invalid' && !incomplete ? 'error' : 'info'}
      action={canLocate ? <Button color="inherit" size="small" onClick={locate}>Go to formula</Button> : undefined}>
      {incomplete && <Typography variant="body2">Check incomplete without preview values.</Typography>}
      {diagnostic?.message ?? (result.state === 'Ready'
        ? 'No diagnostic reported by the limited check.'
        : 'The limited check could not confirm the formula.')}
    </Alert>}
  </Stack>;
}
