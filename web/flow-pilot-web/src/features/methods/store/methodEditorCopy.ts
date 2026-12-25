import { i18n } from '../../../shared/i18n';
import { calibrationFields, copyEditedCalibrationStandards, copyPreparedCalibrationModel, exactCalibrationNumber } from '../domain/calibrationDraft';
import { preparedCalibrationSettingsPatch, preparedScanSettingsPatch, preparedWaveAnalysisPatch } from '../domain/preparedCopySettings';
import { parseScanningQuant, type ScanningQuantConfiguration } from '../domain/scanningQuantDraft';
import { normalizeWavelengthDecimal, readWavelengthDraft } from '../domain/wavelengthProgram';
import { parseWavelengthQuant, type WavelengthQuantConfiguration } from '../domain/wavelengthQuantDraft';
import {
  dissolvedSolidUnit,
  hasSamplePreparation,
  isCleanManualConcentration,
  isDerivedPreparation,
  isManualDormantConcentration,
  requiresDilutionPreparation,
  samplePreparationCopyUnavailable,
  supportsDilutionPreparation,
  type SampleRow,
  type SampleTemplate,
} from '../domain/methodSampleTemplate';
import { consistentAutoSamplerProjection } from '../domain/methodAutoSampler';
import { consistentPeltierProjection } from '../domain/methodTemperature';
import type {
  CreateMethodPayload,
  Lambda35PeakCapabilities,
  WavelengthScanMethodDetail,
} from '../api/methodContractTypes';
import {
  isNewMethodModel,
  UnsupportedMethodEditorError,
  type EditableMethodConfiguration,
  type EditableMethodDetail,
  type MethodEditorState,
  type MethodFormFields,
} from './methodEditorTypes';
import { fieldsFromDetail, hasSipperPrecision, readEditableDetail } from './methodEditorDraft';

function manualConcentrationCopyTemplate(configuration: EditableMethodConfiguration) {
  const { sampleTemplate, processing, accessories } = configuration;
  return (configuration.methodType === 'ScanningQuant' || configuration.methodType === 'WavelengthQuant') &&
    configuration.instrumentModel === 'Lambda 365+' && sampleTemplate?.preparationMode === 'Concentration' &&
    accessories == null && (processing == null || (Array.isArray(processing.preProcessChain) &&
      !processing.preProcessChain.length && Array.isArray(processing.postProcessChain) && !processing.postProcessChain.length)) &&
    Array.isArray(sampleTemplate.rows) &&
    sampleTemplate.rows.every(row => row != null && row.cell == null && row.targetTemperatureCOverride == null &&
      row.autoSampler == null && row.sipper == null) ? sampleTemplate : undefined;
}

function canCopyManualConcentration(configuration: EditableMethodConfiguration, capabilities: Lambda35PeakCapabilities | null | undefined) {
  return capabilities?.quantManualConcentrationCopyVersion === 1 && capabilities.quantDissolvedSolidPreparationVersion === 1 &&
    isCleanManualConcentration(manualConcentrationCopyTemplate(configuration));
}

function canCopyManualDormantConcentration(configuration: EditableMethodConfiguration, capabilities: Lambda35PeakCapabilities | null | undefined) {
  const template = manualConcentrationCopyTemplate(configuration);
  return capabilities?.quantManualDormantCopyVersion === 1 && capabilities.quantDissolvedSolidPreparationVersion === 1 &&
    isManualDormantConcentration(template) && (!requiresDilutionPreparation(template) || supportsDilutionPreparation(capabilities));
}

function canCloneStagedQuant(configuration: EditableMethodConfiguration, capabilities: Lambda35PeakCapabilities | null | undefined) {
  return canClonePreparedQuant(configuration, capabilities) || canCopyManualDormantConcentration(configuration, capabilities);
}

function canClonePreparedQuant(configuration: EditableMethodConfiguration, capabilities: Lambda35PeakCapabilities | null | undefined) {
  const { sampleTemplate, processing, accessories } = configuration;
  if ((configuration.methodType !== 'ScanningQuant' && configuration.methodType !== 'WavelengthQuant') ||
      configuration.instrumentModel !== 'Lambda 365+' || configuration.quant?.concentrationUnit !== dissolvedSolidUnit ||
      !sampleTemplate || !Array.isArray(sampleTemplate.rows) || accessories != null || (processing != null && (
        !Array.isArray(processing.preProcessChain) || processing.preProcessChain.length !== 0 ||
        !Array.isArray(processing.postProcessChain) || processing.postProcessChain.length !== 0))) return false;
  if (sampleTemplate.preparationMode === 'DissolvedAndDilution')
    return supportsDilutionPreparation(capabilities) && capabilities?.quantDissolvedAndDilutionCloneVersion === 1;
  return sampleTemplate.preparationMode === 'DissolvedSolid' && !requiresDilutionPreparation(sampleTemplate) &&
    capabilities?.quantDissolvedSolidPreparationVersion === 1 && capabilities.quantDissolvedSolidCloneVersion === 1;
}

const getPreparedSampleSaveAsScope = () => i18n.t('methods:store.preparedSaveAsScope');

