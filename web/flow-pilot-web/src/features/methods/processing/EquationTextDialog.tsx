import { useId, useLayoutEffect, useRef, useState } from 'react';
import AddIcon from '@mui/icons-material/Add';
import ExpandLessIcon from '@mui/icons-material/ExpandLess';
import ExpandMoreIcon from '@mui/icons-material/ExpandMore';
import { Alert, Box, Button, Chip, Dialog, DialogActions, DialogContent, DialogTitle, Divider,
  IconButton, Stack, Tooltip, Typography } from '@mui/material';
import { Maximize2, Minimize2, PanelLeftClose, PanelLeftOpen, PanelRightClose, PanelRightOpen, X } from 'lucide-react';
import type { components } from '../../../infrastructure/http/generated/schema';
import { colors, typography } from '../../../shared/tokens/designTokens';
import { FormTextField, FormGrid } from '../../../shared/ui/form';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import type { EquationTextChange, EquationTextDraft } from '../methodEditorStore';
import { EquationInputFields } from './EquationInputFields';
import { EquationOperandEditor } from './EquationOperandEditor';
import { EquationFunctionPicker } from './EquationFunctionPicker';
import { EquationFormulaCheck, useEquationFormulaCheck } from './EquationFormulaCheck';
import { EquationSpectrumPreview } from './EquationSpectrumPreview';
import { formulaTextareaOffset, formulaTextareaValue, formulaWireOffset, maxMethodEquationOperands,
  maxMethodFormulaLength, newEquationOperand, operandCompletions, sameEquationOperands } from './equationOperandCompletion';
import { processingSections, processingStepLabel } from './processingChains';

const operators = [
  ['+', '+', 'Add'], ['-', '−', 'Subtract'], ['*', '×', 'Multiply'], ['/', '÷', 'Divide'],
  ['^', '^', 'Power'], ['(', '(', 'Open parentheses'], [')', ')', 'Close parentheses'],
] as const;
const pane = { minWidth: 0, minHeight: 0, overflowY: 'auto', p: 1.5 };
const headerButton = { p: 0.5 };
const emptyCell = 'Not inferred';

type ReadOnlySource = { id: string; title: string };

