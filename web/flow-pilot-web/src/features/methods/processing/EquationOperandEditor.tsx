import { useId, useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent, type RefObject } from 'react';
import Box from '@mui/material/Box';
import IconButton from '@mui/material/IconButton';
import List from '@mui/material/List';
import ListItemButton from '@mui/material/ListItemButton';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import { HelpCircle } from 'lucide-react';
import { FormTextField } from '../../../shared/ui/form';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import { typography } from '../../../shared/tokens/designTokens';
import type { components } from '../../../infrastructure/http/generated/schema';
import { getActiveFunctionHint } from './equationCatalogMeta';
import { functionCompletions } from './equationFunctionInsertion';
import {
  isInsideOperandToken, maxMethodFormulaLength, operandBracketEdit, operandCompletions, type FormulaRange, type FormulaReplacement,
} from './equationOperandCompletion';

type CatalogFunction = components['schemas']['EquationFunctionCapability'];
type CompletionSession = { source: string; range: FormulaRange; choice: number };

function readRange(field: HTMLTextAreaElement): FormulaRange {
  return { start: field.selectionStart, end: field.selectionEnd };
}

export function EquationOperandEditor({
  text,
  operands,
  functions,
  fieldError,
  errorDescriptionId,
  input,
  onChange,
  rows = 3,
  disabled = false,
  autoFocus = false,
  showHintDescription = false,
}: {
  text: string;
  operands: readonly { name: string; shape?: string }[];
  functions?: readonly CatalogFunction[];
  fieldError?: string;
  errorDescriptionId?: string;
  input: RefObject<HTMLTextAreaElement | null>;
  onChange: (text: string) => void;
  rows?: number;
  disabled?: boolean;
  autoFocus?: boolean;
  showHintDescription?: boolean;
}) {
  const [session, setSession] = useState<CompletionSession>();
  const [caret, setCaret] = useState(0);
  const pendingSelection = useRef<{ source: string; caret: number } | undefined>(undefined);
  const composing = useRef(false);
  const listId = useId();

  const seriesOperands = useMemo(
    () => operands.filter((op) => op.shape === 'NumericSeries' && op.name.trim()).map((op) => op.name.trim()),
    [operands],
  );
  const visibleSession = !disabled && session?.source === text ? session : undefined;
  const operandMode = visibleSession ? isInsideOperandToken(text, visibleSession.range) : false;
  const choices = !visibleSession ? [] : operandMode
    ? operandCompletions(text, visibleSession.range, operands.map(({ name }) => name))
    : functions ? functionCompletions(text, visibleSession.range, functions, seriesOperands[0], seriesOperands[1] ?? seriesOperands[0]) : [];
  const activeChoice = Math.min(visibleSession?.choice ?? 0, choices.length - 1);
  const activeHint = useMemo(
    () => (disabled ? undefined : getActiveFunctionHint(text, caret)),
    [caret, disabled, text],
  );

  useLayoutEffect(() => {
    const pending = pendingSelection.current;
    if (pending?.source !== text) return;
    pendingSelection.current = undefined;
    input.current?.setSelectionRange(pending.caret, pending.caret);
    setCaret(pending.caret);
  }, [input, text]);

  useLayoutEffect(() => {
    if (activeChoice >= 0) document.getElementById(`${listId}-${activeChoice}`)?.scrollIntoView?.({ block: 'nearest' });
  }, [activeChoice, listId]);

  useLayoutEffect(() => () => {
    // Hidden Workbench documents preserve React state. Suggestions belong only to the current focus.
    pendingSelection.current = undefined;
    composing.current = false;
    setSession(undefined);
  }, []);

  function replace(edit: FormulaReplacement, complete = false) {
    const next = text.slice(0, edit.start) + edit.text + text.slice(edit.end);
    const range = { start: edit.caret, end: edit.caret };
    setCaret(edit.caret);
    setSession(complete ? { source: next, range, choice: 0 } : undefined);
    if (next === text) {
      input.current?.setSelectionRange(edit.caret, edit.caret);
    } else {
      pendingSelection.current = { source: next, caret: edit.caret };
      onChange(next);
    }
  }

  function navigate(event: KeyboardEvent) {
    const field = input.current;
    if (!field || event.defaultPrevented || composing.current || event.nativeEvent.isComposing ||
        event.ctrlKey || event.metaKey || event.altKey) return;
    const range = readRange(field);
    const current = activeChoice >= 0 && visibleSession &&
      range.start === visibleSession.range.start && range.end === visibleSession.range.end;
    if (current && !event.shiftKey) {
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        event.preventDefault();
        const choice = (activeChoice + choices.length + (event.key === 'ArrowDown' ? 1 : -1)) % choices.length;
        setSession({ ...visibleSession, choice });
        return;
      }
      if (event.key === 'Enter' || event.key === 'Tab') {
        event.preventDefault();
        replace(choices[activeChoice]!);
        return;
      }
      if (event.key === 'Escape') {
        event.preventDefault();
        event.stopPropagation();
        setSession(undefined);
        return;
      }
    }
    // Some layouts use Shift to type literal brackets. Shift+Backspace remains a native edit.
    if (event.shiftKey && event.key === 'Backspace') return;
    const bracket = operandBracketEdit(event.key, text, range);
    if (bracket) {
      event.preventDefault();
      replace(bracket, event.key === '[' && bracket.text === '[]');
    }
  }

  return <>
    <FormTextField fullWidth multiline minRows={rows} maxRows={8} size="small" label="Formula" inputRef={input}
      value={text} disabled={disabled} autoFocus={autoFocus}
      onChange={(event) => {
        const value = event.target.value;
        const field = input.current;
        const ime = composing.current || ('isComposing' in event.nativeEvent && event.nativeEvent.isComposing);
        if (field) setCaret(field.selectionStart);
        setSession(field && !ime ? { source: value, range: readRange(field), choice: 0 } : undefined);
        onChange(value);
      }}
      error={Boolean(fieldError || errorDescriptionId)} helperText={fieldError}
      sx={formControlSx}
      slotProps={{ htmlInput: {
        maxLength: maxMethodFormulaLength, spellCheck: false, 'data-processing-field': 'equation',
        ...(errorDescriptionId ? { 'aria-describedby': errorDescriptionId } : {}),
        'aria-autocomplete': 'list',
        'aria-controls': choices.length ? listId : undefined,
        'aria-activedescendant': activeChoice < 0 ? undefined : `${listId}-${activeChoice}`,
        onKeyDown: navigate,
        onKeyUp: () => {
          const field = input.current;
          if (field && !pendingSelection.current) setCaret(field.selectionStart);
        },
        onClick: () => {
          const field = input.current;
          if (field && !pendingSelection.current) setCaret(field.selectionStart);
        },
        onSelect: () => {
          const field = input.current;
          if (!field || pendingSelection.current) return;
          const source = field.value;
          const range = readRange(field);
          setCaret(range.start);
          setSession((previous) => {
            // A selection event for the old DOM value must not dismiss a newer edit's menu.
            if (!previous || previous.source !== source) return previous;
            if (previous.range.start === range.start && previous.range.end === range.end) return previous;
            return { source, range, choice: 0 };
          });
        },
        onBlur: () => setSession(undefined),
        onCompositionStart: () => { composing.current = true; setSession(undefined); },
        onCompositionEnd: () => { composing.current = false; },
      } }} />
    {choices.length > 0 && <Paper variant="outlined" sx={{ borderColor: 'var(--wb-rule-strong)', maxHeight: '12rem', overflowY: 'auto' }}>
      <List id={listId} role="listbox" aria-label={operandMode ? 'Formula input completions' : 'Formula function completions'} dense disablePadding>
        {choices.map((choice, index) => <ListItemButton key={choice.label} id={`${listId}-${index}`}
          role="option" selected={index === activeChoice} aria-selected={index === activeChoice} tabIndex={-1}
          onMouseDown={(event) => event.preventDefault()} onClick={() => {
            const field = input.current;
            if (!field || !visibleSession) return;
            const range = readRange(field);
            if (range.start === visibleSession.range.start && range.end === visibleSession.range.end) replace(choice);
          }} sx={{ ...typography.code, justifyContent: 'space-between', gap: 1 }}>
          <span>{choice.label}</span>
          {index === activeChoice && (
            <Box
              component="kbd"
              aria-hidden="true"
              sx={{
                fontFamily: 'var(--wb-mono-font)',
                fontSize: 10,
                px: 0.5,
                border: '1px solid var(--wb-rule)',
                borderRadius: '2px',
                color: 'var(--wb-muted)',
                flexShrink: 0,
              }}
            >
              Tab
            </Box>
          )}
        </ListItemButton>)}
      </List>
    </Paper>}
    {activeHint && (
      <Box
        role="note"
        aria-label={`${activeHint.name} signature hint`}
        sx={{
          px: 1,
          py: 0.55,
          borderInlineStart: '2px solid var(--wb-info)',
          bgcolor: 'var(--wb-subtle)',
          fontSize: typography.bodySm.fontSize,
          lineHeight: typography.bodySm.lineHeight,
        }}
      >
        <Stack direction="row" spacing={0.75} sx={{ alignItems: 'center', justifyContent: 'space-between' }}>
          <Box component="code" sx={{ fontFamily: 'var(--wb-mono-font)', fontWeight: 600 }}>
            {activeHint.name}(
            {activeHint.signature.map((param, idx) => (
              <Box component="span" key={`${param}-${idx}`}>
                {idx > 0 && ', '}
                {idx === activeHint.parameterIndex ? (
                  <Box
                    component="mark"
                    sx={{
                      bgcolor: 'var(--wb-selection)',
                      color: 'var(--wb-accent)',
                      px: 0.35,
                      borderRadius: '2px',
                      fontWeight: 700,
                    }}
                  >
                    {param}
                  </Box>
                ) : (
                  param
                )}
              </Box>
            ))}
            )
          </Box>
          {!showHintDescription && (
            <Tooltip title={activeHint.description}>
              <IconButton size="small" aria-label={`About ${activeHint.name}`} sx={{ p: 0.25, color: 'var(--wb-muted)' }}>
                <HelpCircle size={13} />
              </IconButton>
            </Tooltip>
          )}
        </Stack>
        {showHintDescription && (
          <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 0.25 }}>
            {activeHint.description}
          </Typography>
        )}
      </Box>
    )}
  </>;
}