type PreparedSampleSaveAs = Pick<CreateMethodPayload, 'configuration' | 'scanningQuantDecimalText' | 'wavelengthDecimalText' |
  'preparedCalibrationEdits' | 'preparedQuantEdits' | 'preparedCalibrationModelEdits' | 'preparedWorkingCopySettingsEdits' | 'preparedCalibrationAppends' | 'preparedSampleTextEditsVersion' | 'preparedSampleDisplayEditsVersion' | 'preparedWaveDormantBaselineEditsVersion' | 'preparedWaveDormantAnalyticalEditsVersion'>
  & { preparedCopyVersion?: 4 | 5 | 6 };
const sampleText = ({ sampleId, description, comments }: SampleRow) => ({ sampleId, description, comments });
const sameSampleText = (left: SampleRow, right: SampleRow) =>
  left.sampleId === right.sampleId && left.description === right.description && left.comments === right.comments;
const matchesOrdinarySample = (saved: SampleRow, edited: SampleRow | undefined): edited is SampleRow =>
  saved.type === 'Sample' && edited?.type === 'Sample' && saved.id === edited.id;
type PreparedQuantPatch = Pick<PreparedSampleSaveAs, 'configuration' | 'scanningQuantDecimalText' | 'wavelengthDecimalText' |
  'preparedQuantEdits' | 'preparedWorkingCopySettingsEdits'>;

function preparedQuantPatch(base: ScanningQuantConfiguration | WavelengthQuantConfiguration, detail: EditableMethodDetail,
  fields: MethodFormFields, saved: MethodFormFields, canCopySettings: boolean, canCopyWaveAnalysis: boolean,
  canCopyWaveTransitions: boolean): PreparedQuantPatch | { reason: string } {
  if (base.methodType === 'ScanningQuant') {
    const input = fields.scanningQuant, exact = detail.scanningQuantDecimalText;
    if (!input || !exact || !base.quant) return { reason: getPreparedSampleSaveAsScope() };
    const parsed = parseScanningQuant(base, fields, input);
    const { configuration, decimalText } = parsed;
    if (!configuration?.quant || !decimalText) return { reason: parsed.issues[0]?.message ?? getPreparedSampleSaveAsScope() };
    const editComponentName = input.componentName !== saved.scanningQuant?.componentName &&
      configuration.quant.componentName !== base.quant.componentName;
    const editScanStart = decimalText.startWavelengthNm !== exact.startWavelengthNm;
    const editScanEnd = decimalText.endWavelengthNm !== exact.endWavelengthNm;
    const baseline = { ...base, acquisition: { ...base.acquisition,
      ...(editScanStart ? { startWavelengthNm: configuration.acquisition.startWavelengthNm } : {}),
      ...(editScanEnd ? { endWavelengthNm: configuration.acquisition.endWavelengthNm } : {}) },
    quant: editComponentName ? { ...base.quant, componentName: configuration.quant.componentName } : base.quant };
    const optical = { ...exact, ...(editScanStart ? { startWavelengthNm: decimalText.startWavelengthNm } : {}),
      ...(editScanEnd ? { endWavelengthNm: decimalText.endWavelengthNm } : {}) };
    const extra = canCopySettings && saved.scanningQuant
      ? preparedScanSettingsPatch(baseline, configuration, optical, decimalText, saved.scanningQuant, input) : undefined;
    if (extra && 'reason' in extra) return extra;
    return {
      configuration: extra?.configuration ?? baseline,
      scanningQuantDecimalText: extra?.decimalText ?? optical,
      ...(extra?.intent ? { preparedWorkingCopySettingsEdits: { scan: extra.intent } } : {}),
      ...(editComponentName || editScanStart || editScanEnd
        ? { preparedQuantEdits: { editComponentName, editScanStart, editScanEnd, wavelengthIds: [] } } : {}),
    };
  }

  const rows = fields.wavelengthRows, quant = fields.wavelengthQuant;
  const projected = new Map(detail.wavelengthDecimalText?.map(row => [row.id, row.text]));
  if (!rows || !quant || !base.quant || rows.length !== base.wavelengths.length ||
      rows.some((row, index) => row.id !== base.wavelengths[index]?.id || !projected.has(row.id)))
    return { reason: i18n.t('methods:store.preparedWaveEditScope') };
  const wavelengths = readWavelengthDraft(rows);
  const bound = parseWavelengthQuant(quant, rows);
  if (wavelengths.issues.length || bound.issues.length || !bound.quant)
    return { reason: wavelengths.issues[0]?.message ?? bound.issues[0]?.message ?? getPreparedSampleSaveAsScope() };
  const editComponentName = quant.quant?.componentName !== saved.wavelengthQuant?.quant?.componentName &&
    bound.quant.componentName !== base.quant.componentName;
  const wavelengthIds: string[] = [];
  const wavelengthDecimalText = rows.map(({ id, input }) => {
    const text = normalizeWavelengthDecimal(input)!; // readWavelengthDraft validated every row above.
    if (text !== projected.get(id)) wavelengthIds.push(id);
    return { id, text };
  });
  const editAnalyticalWavelengthId = canCopySettings && bound.analyticalWavelengthId !== base.analyticalWavelengthId;
  const extra = canCopyWaveAnalysis ? preparedWaveAnalysisPatch(base.quant, bound.quant, canCopyWaveTransitions) : undefined;
  if (extra && 'reason' in extra) return extra;
  const settings = extra?.settings ?? base.quant;
  return {
    configuration: { ...base, wavelengths: wavelengths.values,
      ...(editAnalyticalWavelengthId ? { analyticalWavelengthId: bound.analyticalWavelengthId! } : {}),
      quant: editComponentName ? { ...settings, componentName: bound.quant.componentName } : settings },
    wavelengthDecimalText,
    ...(editAnalyticalWavelengthId || extra?.intent ? { preparedWorkingCopySettingsEdits: {
      wavelength: { editAnalyticalWavelengthId, ...(extra?.intent ? { analysis: extra.intent } : {}) },
    } } : {}),
    ...(editComponentName || wavelengthIds.length
      ? { preparedQuantEdits: { editComponentName, editScanStart: false, editScanEnd: false, wavelengthIds } } : {}),
  };
}

