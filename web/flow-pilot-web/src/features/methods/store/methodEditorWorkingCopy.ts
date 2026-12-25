import { i18n } from '../../../shared/i18n';
import { parseNumberDraft } from '../../../shared/ui/inputs/numberDraft';
import { isControlledMethod } from '../domain/methodLifecycle';
import { changeSamplerRows, samplerLayout } from '../domain/methodAutoSampler';
import { assignSampleCells } from '../domain/methodAccessories';
import { dissolvedSolidUnit, EMPTY_SAMPLE_TEMPLATE, isDerivedPreparation, isQuant, planSampleReplicates, sampleConcentrationVisible, sampleFactorVisible, supportsDilutionPreparation, type SampleColumn, type SamplePreparationMode, type SampleRow, type SampleTableFormatSettings, type SampleTemplate } from '../domain/methodSampleTemplate';
import { reconcileSampleTableDisplay, type SampleTableDisplay } from '../domain/sampleTableDisplay';
import type { ChainKey, ProcessingConfiguration } from '../processing/processingChains';
import { sameEquationCondition, sameEquationResult } from '../processing/equationFormatting';
import {
  emptyEquationOperands,
  firstEquationOperandIssue,
  maxMethodEquationOperands,
  maxMethodFormulaLength,
  sameEquationOperands,
} from '../processing/equationOperandCompletion';
import type { MethodValidationResult } from '../api/methodContractTypes';
import { firstEquationNameIssue } from './methodEditorDraft';
import {
  historyLimit,
  isEnergyMode,
  isUnsavedMethod,
  type DraftDestination,
  type EquationTextChange,
  type EquationTextDraft,
  type MethodFormFields,
} from './methodEditorTypes';
import { isStagedPreparedClone } from './methodEditorCopy';
import type { MethodEditorStore } from './methodEditorStore';

function parseStrictFiniteNumber(raw: string): number | null {
  return parseNumberDraft(raw, { allowScientificNotation: true }).status === 'valid' ? Number(raw) : null;
}

export interface WorkingCopyContext {
  store: MethodEditorStore;
  getMethodId: () => string;
  hasPendingFirstSave: () => boolean;
  clearBlockedLocalSave: () => void;
  setBlockedLocalSave: (value: MethodValidationResult | undefined) => void;
  notifyMeta: () => void;
}

