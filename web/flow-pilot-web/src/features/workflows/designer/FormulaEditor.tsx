import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import {
  Alert, Box, Button, Checkbox, Dialog, DialogActions, DialogContent, DialogTitle, FormControlLabel,
  List, ListItemButton, ListItemText, MenuItem, Stack, TextField, Typography,
} from '@mui/material';
import { typography } from '../../../shared/tokens/designTokens';
import {
  activeFunction, availableVariables, bracketEdit, completions, formulaFunctions, formulaName, nextName,
  plannedFunctions, renameReferences, sampleCoordinate, singleYVal,
  type Equation, type Formula, type FormulaSpectrum, type TextRange,
} from './formulaEditing';
import type { WorkflowIssue } from './workflowClient';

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
  const expression = useRef<HTMLInputElement>(null);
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
    : [...formulaIssues, { code: 'ResultRequired', message: '至少将一个步骤登记为结果。', field: 'registerResult' }];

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

  function focusIssue() {
    if (!location) return;
    const field = location.field;
    const target = location.variableRow != null
      ? field === 'binding' ? 'spectrum-binding'
        : location.variableRow === 1 ? 'spectrum-name' : `variable-${location.variableRow - 2}-${field === 'unit' ? 'unit' : 'name'}`
      : location.stepNumber != null ? `step-${field ?? 'expression'}` : undefined;
    const input = target ? window.document.getElementById(`${id}-${target}`) : null;
    if (!input || !content.current?.contains(input)) return;
    input.focus();
    if (field === 'expression' && location.start != null && input instanceof HTMLInputElement) {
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
    if (count) setNotice(`已同步更新 ${count} 处引用。`);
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
    const tokens = coordinate.split(/[,，]/).map(value => value.trim());
    const points = tokens.map(value => sampleCoordinate(value, spectrum));
    const invalid = tokens.filter((_, i) => points[i] === undefined);
    if (invalid.length || (helper === 'point' && points.length !== 1)) {
      setHelperError({ field: 'coordinate', message: !spectrum?.unit ? '请先绑定已发布的采集方法。'
        : invalid.length ? `不是采样点：${invalid.map(value => value || '（空）').join('、')}` : '请输入一个采样位置。' });
      coordinateInput.current?.focus();
      return;
    }
    if (helper === 'point') {
      insert(`YVal(${explicitSpectrum ? `[${spectrumName}], ` : ''}${points[0]})`);
    } else {
      if (!formulaName.test(prefix)) {
        setHelperError({ field: 'prefix', message: '前缀须以字母或下划线开头，仅含字母、数字和下划线。' });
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
      setNotice(`已新增 ${additions.length} 步${skipped.length ? `；已跳过 ${skipped.join('、')}` : ''}。`);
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
  const columns = { minWidth: 0, p: 1.5, borderColor: 'divider' };

  return (
    <>
      <Dialog open fullWidth maxWidth="xl" aria-labelledby={`${id}-title`} onClose={close}
        onKeyDown={historyKey} slotProps={{ transition: { onEntered: focusIssue } }}>
        <DialogTitle id={`${id}-title`}>{readOnly ? '查看处理步骤' : '编辑处理步骤'} · {title}</DialogTitle>
        <DialogContent ref={content} dividers sx={{ p: 0 }}>
          <Box sx={{ display: 'grid', gridTemplateColumns: { xs: 'minmax(0, 1fr)', md: 'minmax(0, 1fr) minmax(0, 1fr) minmax(0, 1.5fr)' } }}>
            <Stack component="section" aria-label="变量" spacing={1} sx={columns}>
              <Typography component="h3" variant="subtitle2">可用变量</Typography>
              <List dense disablePadding id={`${id}-spectrum-binding`} tabIndex={-1}>
                {availableVariables(formula, index).map(({ name, detail, available }, i) => (
                  <ListItemButton key={i} id={i === 0 ? `${id}-spectrum-name` : undefined}
                    component="button" disabled={readOnly || !available || !step || !formulaName.test(name)}
                    onMouseDown={event => event.preventDefault()} onClick={() => insert(`[${name}]`)} sx={{ width: '100%', overflowWrap: 'anywhere' }}>
                    <ListItemText primary={`[${name}]`} secondary={available ? detail : `${detail}（不可在此引用）`} />
                  </ListItemButton>
                ))}
              </List>
              <Typography component="h3" variant="subtitle2">预定义数值变量</Typography>
              {(!readOnly || formula.numericVariables.length > 0) && (
                <Typography variant="caption" color="text.secondary">制样确认时从同名样品行字段录入。</Typography>
              )}
              {formula.numericVariables.map((variable, row) => (
                <Stack key={row} spacing={0.5} sx={{ borderTop: 1, borderColor: 'divider', pt: 1 }}>
                  <TextField size="small" label="样品行字段名" id={`${id}-variable-${row}-name`} value={variable.name}
                    error={!!messageForVariable(row, 'name')} helperText={messageForVariable(row, 'name')}
                    slotProps={{ input: { readOnly } }} onBlur={sealGroup}
                    onChange={event => changeName(variable.name, event.target.value, 'variable', row)} />
                  <TextField size="small" label="字段单位" id={`${id}-variable-${row}-unit`} value={variable.unit ?? ''}
                    error={!!messageForVariable(row, 'unit')} helperText={messageForVariable(row, 'unit')}
                    slotProps={{ input: { readOnly } }} onBlur={sealGroup}
                    onChange={event => commit({ ...formula, numericVariables: formula.numericVariables.map((item, i) =>
                      i === row ? { ...item, unit: event.target.value || null } : item) }, `variable-${row}-unit`)} />
                  {!readOnly && <Button size="small" color="error" onClick={() => commit({
                    ...formula, numericVariables: formula.numericVariables.filter((_, i) => i !== row),
                  })}>删除字段 {row + 1}</Button>}
                </Stack>
              ))}
              {!readOnly && <Button size="small" onClick={() => commit({ ...formula,
                numericVariables: [...formula.numericVariables, { name: nextName(formula, 'Input'), type: 'number', unit: null }],
              })}>添加数值变量</Button>}
            </Stack>
            <Stack component="section" aria-label="有序步骤" spacing={1} sx={{ ...columns, borderInlineStart: { md: 1 }, borderTop: { xs: 1, md: 0 }, borderColor: 'divider' }}>
              <Typography component="h3" variant="subtitle2">步骤</Typography>
              {!readOnly && (
                <Box role="toolbar" aria-label="步骤命令" sx={{ display: 'flex', flexWrap: 'wrap', gap: 0.5 }}>
                  <Button size="small" disabled={!history.previous.length} onClick={() => travel('previous')}>撤销</Button>
                  <Button size="small" disabled={!history.next.length} onClick={() => travel('next')}>重做</Button>
                  <Button size="small" onClick={() => setSteps([...formula.steps, {
                    name: nextName(formula, `Step${formula.steps.length + 1}`), expression: '', unit: null, registerResult: false,
                  }], formula.steps.length)}>新步骤</Button>
                  <Button size="small" onClick={() => openHelper('batch')}>读取光谱值…</Button>
                  <Button size="small" disabled={!step || index === 0} onClick={() => move(-1)}>上移</Button>
                  <Button size="small" disabled={!step || index >= formula.steps.length - 1} onClick={() => move(1)}>下移</Button>
                  <Button size="small" disabled={!step} onClick={() => step && setSteps([
                    ...formula.steps.slice(0, index + 1), { ...step, name: nextName(formula, `${step.name}_Copy`) }, ...formula.steps.slice(index + 1),
                  ], index + 1)}>复制</Button>
                  <Button size="small" color="error" disabled={!step} onClick={() =>
                    setSteps(formula.steps.filter((_, i) => i !== index), Math.max(0, Math.min(index, formula.steps.length - 2)))}>删除</Button>
                </Box>
              )}
              <List dense disablePadding>
                {formula.steps.map((item, i) => (
                  <ListItemButton key={i} component="button" selected={i === index} aria-current={i === index ? 'step' : undefined}
                    onClick={() => select(i)} sx={{ width: '100%', overflowWrap: 'anywhere' }}>
                    <ListItemText primary={`${i + 1}. ${item.name || '未命名'}`}
                      secondary={[item.expression, item.unit, item.registerResult ? '结果' : ''].filter(Boolean).join(' · ')} />
                  </ListItemButton>
                ))}
              </List>
              {formula.steps.length === 0 && <Typography color="text.secondary" variant="body2">无步骤</Typography>}
            </Stack>
            <Stack component="section" aria-label="步骤详情" spacing={1} sx={{ ...columns, borderInlineStart: { md: 1 }, borderTop: { xs: 1, md: 0 }, borderColor: 'divider' }}>
              <Typography component="h3" variant="subtitle2">步骤详情{step ? ` · 第 ${index + 1} 步` : ''}</Typography>
              {helper && !readOnly && (
                <Stack component="form" aria-label={helper === 'batch' ? '读取光谱值' : 'YVal 取值'} spacing={1}
                  onSubmit={event => { event.preventDefault(); applyHelper(); }}
                  sx={{ p: 1, border: 1, borderColor: 'divider', bgcolor: 'action.hover' }}>
                  <TextField autoFocus size="small" label={helper === 'batch' ? '采样位置列表' : '采样位置'}
                    inputRef={coordinateInput} value={coordinate} error={helperError?.field === 'coordinate'}
                    helperText={helperError?.field === 'coordinate' ? helperError.message : undefined}
                    onChange={event => { setCoordinate(event.target.value); setHelperError(undefined); }} />
                  {helper === 'batch' ? <TextField size="small" label="变量名前缀" value={prefix}
                    inputRef={prefixInput} error={helperError?.field === 'prefix'}
                    helperText={helperError?.field === 'prefix' ? helperError.message : undefined}
                    onChange={event => { setPrefix(event.target.value); setHelperError(undefined); }} />
                    : <TextField size="small" select label="取值光谱" value={explicitSpectrum ? 'explicit' : 'default'}
                      onChange={event => setExplicitSpectrum(event.target.value === 'explicit')}>
                      <MenuItem value="default">默认 [{spectrumName}]</MenuItem>
                      <MenuItem value="explicit">显式 [{spectrumName}]</MenuItem>
                    </TextField>}
                  <Stack direction="row" spacing={1}>
                    <Button type="submit" variant="contained" size="small">{helper === 'batch' ? '生成步骤' : '插入 YVal'}</Button>
                    <Button size="small" onClick={() => setHelper(undefined)}>取消取值</Button>
                  </Stack>
                </Stack>
              )}
              {step && (
                <>
                  <TextField size="small" label="输出变量名" id={`${id}-step-name`} value={step.name}
                    error={!!messageForStep('name')} helperText={messageForStep('name')}
                    slotProps={{ input: { readOnly } }} onBlur={sealGroup}
                    onChange={event => changeName(step.name, event.target.value, 'step', index)} />
                  <Typography variant="body2" color="text.secondary">输出类型：数值</Typography>
                  {!readOnly && <Box sx={{ display: 'flex', alignItems: 'center', flexWrap: 'wrap', gap: 0.5 }}>
                    <Button size="small" onMouseDown={event => event.preventDefault()} onClick={() => openHelper('point')}>YVal 取值…</Button>
                    {['+', '-', '*', '/', '(', ')'].map(token => (
                      <Button key={token} size="small" aria-label={`插入 ${token}`} sx={{ minWidth: 0 }}
                        onMouseDown={event => event.preventDefault()} onClick={() => operator(token)}>{token}</Button>
                    ))}
                    <TextField size="small" select label="插入函数" value="" sx={{ minWidth: '9rem' }}
                      onChange={event => insert(`${event.target.value}()`, true)}>
                      <MenuItem value="" disabled>选择函数</MenuItem>
                      {formulaFunctions.map(fn => <MenuItem key={fn.name} value={fn.name}>{fn.signature}</MenuItem>)}
                      {plannedFunctions.map(fn => <MenuItem key={fn} value={fn} disabled>{fn}（阶段 2）</MenuItem>)}
                    </TextField>
                  </Box>}
                  <TextField size="small" label="表达式" id={`${id}-step-expression`} inputRef={expression} value={step.expression}
                    error={!!expressionIssue} helperText={expressionIssue}
                    onKeyDown={expressionKey}
                    onChange={event => {
                      replaceStep({ expression: event.target.value }, `step-${index}-expression`);
                      setRange(inputRange());
                      setCompleting(!('isComposing' in event.nativeEvent && event.nativeEvent.isComposing));
                      setChoice(0);
                    }}
                    onBlur={() => { sealGroup(); setCompleting(false); }}
                    slotProps={{ input: { readOnly, sx: typography.code }, htmlInput: {
                      role: readOnly ? undefined : 'combobox',
                      'aria-expanded': readOnly ? undefined : choices.length > 0,
                      'aria-autocomplete': readOnly ? undefined : 'list',
                      'aria-controls': choices.length ? `${id}-choices` : undefined,
                      'aria-activedescendant': choices.length ? `${id}-choice-${suggestion}` : undefined,
                      'aria-describedby': [expressionIssue && `${id}-step-expression-helper-text`, signature && `${id}-signature`].filter(Boolean).join(' ') || undefined,
                      onSelect: () => setRange(inputRange()),
                    } }} />
                  {choices.length > 0 && <List id={`${id}-choices`} role="listbox" aria-label="表达式补全" dense disablePadding
                    sx={{ maxHeight: '12rem', overflowY: 'auto', bgcolor: 'action.hover' }}>
                    {choices.map((item, i) => <ListItemButton key={`${item.label}-${i}`} id={`${id}-choice-${i}`} role="option"
                      aria-selected={i === suggestion} selected={i === suggestion} tabIndex={-1}
                      onMouseDown={event => event.preventDefault()} onClick={() => replace(item)}>{item.label}</ListItemButton>)}
                  </List>}
                  {signature && <Typography id={`${id}-signature`} variant="caption">{signature.signature} · {signature.description}</Typography>}
                  <TextField size="small" label="单位" id={`${id}-step-unit`} value={step.unit ?? ''}
                    error={!!messageForStep('unit')} helperText={messageForStep('unit')}
                    slotProps={{ input: { readOnly } }} onBlur={sealGroup}
                    onChange={event => replaceStep({ unit: event.target.value || null }, `step-${index}-unit`)} />
                  {!readOnly && !step.unit?.trim() && spectrum?.unit && singleYVal(step.expression) && (
                    <Button size="small" onClick={() => replaceStep({ unit: spectrum.unit })}>使用光谱纵坐标单位</Button>
                  )}
                  {readOnly ? <Typography variant="body2">{step.registerResult ? '登记为结果' : '中间变量'}</Typography>
                    : <FormControlLabel label="登记为结果" control={<Checkbox id={`${id}-step-registerResult`} checked={step.registerResult}
                      onChange={event => replaceStep({ registerResult: event.target.checked })} />} />}
                </>
              )}
              {displayedIssues.filter(issue => {
                if (issue.stepNumber != null && issue.stepNumber !== index + 1) return false;
                if (issue.stepNumber != null) return !['name', 'expression', 'unit'].includes(issue.field ?? '');
                return issue.variableRow == null || issue.variableRow === 1 || !['name', 'unit'].includes(issue.field ?? '');
              }).map((issue, i) => (
                <Typography key={`${issue.code}-${i}`} variant="body2" color="error.main">
                  {issue.variableRow != null ? `${issue.variableRow === 1 ? '光谱' : `字段 ${issue.variableRow - 1}`}：` : ''}{issue.message}
                </Typography>
              ))}
              {validation?.formula === formula && !validation.issues && <Alert severity="warning">无法校验工作副本。</Alert>}
              <Typography variant="caption" role="status">{notice}</Typography>
            </Stack>
          </Box>
        </DialogContent>
        <DialogActions>
          <Button onClick={close}>关闭</Button>
          {!readOnly && <Button variant="contained" disabled={!dirty} onClick={apply}>应用到草稿</Button>}
        </DialogActions>
      </Dialog>
      {confirmClose && <Dialog open onClose={() => setConfirmClose(false)} aria-labelledby={`${id}-close`}>
        <DialogTitle id={`${id}-close`}>处理步骤有未应用的修改</DialogTitle>
        <DialogActions>
          <Button onClick={() => setConfirmClose(false)}>继续编辑</Button>
          <Button color="error" onClick={onClose}>放弃修改</Button>
          <Button variant="contained" onClick={apply}>应用到草稿</Button>
        </DialogActions>
      </Dialog>}
    </>
  );
}