function preparedSampleSaveAs(state: MethodEditorState): PreparedSampleSaveAs | { reason: string } | undefined {
  const { detail, fields, capabilities } = state;
  const base = detail?.configuration;
  const template = base?.sampleTemplate;
  const working = fields.sampleTemplate;
  if (!hasSamplePreparation(template) && !hasSamplePreparation(working)) return;
  if (isManualDormantConcentration(template) || isManualDormantConcentration(working)) {
    if (!detail?.methodId || !base || detail.draftVersion < 1 || detail.archivedAtUtc || detail.latestPublishedRevision ||
        detail.revisions.length || state.conflict ||
        !canCopyManualDormantConcentration(base, capabilities))
      return { reason: i18n.t('methods:store.manualDormantOnlyDraft') };
    if (base.methodType !== 'ScanningQuant' && base.methodType !== 'WavelengthQuant') return { reason: samplePreparationCopyUnavailable };
    if (base.methodType === 'ScanningQuant' ? !detail.scanningQuantDecimalText
      : detail.wavelengthDecimalText?.length !== base.wavelengths.length)
      return { reason: i18n.t('methods:store.preparedNeedExactOptics') };

    const savedFields = fieldsFromDetail(detail);
    const { name: _, description: __, calibration: oldCalibration, ...saved } = savedFields;
    const { name: ___, description: ____, calibration: newCalibration, ...current } = fields;
    const unchanged = (left: unknown, right: unknown) => JSON.stringify(left) === JSON.stringify(right);
    const canEditAnalyte = base.methodType === 'WavelengthQuant' && capabilities?.quantManualDormantAnalyteSaveAsVersion === 1;
    const canEditSampleOptics = canEditAnalyte && capabilities?.quantManualDormantSampleOpticsSaveAsVersion === 1;
    const canEditScanSample = base.methodType === 'ScanningQuant' && capabilities?.quantManualDormantScanSampleSaveAsVersion === 1;
    const canEditSampleText = capabilities?.quantPreparedSampleTextEditsVersion === 1;
    const savedWave = saved.wavelengthQuant?.quant;
    const currentWave = current.wavelengthQuant?.quant;
    const sameBaselineMode = base.methodType === 'WavelengthQuant' && savedWave &&
      savedWave.baselineMode === currentWave?.baselineMode;
    const editPoint1 = sameBaselineMode && (savedWave.baselineMode === 'OnePoint' || savedWave.baselineMode === 'TwoPoint') &&
      savedWave.basePoint1WavelengthId !== currentWave?.basePoint1WavelengthId;
    const editPoint2 = sameBaselineMode && savedWave.baselineMode === 'TwoPoint' &&
      savedWave.basePoint2WavelengthId !== currentWave?.basePoint2WavelengthId;
    const changedBaseline = editPoint1 || editPoint2;
    const changedAnalytical = base.methodType === 'WavelengthQuant' &&
      saved.wavelengthQuant?.analyticalWavelengthId !== current.wavelengthQuant?.analyticalWavelengthId;
    if (changedAnalytical && capabilities?.waveDormantAnalyticalEditsVersion !== 1)
      return { reason: i18n.t('methods:store.waveDormantAnalyticalUnsupported') };
    if (changedBaseline && capabilities?.waveDormantBaselineEditsVersion !== 1)
      return { reason: i18n.t('methods:store.waveDormantBaselineUnsupported') };
    const changedDisplay = !unchanged(template?.display ?? null, working?.display ?? null);
    if (changedDisplay && capabilities?.quantPreparedSampleDisplayEditsVersion !== 1)
      return { reason: i18n.t('methods:store.preparedSampleDisplayUnsupported') };
    const copyScope = canEditSampleOptics
      ? i18n.t('methods:store.dormantScopeOptics')
      : canEditAnalyte
      ? i18n.t('methods:store.dormantScopeAnalyte')
      : canEditScanSample
      ? i18n.t('methods:store.dormantScopeScan')
      : i18n.t('methods:store.dormantScopeDefault');
    function maskTemplate(raw: SampleTemplate | null | undefined) {
      if (!raw) return raw;
      const { display: _display, ...withoutDisplay } = raw;
      return { ...(changedDisplay ? withoutDisplay : raw), rows: raw.rows.map(row =>
        row.type === 'Sample' ? { ...row,
          ...(canEditSampleOptics || canEditScanSample ? { concentration: null } : {}),
          ...(canEditSampleText ? { sampleId: '', description: null, comments: null } : {}),
        } : row) };
    }
    const withoutCopyFields = (raw: typeof saved) => ({
      ...raw,
      ...((canEditAnalyte || changedBaseline || changedAnalytical) && raw.wavelengthQuant?.quant ? {
        wavelengthQuant: { ...raw.wavelengthQuant,
          ...(changedAnalytical ? { analyticalWavelengthId: '' } : {}),
          quant: { ...raw.wavelengthQuant.quant,
          ...(canEditAnalyte ? { componentName: '' } : {}),
          ...(editPoint1 ? { basePoint1WavelengthId: null } : {}),
          ...(editPoint2 ? { basePoint2WavelengthId: null } : {}),
        } },
      } : {}),
      ...(canEditSampleOptics ? {
        wavelengthRows: raw.wavelengthRows?.map(row => ({ ...row, input: '' })),
      } : {}),
      ...(canEditSampleOptics || canEditScanSample || canEditSampleText || changedDisplay ? {
        sampleTemplate: maskTemplate(raw.sampleTemplate),
      } : {}),
    });
    if (!unchanged(withoutCopyFields(saved), withoutCopyFields(current))) return { reason: copyScope };
    let configuration = base;
    let wavelengthDecimalText = detail.wavelengthDecimalText;
    if (canEditSampleOptics && base.methodType === 'WavelengthQuant' && template && working &&
        (!unchanged(template, working) || !unchanged(saved.wavelengthRows, current.wavelengthRows))) {
      const patch = preparedQuantPatch(base, detail, fields, savedFields, false, false, false);
      if ('reason' in patch) return patch;
      if (patch.configuration.methodType !== 'WavelengthQuant') return { reason: copyScope };
      configuration = { ...patch.configuration, sampleTemplate: { ...template, rows: template.rows.map((row, index) =>
        row.type === 'Sample' && row.id === working.rows[index]?.id && row.concentration !== working.rows[index].concentration
          ? { ...row, concentration: working.rows[index].concentration } : row) } };
      wavelengthDecimalText = patch.wavelengthDecimalText;
    }
    const editAnalyte = canEditAnalyte && currentWave && currentWave.componentName !== savedWave?.componentName;
    if ((editAnalyte || changedBaseline || changedAnalytical) && configuration.methodType === 'WavelengthQuant' &&
        configuration.quant && current.wavelengthQuant) {
      const parsed = parseWavelengthQuant(current.wavelengthQuant, current.wavelengthRows ?? []);
      if (!parsed.quant || parsed.issues.length) return { reason: parsed.issues[0]?.message ?? copyScope };
      const analyticalWavelengthId = parsed.analyticalWavelengthId;
      if (changedAnalytical && (!analyticalWavelengthId || !configuration.wavelengths.some(row => row.id === analyticalWavelengthId)))
        return { reason: copyScope };
      configuration = { ...configuration,
        ...(changedAnalytical && analyticalWavelengthId ? { analyticalWavelengthId } : {}),
        quant: { ...configuration.quant,
        ...(editAnalyte ? { componentName: parsed.quant.componentName } : {}),
        ...(editPoint1 ? { basePoint1WavelengthId: parsed.quant.basePoint1WavelengthId } : {}),
        ...(editPoint2 ? { basePoint2WavelengthId: parsed.quant.basePoint2WavelengthId } : {}),
      } };
    }
    if (canEditScanSample && configuration.methodType === 'ScanningQuant' && template && working && !unchanged(template, working)) {
      configuration = { ...configuration, sampleTemplate: { ...template, rows: template.rows.map((row, index) =>
        row.type === 'Sample' && row.id === working.rows[index]?.id && row.concentration !== working.rows[index].concentration
          ? { ...row, concentration: working.rows[index].concentration } : row) } };
    }
    let changedSampleText = false;
    if (canEditSampleText && configuration.sampleTemplate && working) {
      const copy = configuration.sampleTemplate;
      const rows = copy.rows.map((row, index) => {
        const edited = working.rows[index];
        if (!matchesOrdinarySample(row, edited) || sameSampleText(row, edited)) return row;
        changedSampleText = true;
        return { ...row, ...sampleText(edited) };
      });
      if (changedSampleText) configuration = { ...configuration, sampleTemplate: { ...copy, rows } };
    }
    if (changedDisplay && configuration.sampleTemplate)
      configuration = { ...configuration, sampleTemplate: { ...configuration.sampleTemplate, display: working?.display } };
    if (!unchanged(oldCalibration, newCalibration)) {
      if (!base.calibration || !oldCalibration || !newCalibration ||
          !unchanged(oldCalibration.standards, newCalibration.standards) ||
          (base.calibration.type !== 'Factor' && base.calibration.type !== 'SlopeIntercept'))
        return { reason: copyScope };
      const edited = copyPreparedCalibrationModel(base.calibration, newCalibration);
      if (!edited?.edits) return { reason: copyScope };
      configuration = { ...configuration, calibration: edited.settings };
    }
    return { configuration, scanningQuantDecimalText: detail.scanningQuantDecimalText,
      wavelengthDecimalText, ...(changedSampleText ? { preparedSampleTextEditsVersion: 1 } : {}),
      ...(changedDisplay ? { preparedSampleDisplayEditsVersion: 1 } : {}),
      ...(changedBaseline ? { preparedWaveDormantBaselineEditsVersion: 1 } : {}),
      ...(changedAnalytical ? { preparedWaveDormantAnalyticalEditsVersion: 1 } : {}) };
  }
  if (template?.preparationMode === 'Concentration' || working?.preparationMode === 'Concentration') {
    if (detail?.methodId && base && detail.draftVersion >= 1 && !detail.archivedAtUtc && !state.conflict &&
        canCopyManualConcentration(base, capabilities) && canCopyManualConcentration({ ...base, sampleTemplate: working,
          accessories: fields.accessories, processing: fields.processing }, capabilities)) return;
    return { reason: i18n.t('methods:store.manualCopyScope') };
  }
  if (!detail?.methodId || !base || detail.draftVersion < 1 || detail.archivedAtUtc || detail.latestPublishedRevision ||
      detail.revisions.length || state.conflict)
    return { reason: i18n.t('methods:store.preparedOnlyDraft') };
  if (capabilities?.quantPreparedSampleSaveAsVersion !== 1)
    return { reason: i18n.t('methods:store.preparedSaveAsServerUnsupported') };
  const canCopyWorking = capabilities.quantPreparedWorkingCopySaveAsVersion === 6;
  const canCopySettings = canCopyWorking && capabilities.quantPreparedWorkingCopySettingsVersion === 1;
  const canCopyWaveAnalysis = canCopySettings && capabilities.quantPreparedWaveAnalysisVersion === 1;
  const canCopyWaveTransitions = canCopyWaveAnalysis && capabilities.quantPreparedWaveAnalysisTransitionsVersion === 1;
  const canAppendResponses = canCopyWorking && capabilities.quantPreparedCalibrationAppendVersion === 1;
  const scope = canCopyWorking ? i18n.t('methods:store.preparedWorkingScope')
    : capabilities.quantPreparedCalibrationSaveAsVersion === 2
    ? i18n.t('methods:store.preparedCalibrationScope')
    : getPreparedSampleSaveAsScope();
  if ((base.methodType !== 'ScanningQuant' && base.methodType !== 'WavelengthQuant') ||
      base.instrumentModel !== 'Lambda 365+' || base.quant?.concentrationUnit !== dissolvedSolidUnit ||
      !template || !working || base.accessories != null ||
      (base.processing != null && (base.processing.preProcessChain.length !== 0 || base.processing.postProcessChain.length !== 0)) ||
      !isDerivedPreparation(template.preparationMode) || template.preparationMode !== working.preparationMode ||
      capabilities.quantDissolvedSolidPreparationVersion !== 1 ||
      (template.preparationMode === 'DissolvedAndDilution' ? !supportsDilutionPreparation(capabilities) : requiresDilutionPreparation(template)) ||
      template.rows.some(row => row.cell != null || row.targetTemperatureCOverride != null || row.autoSampler != null || row.sipper != null))
    return { reason: i18n.t('methods:store.preparedModelUnsupported') };
  if (base.methodType === 'ScanningQuant' ? !detail.scanningQuantDecimalText
    : detail.wavelengthDecimalText?.length !== base.wavelengths.length)
    return { reason: i18n.t('methods:store.preparedNeedExactOpticsRetry') };

  const rawConfigFields = ({ sampleTemplate: _, name: __, description: ___, calibration: ____, ...raw }: MethodFormFields) => raw;
  const unchanged = (left: unknown, right: unknown) => JSON.stringify(left) === JSON.stringify(right);
  const { rows: savedRows, display: savedDisplay, ...savedTable } = template;
  const { rows: workingRows, display: workingDisplay, ...workingTable } = working;
  const changedDisplay = !unchanged(savedDisplay ?? null, workingDisplay ?? null);
  if (changedDisplay && (!canCopyWorking || capabilities.quantPreparedSampleDisplayEditsVersion !== 1))
    return { reason: i18n.t('methods:store.preparedSampleDisplayUnsupported') };
  const savedFields = fieldsFromDetail(detail);
  if (!unchanged(savedTable, workingTable) || savedRows.length !== workingRows.length)
    return { reason: scope };
  let quantPatch: PreparedQuantPatch | undefined;
  if (!unchanged(rawConfigFields(fields), rawConfigFields(savedFields))) {
    if (!canCopyWorking && capabilities.quantPreparedQuantFieldsSaveAsVersion !== 3) return { reason: scope };
    const otherFields = (raw: ReturnType<typeof rawConfigFields>) => {
      if (base.methodType === 'ScanningQuant') {
        const { startWavelengthInput: _, endWavelengthInput: __, intervalInput, scanningQuant, ...rest } = raw;
        return { ...rest, ...(canCopySettings ? {} : { intervalInput }),
          scanningQuant: scanningQuant && { ...scanningQuant, componentName: '',
            ...(canCopySettings ? { speedInput: '', ordinateMode: '', baselineMode: '', signalStartNm: '',
              signalEndNm: '', basePoint1Nm: '', basePoint2Nm: '' } : {}) } };
      }
      const { wavelengthRows, wavelengthQuant, ...rest } = raw;
      return { ...rest, wavelengthRows: wavelengthRows?.map(row => ({ ...row, input: '' })),
        wavelengthQuant: wavelengthQuant && { ...wavelengthQuant, ...(canCopySettings ? { analyticalWavelengthId: '' } : {}),
        quant: wavelengthQuant.quant && { ...wavelengthQuant.quant, componentName: '', ...(canCopyWaveAnalysis ? {
          baselineMode: '', basePoint1WavelengthId: null, basePoint2WavelengthId: null, ordinateMode: '', signalEndWavelengthId: null,
        } : {}) } } };
    };
    if (!unchanged(otherFields(rawConfigFields(fields)), otherFields(rawConfigFields(savedFields))))
      return { reason: canCopySettings ? (base.methodType === 'WavelengthQuant'
        ? i18n.t(canCopyWaveTransitions ? 'methods:store.preparedWaveTransitionsScope'
          : canCopyWaveAnalysis ? 'methods:store.preparedWaveAnalysisScope'
          : 'methods:store.preparedWaveOpticsScope')
        : i18n.t('methods:store.preparedScanSettingsScope'))
        : i18n.t(canCopyWorking ? 'methods:store.preparedQuantWorkingScope' : 'methods:store.preparedQuantSeparateScope') };
    const patch = preparedQuantPatch(base, detail, fields, savedFields, canCopySettings, canCopyWaveAnalysis, canCopyWaveTransitions);
    if ('reason' in patch) return patch;
    quantPatch = patch;
  }

  const baseCalibration = base.calibration;
  let calibration = baseCalibration;
  let calibrationEdits: NonNullable<CreateMethodPayload['preparedCalibrationEdits']> | undefined;
  let calibrationAppends: NonNullable<CreateMethodPayload['preparedCalibrationAppends']> | undefined;
  let calibrationModelEdits: NonNullable<CreateMethodPayload['preparedCalibrationModelEdits']> | undefined;
  let preparationCalibrationSettings: NonNullable<CreateMethodPayload['preparedWorkingCopySettingsEdits']>['calibration'];
  if (!unchanged(savedFields.calibration, fields.calibration)) {
    if ((!canCopyWorking && capabilities.quantPreparedCalibrationSaveAsVersion !== 2) || !baseCalibration || !fields.calibration)
      return { reason: scope };
    const extra = canCopySettings ? preparedCalibrationSettingsPatch(baseCalibration, fields.calibration) : undefined;
    if (extra && 'reason' in extra) return extra;
    preparationCalibrationSettings = extra?.intent;
    const model = canCopyWorking ? copyPreparedCalibrationModel(extra?.settings ?? baseCalibration, fields.calibration) : undefined;
    if (model === null)
      return { reason: i18n.t(canCopySettings ? 'methods:store.preparedCalibrationSettingsInvalid' : 'methods:store.preparedCalibrationModelInvalid') };
    // Existing IDs retain their saved order even when the editor moves one to
    // the end on edit. Only newly authored records produce the append intent.
    const responseFields = model ? { ...calibrationFields(baseCalibration), standards: fields.calibration.standards } : fields.calibration;
    const savedResponseIds = new Set(baseCalibration.standards.map(entry => entry.rowId));
    const additions = responseFields.standards.filter(entry => !savedResponseIds.has(entry.rowId));
    if (additions.length) {
      if (!canAppendResponses)
        return { reason: i18n.t('methods:store.preparedAppendUnsupported') };
      const available = new Set(savedRows.filter(row => row.type === 'Standard').map(row => row.id));
      calibrationAppends = [];
      for (const { rowId, response: raw, excluded } of additions) {
        const response = raw === '' ? null : raw;
        if (!available.delete(rowId) || typeof excluded !== 'boolean' || (response === null ? !excluded :
          typeof response !== 'string' || exactCalibrationNumber(response) === null))
          return { reason: i18n.t('methods:store.preparedAppendInvalid') };
        calibrationAppends.push({ rowId, response, excluded });
      }
    }
    const edited = copyEditedCalibrationStandards(baseCalibration, additions.length
      ? { ...responseFields, standards: responseFields.standards.filter(entry => savedResponseIds.has(entry.rowId)) }
      : responseFields);
    if (!edited) return { reason: i18n.t(canAppendResponses ? 'methods:store.preparedStandardsInvalidAppend'
      : canCopySettings ? 'methods:store.preparedStandardsInvalidSettings' : 'methods:store.preparedStandardsInvalidBasic') };
    if (edited !== baseCalibration) {
      calibrationEdits = edited.standards.filter((entry, index) => entry !== baseCalibration.standards[index])
        .map(({ rowId, response, excluded }) => ({ rowId, response, excluded }));
    }
    calibrationModelEdits = model?.edits;
    calibration = model ? { ...model.settings, standards: edited.standards } : edited;
    if (calibrationAppends) calibration = { ...calibration, standards: [...calibration.standards, ...calibrationAppends] };
  }

  const rows = savedRows.slice();
  const canEditSampleText = canCopyWorking && capabilities.quantPreparedSampleTextEditsVersion === 1;
  let changedSampleText = false;
  let changedSample = false;
  let changedStandardControl = false;
  for (let index = 0; index < rows.length; index++) {
    const saved = rows[index]!;
    const edited = workingRows[index]!;
    const { dissolvedSolid: oldPrep, ...savedFields } = saved;
    const { dissolvedSolid: newPrep, ...editedFields } = edited;
    const withText = canEditSampleText && matchesOrdinarySample(saved, edited) && !sameSampleText(saved, edited);
    if (!unchanged(withText ? { ...savedFields, ...sampleText(edited) } : savedFields, editedFields)) return { reason: scope };
    if (withText) {
      rows[index] = { ...saved, ...sampleText(edited) };
      changedSampleText = true;
    }
    if (unchanged(oldPrep, newPrep)) continue;
    const standardControl = saved.type === 'Standard' || saved.type === 'Control';
    if ((!standardControl && saved.type !== 'Sample') || (template.preparationMode === 'DissolvedSolid' && newPrep?.dilution != null))
      return { reason: scope };
    if (standardControl && !canCopyWorking && capabilities.quantPreparedStandardControlSaveAsVersion !== 5)
      return { reason: i18n.t('methods:store.preparedStdCtrlUnsupported') };
    if (!newPrep?.weightMg?.trim() || !newPrep.preparationVolumeMl?.trim() ||
        (template.preparationMode === 'DissolvedAndDilution' &&
         (!newPrep.dilution?.aliquotVolumeMl?.trim() || !newPrep.dilution.finalVolumeMl?.trim())))
      return { reason: i18n.t(standardControl ? 'methods:store.preparedStdCtrlIncomplete' : 'methods:store.preparedSampleIncomplete') };
    rows[index] = { ...rows[index]!, dissolvedSolid: newPrep };
    if (standardControl) changedStandardControl = true;
    else changedSample = true;
  }
  if (!canCopyWorking && changedStandardControl && (quantPatch?.preparedQuantEdits || calibrationEdits !== undefined))
    return { reason: i18n.t('methods:store.preparedStdCtrlConflict') };
  const composition = !!quantPatch?.preparedQuantEdits && (changedSample || calibrationEdits !== undefined);
  if (!canCopyWorking && composition && capabilities.quantPreparedCompositionSaveAsVersion !== 4)
    return { reason: i18n.t('methods:store.preparedCompositionUnsupported') };
  const settingsEdits = preparationCalibrationSettings
    ? { ...quantPatch?.preparedWorkingCopySettingsEdits, calibration: preparationCalibrationSettings }
    : quantPatch?.preparedWorkingCopySettingsEdits;
  const useWorkingVersion = canCopyWorking && (changedDisplay || changedSampleText || changedSample || changedStandardControl ||
    quantPatch?.preparedQuantEdits || calibrationEdits || calibrationModelEdits || settingsEdits || calibrationAppends);
  return { ...quantPatch, configuration: { ...(quantPatch?.configuration ?? base), sampleTemplate: { ...template, rows, ...(changedDisplay ? { display: workingDisplay } : {}) },
    ...(calibrationEdits || calibrationModelEdits || preparationCalibrationSettings || calibrationAppends ? { calibration } : {}) },
    ...(calibrationEdits ? { preparedCalibrationEdits: calibrationEdits } : {}),
    ...(calibrationAppends ? { preparedCalibrationAppends: calibrationAppends } : {}),
    ...(calibrationModelEdits ? { preparedCalibrationModelEdits: calibrationModelEdits } : {}),
    ...(settingsEdits ? { preparedWorkingCopySettingsEdits: settingsEdits } : {}),
    ...(changedSampleText ? { preparedSampleTextEditsVersion: 1 } : {}),
    ...(changedDisplay ? { preparedSampleDisplayEditsVersion: 1 } : {}),
    ...(useWorkingVersion ? { preparedCopyVersion: 6 as const } : changedStandardControl ? { preparedCopyVersion: 5 as const }
      : composition ? { preparedCopyVersion: 4 as const } : {}),
    ...(quantPatch ? {} : base.methodType === 'ScanningQuant' ? { scanningQuantDecimalText: detail.scanningQuantDecimalText }
      : { wavelengthDecimalText: detail.wavelengthDecimalText }) };
}

