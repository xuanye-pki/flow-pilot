import { FormTextField } from '../../../shared/ui/form';
import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import {
  Alert, Button, Checkbox, Dialog, DialogActions, DialogContent, DialogTitle,
  List, ListItemButton, Typography,
} from '@mui/material';
import { useTranslation } from 'react-i18next';
import { typography } from '../../../shared/tokens/designTokens';
import {
  activeFunction, availableVariables, bracketEdit, completions, formulaFunctions, formulaName, nextName,
  plannedFunctions, renameReferences, sampleCoordinate, singleYVal,
  type Equation, type Formula, type FormulaSpectrum, type TextRange,
} from './formulaEditing';
import type { WorkflowIssue } from './workflowClient';
import './formulaEditor.css';

type Frame = { formula: Formula; index: number };
type History = {
  previous: Frame[]; present: Frame; next: Frame[]; group?: { field: string; time: number };
};
type Helper = 'batch' | 'point';
const historyLimit = 200;
const initialRange = { start: 0, end: 0 };

export function FormulaEditor({ title, initial, spectrum, issues = [], location, readOnly = false, validate, onApply, onClose }: {
  title: string;
  initial: Formula;
  spectrum?: FormulaSpectrum;
  issues?: WorkflowIssue[];
  location?: WorkflowIssue;
  readOnly?: boolean;
  validate?: (formula: Formula) => Promise<WorkflowIssue[]>;
  onApply?: (formula: Formula) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('workflows');
  const [history, setHistory] = useState<History>(() => ({
    previous: [], present: { formula: initial, index: (location?.stepNumber ?? 1) - 1 }, next: [],
  }));
  const { formula, index } = history.present;
  const step = formula.steps[index];
  const dirty = JSON.stringify(formula) !== JSON.stringify(initial);
  const [confirmClose, setConfirmClose] = useState(false);
  const [helper, setHelper] = useState<Helper>();
  const [coordinate, setCoordinate] = useState('');
  const [prefix, setPrefix] = useState('A');
  const [explicitSpectrum, setExplicitSpectrum] = useState(false);
  const [helperError, setHelperError] = useState<{ field: 'coordinate' | 'prefix'; message: string }>();
  const [notice, setNotice] = useState('');
  const [validation, setValidation] = useState<{ formula: Formula; issues?: WorkflowIssue[] }>();
  const [range, setRange] = useState<TextRange>(initialRange);
  const [completing, setCompleting] = useState(false);
  const [choice, setChoice] = useState(0);
  const content = useRef<HTMLDivElement>(null);
  const expression = useRef<HTMLTextAreaElement>(null);
  const selectedRow = useRef<HTMLButtonElement>(null);
  const coordinateInput = useRef<HTMLInputElement>(null);
  const prefixInput = useRef<HTMLInputElement>(null);
  const rename = useRef<{ field: string; baseline: Formula; previous: string; unique: boolean } | null>(null);
  const pendingCaret = useRef<number | null>(null);
  const id = useId();
  const choices = !readOnly && completing && step ? completions(formula, index, step.expression, range) : [];
  const suggestion = Math.min(choice, choices.length - 1);
  const signature = step ? activeFunction(step.expression, range.start) : undefined;
  const spectrumName = formula.spectrumName ?? 'Spectrum';
  const currentIssues = validation?.formula === formula ? validation.issues : undefined;
  const formulaIssues = !dirty && currentIssues === undefined ? issues : currentIssues ?? [];
  const displayedIssues = formulaIssues.some(issue => issue.code === 'ResultRequired') ||
    readOnly || formula.steps.some(item => item.registerResult)
    ? formulaIssues
    : [...formulaIssues, { code: 'ResultRequired', message: t('formula.resultRequired'), field: 'registerResult' }];

  useEffect(() => {
    if (!validate || readOnly) return;
    let active = true;
    const timer = window.setTimeout(() => {
      void validate(formula).then(
        issues => { if (active) setValidation({ formula, issues }); },
        () => { if (active) setValidation({ formula }); },
      );
    }, 350);
    return () => { active = false; window.clearTimeout(timer); };
  }, [formula, readOnly, validate]);

  useLayoutEffect(() => {
    if (pendingCaret.current === null) return;
    expression.current?.focus();
    expression.current?.setSelectionRange(pendingCaret.current, pendingCaret.current);
    pendingCaret.current = null;
  });

  useLayoutEffect(() => {
    selectedRow.current?.scrollIntoView?.({ block: 'nearest' });
  }, [index, formula.steps.length]);

  function focusIssue() {
    if (!location) return;
    const field = location.field;
    const target = location.variableRow != null
      ? field === 'binding' ? 'spectrum-binding'
        : location.variableRow === 1 ? 'spectrum-name' : `variable-${location.variableRow - 2}-${field === 'unit' ? 'unit' : 'name'}`
      : location.code === 'ResultRequired' && !step ? 'add-step'
      : location.stepNumber != null ? `step-${field ?? 'expression'}` : undefined;
    const input = target ? window.document.getElementById(`${id}-${target}`) : null;
    if (!input || !content.current?.contains(input)) return;
    input.focus();
    if (field === 'expression' && location.start != null && input instanceof HTMLTextAreaElement) {
      const start = Math.max(0, location.start);
      input.setSelectionRange(start, start + (location.length ?? 0));
    }
  }

  function commit(value: Formula, field?: string, selection = index) {
    if (readOnly || JSON.stringify(value) === JSON.stringify(formula)) return;
    const time = Date.now();
    setHistory(current => {
      const merge = field && current.group?.field === field && time - current.group.time <= 1000;
      return {
        previous: merge ? current.previous : [...current.previous, current.present].slice(-historyLimit),
        present: { formula: value, index: selection },
        next: [],
        group: field ? { field, time } : undefined,
      };
    });
  }

  function travel(direction: 'previous' | 'next') {
    rename.current = null;
    setCompleting(false);
    setNotice('');
    setHistory(current => {
      const target = current[direction].at(-1);
      if (!target) return current;
      const other = direction === 'previous' ? 'next' : 'previous';
      return { ...current, present: target, group: undefined, [direction]: current[direction].slice(0, -1), [other]: [...current[other], current.present] };
    });
  }

  function select(index: number) {
    setCompleting(false);
    setRange(initialRange);
    setHistory(current => ({ ...current, group: undefined, present: { ...current.present, index } }));
  }

  function sealGroup() {
    rename.current = null;
    setHistory(current => current.group ? { ...current, group: undefined } : current);
  }

  function replaceStep(patch: Partial<Equation>, field?: string) {
    if (!step) return;
    commit({ ...formula, steps: formula.steps.map((item, i) => i === index ? { ...item, ...patch } : item) }, field);
  }

  function changeName(previous: string, name: string, where: 'step' | 'variable', row: number) {
    const field = `${where}-${row}-name`;
    if (rename.current?.field !== field) {
      rename.current = { field, baseline: formula, previous,
        unique: formulaName.test(previous) && availableVariables(formula, index).filter(item => item.name === previous).length === 1 };
    }
    const edit = rename.current;
    const { formula: updated, count } = edit.unique
      ? renameReferences(edit.baseline, edit.previous, name) : { formula: { ...formula }, count: 0 };
    if (count) setNotice(t('formula.syncRenamed', { count }));
    if (where === 'step') {
      updated.steps = updated.steps.map((item, i) => i === row ? { ...item, name } : item);
    } else {
      updated.numericVariables = updated.numericVariables.map((item, i) => i === row ? { ...item, name } : item);
    }
    commit({ ...updated }, field);
  }

  function setSteps(steps: Equation[], selection: number) {
    setCompleting(false);
    setRange(initialRange);
    commit({ ...formula, steps }, undefined, selection);
  }

  function move(delta: number) {
    const target = index + delta;
    if (!step || target < 0 || target >= formula.steps.length) return;
    const steps = [...formula.steps];
    [steps[index], steps[target]] = [steps[target], steps[index]];
    setSteps(steps, target);
  }

  function replace({ start, end, text, caret = start + text.length }: TextRange & { text: string; caret?: number }) {
    if (!step) return;
    sealGroup();
    pendingCaret.current = caret;
    setRange({ start: caret, end: caret });
    setCompleting(false);
    replaceStep({ expression: step.expression.slice(0, start) + text + step.expression.slice(end) });
  }

  function inputRange(): TextRange {
    return {
      start: expression.current?.selectionStart ?? range.start,
      end: expression.current?.selectionEnd ?? range.end,
    };
  }

  function insert(text: string, inside = false) {
    const target = inputRange();
    replace({ ...target, text, caret: inside ? target.start + text.length - 1 : undefined });
  }

  function operator(token: string) {
    const target = inputRange();
    const edit = step && bracketEdit(token, step.expression, target);
    if (edit) replace(edit);
    else insert(token === '(' ? '()' : token, token === '(');
  }

  function expressionKey(event: KeyboardEvent) {
    if (!step || readOnly || event.nativeEvent.isComposing || event.ctrlKey || event.metaKey || event.altKey) return;
    if (choices.length) {
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        event.preventDefault();
        setChoice((suggestion + choices.length + (event.key === 'ArrowDown' ? 1 : -1)) % choices.length);
        return;
      }
      if (event.key === 'Tab' || event.key === 'Enter') {
        event.preventDefault();
        replace(choices[suggestion]);
        return;
      }
      if (event.key === 'Escape') {
        event.stopPropagation();
        setCompleting(false);
        return;
      }
    }
    const edit = bracketEdit(event.key, step.expression, inputRange());
    if (edit) {
      event.preventDefault();
      replace(edit);
      if (event.key === '[' && edit.text === '[]') {
        setChoice(0);
        setCompleting(true);
      }
    }
  }

  function historyKey(event: KeyboardEvent) {
    if (readOnly || event.nativeEvent.isComposing || !(event.ctrlKey || event.metaKey) || event.altKey) return;
    const key = event.key.toLowerCase();
    if (key !== 'z' && key !== 'y') return;
    event.preventDefault();
    event.stopPropagation();
    travel(key === 'y' || event.shiftKey ? 'next' : 'previous');
  }

  function openHelper(kind: Helper) {
    setCoordinate('');
    setHelperError(undefined);
    setHelper(kind);
  }

  function applyHelper() {
    const tokens = coordinate.split(/[,，]/u).flatMap(part => part.trim().split(/\s+/u));
    const points = tokens.map(value => sampleCoordinate(value, spectrum));
    const invalid = tokens.filter((_, i) => points[i] === undefined);
    if (invalid.length || (helper === 'point' && points.length !== 1)) {
      setHelperError({ field: 'coordinate', message: !spectrum?.unit ? t('formula.notBoundError')
        : invalid.length ? t('formula.invalidPoints', { points: invalid.map(value => value || t('formula.emptyToken')).join(', ') }) : t('formula.singlePointRequired') });
      coordinateInput.current?.focus();
      return;
    }
    if (helper === 'point') {
      insert(`YVal(${explicitSpectrum ? `[${spectrumName}], ` : ''}${points[0]})`);
    } else {
      if (!formulaName.test(prefix)) {
        setHelperError({ field: 'prefix', message: t('formula.invalidPrefix') });
        prefixInput.current?.focus();
        return;
      }
      const names = new Set(availableVariables(formula, index).map(({ name }) => name));
      const additions: Equation[] = [];
      const skipped: string[] = [];
      for (const point of points as number[]) {
        const name = `${prefix}${String(point).replace('-', '_').replace('.', '_').replace('+', '')}`;
        if (names.has(name)) skipped.push(name);
        else {
          names.add(name);
          additions.push({ name, expression: `YVal(${point})`, unit: spectrum?.unit ?? null, registerResult: false });
        }
      }
      if (additions.length) setSteps([...formula.steps, ...additions], formula.steps.length);
      setNotice(t('formula.stepsAdded', {
        count: additions.length,
        skipped: skipped.length ? t('formula.stepsSkipped', { names: skipped.join(', ') }) : '',
      }));
    }
    setHelper(undefined);
  }

  function close() {
    if (dirty && !readOnly) setConfirmClose(true);
    else onClose();
  }

  function apply() {
    if (readOnly) return;
    onApply?.({
      ...formula,
      numericVariables: formula.numericVariables.map(item => ({ ...item, unit: item.unit?.trim() || null })),
      steps: formula.steps.map(item => ({ ...item, unit: item.unit?.trim() || null })),
    });
    onClose();
  }

  const stepIssues = displayedIssues.filter(issue => issue.stepNumber === index + 1);
  const messageForStep = (field: string) => stepIssues.filter(issue => issue.field === field).map(issue => issue.message).join(' ');
  const messageForVariable = (row: number, field: string) => displayedIssues
    .filter(issue => issue.variableRow === row + 2 && issue.field === field).map(issue => issue.message).join(' ');
  const expressionIssue = messageForStep('expression');
  const span = stepIssues.find(issue => issue.field === 'expression' && issue.start != null && issue.length);
  const start = span?.start == null || !step ? undefined : Math.min(step.expression.length, Math.max(0, span.start));
  const end = start == null ? undefined : start + (span?.length ?? 0);
  const spectrumRange = spectrum?.start != null && spectrum.end != null && spectrum.interval != null
    ? t('formula.spectrumRange', {
      min: Math.min(spectrum.start, spectrum.end),
      max: Math.max(spectrum.start, spectrum.end),
      interval: spectrum.interval,
      unit: spectrum.unit ?? t('formula.unknownUnit'),
    })
    : t('formula.notBoundError');
  const checking = !!validate && validation?.formula !== formula;
  const helperPanel = helper && !readOnly && (
    <form className="equation-helper" aria-label={helper === 'batch' ? t('formula.helper.batchLabel') : t('formula.helper.pointLabel')}
      onSubmit={event => { event.preventDefault(); applyHelper(); }}>
      <div className="equation-helper-fields">
        <FormTextField autoFocus size="small" label={helper === 'batch' ? t('formula.helper.batchPositions') : t('formula.helper.singlePosition')}
          placeholder={helper === 'batch' ? t('formula.helper.batchPlaceholder') : undefined}
          inputRef={coordinateInput} value={coordinate} error={helperError?.field === 'coordinate'}
          helperText={helperError?.field === 'coordinate' ? helperError.message : undefined}
          onChange={event => { setCoordinate(event.target.value); setHelperError(undefined); }} />
        {helper === 'batch' ? <FormTextField size="small" label={t('formula.helper.prefixLabel')} value={prefix}
          inputRef={prefixInput} error={helperError?.field === 'prefix'}
          helperText={helperError?.field === 'prefix' ? helperError.message : undefined}
          onChange={event => { setPrefix(event.target.value); setHelperError(undefined); }} />
          : <label className="equation-field">{t('formula.helper.spectrumLabel')}
            <select value={explicitSpectrum ? 'explicit' : 'default'} onChange={event => setExplicitSpectrum(event.target.value === 'explicit')}>
              <option value="default">{t('formula.helper.spectrumDefault', { name: spectrumName })}</option>
              <option value="explicit">{t('formula.helper.spectrumExplicit', { name: spectrumName })}</option>
            </select>
          </label>}
        <Button type="submit" variant="contained" size="small">{helper === 'batch' ? t('formula.helper.generateSteps') : t('formula.helper.insertYVal')}</Button>
        <Button size="small" onClick={() => setHelper(undefined)}>{t('formula.helper.cancel')}</Button>
      </div>
      <small>{spectrumRange}</small>
    </form>
  );

  return (
    <>
      <Dialog open maxWidth={false} aria-labelledby={`${id}-title`} aria-describedby={`${id}-subtitle`} onClose={close} onKeyDown={historyKey}
        slotProps={{ transition: { onEntered: focusIssue }, paper: { className: 'equation-paper', sx: (theme) => ({
          '--eq-surface': theme.palette.background.paper, '--eq-text': theme.palette.text.primary,
          '--eq-muted': theme.palette.text.secondary, '--eq-line': theme.palette.divider,
          '--eq-accent': theme.palette.primary.main, '--eq-accent-text': theme.palette.primary.contrastText,
          '--eq-accent-fill': theme.palette.action.selected, '--eq-hover': theme.palette.action.hover,
          '--eq-error': theme.palette.error.main, '--eq-good': theme.palette.success.main, '--eq-info': theme.palette.info.main,
          '--eq-code': typography.code.fontFamily,
        }) } }}>
        <DialogTitle id={`${id}-titlebar`} className="equation-title" component="div">
          <h2 id={`${id}-title`}>{readOnly ? t('formula.dialog.titleView') : t('formula.dialog.titleEdit')} · {title}</h2>
          <small id={`${id}-subtitle`}>{readOnly ? t('formula.dialog.subtitleReadOnly') : t('formula.dialog.subtitleDraft')}</small>
          <Button className="eq-icon" aria-label={t('formula.dialog.closeAria')} onClick={close}>×</Button>
        </DialogTitle>
        {!readOnly && <datalist id={`${id}-units`}>{['Abs','%T','%R','1','mm','mg/L','g/L','mol/L','nm']
          .map(unit => <option key={unit} value={unit} />)}</datalist>}
        <DialogContent ref={content} className="equation-body">
          <section className="equation-variables" aria-label={t('formula.variables.sectionLabel')}>
            <h3>{t('formula.variables.heading')} {!readOnly && <small>{t('formula.variables.clickToInsert')}</small>}</h3>
            <div id={`${id}-spectrum-binding`} tabIndex={-1} className="equation-variable-list">
              {availableVariables(formula, index).map(({ name, detail, available }, i) => {
                const description = i === 0 && spectrum?.source ? spectrum.source
                  : available ? detail : t('formula.variables.unavailable', { detail });
                return (
                  <button type="button" className="equation-variable" key={i} id={i === 0 ? `${id}-spectrum-name` : undefined}
                    disabled={readOnly || !available || !step || !formulaName.test(name)}
                    onMouseDown={event => event.preventDefault()} onClick={() => insert(`[${name}]`)}>
                    <code title={name}>[{name}]</code><span className="equation-type" data-spectrum={i === 0}>{i === 0 ? t('formula.variables.typeSpectrum') : t('formula.variables.typeNumber')}</span>
                    <small title={description}>{description}</small>
                  </button>
                );
              })}
            </div>
            <h3 className="equation-input-title">{t('formula.inputs.heading')} {!readOnly && <Button size="small" aria-label={t('formula.inputs.addAria')} onClick={() => commit({ ...formula,
              numericVariables: [...formula.numericVariables, { name: nextName(formula, 'Input'), type: 'number', unit: null }],
            })}>{t('formula.inputs.add')}</Button>}</h3>
            <div className="equation-inputs">
              {formula.numericVariables.map((variable, row) => (
                <div key={row} className="equation-input-row">
                  <input aria-label={t('formula.inputs.fieldNameAria')} id={`${id}-variable-${row}-name`} value={variable.name}
                    aria-invalid={!!messageForVariable(row, 'name')} readOnly={readOnly} onBlur={sealGroup}
                    onChange={event => changeName(variable.name, event.target.value, 'variable', row)} />
                  <input aria-label={t('formula.inputs.fieldUnitAria')} id={`${id}-variable-${row}-unit`} value={variable.unit ?? ''} placeholder={t('formula.inputs.unitPlaceholder')} list={readOnly ? undefined : `${id}-units`}
                    aria-invalid={!!messageForVariable(row, 'unit')} readOnly={readOnly} onBlur={sealGroup}
                    onChange={event => commit({ ...formula, numericVariables: formula.numericVariables.map((item, i) =>
                      i === row ? { ...item, unit: event.target.value || null } : item) }, `variable-${row}-unit`)} />
                  {!readOnly && <Button size="small" className="eq-icon eq-danger" aria-label={t('formula.inputs.deleteAria', { index: row + 1 })} onClick={() => commit({
                    ...formula, numericVariables: formula.numericVariables.filter((_, i) => i !== row),
                  })}>×</Button>}
                  {['name', 'unit'].map(field => {
                    const message = messageForVariable(row, field);
                    return message ? <small className="eq-danger" key={field}>{message}</small> : null;
                  })}
                </div>
              ))}
              {!formula.numericVariables.length && <small>{t('formula.inputs.none')}</small>}
              <small>{t('formula.inputs.hint')}</small>
            </div>
          </section>
          <section className="equation-steps" aria-label={t('formula.steps.sectionLabel')}>
            <h3>{t('formula.steps.heading', { count: formula.steps.length })}<small>{t('formula.steps.executionOrder')}</small></h3>
            {!readOnly && <div role="toolbar" aria-label={t('formula.steps.toolbarAria')} className="equation-tools">
              <Button size="small" className="eq-icon" aria-label={t('formula.steps.undo')} title={t('formula.steps.undoTitle')} disabled={!history.previous.length} onClick={() => travel('previous')}>↶</Button>
              <Button size="small" className="eq-icon" aria-label={t('formula.steps.redo')} title={t('formula.steps.redoTitle')} disabled={!history.next.length} onClick={() => travel('next')}>↷</Button>
              <Button size="small" id={`${id}-add-step`} aria-label={t('formula.steps.newStepAria')} onClick={() => setSteps([...formula.steps, {
                name: nextName(formula, `Step${formula.steps.length + 1}`), expression: '', unit: null, registerResult: false,
              }], formula.steps.length)}>{t('formula.steps.newStep')}</Button>
              <Button size="small" aria-label={t('formula.steps.readSpectrumAria')} aria-expanded={helper === 'batch'} onClick={() => openHelper('batch')}>{t('formula.steps.readSpectrum')}</Button>
              <span className="equation-spacer" />
              <Button size="small" className="eq-icon" aria-label={t('formula.steps.moveUp')} title={t('formula.steps.moveUp')} disabled={!step || index === 0} onClick={() => move(-1)}>↑</Button>
              <Button size="small" className="eq-icon" aria-label={t('formula.steps.moveDown')} title={t('formula.steps.moveDown')} disabled={!step || index >= formula.steps.length - 1} onClick={() => move(1)}>↓</Button>
              <Button size="small" disabled={!step} onClick={() => step && setSteps([
                ...formula.steps.slice(0, index + 1), { ...step, name: nextName(formula, `${step.name}_Copy`) }, ...formula.steps.slice(index + 1),
              ], index + 1)}>{t('formula.steps.duplicate')}</Button>
              <Button size="small" className="eq-icon eq-danger" aria-label={t('formula.steps.delete')} title={t('formula.steps.delete')} disabled={!step} onClick={() =>
                setSteps(formula.steps.filter((_, i) => i !== index), Math.max(0, Math.min(index, formula.steps.length - 2)))}>×</Button>
            </div>}
            {helper === 'batch' && helperPanel}
            <div className="equation-step-list">
              {formula.steps.map((item, i) => {
                const problem = displayedIssues.some(issue => issue.stepNumber === i + 1);
                const name = item.name || t('formula.steps.unnamed');
                return <button type="button" className="equation-step" key={i} ref={i === index ? selectedRow : undefined} aria-current={i === index ? 'step' : undefined}
                  aria-label={`${i + 1}. ${name} ${item.expression} ${item.unit ?? ''}${item.registerResult ? ` ${t('formula.steps.resultTag')}` : ''}${problem ? ` ${t('formula.steps.issueTag')}` : ''}`}
                  onClick={() => select(i)}>
                  <span>{i + 1}</span><code title={name}>{name}</code><code title={item.expression}>= {item.expression || '…'}</code>
                  <span title={item.unit ?? ''}>{item.unit}</span><strong>{item.registerResult ? t('formula.steps.resultTag') : ''}</strong>
                  <i aria-hidden="true" data-issue={problem} data-checked={!checking && !!validate && !!validation?.issues} />
                </button>;
              })}
              {!formula.steps.length && <small className="equation-empty">{t('formula.steps.empty')}</small>}
            </div>
          </section>
          <section className="equation-detail" aria-label={t('formula.detail.sectionLabel')}>
            <h3>{step ? t('formula.detail.headingStep', { index: index + 1 }) : t('formula.detail.headingEmpty')}</h3>
            {!step && <small>{t('formula.detail.emptyHint')}</small>}
            {step && <>
              <label className="equation-field">{t('formula.detail.outputName')}
                <input id={`${id}-step-name`} value={step.name} readOnly={readOnly}
                  aria-invalid={!!messageForStep('name')} onBlur={sealGroup}
                  onChange={event => changeName(step.name, event.target.value, 'step', index)} />
              </label>
              {messageForStep('name') ? <small className="eq-danger">{messageForStep('name')}</small>
                : !readOnly && <small>{t('formula.detail.renameHint', { name: step.name || t('formula.detail.namePlaceholder') })}</small>}
              <label className="equation-label" htmlFor={`${id}-step-expression`}>{t('formula.detail.expression')}</label>
              {!readOnly && <div className="equation-expression-tools" role="toolbar" aria-label={t('formula.detail.insertToolbarAria')}>
                <Button size="small" aria-expanded={helper === 'point'} onMouseDown={event => event.preventDefault()} onClick={() => openHelper('point')}>{t('formula.detail.yvalButton')}</Button>
                {['+', '-', '*', '/', '(', ')'].map(token => (
                  <Button key={token} size="small" aria-label={t('formula.detail.insertOperatorAria', { token })} onMouseDown={event => event.preventDefault()}
                    onClick={() => operator(token)}>{({ '-': '−', '*': '×', '/': '÷' } as Record<string, string>)[token] ?? token}</Button>
                ))}
                <select aria-label={t('formula.detail.insertFunctionAria')} value="" onChange={event => insert(`${event.target.value}()`, true)}>
                  <option value="" disabled>{t('formula.detail.functionPlaceholder')}</option>
                  <optgroup label={t('formula.detail.mathGroup')}>{formulaFunctions.filter(fn => fn.name !== 'YVal')
                    .map(fn => <option value={fn.name} key={fn.name}>{fn.signature} · {fn.description}</option>)}</optgroup>
                  <optgroup label={t('formula.detail.plannedGroup')}>{plannedFunctions.map(fn => <option key={fn} disabled>{fn}</option>)}</optgroup>
                </select>
              </div>}
              {helper === 'point' && helperPanel}
              <textarea rows={3} id={`${id}-step-expression`} ref={expression} value={step.expression} readOnly={readOnly} autoFocus={!readOnly && !location}
                role={readOnly ? undefined : 'combobox'} aria-expanded={readOnly ? undefined : choices.length > 0}
                aria-autocomplete={readOnly ? undefined : 'list'} aria-controls={choices.length ? `${id}-choices` : undefined}
                aria-activedescendant={choices.length ? `${id}-choice-${suggestion}` : undefined}
                aria-invalid={!!expressionIssue}
                aria-describedby={[expressionIssue && `${id}-step-expression-helper-text`, signature && `${id}-signature`].filter(Boolean).join(' ') || undefined}
                spellCheck={false} autoComplete="off" onSelect={() => setRange(inputRange())} onKeyDown={expressionKey}
                onBlur={() => { sealGroup(); setCompleting(false); }}
                onChange={event => {
                  replaceStep({ expression: event.target.value }, `step-${index}-expression`);
                  setRange(inputRange());
                  setCompleting(!('isComposing' in event.nativeEvent && event.nativeEvent.isComposing));
                  setChoice(0);
                }} />
              {choices.length > 0 && <List id={`${id}-choices`} role="listbox" aria-label={t('formula.detail.completionsAria')} dense disablePadding className="equation-completions">
                {choices.map((item, i) => <ListItemButton key={`${item.label}-${i}`} id={`${id}-choice-${i}`} role="option"
                  aria-selected={i === suggestion} selected={i === suggestion} tabIndex={-1}
                  onMouseDown={event => event.preventDefault()} onClick={() => replace(item)}><code>{item.label}</code>
                  {i === suggestion && <kbd aria-hidden="true">Tab / Enter</kbd>}</ListItemButton>)}
              </List>}
              {signature ? <small className="equation-signature" id={`${id}-signature`}>{signature.signature} · {signature.description}</small>
                : !readOnly && <small>{t('formula.detail.completionHint')}</small>}
              <div className="equation-output">
                <label className="equation-field">{t('formula.detail.unit')}
                  <input id={`${id}-step-unit`} value={step.unit ?? ''} readOnly={readOnly}
                    placeholder={singleYVal(step.expression) ? spectrum?.unit : t('formula.detail.unitExample')} list={readOnly ? undefined : `${id}-units`} aria-invalid={!!messageForStep('unit')}
                    onBlur={sealGroup} onChange={event => replaceStep({ unit: event.target.value || null }, `step-${index}-unit`)} />
                </label>
                <span className="equation-type">{t('formula.variables.typeNumber')}</span>
                {readOnly ? <small>{step.registerResult ? t('formula.detail.registerResult') : t('formula.detail.intermediate')}</small>
                  : <label className="equation-registration"><Checkbox id={`${id}-step-registerResult`} size="small" checked={step.registerResult}
                    onChange={event => replaceStep({ registerResult: event.target.checked })} />{t('formula.detail.registerResult')}</label>}
              </div>
              {messageForStep('unit') && <small className="eq-danger">{messageForStep('unit')}</small>}
              {!readOnly && !step.unit?.trim() && spectrum?.unit && singleYVal(step.expression) && (
                <Button size="small" onClick={() => replaceStep({ unit: spectrum.unit })}>{t('formula.detail.useSpectrumUnit')}</Button>
              )}
              {expressionIssue && <small className="eq-danger" id={`${id}-step-expression-helper-text`}>{expressionIssue}
                {start != null && end != null && <code className="equation-error-span" aria-hidden="true">
                  {step.expression.slice(0, start)}<mark>{step.expression.slice(start, end) || ' '}</mark>{step.expression.slice(end)}
                </code>}
              </small>}
            </>}
            {displayedIssues.filter(issue => {
              if (issue.stepNumber != null && issue.stepNumber !== index + 1) return false;
              if (issue.stepNumber != null) return !['name', 'expression', 'unit'].includes(issue.field ?? '');
              return issue.variableRow == null || issue.variableRow === 1 || !['name', 'unit'].includes(issue.field ?? '');
            }).map((issue, i) => (
              <Typography key={`${issue.code}-${i}`} variant="body2" color="error.main">
                {issue.variableRow != null ? `${issue.variableRow === 1 ? t('formula.detail.issuePrefixSpectrum') : t('formula.detail.issuePrefixField', { index: issue.variableRow - 1 })}: ` : ''}{issue.message}
              </Typography>
            ))}
            {validation?.formula === formula && !validation.issues && <Alert severity="warning">{t('formula.detail.validationUnavailable')}</Alert>}
          </section>
        </DialogContent>
        <DialogActions className="equation-footer">
          <small className={displayedIssues.length ? 'eq-danger' : undefined}>{displayedIssues.length
            ? t('formula.footer.issueCount', { count: displayedIssues.length })
            : readOnly ? t('formula.footer.readOnly') : checking ? t('formula.footer.checking')
              : currentIssues ? t('formula.footer.valid') : t('formula.footer.serverValidation')}</small>
          <small role="status">{notice}</small>
          <span className="equation-spacer" />
          <Button onClick={close}>{t('formula.footer.close')}</Button>
          {!readOnly && <Button variant="contained" disabled={!dirty} onClick={apply}>{t('formula.footer.apply')}</Button>}
        </DialogActions>
      </Dialog>
      {confirmClose && <Dialog open onClose={() => setConfirmClose(false)} aria-labelledby={`${id}-close`}>
        <DialogTitle id={`${id}-close`}>{t('formula.confirmClose.title')}</DialogTitle>
        <DialogActions>
          <Button onClick={() => setConfirmClose(false)}>{t('formula.confirmClose.keepEditing')}</Button>
          <Button color="error" onClick={onClose}>{t('formula.confirmClose.discard')}</Button>
          <Button variant="contained" onClick={apply}>{t('formula.confirmClose.apply')}</Button>
        </DialogActions>
      </Dialog>}
    </>
  );
}
