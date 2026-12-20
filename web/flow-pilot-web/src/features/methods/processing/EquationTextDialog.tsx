import { useId, useLayoutEffect, useRef, useState } from 'react';
import { Alert, Button, Dialog, DialogActions, DialogContent, DialogTitle, Stack, Typography } from '@mui/material';
import type { EquationTextDraft } from '../methodEditorStore';
import { EquationOperandEditor } from './EquationOperandEditor';
import { EquationFunctionPicker } from './EquationFunctionPicker';

export function EquationTextDialog({ draft, active, onEdit, onFinish }: {
  draft: EquationTextDraft;
  active: boolean;
  onEdit: (text: string) => void;
  onFinish: (apply: boolean) => void;
}) {
  const titleId = useId();
  const discardTitleId = useId();
  const input = useRef<HTMLTextAreaElement>(null);
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const open = active && draft.visible;
  const dirty = draft.text !== draft.originalText;
  const operands = draft.step.equation?.operands ?? [];
  useLayoutEffect(() => () => setConfirmDiscard(false), [open]);

  function requestClose() {
    if (dirty) setConfirmDiscard(true);
    else onFinish(false);
  }

  return <>
    <Dialog open={open} onClose={requestClose} aria-labelledby={titleId} fullWidth maxWidth="md"
      slotProps={{ transition: { onEntered: () => input.current?.focus() } }}>
      <DialogTitle id={titleId}>Edit Formula separately</DialogTitle>
      <DialogContent dividers>
        <Stack spacing={1.25}>
          <Typography variant="body2">
            {draft.step.name || 'Equation'} · Changes apply only to this step's formula in the method draft.
          </Typography>
          <Typography variant="body2" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
            Inputs: {operands.map(({ name }) => name).filter(Boolean).join(', ') || 'None declared'} ·
            Output variable: {draft.step.parameters.variableName || 'Not named'}. Applying does not save or run the method.
          </Typography>
          {draft.stale && <Alert severity="warning">The source or selection changed. Cancel, then reopen the intended Formula.</Alert>}
          {!draft.stale && draft.notice && <Alert severity="warning">{draft.notice}</Alert>}
          <EquationOperandEditor text={draft.text} input={input} operands={operands} onChange={onEdit} />
          <EquationFunctionPicker input={input} text={draft.text} scope={draft}
            available={open && !draft.stale && !confirmDiscard} onInsert={onEdit} />
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button onClick={requestClose}>Cancel</Button>
        <Button variant="contained" disabled={draft.stale} onClick={() => onFinish(true)}>Apply to draft</Button>
      </DialogActions>
    </Dialog>
    <Dialog open={open && confirmDiscard} onClose={() => setConfirmDiscard(false)} aria-labelledby={discardTitleId} fullWidth maxWidth="xs">
      <DialogTitle id={discardTitleId}>Discard separate Formula changes?</DialogTitle>
      <DialogContent>Only the unapplied text in this editor will be discarded.</DialogContent>
      <DialogActions>
        <Button onClick={() => setConfirmDiscard(false)} autoFocus>Keep editing</Button>
        <Button onClick={() => onFinish(false)}>Discard</Button>
      </DialogActions>
    </Dialog>
  </>;
}