export function ordinaryPreparedSaveAsUnavailableReason(state: MethodEditorState) {
  const candidate = preparedSampleSaveAs(state);
  return candidate && 'reason' in candidate ? candidate.reason : undefined;
}

export function isStagedPreparedClone(detail: WavelengthScanMethodDetail | null) {
  const template = detail?.configuration.sampleTemplate;
  return !!detail && !detail.methodId && detail.origin?.operation === 'Clone' &&
    hasSamplePreparation(template) && !isCleanManualConcentration(template);
}

export function methodLibraryCloneUnavailableReason(type?: string, detail?: WavelengthScanMethodDetail, capabilities?: Lambda35PeakCapabilities) {
  if (detail && !isNewMethodModel(detail.configuration.instrumentModel)) return i18n.t('methods:store.cloneTypeUnsupported');
  if (detail && isManualDormantConcentration(detail.configuration.sampleTemplate) &&
      (detail.latestPublishedRevision || detail.revisions.length))
    return i18n.t('methods:store.cloneManualOnlyDraft');
  if (detail && hasSamplePreparation(detail.configuration.sampleTemplate) &&
      !canCopyManualConcentration(detail.configuration, capabilities) &&
      !canCloneStagedQuant(detail.configuration, capabilities)) return samplePreparationCopyUnavailable;
  if (type === 'Scan') return undefined;
  if (type !== 'ScanningQuant' && type !== 'WavelengthProgram' && type !== 'WavelengthQuant' &&
      type !== 'TimeDrive' && type !== 'ThermalDenaturation')
    return i18n.t('methods:store.cloneTypeUnsupported');

  const configuration = detail?.configuration;
  const accessories = configuration?.accessories;
  const { legacyAutoSampler: sampler, peltier, sipper, linearCellChanger, stirrer } = accessories ?? {};
  const correction = peltier?.ptck?.correction;
  // This verified copy path excludes processing chains and the resources they may reference.
  const processing = configuration?.processing;
  const noProcessing = processing == null ||
    (Array.isArray(processing.preProcessChain) && processing.preProcessChain.length === 0 &&
      Array.isArray(processing.postProcessChain) && processing.postProcessChain.length === 0);
  const sipperTimings = [sipper?.fillSeconds, sipper?.purgeSeconds, sipper?.delaySeconds];
  const withPump = configuration?.instrumentModel === 'Lambda 365+';
  const activeProgramSipper = type === 'WavelengthProgram' && sipper?.enabled === true;
  const programStirrer = stirrer == null || (Object.keys(stirrer).every(key =>
    key === 'enabled' || key === 'speed' || key === 'description') &&
    (stirrer.enabled === false ? stirrer.speed == null && stirrer.description == null
      : stirrer.enabled === true && ['Stop', 'Low', 'Medium', 'High'].includes(stirrer.speed ?? '')));
  const exactProgramSipperShape = type === 'WavelengthProgram' && sipper != null
    && typeof sipper.enabled === 'boolean' && configuration?.methodType === 'WavelengthProgram'
    && withPump
    && configuration.schemaVersion === 1 && detail?.acquisitionType === null
    && sipperTimings.every(value => value != null) && sipper.pumpSpeedRpm != null
    && Object.keys(accessories ?? {}).every(key => key === 'sipper' || key === 'stirrer')
    && Object.keys(sipper).every(key => ['enabled', 'flush', 'promptBeforeFlushing', 'description',
      'fillSeconds', 'purgeSeconds', 'delaySeconds', 'pumpSpeedRpm'].includes(key))
    && programStirrer
    && (configuration.sampleTemplate?.rows.every(row => row.autoSampler == null &&
      row.targetTemperatureCOverride == null && row.cell == null) ?? true);
  const exactSipperClone = detail && ((type === 'ScanningQuant' && withPump) || exactProgramSipperShape)
    && noProcessing && hasSipperPrecision(detail);
  const samplerDefaults = [sampler?.probeDepthMm, sampler?.fillSeconds, sampler?.purgeSeconds, sampler?.delaySeconds];
  const s23CloneLane = type === 'WavelengthProgram' && detail?.configuration.instrumentModel === 'Lambda 365+'
    && sampler?.enabled === true && sampler.model === 'S23';
  const exactSamplerClone = s23CloneLane && noProcessing
    && sipper == null && peltier == null && linearCellChanger == null && stirrer == null
    && samplerDefaults.every(value => value != null)
    && consistentAutoSamplerProjection(sampler, detail.autoSamplerDecimalText);
  const ptckBaseDefaults = [peltier?.targetTemperatureC, peltier?.ptck?.errorRangeC, correction?.startC, correction?.endC,
    correction?.intervalC, correction?.errorRangeC];
  const ptckPreciseDefaults = [correction?.rateCPerMin, correction?.holdMinutes, correction?.waitMinutes];
  const ptckCloneLane = type === 'WavelengthProgram' && detail?.configuration.instrumentModel === 'Lambda 365+'
    && peltier?.enabled === true && peltier.kind === 'PTCK';
  const exactPtckClone = ptckCloneLane && noProcessing
    && sampler == null && sipper == null && stirrer == null && peltier.routine == null
    && peltier.ptck?.predicted === true && typeof correction?.precise === 'boolean'
    && linearCellChanger?.enabled === true && linearCellChanger.slotCount === 6
    && ptckBaseDefaults.every(value => value != null)
    && (!correction.precise || ptckPreciseDefaults.every(value => value != null))
    && consistentPeltierProjection(peltier, detail.peltierDecimalText);
  if ((!exactSamplerClone && (s23CloneLane || samplerDefaults.some(value => value != null)))
    || (!exactPtckClone && (ptckCloneLane ||
      [...ptckBaseDefaults, ...ptckPreciseDefaults].some(value => value != null)))
    || (!exactSipperClone && (activeProgramSipper || sipper?.pumpSpeedRpm != null || sipperTimings.some(value => value != null))))
    return i18n.t('methods:store.cloneAccessoryUnsupported');
  return undefined;
}

export function readMethodLibraryClone(detail: WavelengthScanMethodDetail, capabilities?: Lambda35PeakCapabilities) {
  if (!detail.methodId || detail.archivedAtUtc ||
      methodLibraryCloneUnavailableReason(detail.configuration.methodType, detail, capabilities)) return undefined;
  try {
    const { configuration, scanningQuantDecimalText, wavelengthDecimalText, timeDriveDecimalText, thermalDecimalText, sipperDecimalText, autoSamplerDecimalText, peltierDecimalText } = readEditableDetail(detail);
    return { methodType: configuration.methodType, configuration, scanningQuantDecimalText, wavelengthDecimalText, timeDriveDecimalText, thermalDecimalText,
      ...(sipperDecimalText ? { sipperDecimalText } : {}), ...(autoSamplerDecimalText ? { autoSamplerDecimalText } : {}),
      ...(peltierDecimalText ? { peltierDecimalText } : {}) };
  } catch (error) {
    if (!(error instanceof UnsupportedMethodEditorError)) throw error;
    return undefined;
  }
}

export {
  canCopyManualConcentration,
  canCopyManualDormantConcentration,
  canCloneStagedQuant,
  canClonePreparedQuant,
  preparedSampleSaveAs,
};