export function EquationTextDialog({ draft, active, methodType, sampleColumns, onEdit, onFinish }: {
  draft: EquationTextDraft;
  active: boolean;
  methodType?: string;
  sampleColumns?: readonly ReadOnlySource[];
  onEdit: (change: EquationTextChange) => void;
  onFinish: (apply: boolean) => void;
}) {
  const titleId = useId();
  const discardTitleId = useId();
  const inputsId = useId();
  const leftId = useId();
  const rightId = useId();
  const formulaErrorId = useId();
  const input = useRef<HTMLTextAreaElement>(null);
  const nameInput = useRef<HTMLInputElement>(null);
  const variableInput = useRef<HTMLInputElement>(null);
  const issueInput = useRef<HTMLInputElement>(null);
  const pendingCaret = useRef<{ text: string; offset: number } | undefined>(undefined);
  const [confirmDiscard, setConfirmDiscard] = useState(false);
  const [maximized, setMaximized] = useState(false);
  const [leftOpen, setLeftOpen] = useState(true);
  const [rightOpen, setRightOpen] = useState(true);
  const [inputsOpen, setInputsOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [insertError, setInsertError] = useState(false);
  const [catalogFunctions, setCatalogFunctions] = useState<components['schemas']['EquationFunctionCapability'][]>([]);
  const open = active && draft.visible;
  const available = open && !draft.stale && !confirmDiscard;
  const formulaCheck = useEquationFormulaCheck({ draft, open, available, input });
  const errorDescriptionId = formulaCheck.syntaxError ? formulaErrorId : undefined;
  const { operands, operandIssue, nameIssue, name, variableName, text } = draft;
  const dirty = text !== draft.originalText || !sameEquationOperands(operands, draft.step.equation?.operands) ||
    name !== draft.step.name || variableName !== (draft.step.parameters.variableName ?? '');
  const checking = formulaCheck.visible?.state === 'checking';
  const sizeAction = maximized ? 'Restore Formula editor' : 'Maximize Formula editor';
  const columns = [leftOpen && 'minmax(185px, 235px)', 'minmax(0, 1fr)', rightOpen && 'minmax(250px, 320px)']
    .filter(Boolean).join(' ');
  const filter = query.trim().toLowerCase();
  const matches = (name: string) => name.toLowerCase().includes(filter);
  const variables = operands.filter(({ name }) => matches(name));
  const chainLabel = (methodType ? processingSections(methodType).find(({ key }) => key === draft.chain)?.label : undefined)
    ?? (draft.chain === 'preProcessChain' ? 'Pre-Processing' : 'Post-Processing');
  const steps = draft.configuration[draft.chain];
  const stepIndex = steps.findIndex(({ id }) => id === draft.step.id);
  const earlierSteps = stepIndex < 0 ? [] : [
    ...(draft.chain === 'postProcessChain' ? draft.configuration.preProcessChain : []),
    ...steps.slice(0, stepIndex),
  ].map(step => ({ id: step.id, title: processingStepLabel(step) }));
  const insertable = new Set(operandCompletions('[', { start: 1, end: 1 }, operands.map(item => item.name)).map(item => item.text));
  const title = name.trim() || draft.step.name || 'Equation';
  const checkResult = formulaCheck.result;
  const checkTarget = checkResult?.state === 'Ready' ? checkResult.target
    : checking || checkResult?.state === 'Pending' ? 'Pending'
      : formulaCheck.visible || formulaCheck.syntaxError ? emptyCell : 'Not checked';

  useLayoutEffect(() => () => {
    pendingCaret.current = undefined;
    setConfirmDiscard(false);
    setMaximized(false);
    setLeftOpen(true);
    setRightOpen(true);
    setInputsOpen(false);
    setQuery('');
    setInsertError(false);
  }, [open]);

  const locateInvalidInput = useRef(false);
  useLayoutEffect(() => {
    locateInvalidInput.current = available && !!operandIssue;
    if (locateInvalidInput.current) {
      setLeftOpen(true);
      setInputsOpen(true);
    }
  }, [operandIssue, available]);
  useLayoutEffect(() => {
    if (leftOpen && inputsOpen && locateInvalidInput.current) {
      issueInput.current?.focus();
      locateInvalidInput.current = false;
    }
  }, [operandIssue, available, inputsOpen, leftOpen]);

  useLayoutEffect(() => {
    if (available && nameIssue) (nameIssue.field === 'name' ? nameInput.current : variableInput.current)?.focus();
  }, [nameIssue, available]);

  useLayoutEffect(() => {
    const pending = pendingCaret.current;
    pendingCaret.current = undefined;
    const field = input.current;
    if (available && pending?.text === text && field?.value === formulaTextareaValue(text)) {
      field.focus();
      field.setSelectionRange(pending.offset, pending.offset);
    }
  }, [available, text]);

  useLayoutEffect(() => setInsertError(false), [text]);

  function requestClose() {
    if (dirty) setConfirmDiscard(true);
    else onFinish(false);
  }

  function apply() {
    if (!available) return;
    if (formulaCheck.syntaxError) formulaCheck.locateDiagnosis();
    else onFinish(true);
  }

  function insertToken(token: string) {
    const field = input.current;
    if (!available || !field?.isConnected || field.value !== formulaTextareaValue(text)) return;
    const start = formulaWireOffset(text, field.selectionStart);
    const end = formulaWireOffset(text, field.selectionEnd);
    if (token === ')' && start === end && text[start] === ')') {
      const caret = formulaTextareaOffset(text, start + 1);
      field.focus();
      field.setSelectionRange(caret, caret);
      return;
    }
    const selected = text.slice(start, end);
    const insertion = token === '(' ? '(' + selected + ')' : token;
    const next = text.slice(0, start) + insertion + text.slice(end);
    if (next.length > maxMethodFormulaLength) {
      setInsertError(true);
      field.focus();
      return;
    }
    const offset = formulaTextareaOffset(next, start + (token === '(' && !selected ? 1 : insertion.length));
    if (text === next) {
      field.focus();
      field.setSelectionRange(offset, offset);
      return;
    }
    pendingCaret.current = { text: next, offset };
    onEdit({ text: next });
  }

  function locatePreviewDiagnostic(start: number, length: number) {
    const field = input.current;
    if (!available || !field?.isConnected || field.value !== formulaTextareaValue(text) ||
        !Number.isSafeInteger(start) || start < 0 || !Number.isSafeInteger(length) || length < 0) return;
    const end = Math.min(text.length, start + length);
    field.focus();
    field.setSelectionRange(formulaTextareaOffset(text, start), formulaTextareaOffset(text, end));
  }

  function addInput() {
    setInputsOpen(true);
    onEdit({ operands: [...operands, newEquationOperand()] });
  }

  return <>
    <Dialog open={open} onClose={requestClose} aria-labelledby={titleId} maxWidth={false} fullScreen={maximized}
      slotProps={{ paper: { sx: (theme) => ({
        // MUI portals the dialog outside the workbench's inherited CSS variables.
        '--wb-rule': theme.palette.divider,
        '--wb-rule-strong': colors[theme.palette.mode].borderStrong,
        '--wb-subtle': colors[theme.palette.mode].surfaceSubtle,
        '--wb-mono-font': typography.code.fontFamily,
        width: maximized ? '100vw' : 'min(1200px, 96vw)', height: maximized ? '100dvh' : 'min(780px, 92dvh)',
        maxHeight: maximized ? '100dvh' : '92dvh', m: 0, minWidth: 0,
        ...(!maximized && { border: '1px solid var(--wb-rule-strong)' }),
      }) } }}>
      <DialogTitle id={titleId + "-chrome"} sx={{ px: 2, py: 1, bgcolor: 'var(--wb-subtle)', borderBottom: '1px solid var(--wb-rule)',
        display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 1, minHeight: 42 }}>
        <Stack direction="row" spacing={1} sx={{ alignItems: 'center', minWidth: 0 }}>
          <Typography id={titleId} variant="subtitle2" component="span" noWrap>Equation Studio · {title}</Typography>
          <Chip size="small" variant="outlined" label={chainLabel}
            sx={{ height: 20, display: { xs: 'none', sm: 'inline-flex' } }} />
        </Stack>
        <Stack direction="row" spacing={0.5} sx={{ flexShrink: 0 }}>
          <Tooltip title={leftOpen ? 'Hide Variables panel' : 'Show Variables panel'}>
            <IconButton size="small" aria-label={leftOpen ? 'Hide Variables panel' : 'Show Variables panel'}
              aria-expanded={leftOpen} aria-controls={leftId} sx={headerButton} onClick={() => setLeftOpen((value) => !value)}>
              {leftOpen ? <PanelLeftClose size={16} /> : <PanelLeftOpen size={16} />}
            </IconButton>
          </Tooltip>
          <Tooltip title={rightOpen ? 'Hide Output & Results panel' : 'Show Output & Results panel'}>
            <IconButton size="small" aria-label={rightOpen ? 'Hide Output & Results panel' : 'Show Output & Results panel'}
              aria-expanded={rightOpen} aria-controls={rightId} sx={headerButton} onClick={() => setRightOpen((value) => !value)}>
              {rightOpen ? <PanelRightClose size={16} /> : <PanelRightOpen size={16} />}
            </IconButton>
          </Tooltip>
          <Tooltip title={sizeAction}>
            <IconButton size="small" aria-label={sizeAction} sx={headerButton} onClick={() => setMaximized((value) => !value)}>
              {maximized ? <Minimize2 size={16} /> : <Maximize2 size={16} />}
            </IconButton>
          </Tooltip>
          <IconButton size="small" aria-label="Close Equation Studio" sx={headerButton} onClick={requestClose}><X size={16} /></IconButton>
        </Stack>
      </DialogTitle>

      <DialogContent sx={{ p: 0, paddingInline: 0, display: 'grid', gridTemplateColumns: columns, minHeight: 0, overflow: 'hidden',
        '@media (max-width: 740px)': { gridTemplateColumns: 'minmax(0, 1fr)', gridAutoRows: 'max-content', overflowY: 'auto',
          '& > :not([hidden])': { overflow: 'visible' } } }}>
        <Stack id={leftId} hidden={!leftOpen} component="section" aria-label="Variables" spacing={1}
          sx={{ ...pane, borderRight: '1px solid var(--wb-rule)', '&[hidden]': { display: 'none' } }}>
          <Typography variant="caption" sx={{ fontWeight: 600 }}>Variables</Typography>
          <FormTextField size="small" fullWidth label="Search variables" placeholder="e.g., Sample, Concentration"
            value={query} onChange={(event) => setQuery(event.target.value)} disabled={!available} sx={formControlSx} />
          <Stack role="group" aria-label="Declared formula variables" spacing={0.5}>
            {variables.length > 0 ? variables.map((operand) => {
              const token = '[' + operand.name + ']';
              return <Button key={operands.indexOf(operand)} size="small" variant="outlined" color="inherit"
                aria-label={operand.name ? 'Insert ' + token : undefined}
                disabled={!available || !insertable.has(token)}
                onMouseDown={(event) => event.preventDefault()} onClick={() => insertToken(token)}
                sx={{ justifyContent: 'space-between', gap: 0.5, textAlign: 'left', textTransform: 'none', overflowWrap: 'anywhere' }}>
                <Box component="span" sx={{ fontFamily: 'var(--wb-mono-font)', minWidth: 0 }}>{operand.name ? token : 'Unnamed input'}</Box>
                <Typography variant="caption" color="text.secondary" component="span">{operand.shape === 'Scalar' ? 'Scalar' : 'Series'}</Typography>
              </Button>;
            }) : <Typography variant="caption" color="text.secondary">{filter ? 'No matching declared inputs.' : 'No declared inputs.'}</Typography>}
          </Stack>
          <Button size="small" sx={{ alignSelf: 'flex-start', p: 0.25 }} aria-expanded={inputsOpen} aria-controls={inputsId}
            startIcon={inputsOpen ? <ExpandLessIcon /> : <ExpandMoreIcon />} onClick={() => setInputsOpen((value) => !value)}>
            Declared inputs ({operands.length})
          </Button>
          <Stack id={inputsId} hidden={!inputsOpen} spacing={0.75} sx={{ '&[hidden]': { display: 'none' } }}>
            {inputsOpen && <>
              {operands.map((operand, index) => <EquationInputFields key={index} operand={operand} index={index}
                disabled={!available} issue={operandIssue?.index === index ? operandIssue : undefined} issueInput={issueInput}
                onChange={(patch) => onEdit({ operands: operands.map((item, i) => i === index ? { ...item, ...patch } : item) })}
                onRemove={() => onEdit({ operands: operands.filter((_, i) => i !== index) })} />)}
              <Button size="small" variant="outlined" startIcon={<AddIcon />} sx={{ alignSelf: 'flex-start' }}
                disabled={!available || operands.length >= maxMethodEquationOperands} onClick={addInput}>Add input</Button>
            </>}
          </Stack>
          {sampleColumns && <StudioSourceGroup name="Method sample columns" sources={sampleColumns.filter(({ title }) => matches(title))}
            reason="These sample-table fields are not bound to this Formula." />}
          {earlierSteps.length > 0 && <StudioSourceGroup name="Earlier steps" sources={earlierSteps.filter(({ title }) => matches(title))}
            reason="Earlier steps are not bound to this Formula." />}
          <StudioSourceGroup name="Managed spectra" reason="No managed spectrum binding is connected." />
          <StudioSourceGroup name="Favorites" reason="Personal Equation favorites are not connected." />
        </Stack>

        <Stack component="section" aria-label="Formula and functions" spacing={1} sx={pane}>
          {draft.stale && <Alert severity="warning">The source or selection changed. Cancel, then reopen the intended Formula.</Alert>}
          {!draft.stale && draft.notice && <Alert severity="warning">{draft.notice}</Alert>}
          <FormGrid>
            <FormTextField size="small" label="Equation name" value={name} inputRef={nameInput} disabled={!available} sx={formControlSx}
              error={nameIssue?.field === 'name'} helperText={nameIssue?.field === 'name' ? nameIssue.message : undefined}
              onChange={(event) => onEdit({ name: event.target.value })} slotProps={{ htmlInput: { maxLength: 100 } }} />
            <FormTextField size="small" label="Variable name" value={variableName} inputRef={variableInput} disabled={!available} sx={formControlSx}
              error={nameIssue?.field === 'variableName'} helperText={nameIssue?.field === 'variableName' ? nameIssue.message : undefined}
              onChange={(event) => onEdit({ variableName: event.target.value })} slotProps={{ htmlInput: { maxLength: 100 } }} />
          </FormGrid>
          <Stack direction="row" sx={{ alignItems: 'center', justifyContent: 'space-between', gap: 0.5, flexWrap: 'wrap' }}>
            <Stack role="group" aria-label="Formula operators" direction="row" spacing={0.5}>
              {operators.map(([token, label, name]) => <Button key={token} variant="outlined" color="inherit" size="small"
                aria-label={name} title={name} disabled={!available} sx={{ px: 0.5, minWidth: 25, fontFamily: 'var(--wb-mono-font)' }}
                onMouseDown={(event) => event.preventDefault()} onClick={() => insertToken(token)}>{label}</Button>)}
            </Stack>
            <Tooltip title="No sample values are sent. Checking does not save or run the method.">
              <span><Button size="small" variant="outlined" color="inherit" disabled={!available || checking}
                aria-label={checking ? 'Checking Formula…' : 'Check Formula'} onClick={() => void formulaCheck.check()}>
                {checking ? 'Checking…' : 'Check'}
              </Button></span>
            </Tooltip>
          </Stack>
          <EquationOperandEditor text={formulaTextareaValue(text)} input={input} operands={operands}
            functions={available ? catalogFunctions : undefined} rows={6}
            autoFocus disabled={draft.stale} errorDescriptionId={errorDescriptionId} onChange={(text) => onEdit({ text })} />
          {insertError && <Alert severity="warning" sx={{ py: 0 }}>The Formula limit is 512 characters.</Alert>}
          <EquationFormulaCheck {...formulaCheck} errorDescriptionId={errorDescriptionId} />
          <EquationFunctionPicker input={input} text={text} scope={draft} available={available} variant="inline"
            onCatalogLoaded={setCatalogFunctions}
            inventoryNote={<Typography variant="caption" color="text.secondary">
              Buttons insert supported templates. Some functions with no template can still be typed for temporary CSV preview.
            </Typography>} onInsert={(text) => onEdit({ text })} />
        </Stack>

        <Stack id={rightId} hidden={!rightOpen} component="section" aria-label="Output and results"
          sx={{ ...pane, overflow: 'hidden', p: 0, borderLeft: '1px solid var(--wb-rule)', '&[hidden]': { display: 'none' } }}>
          <Stack spacing={0.75} sx={{ p: 1.5, flex: '1 1 0', minHeight: 0, overflowY: 'auto' }}>
            <Typography variant="caption" sx={{ fontWeight: 600 }}>Output Settings</Typography>
            <FormTextField size="small" label="Output variable" value={variableName} placeholder="Not named" sx={formControlSx}
              slotProps={{ htmlInput: { readOnly: true } }} />
            <Stack component="dl" spacing={0.75} sx={{ m: 0 }}>
              {[
                ['Formula Check target', checkTarget],
                ['Formula Check unit', checkResult?.state === 'Ready' ? checkResult.unit ?? 'Unitless' : emptyCell],
              ].map(([label, value]) => <Stack key={label} direction="row" spacing={1} sx={{ justifyContent: 'space-between' }}>
                <Typography variant="caption" color="text.secondary" component="dt">{label}</Typography>
                <Typography variant="caption" component="dd" sx={{ m: 0 }}>{value}</Typography>
              </Stack>)}
            </Stack>
            <Typography variant="caption" color="text.secondary">Column formatting and conditional output are not connected.</Typography>
          </Stack>
          <Divider />
          <Stack spacing={0.75} sx={{ p: 1.5, flex: '0 0 auto', minHeight: 0, maxHeight: '76%', overflowY: 'auto' }}>
            <EquationSpectrumPreview key={draft.methodId + ':' + draft.chain + ':' + draft.step.id}
              mode="studio" formulaText={text} active={open && !draft.stale} available={available}
              onFocusFormulaRange={locatePreviewDiagnostic} />
          </Stack>
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 2, py: 1, minHeight: 46, bgcolor: 'var(--wb-subtle)', borderTop: '1px solid var(--wb-rule)',
        justifyContent: 'space-between' }}>
        <Typography variant="caption" color={dirty ? 'text.primary' : 'text.secondary'}>
          {dirty ? 'Unapplied Studio changes' : 'Edits stay in Studio until Apply'}
        </Typography>
        <Stack direction="row" spacing={1} sx={{ flexShrink: 0 }}>
          <Button variant="outlined" color="inherit" onClick={requestClose}>Cancel</Button>
          <Button variant="contained" disabled={draft.stale} onClick={apply}>Apply to draft</Button>
        </Stack>
      </DialogActions>
    </Dialog>
    <Dialog open={open && confirmDiscard} onClose={() => setConfirmDiscard(false)} aria-labelledby={discardTitleId} fullWidth maxWidth="xs">
      <DialogTitle id={discardTitleId}>Discard separate Formula changes?</DialogTitle>
      <DialogContent>Only unapplied changes in Equation Studio will be discarded.</DialogContent>
      <DialogActions>
        <Button onClick={() => setConfirmDiscard(false)} autoFocus>Keep editing</Button>
        <Button onClick={() => onFinish(false)}>Discard</Button>
      </DialogActions>
    </Dialog>
  </>;
}

function StudioSourceGroup({ name, sources, reason }: { name: string; sources?: readonly ReadOnlySource[]; reason: string }) {
  return <Stack component="section" aria-label={name} spacing={0.5}>
    <Divider />
    <Typography variant="caption" sx={{ fontWeight: 600 }}>{name}</Typography>
    <Typography variant="caption" color="text.secondary">{reason}</Typography>
    {sources?.map(({ id, title }) => <Button key={id} size="small" disabled color="inherit" variant="outlined"
      sx={{ justifyContent: 'flex-start', minHeight: 22, textAlign: 'left', overflowWrap: 'anywhere', px: 0.75, py: 0 }}>
      {title}
    </Button>)}
  </Stack>;
}
