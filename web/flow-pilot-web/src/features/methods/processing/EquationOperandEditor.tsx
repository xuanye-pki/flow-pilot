import { useId, useLayoutEffect, useRef, useState, type KeyboardEvent, type RefObject } from 'react';
import { List, ListItemButton, Paper, TextField } from '@mui/material';
import { formControlSx } from '../../../shared/ui/forms/formStyles';
import { typography } from '../../../shared/tokens/designTokens';
import {
  maxMethodFormulaLength, operandBracketEdit, operandCompletions, type FormulaRange, type FormulaReplacement,
} from './equationOperandCompletion';

type CompletionSession = { source: string; range: FormulaRange; choice: number };

function readRange(field: HTMLTextAreaElement): FormulaRange {
  return { start: field.selectionStart, end: field.selectionEnd };
}

export function EquationOperandEditor({ text, operands, fieldError, errorDescriptionId, input, onChange, expanded = false, disabled = false, autoFocus = false }: {
  text: string;
  operands: readonly { name: string }[];
  fieldError?: string;
  errorDescriptionId?: string;
  input: RefObject<HTMLTextAreaElement | null>;
  onChange: (text: string) => void;
  expanded?: boolean;
  disabled?: boolean;
  autoFocus?: boolean;
}) {
  const [session, setSession] = useState<CompletionSession>();
  const pendingSelection = useRef<{ source: string; caret: number } | undefined>(undefined);
  const composing = useRef(false);
  const listId = useId();
  const visibleSession = !disabled && session?.source === text ? session : undefined;
  const choices = visibleSession ? operandCompletions(text, visibleSession.range, operands.map(({ name }) => name)) : [];
  const activeChoice = Math.min(visibleSession?.choice ?? 0, choices.length - 1);

  useLayoutEffect(() => {
    const pending = pendingSelection.current;
    if (pending?.source !== text) return;
    pendingSelection.current = undefined;
    input.current?.setSelectionRange(pending.caret, pending.caret);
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
    <TextField fullWidth multiline minRows={3} maxRows={8} size="small" label="Formula" inputRef={input}
      value={text} disabled={disabled} autoFocus={autoFocus}
      onChange={(event) => {
        const value = event.target.value;
        const field = input.current;
        const ime = composing.current || ('isComposing' in event.nativeEvent && event.nativeEvent.isComposing);
        setSession(field && !ime ? { source: value, range: readRange(field), choice: 0 } : undefined);
        onChange(value);
      }}
      error={Boolean(fieldError || errorDescriptionId)} helperText={fieldError}
      sx={[formControlSx, expanded && { '& textarea:not([aria-hidden="true"])': { minHeight: '50dvh' } }]}
      slotProps={{ htmlInput: {
        maxLength: maxMethodFormulaLength, spellCheck: false, 'data-processing-field': 'equation',
        ...(errorDescriptionId ? { 'aria-describedby': errorDescriptionId } : {}),
        'aria-autocomplete': 'list',
        'aria-controls': choices.length ? listId : undefined,
        'aria-activedescendant': activeChoice < 0 ? undefined : `${listId}-${activeChoice}`,
        onKeyDown: navigate,
        onSelect: () => {
          const field = input.current;
          if (!field || pendingSelection.current) return;
          const source = field.value;
          const range = readRange(field);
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
      <List id={listId} role="listbox" aria-label="Formula input completions" dense disablePadding>
        {choices.map((choice, index) => <ListItemButton key={choice.label} id={`${listId}-${index}`}
          role="option" selected={index === activeChoice} aria-selected={index === activeChoice} tabIndex={-1}
          onMouseDown={(event) => event.preventDefault()} onClick={() => {
            const field = input.current;
            if (!field || !visibleSession) return;
            const range = readRange(field);
            if (range.start === visibleSession.range.start && range.end === visibleSession.range.end) replace(choice);
          }} sx={typography.code}>
          {choice.label}
        </ListItemButton>)}
      </List>
    </Paper>}
  </>;
}
