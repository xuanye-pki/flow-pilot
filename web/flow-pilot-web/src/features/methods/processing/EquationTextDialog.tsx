import { useId, useLayoutEffect, useRef, useState } from 'react';
import AddIcon from '@mui/icons-material/Add';
import ExpandLessIcon from '@mui/icons-material/ExpandLess';
import ExpandMoreIcon from '@mui/icons-material/ExpandMore';
import CloseFullscreenIcon from '@mui/icons-material/CloseFullscreen';
import OpenInFullIcon from '@mui/icons-material/OpenInFull';
import { Alert, Button, Dialog, DialogActions, DialogContent, DialogTitle, IconButton, Stack, Tooltip, Typography } from '@mui/material';
import type { EquationTextChange, EquationTextDraft } from '../methodEditorStore';
import { EquationInputFields } from './EquationInputFields';
import { EquationOperandEditor } from './EquationOperandEditor';
import { EquationFunctionPicker } from './EquationFunctionPicker';
import { EquationFormulaCheck, useEquationFormulaCheck } from './EquationFormulaCheck';
import { formulaTextareaValue, maxMethodEquationOperands, newEquationOperand, sameEquationOperands } from './equationOperandCompletion';

export function EquationTextDialog({ draft, active, onEdit, onFinish }: {
  draft: EquationTextDraft;
  active: boolean;
  onEdit: (change: EquationTextChange) => void;
  onFinish: (apply: boolean) => void;
}) {
  const titleId = useId();
  const discardTitleId = useId();
  const inputsId = useId();
  const formulaErrorId = useId();
  const input = useRef<HTMLTextAreaElement>(null);
  const issueInput = useRef<HTMLInputElement>(null);
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const [maximized, setMaximized] = useState(false);
  const [inputsOpen, setInputsOpen] = useState(false);
  const open = active && draft.visible;
  const available = open && !draft.stale && !confirmDiscard;
  const formulaCheck = useEquationFormulaCheck({ draft, open, available, input });
  const errorDescriptionId = formulaCheck.syntaxError ? formulaErrorId : undefined;
  const { operands, operandIssue } = draft;
  const dirty = draft.text !== draft.originalText || !sameEquationOperands(operands, draft.step.equation?.operands);
  const sizeAction = maximized ? 'Restore Formula editor' : 'Maximize Formula editor';
  useLayoutEffect(() => () => {
    setConfirmDiscard(false);
    setMaximized(false);
    setInputsOpen(false);
  }, [open]);
  const locateInvalidInput = useRef(false);
  useLayoutEffect(() => {
    locateInvalidInput.current = available && !!operandIssue;
    if (locateInvalidInput.current) setInputsOpen(true);
  }, [operandIssue, available]);
  useLayoutEffect(() => {
    if (inputsOpen && locateInvalidInput.current) {
      issueInput.current?.focus();
      locateInvalidInput.current = false;
    }
  }, [operandIssue, available, inputsOpen]);

  function requestClose() {
    if (dirty) setConfirmDiscard(true);
    else onFinish(false);
  }

  function apply() {
    if (!available) return;
    if (formulaCheck.syntaxError) formulaCheck.locateDiagnosis();
    else onFinish(true);
  }

  return <>
    <Dialog open={open} onClose={requestClose} aria-labelledby={titleId} fullWidth maxWidth="md" fullScreen={maximized}>
      <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', pr: 3 }}>
        <DialogTitle id={titleId}>Edit Formula separately</DialogTitle>
        <Tooltip title={sizeAction}>
          <IconButton aria-label={sizeAction} onClick={() => setMaximized((value) => !value)}>
            {maximized ? <CloseFullscreenIcon /> : <OpenInFullIcon />}
          </IconButton>
        </Tooltip>
      </Stack>
      <DialogContent dividers>
        <Stack spacing={1.25}>
          <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
            {draft.step.name || 'Equation'} · Output variable: {draft.step.parameters.variableName || 'Not named'}
          </Typography>
          {draft.stale && <Alert severity="warning">The source or selection changed. Cancel, then reopen the intended Formula.</Alert>}
          {!draft.stale && draft.notice && <Alert severity="warning">{draft.notice}</Alert>}
          <Stack spacing={0.75} component="section" aria-label="Formula input declarations">
            <Button size="small" sx={{ alignSelf: 'flex-start' }} aria-expanded={inputsOpen} aria-controls={inputsId}
              startIcon={inputsOpen ? <ExpandLessIcon /> : <ExpandMoreIcon />} onClick={() => setInputsOpen((value) => !value)}>
              Declared inputs ({operands.length})
            </Button>
            <Stack id={inputsId} spacing={0.75} hidden={!inputsOpen} sx={{ '&[hidden]': { display: 'none' } }}>
              {inputsOpen && <>
                {operands.map((operand, index) => <EquationInputFields key={index} operand={operand} index={index}
                  disabled={!available} issue={operandIssue?.index === index ? operandIssue : undefined} issueInput={issueInput}
                  onChange={(patch) => onEdit({ operands: operands.map((item, i) => i === index ? { ...item, ...patch } : item) })}
                  onRemove={() => onEdit({ operands: operands.filter((_, i) => i !== index) })} />)}
                <Button size="small" variant="outlined" startIcon={<AddIcon />} sx={{ alignSelf: 'flex-start' }}
                  disabled={!available || operands.length >= maxMethodEquationOperands}
                  onClick={() => onEdit({ operands: [...operands, newEquationOperand()] })}>Add input</Button>
              </>}
            </Stack>
          </Stack>
          {/* Keep the controlled DOM value stable on focus without changing the stored shadow or its check request. */}
          <EquationOperandEditor text={formulaTextareaValue(draft.text)} input={input} operands={operands}
            autoFocus disabled={draft.stale} errorDescriptionId={errorDescriptionId}
            onChange={(text) => onEdit({ text })} expanded={maximized} />
          <EquationFunctionPicker input={input} text={draft.text} scope={draft}
            available={available} onInsert={(text) => onEdit({ text })} />
          <EquationFormulaCheck {...formulaCheck} errorDescriptionId={errorDescriptionId} />
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button onClick={requestClose}>Cancel</Button>
        <Button variant="contained" disabled={draft.stale} onClick={apply}>Apply to draft</Button>
      </DialogActions>
    </Dialog>
    <Dialog open={open && confirmDiscard} onClose={() => setConfirmDiscard(false)} aria-labelledby={discardTitleId} fullWidth maxWidth="xs">
      <DialogTitle id={discardTitleId}>Discard separate Formula changes?</DialogTitle>
      <DialogContent>Only the unapplied formula and input changes in this editor will be discarded.</DialogContent>
      <DialogActions>
        <Button onClick={() => setConfirmDiscard(false)} autoFocus>Keep editing</Button>
        <Button onClick={() => onFinish(false)}>Discard</Button>
      </DialogActions>
    </Dialog>
  </>;
}