export function createMethodEditorWorkingCopy(ctx: WorkingCopyContext) {
  const { store, notifyMeta } = ctx;
  let inlineEdit: { commit: () => void } | undefined;
  let saveAsAction: (() => void) | undefined;
  let equationEditorVisible = false;

  // Separate Apply/Cancel workspaces never register here.
  function registerPendingEdit(commit: () => void) {
    const registration = { commit };
    inlineEdit = registration;
    return () => {
      if (inlineEdit === registration) inlineEdit = undefined;
    };
  }

  function registerSaveAsAction(action: () => void) {
    saveAsAction = action;
    return () => {
      if (saveAsAction === action) saveAsAction = undefined;
    };
  }

  function commitPendingEdit(): undefined {
    inlineEdit?.commit();
    return undefined;
  }

  function changeWorkingCopy(
    fields: MethodFormFields,
    undoStack: readonly MethodFormFields[],
    redoStack: readonly MethodFormFields[],
    notice = '',
    finishFormula = false,
  ) {
    store.setState((prev) => ({
      fields,
      ...(finishFormula ? { equationText: null } : {}),
      undoStack,
      redoStack,
      editSeq: prev.editSeq + 1,
      currentValidation: null,
      scanPreview: null,
      fieldErrors: {},
      actionError: '',
      actionNotice: notice,
      conflictActionError: '',
    }));
    notifyMeta();
  }

  function applyWorkingFields(patch: Partial<MethodFormFields>, notice?: string, finishFormula = false) {
    const state = store.getState();
    if (state.loadState !== 'ready' || state.busy === 'reload' || isControlledMethod(state.detail) || state.detail?.archivedAtUtc) return;
    const keys = (Object.keys(patch) as (keyof MethodFormFields)[]).filter(key => !Object.is(state.fields[key], patch[key]));
    if (keys.length === 0 || (isStagedPreparedClone(state.detail) && keys.some(key => key !== 'name' && key !== 'description'))) return;
    changeWorkingCopy({ ...state.fields, ...patch }, [...state.undoStack.slice(-(historyLimit - 1)), state.fields], [], notice, finishFormula);
  }

  function applyFields(patch: Partial<MethodFormFields>, notice?: string) {
    applyWorkingFields(patch, notice);
  }

  function setField<K extends keyof MethodFormFields>(key: K, value: MethodFormFields[K]) {
    const state = store.getState();
    if (state.loadState !== 'ready') return;
    const nextFields: MethodFormFields = { ...state.fields, [key]: value };
    if (key === 'sampleTemplate') {
      const profile = state.detail?.configuration.instrumentModel === state.capabilities?.targetModel
        ? state.capabilities : state.referenceProfile;
      nextFields.sampleTemplate = assignSampleCells(nextFields.sampleTemplate,
        nextFields.accessories?.linearCellChanger, 'added', state.fields.sampleTemplate);
      nextFields.sampleTemplate = changeSamplerRows(nextFields.sampleTemplate,
        samplerLayout(nextFields.accessories?.legacyAutoSampler, profile?.referenceAutoSampler), 'added', state.fields.sampleTemplate).template;
    }
    if (key === 'measurementMode' && isEnergyMode(nextFields.measurementMode)) {
      nextFields.use100Baseline = false;
      nextFields.use0Baseline = false;
    }
    if (
      state.detail?.configuration.methodType !== 'Scan' &&
      (key === 'measurementMode' || key === 'slitBandwidthNm' || key === 'uvLampEnabled' ||
        key === 'visibleLampEnabled' || key === 'lampSwitchWavelengthInput')
    ) {
      nextFields.opticsActive = true;
    }
    if (state.detail?.configuration.methodType === 'ThermalDenaturation' && key === 'wavelengthRows') {
      const rows = nextFields.wavelengthRows ?? [];
      nextFields.thermalWavelengthInput = rows[0]?.input ?? '';
      if (rows.length > 1 || state.fields.thermalWavelengthsActive) {
        nextFields.thermalWavelengthsActive = true;
      }
    }
    let intervalAdjustment = '';
    if (key === 'scanSpeedCode') {
      const speed = state.referenceProfile?.speeds.find((option) => option.speedNmPerMin === nextFields.scanSpeedCode);
      const interval = parseStrictFiniteNumber(nextFields.intervalInput);
      if (speed && interval !== null &&
          !(speed.intervalsNm?.includes(interval) ?? (interval >= speed.minIntervalNm && interval <= speed.maxIntervalNm))) {
        nextFields.intervalInput = String(speed.minIntervalNm);
        intervalAdjustment = i18n.t('methods:store.intervalAdjusted', { from: interval, to: speed.minIntervalNm });
      }
    }
    applyFields(nextFields, intervalAdjustment);
  }

  function openFormatTable(issue?: { columnId: string; editSeq: number }): boolean {
    commitPendingEdit();
    const state = store.getState();
    if (state.loadState !== 'ready' || state.busy !== null || state.formatTable || state.equationText ||
        isControlledMethod(state.detail) || state.detail?.archivedAtUtc || isStagedPreparedClone(state.detail) || (issue && issue.editSeq !== state.editSeq)) return false;
    store.setState({ formatTable: { base: state.fields.sampleTemplate, dirty: false, initialColumnId: issue?.columnId } });
    return true;
  }

  function setFormatTableDirty(dirty: boolean) {
    const { formatTable } = store.getState();
    if (formatTable && formatTable.dirty !== dirty)
      store.setState({ formatTable: { ...formatTable, dirty, notice: undefined } });
  }

  function finishFormatTable(
    display?: SampleTableDisplay,
    preparationMode?: SamplePreparationMode,
    replicates?: number,
    templatePatch?: {
      columns?: SampleColumn[];
      rows?: SampleRow[];
      formatSettings?: SampleTableFormatSettings;
      preparationMode?: string;
    },
  ): boolean {
    const state = store.getState();
    const applying = display !== undefined || preparationMode !== undefined || replicates !== undefined || templatePatch !== undefined;
    if (!state.formatTable || (applying && (state.busy !== null || !state.formatTable.dirty ||
        state.formatTable.base !== state.fields.sampleTemplate))) return false;
    if (preparationMode) {
      const detail = state.detail;
      const unit = state.fields.scanningQuant?.concentrationUnit ?? state.fields.wavelengthQuant?.quant?.concentrationUnit;
      if (!detail || !isQuant(detail.configuration.methodType) ||
          (isUnsavedMethod(detail) && detail.origin) || state.capabilities?.quantDissolvedSolidPreparationVersion !== 1 ||
          (isDerivedPreparation(preparationMode) && unit !== dissolvedSolidUnit) ||
          (preparationMode === 'DissolvedAndDilution' && !supportsDilutionPreparation(state.capabilities))) return false;
    }
    if (templatePatch?.preparationMode !== undefined) {
      const detail = state.detail;
      if (!detail || detail.archivedAtUtc) return false;
      const allowed = detail.configuration.methodType === 'TimeDrive'
        ? ['None', 'Dilution', 'SubstrateConcentration']
        : ['None', 'Factor', 'Dilution', 'DissolvedSolid', 'DissolvedAndDilution'];
      if (!isQuant(detail.configuration.methodType) && !allowed.includes(templatePatch.preparationMode)) return false;
    }
    const baseTemplate = state.fields.sampleTemplate ?? EMPTY_SAMPLE_TEMPLATE;
    const resizedTemplate = templatePatch?.rows !== undefined
      ? {
          ...baseTemplate,
          rows: templatePatch.rows,
          ...(replicates === undefined ? {} : { replicatesPerSample: replicates }),
        }
      : replicates === undefined ? baseTemplate : state.detail && !state.detail.archivedAtUtc && !preparationMode
        ? planSampleReplicates(baseTemplate, replicates, state.detail.configuration.methodType)?.apply() : null;
    if (!resizedTemplate) return false;
    store.setState({ formatTable: null });
    if (applying) {
      const combined: SampleTemplate = {
        ...resizedTemplate,
        ...(templatePatch?.columns === undefined ? {} : { columns: templatePatch.columns }),
        ...(templatePatch?.formatSettings === undefined ? {} : { formatSettings: templatePatch.formatSettings }),
        ...(display === undefined ? {} : { display }),
        ...(preparationMode !== undefined
          ? { preparationMode }
          : templatePatch?.preparationMode !== undefined
            ? { preparationMode: templatePatch.preparationMode }
            : {}),
      };
      const methodType = state.detail?.configuration.methodType;
      const reconcile = templatePatch?.columns !== undefined || combined.preparationMode !== baseTemplate.preparationMode;
      applyFields({ sampleTemplate: reconcile && methodType ? reconcileSampleTableDisplay(combined, {
        allowConcentration: sampleConcentrationVisible(methodType, combined.preparationMode),
        hasFactor: sampleFactorVisible(methodType, combined.preparationMode),
      }) : combined });
    }
    return true;
  }

  function beginEquationText(chain: ChainKey, stepId: string) {
    const state = store.getState();
    const configuration = state.fields.processing;
    if (!equationEditorVisible || state.loadState !== 'ready' || state.busy !== null || state.formatTable || state.equationText ||
        !state.detail || isControlledMethod(state.detail) || state.detail.archivedAtUtc || !configuration || state.conflictDialogOpen) return;
    const matches = configuration[chain].filter(({ id }) => id === stepId);
    const step = matches[0];
    if (matches.length !== 1 || step.type !== 'Equation') return;
    const originalText = step.equation?.text ?? '';
    store.setState({ equationText: {
      chain, step, configuration, methodId: state.methodId, editSeq: state.editSeq,
      draftVersion: state.detail.draftVersion, processingRevision: state.detail.processingRevision,
      name: step.name ?? '', variableName: step.parameters.variableName ?? '',
      originalText, text: originalText, operands: step.equation?.operands ?? emptyEquationOperands,
      equationResult: step.equation?.equationResult ?? undefined,
      condition: step.equation?.condition ?? undefined,
      visible: true,
    } });
  }

  function setEquationTextVisible(visible: boolean) {
    equationEditorVisible = visible;
    const { equationText } = store.getState();
    if (equationText && equationText.visible !== visible)
      store.setState({ equationText: { ...equationText, visible } });
  }

  function invalidateEquationText() {
    const { equationText } = store.getState();
    if (equationText && !equationText.stale) store.setState({ equationText: { ...equationText, stale: true } });
  }

  function stageEquationText(expected: EquationTextDraft, {
    name = expected.name,
    variableName = expected.variableName,
    text = expected.text,
    operands = expected.operands,
    equationResult = expected.equationResult,
    condition = expected.condition,
  }: EquationTextChange) {
    if (store.getState().equationText !== expected || !expected.visible || expected.stale ||
        (name === expected.name && variableName === expected.variableName && text === expected.text &&
          operands === expected.operands && equationResult === expected.equationResult && condition === expected.condition) ||
        operands.length > maxMethodEquationOperands) return;
    store.setState({ equationText: { ...expected, name, variableName, text, operands, equationResult, condition,
      nameIssue: undefined, notice: undefined, operandIssue: undefined } });
  }

  function finishEquationText(expected: EquationTextDraft, apply: boolean) {
    const state = store.getState();
    if (state.equationText !== expected || !expected.visible) return;
    if (!apply) {
      store.setState({ equationText: null });
      return;
    }
    if (expected.stale || state.loadState !== 'ready' || state.busy !== null || state.methodId !== expected.methodId ||
        !state.detail || isControlledMethod(state.detail) || state.detail.archivedAtUtc || state.detail.draftVersion !== expected.draftVersion ||
        state.detail.processingRevision !== expected.processingRevision || state.editSeq !== expected.editSeq ||
        state.fields.processing !== expected.configuration) {
      invalidateEquationText();
      return;
    }
    const { chain, step, configuration, name, variableName, text, operands, equationResult, condition } = expected;
    const originalOperands = step.equation?.operands ?? emptyEquationOperands;
    const nameChanged = name !== step.name;
    const variableChanged = variableName !== (step.parameters.variableName ?? '');
    const textChanged = text !== expected.originalText;
    const inputsChanged = !sameEquationOperands(operands, originalOperands);
    const resultChanged = !sameEquationResult(equationResult, step.equation?.equationResult);
    const conditionChanged = !sameEquationCondition(condition, step.equation?.condition);
    if (!nameChanged && !variableChanged && !textChanged && !inputsChanged && !resultChanged && !conditionChanged) {
      store.setState({ equationText: null });
      return;
    }
    // Only validate and serialize edited fields. Older names or absent formula definitions can round-trip unchanged.
    const nameIssue = nameChanged || variableChanged ? firstEquationNameIssue(expected, nameChanged, variableChanged) : undefined;
    if (nameIssue) {
      store.setState({ equationText: { ...expected, nameIssue, notice: undefined, operandIssue: undefined } });
      return;
    }
    if (textChanged && (text.length > maxMethodFormulaLength || text.includes('\0'))) {
      store.setState({ equationText: { ...expected, notice: 'Formula accepts at most 512 characters and cannot contain a NUL character.' } });
      return;
    }
    const operandIssue = inputsChanged ? firstEquationOperandIssue(operands) : undefined;
    if (operandIssue) {
      store.setState({ equationText: { ...expected, operandIssue, notice: undefined } });
      return;
    }
    const nextEquation = textChanged || inputsChanged || resultChanged || conditionChanged ? {
      kind: step.equation?.kind ?? 'Formula',
      text,
      operands: inputsChanged ? operands : originalOperands,
      ...(equationResult ? { equationResult } : {}),
      ...(condition ? { condition } : {}),
    } : step.equation;
    const nextStep = {
      ...step, name,
      ...(variableChanged ? { parameters: { ...step.parameters, variableName } } : {}),
      ...(nextEquation ? { equation: nextEquation } : {}),
    };
    const updatedProcessing: ProcessingConfiguration = {
      ...configuration,
      [chain]: configuration[chain].map((item) => item === step ? nextStep : item),
    };
    applyWorkingFields({ processing: updatedProcessing }, undefined, true);
  }

  function guardStagedEditors(): boolean {
    const { equationText } = store.getState();
    if (equationText) {
      if (equationText.notice !== 'Apply or cancel the separate Formula edit before running a method command.')
        store.setState({ equationText: { ...equationText, notice: 'Apply or cancel the separate Formula edit before running a method command.' } });
      return false;
    }

    const { formatTable } = store.getState();
    if (!formatTable) return true;
    store.setState({ formatTable: { ...formatTable, notice: i18n.t('methods:store.guardFormatTable') } });
    return false;
  }

  function undo() {
    if (!guardStagedEditors()) return;
    commitPendingEdit();
    const state = store.getState();
    if (isControlledMethod(state.detail) || state.detail?.archivedAtUtc) return;
    const previous = state.undoStack.at(-1);
    if (!previous || state.loadState !== 'ready' || state.busy === 'reload') return;
    changeWorkingCopy(previous, state.undoStack.slice(0, -1), [...state.redoStack, state.fields]);
  }

  function redo() {
    if (!guardStagedEditors()) return;
    commitPendingEdit();
    const state = store.getState();
    if (isControlledMethod(state.detail) || state.detail?.archivedAtUtc) return;
    const next = state.redoStack.at(-1);
    if (!next || state.loadState !== 'ready' || state.busy === 'reload') return;
    changeWorkingCopy(next, [...state.undoStack, state.fields], state.redoStack.slice(0, -1));
  }

  function setFirstSaveDestination(destination: DraftDestination): boolean {
    const { busy, firstSaveRecovery, equationText } = store.getState();
    if (ctx.getMethodId() || equationText || busy !== null || ctx.hasPendingFirstSave() || firstSaveRecovery?.kind === 'clone-source') return false;
    store.setState({ firstSaveDestination: destination, firstSaveRecovery: null, actionError: '' });
    return true;
  }

  return {
    registerPendingEdit,
    registerSaveAsAction,
    commitPendingEdit,
    getSaveAsAction: () => saveAsAction,
    resetSessionRefs: () => {
      inlineEdit = undefined;
      saveAsAction = undefined;
      equationEditorVisible = false;
    },
    setField,
    applyFields,
    applyWorkingFields,
    setFirstSaveDestination,
    openFormatTable,
    setFormatTableDirty,
    finishFormatTable,
    beginEquationText,
    setEquationTextVisible,
    invalidateEquationText,
    stageEquationText,
    finishEquationText,
    guardStagedEditors,
    undo,
    redo,
  };
}

export type MethodEditorWorkingCopy = ReturnType<typeof createMethodEditorWorkingCopy>;
