import { describe, expect, it, vi } from 'vitest';
import { createFakeMethodApi } from '../api/methodApiTestHelper';
import {
  createMethodApiClient,
  MethodCommandError,
  type Lambda35PeakCapabilities,
  type MethodApiClient,
  type SaveMethodDraftPayload,
  type ValidateMethodPayload,
  type MethodValidationResult,
  type MethodScanPreview,
  type WavelengthScanMethodDetail,
  type WavelengthScanMethodRevision,
} from '../api/methodApi';
import { ApiError } from '../../../infrastructure/http/apiError';
import { createApiClient } from '../../../infrastructure/http/client';
import { createMethodEditorPort } from '../api/methodEditorPort';
import { adaptConfigurationForModel, createMethodEditorController as createEditorControllerWithPort, currentCalibrationSnapshot, fieldsFromDetail, getMethodDraftIssues, isMethodDirty, ordinaryPreparedSaveAsUnavailableReason, readMethodLibraryClone, scanConfiguration, type NewMethodDraft, type ScanMethodDetail } from './methodEditorStore';

function createMethodEditorController(
  target: string | NewMethodDraft,
  api: MethodApiClient,
  onMetaChange?: (meta: { title: string; dirty: boolean }) => void,
  onReleased?: () => void,
  onPersisted?: (detail: WavelengthScanMethodDetail) => void,
  onSaved?: () => void,
) {
  return createEditorControllerWithPort(target, createMethodEditorPort(api), onMetaChange, onReleased, onPersisted, onSaved);
}
import { addSampleRow, EMPTY_SAMPLE_TEMPLATE } from '../domain/methodSampleTemplate';
import { defaultScanningQuant } from '../domain/scanningQuantDraft';
import { defaultTimeDrive } from '../domain/timeDriveDraft';
import { defaultCalibration, responseField, setStandard } from '../domain/calibrationDraft';
import type { SampleTemplate } from '../domain/methodSampleTemplate';
import { newProcessingStep } from '../processing/processingChains';
import type { EquationOperand } from '../processing/equationOperandCompletion';
import { saveDocumentSession } from '../../../workbench/sessions/useDocumentSessions';

const capabilitiesFixture: Lambda35PeakCapabilities = {
  targetModel: 'Lambda 35 Peak',
  acquisitionType: 'MpWavelengthScan',
  minWavelengthNm: 190,
  maxWavelengthNm: 1100,
  wavelengthMaxDecimals: 2,
  minIntervalNm: 0.05,
  maxIntervalNm: 10,
  intervalMaxDecimals: 2,
  maxExpectedPointCount: 100000,
  minLampSwitchWavelengthNm: 280,
  maxLampSwitchWavelengthNm: 450,
  defaultLampSwitchWavelengthNm: 340,
  speeds: [
    { code: 0, speedNmPerMin: 7.5, minIntervalNm: 0.05, maxIntervalNm: 10, label: '0 · 7.5 nm/min' },
    { code: 7, speedNmPerMin: 480, minIntervalNm: 0.2, maxIntervalNm: 10, label: '7 · 480 nm/min' },
  ],
  slits: [
    { bandwidthNm: 0.5, protocolPositionIndex: 0, label: '0.5 nm' },
    { bandwidthNm: 1.0, protocolPositionIndex: 1, label: '1.0 nm' },
    { bandwidthNm: 2.0, protocolPositionIndex: 2, label: '2.0 nm' },
    { bandwidthNm: 4.0, protocolPositionIndex: 3, label: '4.0 nm' },
  ],
  measurementModes: [
    { value: 'Absorbance', label: '吸光度 (A)', unit: 'A', enabled: true },
    { value: 'PercentTransmittance', label: '透射率 (%T)', unit: '%T', enabled: true },
  ],
};

function makeMethodDetail(overrides: Partial<ScanMethodDetail> = {}): ScanMethodDetail {
  return {
    methodId: 'method-1',
    methodCode: 'M-001',
    name: '标准吸光度扫描',
    description: '初始说明',
    acquisitionType: 'MpWavelengthScan',
    draftVersion: 1,
    configuration: scanConfiguration({
      startWavelengthNm: 600,
      endWavelengthNm: 400,
      intervalNm: 1,
      scanSpeedCode: 7,
      measurementMode: 'Absorbance',
      slitBandwidthNm: 2,
      uvLampEnabled: true,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
    }),
    effectiveLampSwitchWavelengthNm: 340,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    createdAtUtc: '2026-12-07T08:00:00Z',
    updatedAtUtc: '2026-12-07T08:00:00Z',
    ...overrides,
  };
}

describe('prepared Single Standard calibration ownership', () => {
  it.each([
    ['DissolvedSolid', 'ScanningQuant'], ['DissolvedSolid', 'WavelengthQuant'],
    ['DissolvedAndDilution', 'ScanningQuant'], ['DissolvedAndDilution', 'WavelengthQuant'],
  ] as const)('recovers off-level partial text for %s %s without accepting selected or unproven input', async (preparationMode, methodType) => {
    const wavelengthId = crypto.randomUUID();
    const [a, repeat, b] = [crypto.randomUUID(), crypto.randomUUID(), crypto.randomUUID()] as const;
    const sampleTemplate: SampleTemplate = { columns: [], preparationMode, rows: [a, repeat, b].map((id, i) => ({
      id, sampleId: id, type: 'Standard', concentration: String(77 + i), values: {},
      groupId: null, description: null, comments: null, factor: null,
      dissolvedSolid: { weightMg: i === 2 ? '20.0000' : '10.0000', preparationVolumeMl: '5.00',
        ...(preparationMode === 'DissolvedAndDilution' ? { dilution: { aliquotVolumeMl: '2.50', finalVolumeMl: '5.000' } } : {}) },
    })) };
    const quant = { componentName: 'Synthetic assay', concentrationUnit: 'mg/mL', ordinateMode: 'Wavelength', baselineMode: 'None' };
    const calibration = { ...defaultCalibration, standardLevel: '99.000', standards: [a, repeat, b].map((rowId, i) =>
      ({ rowId, response: ['0.500', '0.600', '1.000'][i]!, excluded: false })) };
    const shared = { schemaVersion: 1, instrumentModel: 'Lambda 365+', calibration, sampleTemplate };
    const configuration: WavelengthScanMethodDetail['configuration'] = methodType === 'ScanningQuant'
      ? { ...shared, methodType, quant: { ...quant, signalStartNm: '260', signalEndNm: null, basePoint1Nm: null, basePoint2Nm: null }, analyticalWavelengthNm: 260,
        acquisition: { startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480 } }
      : { ...shared, methodType, quant: { ...quant, signalEndWavelengthId: null, basePoint1WavelengthId: null, basePoint2WavelengthId: null },
        analyticalWavelengthId: wavelengthId, wavelengths: [{ id: wavelengthId, wavelengthNm: 562 }] };
    const source: WavelengthScanMethodDetail = { ...makeMethodDetail(), configuration,
      ...(methodType === 'ScanningQuant' ? { scanningQuantDecimalText: {
        startWavelengthNm: '200', endWavelengthNm: '400', intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '260' } }
        : { wavelengthDecimalText: [{ id: wavelengthId, text: '562' }] }) };
    const level = preparationMode === 'DissolvedAndDilution' ? '1' : '2';
    const offLevel = preparationMode === 'DissolvedAndDilution' ? '2' : '4';
    const effective = { [a]: level, [repeat]: level, [b]: offLevel };
    const reply: MethodValidationResult = { isValid: true, expectedPointCount: null, effectiveLampSwitchWavelengthNm: null,
      issues: [], effectiveSampleConcentrations: effective };
    const preview = vi.fn(async (_: ValidateMethodPayload) => reply);
    const save = vi.fn(async (_: string, payload: SaveMethodDraftPayload) => ({
      ...source, draftVersion: 2, configuration: payload.configuration,
    }));
    const validate = vi.fn(async (_: string, _payload: ValidateMethodPayload) => reply);
    const api: MethodApiClient = createFakeMethodApi({ getCapabilities: vi.fn(async () => ({ ...capabilitiesFixture,
      quantDissolvedSolidPreparationVersion: 1, quantDissolvedAndDilutionPreparationVersion: 1 })),
    getMethod: vi.fn(async () => source), create: vi.fn(), list: vi.fn(), saveDraft: save, validate,
    publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(), previewCalibration: preview });
    const c = createMethodEditorController(source.methodId, api);
    const state = c.store.getState;
    const fields = () => state().fields.calibration!;
    const request = () => c.requestCalibrationPreview(new AbortController().signal);
    const change = (id: string, response: string) => c.setField('calibration', setStandard(fields(), id, { response }));
    await c.load();
    expect(state().loadState).toBe('ready');
    change(b, '1e-');
    expect(await request()).toBeNull();
    expect(preview).not.toHaveBeenCalled(); // Multi behavior is unchanged.
    c.setField('calibration', { ...fields(), type: 'SingleStandard' });
    expect(await c.saveDraft()).toBe(false);
    expect(await c.validate()).toMatchObject({ isValid: false, issues: [{ field: responseField(b) }] });
    expect(save).not.toHaveBeenCalled(); expect(validate).not.toHaveBeenCalled();
    let resolve!: (result: MethodValidationResult) => void;
    preview.mockImplementationOnce(() => new Promise(r => { resolve = r; }));
    const stale = request();
    c.setField('calibration', { ...fields(), standardLevel: offLevel });
    resolve(reply);
    expect(await stale).toBeNull();
    expect(currentCalibrationSnapshot(state())).toBeNull();
    expect(await c.saveDraft()).toBe(false);
    await request();
    expect(await c.saveDraft()).toBe(false); // Current proof selects the unfinished row.
    expect(save).not.toHaveBeenCalled();
    c.setField('calibration', { ...fields(), standardLevel: '99.000' }); // First valid level fallback.
    preview.mockResolvedValueOnce({ ...reply, effectiveSampleConcentrations: { [a]: level, [repeat]: level } });
    await request();
    expect(await c.saveDraft()).toBe(false); // An absent effective row is unclassified, not off-level proof.
    change(repeat, '2e-');
    await request();
    expect(await c.saveDraft()).toBe(false); // Every replicate at the selected level stays active.
    expect(state().fieldErrors[responseField(repeat)]).toBeTruthy();
    const projected = preview.mock.lastCall![0].configuration;
    expect(projected).toMatchObject({ calibration: { standardLevel: '99.000', standards: [{ rowId: a, response: '0.500' }] } });
    expect('calibration' in projected && projected.calibration?.standards).toHaveLength(1);
    change(repeat, '0.600');
    expect(await c.saveDraft()).toBe(false); // Edits invalidate the old proof even if the level is unchanged.
    expect(state().actionError).toBeTruthy();
    expect(await c.publish()).toBeNull();
    const unrelated = state().actionError;
    expect(unrelated).toContain('unsaved');
    await request();
    expect(state().actionError).toBe(unrelated);
    expect(state().fieldErrors[responseField(b)]).toBeUndefined();
    c.setField('calibration', { ...fields(), standardLevel: '99.00' });
    c.setField('calibration', { ...fields(), standardLevel: '99.000' });
    expect(await c.saveDraft()).toBe(false);
    expect(state().actionError).toBeTruthy();
    await request();
    expect(state().actionError).toBe('');
    expect(state().fieldErrors[responseField(b)]).toBeUndefined();
    expect(state().currentValidation).toBeNull(); // The candidate did not run explicit Validate.
    expect(await c.validate()).toMatchObject({ isValid: true });
    expect(await c.saveDraft()).toBe(true);
    expect(save).toHaveBeenCalledTimes(1);
    expect(save.mock.lastCall![1].configuration).toMatchObject({ calibration: {
      standardLevel: '99.000', standards: [{ rowId: a, response: '0.500' }, { rowId: repeat, response: '0.600' }, { rowId: b, response: '1.000' }],
    } });
    expect(fields().standards.find(row => row.rowId === b)?.response).toBe('1e-');
    expect(c.session.closeState()).toBe('clean');
    c.setField('calibration', { ...fields(), standardLevel: offLevel });
    await request();
    expect(await c.saveDraft()).toBe(false);
    expect(state().fieldErrors[responseField(b)]).toBeTruthy();
    expect(save).toHaveBeenCalledTimes(1);
  });
});

it.each(['locked', 'reviewed', 'approved', 'unknown'])('blocks edits and saves for %s methods', async lifecycleStatus => {
  const detail = makeMethodDetail({ lifecycleStatus, methodVersion: 2 });
  const api: MethodApiClient = createFakeMethodApi({
    getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(async () => detail), create: vi.fn(),
    list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
  });
  const editor = createMethodEditorController(detail.methodId, api);
  await editor.load();
  expect(editor.store.getState().loadState).toBe('ready');
  editor.setField('name', 'Blocked');
  expect(editor.openFormatTable()).toBe(false);
  expect(editor.store.getState().fields.name).toBe(detail.name);
  expect(editor.store.getState().undoStack).toHaveLength(0);
  expect(await editor.saveDraft()).toBe(false);
  expect(api.saveDraft).not.toHaveBeenCalled();
});

async function formulaFixture(operand: EquationOperand = { name: 'Alpha', shape: 'Scalar', scope: 'Sample' }) {
  const first = newProcessingStep('Equation', []);
  first.name = 'First Equation';
  first.equation = { kind: 'Formula', text: '[' + operand.name + ']', operands: [operand] };
  const second = newProcessingStep('Equation', [first]);
  second.equation = { kind: 'Formula', text: '2*[Output]', operands: [{ name: 'Output', shape: 'Scalar', scope: 'Sample' }] };
  second.dependsOn = [first.id];
  const source = makeMethodDetail({ processingRevision: 'p1-original' });
  source.configuration.processing = { preProcessChain: [first, second], postProcessChain: [] };
  const api: MethodApiClient = createFakeMethodApi({
    getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(async () => source), create: vi.fn(),
    list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    previewScan: vi.fn(), previewCalibration: vi.fn(),
  });
  const a = createMethodEditorController(source.methodId, api);
  const b = createMethodEditorController('another-method', api);
  await a.load();
  await b.load();
  a.setEquationTextVisible(true);
  const edit = () => a.store.getState().equationText!;
  const working = () => a.store.getState().fields.processing!;
  return { a, b, api, first, second, edit, working };
}

describe('separate Formula working copy', () => {
  it('keeps commands local, applies input and formula to exactly one step with one atomic state event and one Undo', async () => {
    const { a, b, api, first, second, edit, working } = await formulaFixture();
    a.setField('name', 'Earlier unrelated change');
    const openState = a.store.getState();
    a.beginEquationText('preProcessChain', first.id);
    const operands = [{ name: 'Beta', shape: 'NumericSeries', scope: 'Control', unit: 'A', isResult: true }];
    a.stageEquationText(edit(), { operands, name: 'Updated Equation' });
    a.stageEquationText(edit(), { text: 'Log([Beta], 10)', variableName: 'Purity_260' });
    expect(working()).toBe(openState.fields.processing);
    expect(a.store.getState().editSeq).toBe(openState.editSeq);
    expect(a.session.closeState()).toBe('resolve-edit');

    const saveAs = vi.fn();
    a.registerSaveAsAction(saveAs);
    a.session.requestSaveAs?.();
    vi.mocked(api.getMethod).mockClear();
    await a.load(true);
    expect(await a.reloadFromServer(2)).toBe(false);
    expect(api.getMethod).not.toHaveBeenCalled();
    expect(a.store.getState().loadState).toBe('ready');
    expect(await a.session.save()).toBe(false);
    expect(await a.saveDraft()).toBe(false);
    expect(await a.publish()).toBeNull();
    expect(await a.validate()).toBeNull();
    const signal = new AbortController().signal;
    await a.requestScanPreview(signal);
    await a.requestCalibrationPreview(signal);
    expect(api.previewScan).not.toHaveBeenCalled();
    expect(api.previewCalibration).not.toHaveBeenCalled();
    a.session.undo?.();
    a.session.redo?.();
    expect(saveAs).not.toHaveBeenCalled();
    for (const command of [api.saveDraft, api.publish, api.validate, api.create]) expect(command).not.toHaveBeenCalled();
    expect(a.store.getState().fields).toBe(openState.fields);
    expect(a.store.getState().undoStack).toBe(openState.undoStack);

    b.setField('name', 'Second method');
    b.session.undo?.();
    expect(b.store.getState().fields.name).toBe('标准吸光度扫描');
    expect(edit()).toMatchObject({ text: 'Log([Beta], 10)', operands, name: 'Updated Equation', variableName: 'Purity_260' });
    expect(b.store.getState().equationText).toBeNull();
    expect(b.store.getState().fields.processing?.preProcessChain[0]).toBe(first);
    expect(b.store.getState().fields.processing?.preProcessChain[0].equation?.operands).toEqual(first.equation?.operands);
    const seen = vi.fn();
    const cleanup = a.store.subscribe(seen);
    a.finishEquationText(edit(), true);
    cleanup();
    expect(seen).toHaveBeenCalledTimes(1);
    expect(a.store.getState().equationText).toBeNull();
    expect(a.store.getState().undoStack).toHaveLength(openState.undoStack.length + 1);
    const updated = { ...first, name: 'Updated Equation', parameters: { ...first.parameters, variableName: 'Purity_260' },
      equation: { kind: 'Formula', text: 'Log([Beta], 10)', operands } };
    expect(working().preProcessChain).toEqual([updated, second]);
    expect(first.equation?.operands[0].name).toBe('Alpha');
    expect(working().preProcessChain[1]).toBe(second);
    a.session.undo?.();
    expect(a.store.getState().fields).toBe(openState.fields);
    a.session.redo?.();
    expect(working().preProcessChain).toEqual([updated, second]);
  });

  it('leaves same-text and discarded edits unchanged and refuses invalid wire text', async () => {
    const { a, api, first, edit, working } = await formulaFixture();
    const original = working();
    a.beginEquationText('preProcessChain', first.id);
    a.finishEquationText(edit(), true);
    expect(a.store.getState().undoStack).toEqual([]);
    expect(a.store.getState().equationText).toBeNull();
    a.beginEquationText('preProcessChain', first.id);
    a.stageEquationText(edit(), { text: '1'.repeat(513), name: 'Discard this label', variableName: 'DiscardAlias' });
    a.finishEquationText(edit(), true);
    expect(edit().notice).toContain('512 characters');
    a.stageEquationText(edit(), { text: 'foo' + String.fromCharCode(0) + 'bar' });
    a.finishEquationText(edit(), true);
    expect(edit().text).toBe('foo' + String.fromCharCode(0) + 'bar');
    expect(edit().notice).toContain('NUL');
    expect(edit()).toMatchObject({ name: 'Discard this label', variableName: 'DiscardAlias' });
    a.finishEquationText(edit(), false);
    expect(a.store.getState().equationText).toBeNull();
    expect(working()).toBe(original);
    expect(a.store.getState().undoStack).toEqual([]);
    expect(api.saveDraft).not.toHaveBeenCalled();
  });

  it.each([
    ['name', { name: '\uFEFFAlpha', unit: 'A' }],
    ['unit', { name: 'Alpha', unit: 'A\uFEFF' }],
  ] as const)('preserves a server-valid legacy FEFF %s through text-only Apply, Undo and Redo', async (_, declaration) => {
    const { a, api, first, edit, working } = await formulaFixture({ ...declaration, shape: 'Scalar', scope: 'Sample' });
    const original = working();
    const firstEquation = first.equation!;
    a.beginEquationText('preProcessChain', first.id);
    const text = firstEquation.text + '+1';
    a.stageEquationText(edit(), { text });
    a.finishEquationText(edit(), true);
    expect(a.store.getState().equationText).toBeNull();
    expect(working().preProcessChain[0].equation).toEqual({ ...firstEquation, text });
    expect(working().preProcessChain[0].equation?.operands).toBe(firstEquation.operands);
    expect(a.store.getState().undoStack).toHaveLength(1);
    a.session.undo?.();
    expect(working()).toBe(original);
    a.session.redo?.();
    expect(working().preProcessChain[0].equation).toEqual({ ...firstEquation, text });
    expect(working().preProcessChain[0].equation?.operands).toBe(firstEquation.operands);
    expect(api.saveDraft).not.toHaveBeenCalled();
  });

  it('preserves invalid input drafts, and adding then removing an input makes no undo entry', async () => {
    const { a, first, edit, working } = await formulaFixture();
    const original = working();
    const operands = first.equation!.operands;
    a.beginEquationText('preProcessChain', first.id);
    a.stageEquationText(edit(), { operands: [...operands, { name: 'alpha', shape: 'Scalar', scope: 'Sample' }] });
    a.finishEquationText(edit(), true);
    expect(edit().operandIssue).toMatchObject({ index: 1, field: 'name' });
    expect(edit().operands[1].name).toBe('alpha');
    expect(working()).toBe(original);
    a.stageEquationText(edit(), { operands: operands.map((operand) => ({ ...operand, unit: null, isResult: false })) });
    a.finishEquationText(edit(), true);
    expect(a.store.getState().equationText).toBeNull();
    expect(a.store.getState().undoStack).toEqual([]);
    expect(working()).toBe(original);
  });

  it('rejects obsolete callbacks while hidden or returned, and never applies an A→B→A source edit', async () => {
    const { a, first, edit, working } = await formulaFixture();
    const original = working();
    a.setEquationTextVisible(false);
    a.beginEquationText('preProcessChain', first.id);
    expect(a.store.getState().equationText).toBeNull();
    a.setEquationTextVisible(true);
    a.beginEquationText('preProcessChain', first.id);
    a.stageEquationText(edit(), { text: '2*[Alpha]', name: 'Held across tabs', variableName: 'HeldAlias' });
    const preHide = edit();
    a.setEquationTextVisible(false);
    a.finishEquationText(preHide, true);
    a.finishEquationText(edit(), true);
    a.stageEquationText(preHide, { name: 'Obsolete', variableName: 'ObsoleteAlias' });
    expect(working()).toBe(original);
    expect(edit()).toMatchObject({ text: '2*[Alpha]', name: 'Held across tabs', variableName: 'HeldAlias' });
    a.setEquationTextVisible(true);
    a.finishEquationText(preHide, true);
    expect(working()).toBe(original);
    a.setField('processing', { ...original, preProcessChain: [{ ...first, name: 'Changed' }, ...original.preProcessChain.slice(1)] });
    a.setField('processing', original);
    const undoBeforeApply = a.store.getState().undoStack;
    a.finishEquationText(edit(), true);
    expect(working()).toBe(original);
    expect(edit().stale).toBe(true);
    expect(a.store.getState().undoStack).toBe(undoBeforeApply);
    a.finishEquationText(edit(), false);
    expect(a.store.getState().equationText).toBeNull();
  });

  it('locates duplicate changed names across enabled equations in either chain without touching the dependent', async () => {
    const { api, first, second } = await formulaFixture();
    const originalAlias = first.parameters.variableName;
    const dependent = { ...second, equation: { kind: 'Formula', text: `2*[${originalAlias}]`,
      operands: [{ name: originalAlias, shape: 'Scalar', scope: 'Sample' }] } };
    const processing = { preProcessChain: [first], postProcessChain: [dependent] };
    const a = createMethodEditorController({ methodType: 'TimeDrive', name: 'Two chains',
      configuration: { ...defaultTimeDrive(capabilitiesFixture.targetModel), processing } }, api);
    await a.load();
    a.setEquationTextVisible(true);
    const original = a.store.getState().fields.processing!;
    const draft = () => a.store.getState().equationText!;
    a.beginEquationText('preProcessChain', first.id);
    const name = second.name!.toUpperCase();
    const variableName = second.parameters.variableName.toLowerCase();
    a.stageEquationText(draft(), { name, variableName });
    a.finishEquationText(draft(), true);
    expect(draft()).toMatchObject({ name, variableName, nameIssue: { field: 'name', message: expect.stringContaining('already') } });
    a.stageEquationText(draft(), { name: 'Unique step name' });
    expect(draft().nameIssue).toBeUndefined();
    a.finishEquationText(draft(), true);
    expect(draft()).toMatchObject({ variableName, nameIssue: { field: 'variableName', message: expect.stringContaining('already') } });
    expect(a.store.getState().fields.processing).toBe(original);
    expect(a.store.getState().undoStack).toEqual([]);
    a.stageEquationText(draft(), { variableName: 'Unique_alias' });
    a.finishEquationText(draft(), true);
    const changed = a.store.getState().fields.processing!;
    expect(changed.preProcessChain[0]).toMatchObject({ id: first.id, name: 'Unique step name', parameters: { variableName: 'Unique_alias' } });
    expect(changed.preProcessChain[0].equation).toBe(original.preProcessChain[0].equation);
    expect(changed.postProcessChain).toBe(original.postProcessChain);
    expect(changed.postProcessChain[0]).toBe(original.postProcessChain[0]);
    expect(changed.postProcessChain[0]).toMatchObject({ dependsOn: [first.id], equation: dependent.equation });
    expect(a.store.getState().undoStack).toHaveLength(1);
  });

  it('keeps edited names raw on a syntax error and does not revalidate or reserialize unchanged legacy fields', async () => {
    const { a, first, second, edit, working } = await formulaFixture();
    const legacy = { ...first, parameters: { variableName: second.parameters.variableName } };
    delete legacy.equation;
    a.setField('processing', { ...working(), preProcessChain: [legacy, second] });
    const original = working();
    const historyBefore = a.store.getState().undoStack;
    a.beginEquationText('preProcessChain', first.id);
    for (const [field, value] of [['name', '\u0085'], ['name', 'n'.repeat(101)],
      ['variableName', '1variable'], ['variableName', 'Variable\n']] as const) {
      a.stageEquationText(edit(), { name: legacy.name ?? '', variableName: legacy.parameters.variableName, [field]: value });
      a.finishEquationText(edit(), true);
      expect(edit()).toMatchObject({ [field]: value, nameIssue: { field } });
      expect(working()).toBe(original);
      expect(a.store.getState().undoStack).toBe(historyBefore);
    }
    // An existing alias shared by older data and an omitted Equation definition are not rewritten or validated by a label-only edit.
    a.stageEquationText(edit(), { name: 'n'.repeat(100), variableName: legacy.parameters.variableName });
    a.finishEquationText(edit(), true);
    expect(working().preProcessChain[0]).toEqual({ ...legacy, name: 'n'.repeat(100) });
    expect(working().preProcessChain[0].parameters).toBe(legacy.parameters);
    expect(working().preProcessChain[0]).not.toHaveProperty('equation');
    expect(working().preProcessChain[1]).toBe(second);
    expect(a.store.getState().undoStack).toHaveLength(historyBefore.length + 1);
  });

  it('requires the same selected step, saved revision and draft version after opening', async () => {
    const { a, first, second, edit, working } = await formulaFixture();
    const original = working();
    a.beginEquationText('preProcessChain', first.id);
    a.stageEquationText(edit(), { text: '2*[Alpha]' });
    a.invalidateEquationText();
    a.beginEquationText('preProcessChain', second.id);
    a.finishEquationText(edit(), true);
    expect(edit().step.id).toBe(first.id);
    expect(working()).toBe(original);
    a.finishEquationText(edit(), false);
    a.beginEquationText('preProcessChain', first.id);
    a.stageEquationText(edit(), { text: '3*[Alpha]' });
    a.store.setState((state) => ({
      detail: state.detail && { ...state.detail, draftVersion: state.detail.draftVersion + 1, processingRevision: 'p1-later' },
    }));
    a.finishEquationText(edit(), true);
    expect(edit().stale).toBe(true);
    expect(working()).toBe(original);
    expect(a.store.getState().undoStack).toEqual([]);
  });
});

describe('methodEditorStore', () => {
  it('declines persisted Thermal with no precision projection and preserves local work when a stale snapshot lacks it', async () => {
    const rowId = crypto.randomUUID();
    const detail: WavelengthScanMethodDetail = {
      ...makeMethodDetail(), methodType: 'ThermalDenaturation', acquisitionType: null,
      configuration: { methodType: 'ThermalDenaturation', instrumentModel: 'Lambda 365+', schemaVersion: 1,
        wavelengthNm: 260.125, ramp: [{ id: rowId, startTemperatureC: 25, targetTemperatureC: 95, rampRateCPerMin: 2.375,
          intervalTemperatureC: 1, toleranceTemperatureC: 0.2, waitSeconds: 30.625, holdSeconds: 0, cycles: 1 }] },
    };
    const precise = { ...detail, thermalDecimalText: { wavelengthNm: '260.125000000000000000000001',
      ramp: [{ id: rowId, startTemperatureC: '25.0000000000000000000000001', targetTemperatureC: '95',
        rampRateCPerMin: '2.3750000000000000000000001', intervalTemperatureC: '1', toleranceTemperatureC: '0.2',
        waitSeconds: '30.6250000000000000000000001', holdSeconds: '0' }] } };
    const getMethod = vi.fn<MethodApiClient['getMethod']>().mockResolvedValueOnce(detail).mockResolvedValue(precise);
    const saveDraft = vi.fn<MethodApiClient['saveDraft']>().mockRejectedValue(
      new MethodCommandError(409, 'MethodDraftVersionConflict', '版本冲突', [], 2, { ...detail, draftVersion: 2 }));
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod, create: vi.fn(),
      list: vi.fn(), saveDraft, validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const unavailable = createMethodEditorController(detail.methodId, api);
    await unavailable.load();
    expect(unavailable.store.getState()).toMatchObject({
      detail: null, loadState: 'error', loadError: expect.stringContaining('Update the server and reopen'),
    });
    expect(await unavailable.saveDraft()).toBe(false);
    expect(saveDraft).not.toHaveBeenCalled();

    const ready = createMethodEditorController(detail.methodId, api);
    await ready.load();
    ready.setField('name', 'Only rename');
    expect(await ready.saveDraft()).toBe(false);
    expect(saveDraft).toHaveBeenCalledExactlyOnceWith(detail.methodId, expect.objectContaining({
      name: 'Only rename', expectedDraftVersion: 1, thermalDecimalText: precise.thermalDecimalText,
    }));
    expect(ready.store.getState()).toMatchObject({ busy: null, conflict: null, conflictDialogOpen: false,
      fields: { name: 'Only rename' }, actionError: expect.stringContaining('Edits are preserved') });
  });

  it('tracks same-alias edits and preserves precise Sipper values through an old-server conflict', async () => {
    const setup = { enabled: true, flush: false, fillSeconds: 2, purgeSeconds: 3, delaySeconds: 4, pumpSpeedRpm: 25 };
    const detail: WavelengthScanMethodDetail = {
      ...makeMethodDetail(), methodType: 'ScanningQuant', acquisitionType: null,
      configuration: { ...defaultScanningQuant('Lambda 365+'), accessories: { sipper: setup } },
      scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400', intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '255' },
      sipperDecimalText: { fillSeconds: '2.000000000000000000000000001', purgeSeconds: '3', delaySeconds: '4',
        pumpSpeedRpm: '25.0000000000000000000000001' },
    };
    const unprojected = { ...detail, sipperDecimalText: undefined };
    const getMethod = vi.fn<MethodApiClient['getMethod']>().mockResolvedValueOnce(unprojected).mockResolvedValue(detail);
    const saveDraft = vi.fn<MethodApiClient['saveDraft']>().mockRejectedValue(
      new MethodCommandError(409, 'MethodDraftVersionConflict', '版本冲突', [], 2, { ...unprojected, draftVersion: 2 }));
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod, create: vi.fn(),
      list: vi.fn(), saveDraft, validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const unavailable = createMethodEditorController(detail.methodId, api);
    await unavailable.load();
    expect(unavailable.store.getState()).toMatchObject({ loadState: 'error', loadError: expect.stringContaining('Sipper') });
    expect(await unavailable.saveDraft()).toBe(false);
    expect(saveDraft).not.toHaveBeenCalled();

    const ready = createMethodEditorController(detail.methodId, api);
    await ready.load();
    expect(ready.session.closeState()).toBe('clean');
    const edit = '25.0000000000000000000000002';
    expect(Number(edit)).toBe(setup.pumpSpeedRpm);
    ready.applyFields({ sipperDrafts: { pumpSpeedRpm: edit }, sipperDecimalText: { ...detail.sipperDecimalText, pumpSpeedRpm: edit } });
    expect(ready.session.closeState()).toBe('dirty');
    ready.session.undo?.();
    expect(ready.session.closeState()).toBe('clean');
    ready.session.redo?.();
    expect(ready.session.closeState()).toBe('dirty');
    ready.setField('name', 'Rename plus explicit precise edit');
    expect(await ready.saveDraft()).toBe(false);
    expect(saveDraft).toHaveBeenCalledExactlyOnceWith(detail.methodId, expect.objectContaining({
      name: 'Rename plus explicit precise edit', expectedDraftVersion: 1,
      sipperDecimalText: { ...detail.sipperDecimalText, pumpSpeedRpm: edit },
    }));
    expect(ready.store.getState()).toMatchObject({ busy: null, conflict: null, actionError: expect.stringContaining('Current edits are preserved'),
      fields: { name: 'Rename plus explicit precise edit', sipperDecimalText: { pumpSpeedRpm: edit } } });
  });

  it('forwards verified Sipper text on the currently supported Scan clone first save', async () => {
    const old = makeMethodDetail();
    const sipperDecimalText = { fillSeconds: '0.0000000000000000000000000001', pumpSpeedRpm: '25.0000000000000000000000001' };
    const source = makeMethodDetail({
      configuration: { ...old.configuration, accessories: { sipper: { enabled: false, fillSeconds: 1e-28, pumpSpeedRpm: 25 } } },
      sipperDecimalText,
    });
    const cloned = readMethodLibraryClone(source);
    expect(cloned?.sipperDecimalText).toEqual(sipperDecimalText);
    expect(readMethodLibraryClone({ ...source, sipperDecimalText: undefined })).toBeUndefined();
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue({ ...source, methodId: 'new', name: 'Clone' });
    const controller = createMethodEditorController({
      ...cloned!, name: 'Clone', origin: { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: source.draftVersion },
    }, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create,
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    expect(create).not.toHaveBeenCalled();
    expect(controller.store.getState().fields.sipperDecimalText).not.toBe(sipperDecimalText);
    expect(await controller.saveDraft()).toBe(true);
    expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ sipperDecimalText,
      origin: expect.objectContaining({ operation: 'Clone' }) }));
  });

  describe('verified Wavelength Program library clone with Sipper', () => {
    function fixture() {
      const waveId = crypto.randomUUID();
      const wavelengthDecimalText = [{ id: waveId, text: '270.0000000000000000000000001' }];
      const sipperDecimalText = { fillSeconds: '2.000000000000000000000000001', purgeSeconds: '3.000000000000000000000000001',
        delaySeconds: '4.000000000000000000000000001', pumpSpeedRpm: '25.0000000000000000000000001' };
      const sipper = { enabled: true, flush: false, fillSeconds: 2, purgeSeconds: 3, delaySeconds: 4, pumpSpeedRpm: 25 };
      const accessories = { sipper, stirrer: { enabled: false, speed: null, description: null } };
      const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
      const sampleTemplate = { ...template, rows: [{ ...row, sipper: { fillSecondsOverride: '1.23000' } }] };
      const configuration = { methodType: 'WavelengthProgram' as const, instrumentModel: 'Lambda 365+', schemaVersion: 1,
        wavelengths: [{ id: waveId, wavelengthNm: 270 }], accessories, sampleTemplate };
      const source: WavelengthScanMethodDetail = { ...makeMethodDetail(), methodType: 'WavelengthProgram', draftVersion: 3,
        acquisitionType: null, configuration, wavelengthDecimalText, sipperDecimalText };
      return { source, sipper, accessories, sampleTemplate, configuration, wavelengthDecimalText, sipperDecimalText };
    }

    it('preserves the disabled Lambda 365+ Sipper without weakening the precision gate', () => {
      const { source, sipper, configuration, accessories, sipperDecimalText } = fixture();
      const disabled = { ...sipper, enabled: false };
      const config = { ...configuration, accessories: { ...accessories, sipper: disabled } };
      const dormant = { ...source, configuration: config };
      expect(readMethodLibraryClone(dormant)).toMatchObject({ configuration: config, sipperDecimalText });
      expect(readMethodLibraryClone({ ...dormant, sipperDecimalText: undefined })).toBeUndefined();
      expect(readMethodLibraryClone({ ...dormant, sipperDecimalText: { ...sipperDecimalText, fillSeconds: '3' } })).toBeUndefined();
    });

    it('stages an independent exact copy and forwards the saved wavelength and Sipper inputs only after explicit save', async () => {
      const { source, sipper, configuration, wavelengthDecimalText, sipperDecimalText } = fixture();
      expect(readMethodLibraryClone({ ...source, configuration: { ...configuration, accessories: { sipper } } })).toBeDefined();
      const draft = readMethodLibraryClone(source);
      expect(draft).toMatchObject({ configuration, wavelengthDecimalText, sipperDecimalText });
      const origin = { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: source.draftVersion } as const;
      const created = { ...source, methodId: 'new-sipper-method', name: 'Sipper copy', draftVersion: 1, origin };
      const create = vi.fn<MethodApiClient['create']>().mockResolvedValue(created);
      const saveDraft = vi.fn();
      const controller = createMethodEditorController({ ...draft!, name: created.name, origin }, createFakeMethodApi({
        getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create, saveDraft,
        list: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
      }));
      await controller.load();
      const staged = controller.store.getState();
      expect(staged.detail?.configuration).toEqual(configuration);
      expect(staged.detail?.configuration).not.toBe(configuration);
      expect(staged.fields.sampleTemplate?.rows[0]).not.toBe(configuration.sampleTemplate.rows[0]);
      expect(staged.fields.sipperDecimalText).not.toBe(sipperDecimalText);
      expect(create).not.toHaveBeenCalled();

      expect(await controller.saveDraft()).toBe(true);
      expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
        origin, configuration, wavelengthDecimalText, sipperDecimalText,
      }));
      expect(saveDraft).not.toHaveBeenCalled();
      expect(source.draftVersion).toBe(3);
      expect(source.configuration.sampleTemplate?.rows[0].sipper?.fillSecondsOverride).toBe('1.23000');
    });

    it('copies the saved Lambda 365+ Sipper profile with its exact RPM', async () => {
      const { source, configuration, sipper, wavelengthDecimalText, sipperDecimalText: exact } = fixture();
      const accessories = { sipper, stirrer: { enabled: true, speed: 'Low', description: 'Saved profile' } };
      const config = { ...configuration, accessories };
      const detail = { ...source, configuration: config, sipperDecimalText: exact };
      const draft = readMethodLibraryClone(detail);
      expect(draft?.configuration).toEqual(config);
      expect(readMethodLibraryClone({ ...detail, sipperDecimalText: { ...exact, pumpSpeedRpm: undefined } })).toBeUndefined();
      expect(readMethodLibraryClone({ ...detail, configuration: { ...config, accessories: { ...accessories,
        stirrer: { enabled: true, speed: 'Turbo' },
      } } })).toBeUndefined();
      const origin = { operation: 'Clone', sourceMethodId: detail.methodId, sourceDraftVersion: detail.draftVersion } as const;
      const create = vi.fn<MethodApiClient['create']>().mockResolvedValue({ ...detail, methodId: 'new', draftVersion: 1, origin });
      const controller = createMethodEditorController({ ...draft!, name: 'Offline Sipper copy', origin }, createFakeMethodApi({
        getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create, list: vi.fn(),
        saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
      }));
      await controller.load();
      expect(create).not.toHaveBeenCalled();
      expect(await controller.saveDraft()).toBe(true);
      expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ origin, configuration: config,
        sipperDecimalText: exact, wavelengthDecimalText }));
    });

    it('does not broaden clone admission to incomplete, native, archived, mixed or unsupported profiles', () => {
      const { source, sipper, accessories, sampleTemplate, configuration, sipperDecimalText } = fixture();
      const withConfig = (patch: Partial<typeof configuration>): WavelengthScanMethodDetail =>
        ({ ...source, configuration: { ...configuration, ...patch } });
      const withAccessories = (patch: NonNullable<typeof source.configuration.accessories>): WavelengthScanMethodDetail =>
        ({ ...source, configuration: { ...configuration, accessories: patch } });
      for (const refused of [
        { ...source, sipperDecimalText: undefined },
        { ...source, sipperDecimalText: { ...sipperDecimalText, fillSeconds: null } },
        { ...source, sipperDecimalText: { ...sipperDecimalText, pumpSpeedRpm: '26' } },
        { ...source, wavelengthDecimalText: undefined },
        { ...source, wavelengthDecimalText: [{ id: crypto.randomUUID(), text: '270' }] },
        { ...source, acquisitionType: 'MpWavelengthScan' },
        { ...source, archivedAtUtc: source.updatedAtUtc },
        withConfig({ instrumentModel: 'Lambda 365' }),
        withConfig({ schemaVersion: 2 }),
        withAccessories({ ...accessories, sipper: { ...sipper, enabled: false, fillSeconds: undefined } }),
        withAccessories({ ...accessories, sipper: { ...sipper, fillSeconds: undefined } }),
        { ...withAccessories({ sipper: { enabled: true } }), sipperDecimalText: undefined },
        withAccessories({ ...accessories, stirrer: { enabled: true, speed: 'Turbo' } }),
        withAccessories({ ...accessories, stirrer: { enabled: false, speed: 'High' } }),
        withAccessories({ ...accessories, stirrer: { enabled: false, description: 'dormant authored text' } }),
        withAccessories({ ...accessories, stirrer: { enabled: false, ...{ future: true } } }),
        withAccessories({ ...accessories, sipper: { ...sipper, ...{ future: true } } }),
        withAccessories({ ...accessories, ...{ anotherAccessory: { enabled: false } } }),
        withAccessories({ ...accessories, peltier: { enabled: false, kind: 'Routine' } }),
        withConfig({ sampleTemplate: { ...sampleTemplate, rows: [{ ...sampleTemplate.rows[0], ...{ autoSampler: { position: 2 } } }] } }),
        { ...source, configuration: { ...configuration, processing: { preProcessChain: [newProcessingStep('Equation', [])], postProcessChain: [] } } },
      ]) expect(readMethodLibraryClone(refused)).toBeUndefined();
    });
  });

  it('tracks an AutoSampler same-Number edit and retains old-server guarded local work and row identity', async () => {
    const original = makeMethodDetail();
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const placed = { ...template, rows: [{ ...row, autoSampler: { position: 2, returnPosition: 'Original',
      probeDepthMmOverride: '108.001230000000000000000000000' } }] };
    const exact = { probeDepthMm: '130.0000000000000000000000001', fillSeconds: '0' };
    const settings = { enabled: false, model: 'S23', trayPositions: 96, autozeroPosition: 1, flush: false, probeDepthMm: 130, fillSeconds: 0 };
    const source = makeMethodDetail({ configuration: { ...original.configuration, sampleTemplate: placed,
      accessories: { legacyAutoSampler: settings } }, autoSamplerDecimalText: exact });
    const unprojected = { ...source, autoSamplerDecimalText: undefined };
    const getMethod = vi.fn<MethodApiClient['getMethod']>().mockResolvedValueOnce(unprojected).mockResolvedValue(source);
    const saveDraft = vi.fn<MethodApiClient['saveDraft']>().mockRejectedValue(
      new MethodCommandError(409, 'MethodDraftVersionConflict', '版本冲突', [], 2, { ...unprojected, draftVersion: 2 }));
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod, create: vi.fn(),
      list: vi.fn(), saveDraft, validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const unavailable = createMethodEditorController(source.methodId, api);
    await unavailable.load();
    expect(unavailable.store.getState()).toMatchObject({ loadState: 'error', loadError: expect.stringContaining('autosampler') });
    expect(await unavailable.saveDraft()).toBe(false);
    expect(saveDraft).not.toHaveBeenCalled();

    const ready = createMethodEditorController(source.methodId, api);
    await ready.load();
    expect(ready.session.closeState()).toBe('clean');
    const edit = '130.0000000000000000000000002';
    expect(Number(edit)).toBe(settings.probeDepthMm);
    ready.applyFields({ samplerDraftInputs: { probeDepthMm: edit }, autoSamplerDecimalText: { ...exact, probeDepthMm: edit } });
    expect(ready.session.closeState()).toBe('dirty');
    expect(ready.store.getState().fields.sampleTemplate).toBe(placed);
    ready.session.undo?.();
    expect(ready.session.closeState()).toBe('clean');
    ready.session.redo?.();
    expect(await ready.saveDraft()).toBe(false);
    expect(saveDraft).toHaveBeenCalledExactlyOnceWith(source.methodId, expect.objectContaining({
      autoSamplerDecimalText: { ...exact, probeDepthMm: edit },
      configuration: expect.objectContaining({ sampleTemplate: placed, accessories: { legacyAutoSampler: settings } }),
    }));
    expect(ready.store.getState()).toMatchObject({ busy: null, conflict: null, actionError: expect.stringContaining('Current edits are preserved'),
      fields: { autoSamplerDecimalText: { probeDepthMm: edit } } });
  });

  it('passes verified sampler text only through the existing Scan clone eligibility', async () => {
    const source = makeMethodDetail();
    const exact = { probeDepthMm: '130.0000000000000000000000001', fillSeconds: '0' };
    source.configuration.accessories = { legacyAutoSampler: { enabled: false, probeDepthMm: 130, fillSeconds: 0 } };
    source.autoSamplerDecimalText = exact;
    const cloned = readMethodLibraryClone(source);
    expect(cloned?.autoSamplerDecimalText).toEqual(exact);
    expect(readMethodLibraryClone({ ...source, autoSamplerDecimalText: undefined })).toBeUndefined();
    expect(readMethodLibraryClone({ ...source, methodType: 'ScanningQuant',
      configuration: { ...defaultScanningQuant('Lambda 365+'), accessories: source.configuration.accessories } })).toBeUndefined();
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue({ ...source, methodId: 'sampler-copy', name: 'Exact clone' });
    const controller = createMethodEditorController({
      ...cloned!, name: 'Exact clone', origin: { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: source.draftVersion },
    }, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create,
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    expect(create).not.toHaveBeenCalled();
    expect(controller.store.getState().fields.autoSamplerDecimalText).not.toBe(exact);
    expect(await controller.saveDraft()).toBe(true);
    expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      autoSamplerDecimalText: exact, origin: expect.objectContaining({ operation: 'Clone' }),
    }));
  });

  it('tracks PTCK same-alias accepted text separately from raw and preserves holder/row through stale guard', async () => {
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const placed = { ...template, rows: [{ ...row, cell: 3 }] };
    const peltier = { kind: 'PTCK', enabled: true, targetTemperatureC: 55,
      ptck: { errorRangeC: 0.5, predicted: true, correction: { startC: 30, endC: 90, intervalC: 5, errorRangeC: 0.25,
        probe: 'Probe 1', precise: true, rateCPerMin: 5, holdMinutes: 3, waitMinutes: 0 } } };
    const holder = { enabled: true, slotCount: 6, enabledSlots: [1, 3, 6], autozeroEveryCell: false, autozeroCell: 2 };
    const exact = { targetTemperatureC: '55.0000000000000000000000001', ptck: { errorRangeC: '0.5',
      correction: { startC: '30', endC: '90', intervalC: '5', errorRangeC: '0.2500000000000000000000000001',
        rateCPerMin: '5', holdMinutes: '3', waitMinutes: '0' } } };
    const source: WavelengthScanMethodDetail = { ...makeMethodDetail(), methodType: 'ScanningQuant', acquisitionType: null,
      configuration: { ...defaultScanningQuant('Lambda 365+'), sampleTemplate: placed, accessories: { peltier, linearCellChanger: holder } },
      scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400', intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '255' },
      peltierDecimalText: exact };
    const copiedWithoutProjection = { ...source, peltierDecimalText: undefined };
    const getMethod = vi.fn<MethodApiClient['getMethod']>().mockResolvedValueOnce(copiedWithoutProjection).mockResolvedValue(source);
    const saveDraft = vi.fn<MethodApiClient['saveDraft']>().mockRejectedValue(
      new MethodCommandError(409, 'MethodDraftVersionConflict', '版本冲突', [], 2, { ...copiedWithoutProjection, draftVersion: 2 }));
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod, create: vi.fn(), list: vi.fn(), saveDraft,
      validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const old = createMethodEditorController(source.methodId, api);
    await old.load();
    expect(old.store.getState()).toMatchObject({ loadState: 'error', loadError: expect.stringContaining('temperature') });
    expect(await old.saveDraft()).toBe(false);
    const ready = createMethodEditorController(source.methodId, api);
    await ready.load();
    expect(ready.session.closeState()).toBe('clean');
    const edit = '0.2500000000000000000000000002';
    expect(Number(edit)).toBe(peltier.ptck.correction.errorRangeC);
    ready.applyFields({ temperatureDraftInputs: { 'ptck.correction.errorRangeC': edit },
      temperatureDecimalInputs: { ...ready.store.getState().fields.temperatureDecimalInputs, 'ptck.correction.errorRangeC': edit } });
    expect(ready.session.closeState()).toBe('dirty');
    expect(ready.store.getState().fields.sampleTemplate).toBe(placed);
    ready.session.undo?.();
    expect(ready.session.closeState()).toBe('clean');
    ready.session.redo?.();
    ready.setField('name', 'PTCK target retained');
    expect(await ready.saveDraft()).toBe(false);
    expect(saveDraft).toHaveBeenCalledExactlyOnceWith(source.methodId, expect.objectContaining({
      name: 'PTCK target retained', peltierDecimalText: { ...exact, ptck: { ...exact.ptck,
        correction: { ...exact.ptck.correction, errorRangeC: edit } } },
    }));
    expect(ready.store.getState()).toMatchObject({ busy: null, conflict: null, actionError: expect.stringContaining('Current edits are preserved'),
      fields: { sampleTemplate: placed, accessories: { linearCellChanger: holder }, temperatureDecimalInputs: { 'ptck.correction.errorRangeC': edit } } });
  });

  it('forwards only safe exact Peltier values for an already-eligible Scan clone', async () => {
    const source = makeMethodDetail();
    const exact = { targetTemperatureC: '0', ptck: { correction: { rateCPerMin: '0.0000000000000000000000000001' } } };
    source.configuration.accessories = { peltier: { enabled: false, kind: 'PTCK', targetTemperatureC: 0,
      ptck: { correction: { rateCPerMin: 1e-28 } } } };
    source.peltierDecimalText = exact;
    const cloned = readMethodLibraryClone(source);
    expect(cloned?.peltierDecimalText).toEqual(exact);
    expect(readMethodLibraryClone({ ...source, peltierDecimalText: undefined })).toBeUndefined();
    expect(readMethodLibraryClone({ ...source, methodType: 'ScanningQuant',
      configuration: { ...defaultScanningQuant('Lambda 365+'), accessories: source.configuration.accessories } })).toBeUndefined();
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue({ ...source, methodId: 'peltier-copy', name: 'Exact clone' });
    const controller = createMethodEditorController({
      ...cloned!, name: 'Exact clone', origin: { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: source.draftVersion },
    }, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create, list: vi.fn(),
      saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    expect(create).not.toHaveBeenCalled();
    expect(await controller.saveDraft()).toBe(true);
    expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      peltierDecimalText: exact, origin: expect.objectContaining({ operation: 'Clone' }),
    }));
  });

  it('clones an exact active Wavelength Program PTCK and separately preserves unsaved edits in Save As', async () => {
    const waveId = crypto.randomUUID();
    const rate = '79228162514264337593543950335';
    const peltier = { kind: 'PTCK', enabled: true, targetTemperatureC: 55, ptck: { predicted: true, monitor: 'Probe 1',
      errorRangeC: 0.5, correction: { startC: 30, endC: 90, intervalC: 5, errorRangeC: 0.25, probe: 'Probe 1',
        precise: true, rateCPerMin: Number(rate), holdMinutes: 3, waitMinutes: 0 } } };
    const holder = { enabled: true, slotCount: 6, enabledSlots: [1, 3, 6], autozeroEveryCell: false, autozeroCell: 2 };
    const exact = { targetTemperatureC: '55.0000000000000000000000001', ptck: { errorRangeC: '0.5000000000000000000000000001',
      correction: { startC: '30.0000000000000000000000001', endC: '90.0000000000000000000000001',
        intervalC: '5.000000000000000000000000001', errorRangeC: '0.2500000000000000000000000001',
        rateCPerMin: rate, holdMinutes: '3.000000000000000000000000001', waitMinutes: '0' } } };
    const wavelengthDecimalText = [{ id: waveId, text: '270.00000000000000000000000001' }];
    const config = { methodType: 'WavelengthProgram' as const, schemaVersion: 1, instrumentModel: 'Lambda 365+',
      wavelengths: [{ id: waveId, wavelengthNm: 270 }], accessories: { peltier, linearCellChanger: holder } };
    const source: WavelengthScanMethodDetail = { ...makeMethodDetail(), methodType: 'WavelengthProgram', acquisitionType: null,
      draftVersion: 2, configuration: config, wavelengthDecimalText, peltierDecimalText: exact };
    const withConfig = (configuration: WavelengthScanMethodDetail['configuration']) => ({ ...source, configuration });
    const withAccessories = (accessories: NonNullable<WavelengthScanMethodDetail['configuration']['accessories']>) =>
      withConfig({ ...config, accessories });
    for (const refused of [
      { ...source, wavelengthDecimalText: undefined }, { ...source, peltierDecimalText: undefined },
      { ...source, peltierDecimalText: { ...exact, targetTemperatureC: '56' } },
      withConfig({ ...config, instrumentModel: 'Lambda 365' }),
      withConfig({ ...config, processing: { preProcessChain: [{ ...newProcessingStep('Equation', []), enabled: false }], postProcessChain: [] } }),
      withAccessories({ peltier: { ...peltier, enabled: false }, linearCellChanger: holder }),
      withAccessories({ peltier: { ...peltier, ptck: { ...peltier.ptck, predicted: false } }, linearCellChanger: holder }),
      withAccessories({ peltier: { ...peltier, ptck: { ...peltier.ptck, correction: { ...peltier.ptck.correction, errorRangeC: undefined } } }, linearCellChanger: holder }),
      withAccessories({ peltier, linearCellChanger: { ...holder, enabled: false } }),
      withAccessories({ peltier, linearCellChanger: { ...holder, slotCount: 1 } }),
      withAccessories({ ...config.accessories, sipper: { enabled: false } }),
      { ...withConfig({ ...config, accessories: { peltier: { enabled: true, kind: 'PTCK' }, linearCellChanger: holder } }),
        peltierDecimalText: undefined },
    ]) expect(readMethodLibraryClone(refused)).toBeUndefined();
    const draft = readMethodLibraryClone(source);
    expect(draft?.configuration).toEqual(config);
    expect(draft?.peltierDecimalText).toEqual(exact);
    const created = { ...source, methodId: 'ptck-new', name: 'Exact PTCK copy', draftVersion: 1 };
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue(created);
    const saveDraft = vi.fn<MethodApiClient['saveDraft']>();
    const api = createFakeMethodApi({ getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(async () => source), create,
      list: vi.fn(), saveDraft, validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn() });
    const origin = { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: 2 } as const;
    const clone = createMethodEditorController({ ...draft!, name: created.name, origin }, api);
    await clone.load();
    expect(clone.store.getState().fields.accessories).toEqual(config.accessories);
    expect(create).not.toHaveBeenCalled();
    expect(await clone.saveDraft()).toBe(true);
    expect(create).toHaveBeenNthCalledWith(1, expect.objectContaining({
      origin, wavelengthDecimalText, peltierDecimalText: exact,
      configuration: expect.objectContaining({ accessories: config.accessories }),
    }));

    const existing = createMethodEditorController(source.methodId, api);
    await existing.load();
    const edited = '0.2500000000000000000000000002';
    existing.applyFields({ temperatureDraftInputs: { 'ptck.correction.errorRangeC': edited }, temperatureDecimalInputs: {
      ...existing.store.getState().fields.temperatureDecimalInputs, 'ptck.correction.errorRangeC': edited,
    } });
    expect(await existing.saveMethodCopy({ name: created.name, description: '' })).toEqual(created);
    expect(create).toHaveBeenNthCalledWith(2, expect.objectContaining({
      origin: { ...origin, operation: 'SaveAs' }, wavelengthDecimalText,
      peltierDecimalText: { ...exact, ptck: { ...exact.ptck, correction: { ...exact.ptck.correction, errorRangeC: edited } } },
    }));
    expect(saveDraft).not.toHaveBeenCalled();
    expect(existing.session.closeState()).toBe('dirty');
    expect(existing.store.getState().methodId).toBe(source.methodId);
    expect(source.peltierDecimalText?.ptck?.correction?.errorRangeC).toBe(exact.ptck.correction.errorRangeC);
  });

  it.each([false, true])('copies linked nonprecise PTCK without fabricating dormant settings (present: %s)', async withDormant => {
    const waveId = crypto.randomUUID();
    const wavelengthDecimalText = [{ id: waveId, text: '270.00000000000000000000000001' }];
    const correction = { precise: false, probe: 'Probe 2', startC: 30, endC: 90, intervalC: 5, errorRangeC: 0.25,
      ...(withDormant ? { holdMinutes: 3, waitMinutes: 0 } : {}) };
    const exactCorrection = { startC: '30.0000000000000000000000001', endC: '90', intervalC: '5', errorRangeC: '0.25',
      ...(withDormant ? { holdMinutes: '3.000000000000000000000000001', waitMinutes: '0' } : {}) };
    const peltier = { kind: 'PTCK', enabled: true, targetTemperatureC: 55,
      ptck: { predicted: true, errorRangeC: 0.5, correction } };
    const exact = { targetTemperatureC: '55', ptck: { errorRangeC: '0.5', correction: exactCorrection } };
    const holder = { enabled: true, slotCount: 6, enabledSlots: [1, 3, 6], autozeroEveryCell: true };
    const configuration = { methodType: 'WavelengthProgram' as const, schemaVersion: 1, instrumentModel: 'Lambda 365+',
      wavelengths: [{ id: waveId, wavelengthNm: 270 }], accessories: { peltier, linearCellChanger: holder } };
    const source: WavelengthScanMethodDetail = { ...makeMethodDetail(), methodType: 'WavelengthProgram', acquisitionType: null,
      draftVersion: 2, configuration, peltierDecimalText: exact, wavelengthDecimalText };
    const draft = readMethodLibraryClone(source);
    expect(draft?.configuration).toEqual(configuration);
    expect(readMethodLibraryClone({ ...source, peltierDecimalText: { ...exact, ptck: { ...exact.ptck,
      correction: withDormant ? { ...exactCorrection, holdMinutes: undefined } : { ...exactCorrection, startC: undefined },
    } } })).toBeUndefined();
    const origin = { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: source.draftVersion } as const;
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue({ ...source, methodId: 'new', draftVersion: 1, origin });
    const controller = createMethodEditorController({ ...draft!, name: 'Nonprecise PTCK copy', origin }, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create, list: vi.fn(),
      saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    expect(create).not.toHaveBeenCalled();
    expect(await controller.saveDraft()).toBe(true);
    expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ origin, configuration,
      peltierDecimalText: exact, wavelengthDecimalText }));
  });

  it.each([
    ['ScanningQuant', false], ['WavelengthQuant', false], ['ScanningQuant', true], ['WavelengthQuant', true],
  ] as const)('first-saves an eligible %s prepared clone (dilution=%s) from its source snapshot', async (methodType, diluted) => {
      const wave = crypto.randomUUID();
      const [first, second] = [crypto.randomUUID(), crypto.randomUUID()];
      const sampleTemplate: SampleTemplate = {
        columns: [], preparationMode: diluted ? 'DissolvedAndDilution' : 'DissolvedSolid', rows: [first, second].map((id, index) => ({
          id, sampleId: id, type: 'Standard', concentration: '77.000', values: {},
          groupId: null, description: null, comments: null, factor: null,
          dissolvedSolid: { weightMg: index ? '20.0000' : '0010.0000', preparationVolumeMl: '5.00',
            ...(diluted ? { dilution: { aliquotVolumeMl: '002.50000', finalVolumeMl: '5.0000' } } : {}) },
        })),
      };
      const calibration = { ...defaultCalibration, type: 'SingleStandard', standardLevel: diluted ? '1.000' : '2.000',
        standards: [{ rowId: second, response: null, excluded: false }, { rowId: first, response: '0.500', excluded: false }] };
      const quant = { componentName: 'Synthetic', concentrationUnit: 'mg/mL', ordinateMode: 'Wavelength', baselineMode: 'None' };
      const config: WavelengthScanMethodDetail['configuration'] = methodType === 'ScanningQuant'
        ? { ...defaultScanningQuant('Lambda 365+'), quant: { ...quant, signalStartNm: '255', signalEndNm: null, basePoint1Nm: null, basePoint2Nm: null }, sampleTemplate, calibration }
        : { methodType, schemaVersion: 1, instrumentModel: 'Lambda 365+', wavelengths: [{ id: wave, wavelengthNm: 562 }],
          analyticalWavelengthId: wave, quant: { ...quant, signalEndWavelengthId: null, basePoint1WavelengthId: null,
            basePoint2WavelengthId: null }, sampleTemplate, calibration };
      const optical = methodType === 'ScanningQuant'
        ? { scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400.000000000000000000001',
          intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '255' } }
        : { wavelengthDecimalText: [{ id: wave, text: '562.000000000000000000001' }] };
      const source: WavelengthScanMethodDetail = { ...makeMethodDetail(), methodType, acquisitionType: null, draftVersion: 2,
        configuration: config, ...optical };
      const authoring = { ...capabilitiesFixture, quantDissolvedSolidPreparationVersion: 1, quantDissolvedAndDilutionPreparationVersion: 1 };
      const solidClone = { ...authoring, quantDissolvedSolidCloneVersion: 1 };
      const capabilities = { ...solidClone, quantDissolvedAndDilutionCloneVersion: 1 };
      expect(readMethodLibraryClone(source, authoring)).toBeUndefined(); // Authoring support does not imply clone.
      expect(readMethodLibraryClone({ ...source, scanningQuantDecimalText: null, wavelengthDecimalText: null }, capabilities)).toBeUndefined();
      if (diluted) {
        expect(readMethodLibraryClone(source, solidClone)).toBeUndefined(); // Actual #146 advertises only this clone lane.
        expect(readMethodLibraryClone(source, { ...capabilities, quantDissolvedAndDilutionPreparationVersion: undefined })).toBeUndefined();
      }
      for (const preparationMode of ['Concentration', 'DissolvedSolid']) {
        expect(readMethodLibraryClone({ ...source, configuration: { ...config,
          sampleTemplate: { ...sampleTemplate, preparationMode, rows: sampleTemplate.rows.map(row => ({ ...row,
            dissolvedSolid: { weightMg: row.dissolvedSolid?.weightMg ?? null,
              preparationVolumeMl: row.dissolvedSolid?.preparationVolumeMl ?? null,
              dilution: { aliquotVolumeMl: null, finalVolumeMl: null } },
          })) },
        } }, capabilities)).toBeUndefined();
      }

      const clone = readMethodLibraryClone(source, diluted ? capabilities : solidClone)!;
      const origin = { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: 2 } as const;
      const create = vi.fn<MethodApiClient['create']>().mockResolvedValue({ ...source, methodId: 'solid-copy', draftVersion: 1, origin });
      const api: MethodApiClient = createFakeMethodApi({
        getCapabilities: vi.fn(async () => diluted ? capabilities : solidClone),
        getMethod: vi.fn(), create, list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), previewCalibration: vi.fn(),
        publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
      });
      const target = { ...clone, name: 'Solid copy', origin, newFolder: { name: 'Prepared copies' } };
      const downgraded = createMethodEditorController(target, createFakeMethodApi({
        ...api, getCapabilities: vi.fn(async () => diluted ? solidClone : authoring),
      }));
      await downgraded.load();
      expect(downgraded.store.getState().loadState).toBe('error');
      expect(await downgraded.saveDraft()).toBe(false);
      const controller = createMethodEditorController(target, api);
      await controller.load();
      expect(controller.store.getState().loadState).toBe('ready');
      expect(controller.openFormatTable()).toBe(false);
      expect(await controller.validate()).toBeNull();
      expect(await controller.requestCalibrationPreview(new AbortController().signal)).toBeNull();
      expect(api.validate).not.toHaveBeenCalled();
      expect(api.previewCalibration).not.toHaveBeenCalled();
      controller.setField('sampleTemplate', { ...sampleTemplate, rows: [] });
      expect(controller.store.getState().fields.sampleTemplate).toEqual(sampleTemplate);
      controller.setField('description', 'Preserve this new description');
      expect(create).not.toHaveBeenCalled();
      expect(await controller.saveDraft()).toBe(true);
      expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
        configuration: config, description: 'Preserve this new description', origin, newFolder: { name: 'Prepared copies' }, ...optical,
      }));
      expect(controller.store.getState().detail?.methodId).toBe('solid-copy');
    },
  );

  it('rejects Lambda 45 as a clone source even without accessories', () => {
    const source = makeMethodDetail();
    expect(readMethodLibraryClone({ ...source, configuration: { ...source.configuration, instrumentModel: 'Lambda 45' } })).toBeUndefined();
  });

  it('keeps Format Table local, blocks method commands beforehand, and applies one exact undo record', async () => {
    const source = makeMethodDetail();
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const existing = { ...template, rows: [{ ...row, factor: '0.0250050000010000' }] };
    source.configuration.sampleTemplate = existing;
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(async () => source), create: vi.fn(),
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const controller = createMethodEditorController(source.methodId, api);
    await controller.load();
    expect(controller.openFormatTable()).toBe(true);
    expect(await saveDocumentSession(controller.session)).toBe(false);
    expect(controller.session.closeState()).toBe('clean');
    controller.setFormatTableDirty(true);
    expect(controller.session.closeState()).toBe('resolve-edit');
    expect(await controller.saveDraft()).toBe(false);
    expect(await controller.publish()).toBeNull();
    expect(await controller.validate()).toBeNull();
    expect(api.saveDraft).not.toHaveBeenCalled();
    expect(api.publish).not.toHaveBeenCalled();
    expect(api.validate).not.toHaveBeenCalled();
    expect(controller.store.getState().undoStack).toHaveLength(0);
    expect(controller.store.getState().fields.sampleTemplate).toBe(existing);
    const display = { columns: [{ columnId: 'factor', digits: 2, precisionMode: 'DecimalPlaces' }] };
    expect(controller.finishFormatTable(display)).toBe(true);
    expect(controller.session.closeState()).toBe('dirty');
    expect(controller.store.getState().fields.sampleTemplate).toEqual({ ...existing, display });
    expect(controller.store.getState().undoStack).toHaveLength(1);
    controller.session.undo?.();
    expect(controller.store.getState().fields.sampleTemplate).toBe(existing);
    expect(controller.session.closeState()).toBe('clean');
  });

  it('prunes stale concentration on a mode-only change and restores it on undo', async () => {
    const source = makeMethodDetail();
    const { template } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const factor = { columnId: 'factor', hidden: true };
    const existing = { ...template, preparationMode: 'DissolvedSolid',
      display: { columns: [{ columnId: 'concentration' }, factor] } };
    source.configuration.sampleTemplate = existing;
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(async () => source), create: vi.fn(),
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const controller = createMethodEditorController(source.methodId, api);
    await controller.load();
    expect(controller.openFormatTable()).toBe(true);
    controller.setFormatTableDirty(true);
    expect(controller.finishFormatTable(undefined, undefined, undefined, { preparationMode: 'Dilution' })).toBe(true);
    expect(controller.store.getState().fields.sampleTemplate).toEqual({
      ...existing, preparationMode: 'Dilution', display: { columns: [factor] },
    });
    controller.session.undo?.();
    expect(controller.store.getState().fields.sampleTemplate).toEqual(existing);
  });

  it('opens Format for the exact current issue editSeq but refuses a target invalidated by an inline edit', async () => {
    const source = makeMethodDetail();
    const { template } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    source.configuration.sampleTemplate = { ...template, display: { columns: [{ columnId: 'factor', hidden: true }] } };
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(async () => source), create: vi.fn(),
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const controller = createMethodEditorController(source.methodId, api);
    await controller.load();
    const issue = { columnId: 'factor', editSeq: controller.store.getState().editSeq };
    const stopInline = controller.registerPendingEdit(() => controller.setField('description', 'New raw inline edit'));
    expect(controller.openFormatTable(issue)).toBe(false);
    stopInline();
    expect(controller.store.getState().fields.description).toBe('New raw inline edit');
    expect(controller.store.getState().formatTable).toBeNull();
    const current = controller.store.getState();
    expect(controller.openFormatTable({ ...issue, editSeq: current.editSeq })).toBe(true);
    expect(controller.store.getState().formatTable).toEqual({
      base: source.configuration.sampleTemplate, dirty: false, initialColumnId: 'factor',
    });
    expect(controller.finishFormatTable()).toBe(true);
    expect(controller.store.getState().fields.sampleTemplate).toBe(current.fields.sampleTemplate);
    expect(controller.store.getState().undoStack).toEqual(current.undoStack);
    expect(api.saveDraft).not.toHaveBeenCalled();
    expect(api.validate).not.toHaveBeenCalled();
  });

  it.each(['ScanningQuant', 'WavelengthQuant'] as const)(
    'copies untouched manual %s calibration verbatim, but still parses explicit changes', async methodType => {
      const [a, b, waveId] = [crypto.randomUUID(), crypto.randomUUID(), crypto.randomUUID()];
      const template: SampleTemplate = { columns: [], rows: [a, b].map((id, index) => ({
        id, sampleId: 'Standard ' + (index + 1), type: 'Standard', groupId: null, description: null, comments: null,
        concentration: index ? '2.00' : '1.00', factor: null, values: {},
      })) };
      const calibration = { ...defaultCalibration, type: 'SingleStandard', standardLevel: '3.0000',
        standards: [{ rowId: b, response: null, excluded: false }, { rowId: a, response: '4.0000', excluded: false }] };
      const shared = { schemaVersion: 1, instrumentModel: 'Lambda 365+', sampleTemplate: template, calibration };
      const source: WavelengthScanMethodDetail = methodType === 'ScanningQuant' ? {
        ...makeMethodDetail(), methodType,
        configuration: { ...defaultScanningQuant('Lambda 365+'), ...shared,
          acquisition: { startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480 },
          analyticalWavelengthNm: 260 },
        scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400', intervalNm: '1',
          speedNmPerMin: '480', analyticalWavelengthNm: '260' },
      } : {
        ...makeMethodDetail(), methodType,
        configuration: { ...shared, methodType, wavelengths: [{ id: waveId, wavelengthNm: 562 }], analyticalWavelengthId: waveId },
        wavelengthDecimalText: [{ id: waveId, text: '562' }],
      };
      const create = vi.fn<MethodApiClient['create']>().mockImplementation(async payload => ({
        ...source, ...payload, methodId: 'copy', name: payload.name, description: payload.description ?? null, draftVersion: 1,
      }));
      const saveDraft = vi.fn<MethodApiClient['saveDraft']>();
      const controller = createMethodEditorController(source.methodId, createFakeMethodApi({
        getMethod: vi.fn(async () => source), getCapabilities: vi.fn(async () => capabilitiesFixture), create, saveDraft,
        list: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
      }));
      await controller.load();
      expect(controller.store.getState().loadState).toBe('ready');
      const original = controller.store.getState().fields.calibration!;
      const copyInput = { name: 'Copy of manual Quant', description: 'Independent working copy' };

      expect(await controller.saveMethodCopy(copyInput)).not.toBeNull();
      expect(create).toHaveBeenNthCalledWith(1, expect.objectContaining({
        origin: { operation: 'SaveAs', sourceMethodId: source.methodId, sourceDraftVersion: source.draftVersion },
        configuration: expect.objectContaining({ calibration, sampleTemplate: template }),
      }));
      controller.setField('calibration', { ...original, standardLevel: '2.0000' });
      expect(await controller.saveMethodCopy(copyInput)).not.toBeNull();
      expect(create).toHaveBeenNthCalledWith(2, expect.objectContaining({
        configuration: expect.objectContaining({ calibration: { ...calibration, standardLevel: '2.0000',
          standards: [{ rowId: a, response: '4.0000', excluded: false }] } }),
      }));

      controller.setField('calibration', original);
      const changedTemplate = { ...template, rows: [{ ...template.rows[0]!, concentration: '4.00' }, template.rows[1]!] };
      controller.setField('sampleTemplate', changedTemplate);
      expect(await controller.saveMethodCopy(copyInput)).not.toBeNull();
      expect(create).toHaveBeenNthCalledWith(3, expect.objectContaining({
        configuration: expect.objectContaining({ sampleTemplate: changedTemplate,
          calibration: { ...calibration, standardLevel: '4', standards: [{ rowId: a, response: '4.0000', excluded: false }] } }),
      }));
      controller.setField('calibration', { ...original, controlTolerance: 'not valid' });
      expect(await controller.saveMethodCopy(copyInput)).toBeNull();
      expect(create).toHaveBeenCalledTimes(3);
      expect(saveDraft).not.toHaveBeenCalled();
      expect(source.configuration).toMatchObject({ calibration });

      controller.setField('sampleTemplate', template);
      const responses = [{ rowId: b, response: '8.1000', excluded: true }, { rowId: a, response: '4.0000', excluded: false }];
      controller.setField('calibration', { ...original, type: 'MultiStandard', standards: responses, controlTolerance: 'not valid' });
      expect(await controller.saveMethodCopy({ ...copyInput, omitCalibrationResponses: true })).toBeNull();
      expect(create).toHaveBeenCalledTimes(3);
      controller.setField('calibration', { ...original, type: 'MultiStandard', standards: responses });
      expect(await controller.saveMethodCopy({ ...copyInput, omitCalibrationResponses: false })).not.toBeNull();
      const normal = create.mock.calls[3]![0].configuration;
      if (normal.methodType !== 'ScanningQuant' && normal.methodType !== 'WavelengthQuant') throw new Error('Expected Quant');
      expect(normal.calibration?.standards).toEqual(expect.arrayContaining(responses));
      create.mockRejectedValueOnce(new Error('response interrupted'));
      expect(await controller.saveMethodCopy({ ...copyInput, omitCalibrationResponses: true })).toBeNull();
      const omitted = create.mock.calls[4]![0];
      expect(omitted).not.toHaveProperty('omitCalibrationResponses');
      expect(omitted.configuration).toEqual({ ...normal, calibration: { ...normal.calibration,
        standards: normal.calibration!.standards.map(row => ({ ...row, response: null })),
      } });
      expect(controller.hasPendingOrdinaryCopyOptions()).toBe(true);
      controller.setField('calibration', original);
      expect(await controller.saveMethodCopy({ ...copyInput, omitCalibrationResponses: false })).not.toBeNull();
      expect(create.mock.calls[5]![0]).toEqual(omitted);
      expect(source.configuration).toMatchObject({ calibration });
      expect(saveDraft).not.toHaveBeenCalled();

      create.mockClear();
      const origin = { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: source.draftVersion } as const;
      const draft = readMethodLibraryClone(source);
      expect(draft).toBeDefined();
      const stageClone = async () => {
        const clone = createMethodEditorController({ ...draft!, name: 'Staged manual clone', origin }, createFakeMethodApi({
          getMethod: vi.fn(), getCapabilities: vi.fn(async () => capabilitiesFixture), create, saveDraft,
          list: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
        }));
        await clone.load();
        return clone;
      };
      const pristine = await stageClone();
      expect(create).not.toHaveBeenCalled();
      pristine.setField('name', 'Renamed independent clone');
      expect(await pristine.saveDraft()).toBe(true);
      expect(create).toHaveBeenNthCalledWith(1, expect.objectContaining({ origin,
        configuration: expect.objectContaining({ calibration, sampleTemplate: template }) }));

      const edited = await stageClone();
      edited.setField('calibration', { ...edited.store.getState().fields.calibration!, standardLevel: '2.0000' });
      expect(await edited.saveDraft()).toBe(true);
      expect(create).toHaveBeenNthCalledWith(2, expect.objectContaining({ origin,
        configuration: expect.objectContaining({ calibration: { ...calibration, standardLevel: '2.0000',
          standards: [{ rowId: a, response: '4.0000', excluded: false }] } }) }));

      const editedSamples = await stageClone();
      editedSamples.setField('sampleTemplate', changedTemplate);
      expect(await editedSamples.saveDraft()).toBe(true);
      expect(create).toHaveBeenNthCalledWith(3, expect.objectContaining({ origin,
        configuration: expect.objectContaining({ sampleTemplate: changedTemplate,
          calibration: { ...calibration, standardLevel: '4', standards: [{ rowId: a, response: '4.0000', excluded: false }] } }) }));
      expect(saveDraft).not.toHaveBeenCalled();
      expect(source.configuration).toMatchObject({ calibration, sampleTemplate: template });
    });

  it('keeps the saved manual-dormant snapshot exact across Clone and guarded active-coefficient Save As', async () => {
    const rowId = crypto.randomUUID();
    const sampleTemplate: SampleTemplate = { preparationMode: 'Concentration', columns: [], rows: [{
      id: rowId, sampleId: 'Standard', type: 'Standard', groupId: null, description: null, comments: null,
      values: {}, concentration: '1.00', factor: null,
      dissolvedSolid: { weightMg: ' 0005.00000 ', preparationVolumeMl: null,
        dilution: { aliquotVolumeMl: null, finalVolumeMl: null } },
    }] };
    const calibration = { ...defaultCalibration, type: 'Factor', factor: '000.40000',
      standards: [{ rowId, response: null, excluded: false }] };
    const config = defaultScanningQuant('Lambda 365+');
    const source: WavelengthScanMethodDetail = {
      ...makeMethodDetail(), acquisitionType: null, methodType: 'ScanningQuant', draftVersion: 2,
      configuration: { ...config, sampleTemplate, calibration },
      scanningQuantDecimalText: { startWavelengthNm: String(config.acquisition.startWavelengthNm),
        endWavelengthNm: String(config.acquisition.endWavelengthNm), intervalNm: String(config.acquisition.intervalNm),
        speedNmPerMin: String(config.acquisition.speedNmPerMin), analyticalWavelengthNm: String(config.analyticalWavelengthNm) },
    };
    const legacy = { ...capabilitiesFixture, quantManualConcentrationCopyVersion: 1, quantDissolvedSolidPreparationVersion: 1,
      quantDissolvedAndDilutionPreparationVersion: 1 };
    const current = { ...legacy, quantManualDormantCopyVersion: 1 };
    const create = vi.fn<MethodApiClient['create']>().mockImplementation(async payload => ({
      ...source, ...payload, methodId: 'new-copy', draftVersion: 1, description: payload.description ?? null,
    }));
    const api: MethodApiClient = createFakeMethodApi({ getMethod: vi.fn(async () => source), getCapabilities: vi.fn(async () => current),
      create, saveDraft: vi.fn(), list: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn() });
    const input = { name: 'Independent manual', description: 'Copy note', folderId: null };
    expect(readMethodLibraryClone(source, legacy)).toBeUndefined();
    expect(readMethodLibraryClone(source, { ...current, quantDissolvedAndDilutionPreparationVersion: undefined })).toBeUndefined();
    expect(readMethodLibraryClone({ ...source, archivedAtUtc: '2026-12-20T01:00:00Z' }, current)).toBeUndefined();
    const draft = readMethodLibraryClone(source, current);
    expect(draft).toBeDefined();
    const clone = createMethodEditorController({ ...draft!, ...input,
      origin: { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: 2 } }, api);
    await clone.load();
    expect(clone.store.getState().loadState).toBe('ready');
    clone.setField('calibration', { ...clone.store.getState().fields.calibration!, factor: '000.90000' });
    expect(await clone.saveDraft()).toBe(true);
    expect(create.mock.calls[0]?.[0].configuration).toEqual(source.configuration);

    create.mockClear();
    const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
    await old.load();
    expect(await old.saveMethodCopy(input)).toBeNull();
    const editor = createMethodEditorController(source.methodId, api);
    await editor.load();
    const baseline = editor.store.getState().fields;
    editor.setField('calibration', { ...baseline.calibration!, slope: '05.00' });
    expect(await editor.saveMethodCopy(input)).toBeNull();
    editor.setField('calibration', { ...baseline.calibration!, factor: '000.50000' });
    editor.setField('sampleTemplate', { ...sampleTemplate, rows: [{ ...sampleTemplate.rows[0]!, dissolvedSolid: {
      ...sampleTemplate.rows[0]!.dissolvedSolid!, weightMg: '5',
    } }] });
    expect(await editor.saveMethodCopy(input)).toBeNull();
    expect(create).not.toHaveBeenCalled();
    editor.setField('sampleTemplate', baseline.sampleTemplate);

    create.mockRejectedValueOnce(new Error('Unconfirmed response'));
    expect(await editor.saveMethodCopy(input)).toBeNull();
    const issued = create.mock.calls[0]![0];
    expect(issued).toMatchObject({ ...input, origin: { operation: 'SaveAs', sourceMethodId: source.methodId, sourceDraftVersion: 2 },
      configuration: { ...source.configuration, calibration: { ...calibration, factor: '000.50000' } },
      scanningQuantDecimalText: source.scanningQuantDecimalText });
    editor.setField('calibration', { ...baseline.calibration!, factor: '000.90000' });
    expect(await editor.saveMethodCopy({ ...input, name: 'Not in the frozen retry' })).not.toBeNull();
    expect(create.mock.calls[1]?.[0]).toBe(issued);
    expect(editor.store.getState().fields.calibration?.factor).toBe('000.90000');
    expect(source.configuration).toMatchObject({ calibration, sampleTemplate });
    expect(api.saveDraft).not.toHaveBeenCalled();
  });

  it.each([
    ['ScanningQuant', 'Clone'], ['WavelengthQuant', 'Clone'],
    ['ScanningQuant', 'SaveAs'], ['WavelengthQuant', 'SaveAs'],
  ] as const)('copies explicit clean manual concentration for %s through %s', async (type, operation) => {
    const [a, b, wave] = Array.from({ length: 3 }, () => crypto.randomUUID());
    const sampleTemplate: SampleTemplate = { preparationMode: 'Concentration', columns: [], rows: [a!, b!].map((id, index) => ({
      id, sampleId: 'Manual standard ' + index, type: 'Standard', groupId: null, description: null, comments: null,
      concentration: index ? '2.00' : '1.00', factor: null, values: {},
    })) };
    const calibration = { ...defaultCalibration, type: 'SingleStandard', standardLevel: '3.0000',
      standards: [{ rowId: b!, response: null, excluded: false }, { rowId: a!, response: '4.0000', excluded: false }] };
    const common = { schemaVersion: 1, instrumentModel: 'Lambda 365+', sampleTemplate, calibration };
    const source: WavelengthScanMethodDetail = type === 'ScanningQuant' ? {
      ...makeMethodDetail(), acquisitionType: null, methodType: type, draftVersion: 2,
      configuration: { ...defaultScanningQuant('Lambda 365+'), ...common,
        quant: { componentName: 'Manual', concentrationUnit: 'ppm', ordinateMode: 'Wavelength', baselineMode: 'None',
          signalStartNm: '260', signalEndNm: null, basePoint1Nm: null, basePoint2Nm: null },
        acquisition: { startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480 }, analyticalWavelengthNm: 260 },
      scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400.000000000000000000001',
        intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '260' },
    } : {
      ...makeMethodDetail(), acquisitionType: null, methodType: type, draftVersion: 2,
      configuration: { methodType: type, ...common, wavelengths: [{ id: wave!, wavelengthNm: 562 }], analyticalWavelengthId: wave!,
        quant: { componentName: 'Manual', concentrationUnit: 'ppm', ordinateMode: 'Wavelength', baselineMode: 'None',
          signalEndWavelengthId: null, basePoint1WavelengthId: null, basePoint2WavelengthId: null } },
      wavelengthDecimalText: [{ id: wave!, text: '562.000000000000000000001' }],
    };
    const legacy = { ...capabilitiesFixture, quantDissolvedSolidPreparationVersion: 1 };
    const current = { ...legacy, quantManualConcentrationCopyVersion: 1 };
    const create = vi.fn<MethodApiClient['create']>().mockImplementation(async payload => ({
      ...source, ...payload, methodId: 'new-copy', draftVersion: 1, description: payload.description ?? null,
    }));
    const api: MethodApiClient = createFakeMethodApi({ getMethod: vi.fn(async () => source), getCapabilities: vi.fn(async () => current),
      create, saveDraft: vi.fn(), list: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn() });
    const origin = { operation, sourceMethodId: source.methodId, sourceDraftVersion: source.draftVersion } as const;
    const input = { name: 'Tagged manual copy', description: '', newFolder: { name: 'Copy destination' } };
    const withDormant: SampleTemplate = { ...sampleTemplate, rows: [{ ...sampleTemplate.rows[0]!,
      dissolvedSolid: { weightMg: null, preparationVolumeMl: null } }, sampleTemplate.rows[1]!] };
    const draft = readMethodLibraryClone(source, current);
    if (operation === 'Clone') {
      expect(readMethodLibraryClone(source, legacy)).toBeUndefined();
      expect(draft).toBeDefined();
      expect(readMethodLibraryClone({ ...source, configuration: { ...source.configuration, sampleTemplate: withDormant } }, current)).toBeUndefined();
      const target = { ...draft!, ...input, origin };
      const old = createMethodEditorController(target, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      await old.load();
      expect(old.store.getState().loadState).toBe('error');
      expect(await old.saveDraft()).toBe(false);
      const staged = createMethodEditorController(target, api);
      await staged.load();
      expect(staged.store.getState().loadState).toBe('ready');
      const originalTable = staged.store.getState().fields.sampleTemplate;
      staged.setField('sampleTemplate', withDormant);
      expect(await staged.saveDraft()).toBe(false);
      staged.setField('sampleTemplate', originalTable);
      expect(create).not.toHaveBeenCalled();
      expect(await staged.saveDraft()).toBe(true);
    } else {
      const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      await old.load();
      expect(await old.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      const editor = createMethodEditorController(source.methodId, api);
      await editor.load();
      const originalTable = editor.store.getState().fields.sampleTemplate;
      editor.setField('sampleTemplate', withDormant);
      expect(await editor.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      editor.setField('sampleTemplate', originalTable);
      expect(await editor.saveMethodCopy(input)).not.toBeNull();
    }
    expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ origin, configuration: expect.objectContaining({
      sampleTemplate, calibration, quant: expect.objectContaining({ concentrationUnit: 'ppm' }),
    }), ...(type === 'ScanningQuant' ? { scanningQuantDecimalText: source.scanningQuantDecimalText }
      : { wavelengthDecimalText: source.wavelengthDecimalText }) }));
    const edited = createMethodEditorController(operation === 'Clone' ? { ...draft!, ...input, origin } : source.methodId, api);
    await edited.load();
    edited.setField('calibration', { ...edited.store.getState().fields.calibration!, standardLevel: '2.000' });
    if (operation === 'Clone') expect(await edited.saveDraft()).toBe(true);
    else expect(await edited.saveMethodCopy(input)).not.toBeNull();
    expect(create).toHaveBeenNthCalledWith(2, expect.objectContaining({ origin, configuration: expect.objectContaining({
      sampleTemplate, calibration: { ...calibration, standardLevel: '2.000', standards: [{ rowId: a!, response: '4.0000', excluded: false }] },
    }) }));
    expect(api.saveDraft).not.toHaveBeenCalled();

    if (operation === 'Clone') {
      create.mockClear();
      const receipts = new Map<string, WavelengthScanMethodDetail>();
      create.mockImplementation(async payload => {
        const prior = receipts.get(payload.requestId);
        if (prior) return prior;
        receipts.set(payload.requestId, { ...source, ...payload, methodId: 'reconciled-copy',
          draftVersion: 1, description: payload.description ?? null });
        throw new Error('Response lost after the synthetic Server committed');
      });
      const target = { ...draft!, ...input, origin };
      const processing = { preProcessChain: [newProcessingStep('Equation', [])], postProcessChain: [] };
      const fresh = createMethodEditorController(target, api);
      await fresh.load();
      fresh.setField('processing', processing);
      expect(await fresh.saveDraft()).toBe(false);
      expect(create).not.toHaveBeenCalled();

      const pending = createMethodEditorController(target, api);
      await pending.load();
      expect(await pending.saveDraft()).toBe(false);
      expect(receipts.size).toBe(1);
      const original = create.mock.calls[0]![0];
      expect(original).toMatchObject({ origin, newFolder: input.newFolder });
      pending.setField('processing', processing);
      expect(pending.setFirstSaveDestination({ folderId: 'late-destination' })).toBe(false);
      expect(await pending.saveDraft()).toBe(true);
      expect(create).toHaveBeenCalledTimes(2);
      expect(create.mock.calls[1]![0]).toBe(original);
      expect(receipts.size).toBe(1);
      expect(pending.store.getState()).toMatchObject({ methodId: 'reconciled-copy', fields: { processing } });
      expect(pending.session.closeState()).toBe('dirty');
    }
  });

  describe('ordinary prepared Sample Save As', () => {
    function fixture(methodType: 'ScanningQuant' | 'WavelengthQuant',
      preparationMode: 'DissolvedSolid' | 'DissolvedAndDilution', advertised = true, calibrationVersion?: number) {
      const [standard, noResponse, sample, wave] = Array.from({ length: 4 }, () => crypto.randomUUID());
      const dilution = preparationMode === 'DissolvedAndDilution' ? { dilution: { aliquotVolumeMl: '2.5000', finalVolumeMl: '5.00' } } : {};
      const template: SampleTemplate = { preparationMode, columns: [], rows: [standard, noResponse, sample].map((id, index) => ({
        id: id!, type: index < 2 ? 'Standard' : 'Sample', sampleId: 'Row ' + index, groupId: null, description: null, comments: null,
        concentration: '231.000', factor: null, values: {}, dissolvedSolid: { weightMg: '0015.0000', preparationVolumeMl: '5.000', ...dilution },
      })) };
      const calibration = { ...defaultCalibration, type: 'SingleStandard', standardLevel: '9.0000',
        standards: [{ rowId: noResponse!, response: null, excluded: false }, { rowId: standard!, response: '4.0000', excluded: false }] };
      const shared = { schemaVersion: 1, instrumentModel: 'Lambda 365+', sampleTemplate: template, calibration };
      const source: WavelengthScanMethodDetail = methodType === 'ScanningQuant' ? {
        ...makeMethodDetail(), methodType, draftVersion: 2,
        configuration: { ...shared, ...defaultScanningQuant('Lambda 365+'),
          analyticalWavelengthNm: 260,
          quant: { componentName: 'Synthetic', concentrationUnit: 'mg/mL', ordinateMode: 'Wavelength',
            baselineMode: 'None', signalStartNm: '260', signalEndNm: null, basePoint1Nm: null, basePoint2Nm: null } },
        scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400.000000000000000000001',
          intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '260' },
      } : {
        ...makeMethodDetail(), methodType, draftVersion: 2,
        configuration: { ...shared, methodType, wavelengths: [{ id: wave!, wavelengthNm: 562 }], analyticalWavelengthId: wave!,
          quant: { componentName: 'Synthetic', concentrationUnit: 'mg/mL', ordinateMode: 'Wavelength', baselineMode: 'None',
            signalEndWavelengthId: null, basePoint1WavelengthId: null, basePoint2WavelengthId: null } },
        wavelengthDecimalText: [{ id: wave!, text: '562.000000000000000000001' }],
      };
      const create = vi.fn<MethodApiClient['create']>().mockImplementation(async payload => ({
        ...source, ...payload, methodId: 'separate-copy', name: payload.name, description: payload.description ?? null, draftVersion: 1,
      }));
      const api: MethodApiClient = createFakeMethodApi({
        getMethod: vi.fn(async () => source), getCapabilities: vi.fn(async () => ({ ...capabilitiesFixture,
          quantDissolvedSolidPreparationVersion: 1, quantDissolvedAndDilutionPreparationVersion: 1,
          quantPreparedSampleSaveAsVersion: advertised ? 1 : undefined, quantPreparedCalibrationSaveAsVersion: calibrationVersion })),
        create, saveDraft: vi.fn(), list: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
      });
      const controller = createMethodEditorController(source.methodId, api);
      function editSample(weightMg: string, preparationVolumeMl = '5.000') {
        controller.setField('sampleTemplate', { ...template, rows: template.rows.map(row => row.id !== sample ? row : {
          ...row, dissolvedSolid: { ...row.dissolvedSolid, weightMg, preparationVolumeMl,
            ...(preparationMode === 'DissolvedAndDilution' ? { dilution: { aliquotVolumeMl: '2.60000', finalVolumeMl: '5.00' } } : {}) },
        }) });
      }
      return { source, template, calibration, controller, editSample, api, create };
    }

    const input = { name: 'Prepared sample copy', description: 'Keep exact',
      newFolder: { name: 'Staged', parentFolderId: null } };

    it.each([
      ['ScanningQuant', 'DissolvedSolid'], ['WavelengthQuant', 'DissolvedSolid'],
      ['ScanningQuant', 'DissolvedAndDilution'], ['WavelengthQuant', 'DissolvedAndDilution'],
    ] as const)('copies only explicit %s optics and component in %s, including a same-Number decimal', async (type, mode) => {
      const { source, api, create, controller, calibration, template, editSample } = fixture(type, mode, true, 2);
      const legacy = await api.getCapabilities();
      const current = { ...legacy, quantPreparedQuantFieldsSaveAsVersion: 3 };
      api.getCapabilities = vi.fn(async () => current);
      const otherId = crypto.randomUUID();
      if (source.configuration.methodType === 'WavelengthQuant') {
        source.configuration.wavelengths = [...source.configuration.wavelengths, { id: otherId, wavelengthNm: 650 }];
        source.wavelengthDecimalText = [...source.wavelengthDecimalText!, { id: otherId, text: '650.000000000000000000001' }];
      } else if (source.scanningQuantDecimalText) {
        source.scanningQuantDecimalText.startWavelengthNm = '200.000000000000000000007';
      }
      const change = (doc: typeof controller) => {
        const fields = doc.store.getState().fields;
        if (type === 'ScanningQuant') {
          expect(Number(fields.endWavelengthInput)).toBe(Number('400.000000000000000000002'));
          doc.applyFields({ endWavelengthInput: '400.000000000000000000002',
            scanningQuant: { ...fields.scanningQuant!, componentName: '  Edited analyte  ' } });
        } else {
          const rows = fields.wavelengthRows!;
          expect(Number(rows[1]!.input)).toBe(Number('650.000000000000000000002'));
          doc.applyFields({ wavelengthRows: [rows[0]!, { ...rows[1]!, input: '650.000000000000000000002' }],
            wavelengthQuant: { ...fields.wavelengthQuant!, quant: { ...fields.wavelengthQuant!.quant!, componentName: '  Edited analyte  ' } } });
        }
      };
      const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      await old.load();
      change(old);
      expect(await old.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      await controller.load();
      change(controller);
      create.mockRejectedValueOnce(new Error('response lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const pending = create.mock.calls[0]![0];
      const later = controller.store.getState().fields.calibration!;
      controller.setField('calibration', setStandard(later, later.standards[1]!.rowId, { response: '7.000' }, true));
      expect(await controller.saveMethodCopy(input)).not.toBeNull();
      expect(create.mock.calls[1]![0]).toBe(pending);
      expect(controller.store.getState().fields.calibration?.standards.find(entry => entry.rowId === later.standards[1]!.rowId)?.response).toBe('7.000');
      controller.setField('calibration', later);
      const submitted = create.mock.calls[0]![0];
      expect(submitted).toMatchObject({ preparedQuantEdits: { editComponentName: true, editScanStart: false,
        editScanEnd: type === 'ScanningQuant', wavelengthIds: type === 'WavelengthQuant' ? [otherId] : [] },
        configuration: { quant: { componentName: 'Edited analyte' }, calibration },
      });
      expect(submitted.configuration.sampleTemplate).toEqual(template);
      if (type === 'ScanningQuant') {
        expect(submitted.scanningQuantDecimalText).toEqual({ ...source.scanningQuantDecimalText,
          endWavelengthNm: '400.000000000000000000002' });
      } else {
        expect(submitted.wavelengthDecimalText).toEqual([source.wavelengthDecimalText![0],
          { id: otherId, text: '650.000000000000000000002' }]);
        expect(submitted.configuration).toMatchObject({ wavelengths:
          (source.configuration as { wavelengths: { id: string; wavelengthNm: number }[] }).wavelengths });
      }
      const savedCalibration = controller.store.getState().fields.calibration!;
      controller.setField('calibration', setStandard(savedCalibration, savedCalibration.standards[1]!.rowId, { response: '6.000' }, true));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      controller.setField('calibration', savedCalibration);
      editSample('0016.0000');
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).toHaveBeenCalledTimes(2);
      expect(api.saveDraft).not.toHaveBeenCalled();
      expect(controller.session.closeState()).toBe('dirty');
    });

    it.each([
      ['ScanningQuant', 'DissolvedSolid', true, true], ['WavelengthQuant', 'DissolvedAndDilution', true, true],
      ['WavelengthQuant', 'DissolvedSolid', false, true], ['ScanningQuant', 'DissolvedAndDilution', true, false],
    ] as const)('composes a scoped %s/%s copy (sample=%s calibration=%s) only on V4 and freezes its retry', async (type, mode, sample, response) => {
      const { source, template, calibration, controller, api, create } = fixture(type, mode, true, 2);
      const previous = { ...await api.getCapabilities(), quantPreparedQuantFieldsSaveAsVersion: 3 };
      const current = { ...previous, quantPreparedCompositionSaveAsVersion: 4 };
      api.getCapabilities = vi.fn(async () => current);
      const apply = (doc: typeof controller) => {
        const working = doc.store.getState().fields;
        if (type === 'ScanningQuant') {
          expect(Number(working.endWavelengthInput)).toBe(Number('400.000000000000000000002'));
          doc.applyFields({ endWavelengthInput: '400.000000000000000000002',
            scanningQuant: { ...working.scanningQuant!, componentName: 'V4 analyte' } });
        } else {
          const row = working.wavelengthRows![0]!;
          expect(Number(row.input)).toBe(Number('562.000000000000000000002'));
          doc.applyFields({ wavelengthRows: [{ ...row, input: '562.000000000000000000002' }],
            wavelengthQuant: { ...working.wavelengthQuant!, quant: { ...working.wavelengthQuant!.quant!, componentName: 'V4 analyte' } } });
        }
        if (sample) doc.setField('sampleTemplate', { ...template, rows: template.rows.map((row, i) => i !== 2 ? row : {
          ...row, dissolvedSolid: { ...row.dissolvedSolid, weightMg: '0016.00100', preparationVolumeMl: '5.000' },
        }) });
        const standards = doc.store.getState().fields.calibration!;
        if (response) doc.setField('calibration', setStandard(standards, standards.standards[1]!.rowId, { response: '4.12500' }, true));
      };

      const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => previous) }));
      await old.load();
      apply(old);
      expect(await old.saveMethodCopy(input)).toBeNull();
      expect(old.store.getState().actionError).toContain('This server does not support combining');
      expect(create).not.toHaveBeenCalled();

      await controller.load();
      apply(controller);
      const submittedFields = controller.store.getState().fields;
      // Valid stage-one request, followed by an ambiguous response and an
      // unrelated local edit that the original copy does not support.
      create.mockRejectedValueOnce(new Error('response lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const pending = create.mock.calls[0]?.[0];
      expect(create.mock.calls[0]?.slice(1)).toEqual([undefined, 4]);
      expect(pending).toMatchObject({
        ...input, origin: { operation: 'SaveAs', sourceMethodId: source.methodId, sourceDraftVersion: 2 },
        configuration: { quant: { componentName: 'V4 analyte' }, sampleTemplate: submittedFields.sampleTemplate,
          calibration: { ...calibration, standards: [calibration.standards[0], response
            ? { ...calibration.standards[1], response: '4.12500' } : calibration.standards[1]] } },
        preparedQuantEdits: { editComponentName: true, editScanStart: false, editScanEnd: type === 'ScanningQuant',
          wavelengthIds: type === 'WavelengthQuant' ? [(submittedFields.wavelengthRows ?? [])[0]?.id] : [] },
      });
      expect(pending?.preparedCalibrationEdits).toEqual(response
        ? [{ rowId: calibration.standards[1]!.rowId, response: '4.12500', excluded: false }] : undefined);
      expect(pending?.scanningQuantDecimalText?.endWavelengthNm ?? pending?.wavelengthDecimalText?.[0]?.text)
        .toBe(type === 'ScanningQuant' ? '400.000000000000000000002' : '562.000000000000000000002');
      const late = { ...submittedFields.calibration!, standardLevel: '14.000' };
      controller.setField('calibration', late);
      expect(await controller.saveMethodCopy({ name: 'A different retry name', description: '', folderId: 'late' })).not.toBeNull();
      expect(create.mock.calls[1]?.[0]).toBe(pending);
      expect(create.mock.calls[1]?.slice(1)).toEqual([undefined, 4]);
      expect(controller.store.getState().fields.calibration).toBe(late);
      expect(controller.session.closeState()).toBe('dirty');
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).toHaveBeenCalledTimes(2);
      expect(api.saveDraft).not.toHaveBeenCalled();
    });

    it.each([
      ['ScanningQuant', 'DissolvedSolid', 'Standard', true], ['WavelengthQuant', 'DissolvedAndDilution', 'Control', true],
      ['WavelengthQuant', 'DissolvedSolid', 'Control', false], ['ScanningQuant', 'DissolvedAndDilution', 'Standard', false],
    ] as const)('copies active %s/%s %s preparation (with Sample=%s) without changing calibration', async (type, mode, role, includeSample) => {
      const { source, template, calibration, controller, api, create } = fixture(type, mode, true, 2);
      const baseline = { ...await api.getCapabilities(), quantPreparedQuantFieldsSaveAsVersion: 3, quantPreparedCompositionSaveAsVersion: 4 };
      const current = { ...baseline, quantPreparedStandardControlSaveAsVersion: 5 };
      api.getCapabilities = vi.fn(async () => current);
      const qc = { ...template.rows[0]!, id: crypto.randomUUID(), type: 'Control' as const, sampleId: 'Existing QC' };
      const blank = { ...qc, id: crypto.randomUUID(), type: 'Blank' as const, sampleId: 'Existing Blank', dissolvedSolid: null };
      template.rows = [...template.rows, qc, blank];
      const select = role === 'Standard' ? template.rows[0]!.id : qc.id;
      const replace = (table: SampleTemplate, addRole: boolean, sample: boolean): SampleTemplate => ({
        ...table, rows: table.rows.map((row) => (addRole && row.id === select) || (sample && row.type === 'Sample') ? {
          ...row, dissolvedSolid: { weightMg: '0019.25000', preparationVolumeMl: '05.00100',
            ...(mode === 'DissolvedAndDilution' ? { dilution: { aliquotVolumeMl: '001.20000', finalVolumeMl: '07.25000' } } : {}) },
        } : row),
      });
      const working = replace(template, true, includeSample);
      const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => baseline) }));
      await old.load();
      old.setField('sampleTemplate', working);
      expect(await old.saveMethodCopy(input)).toBeNull();
      expect(old.store.getState().actionError).toContain('This server does not support saving standard or control');
      expect(create).not.toHaveBeenCalled();

      await controller.load();
      const baseFields = controller.store.getState().fields;
      controller.setField('sampleTemplate', working);
      const existing = baseFields.calibration!;
      controller.setField('calibration', setStandard(existing, existing.standards[1]!.rowId, { response: '5' }, true));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      controller.setField('calibration', { ...existing, standardLevel: '3.5' });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      controller.setField('calibration', existing);
      if (type === 'ScanningQuant') controller.setField('endWavelengthInput', '399');
      else controller.setField('wavelengthRows', [{ ...baseFields.wavelengthRows![0]!, input: '575' }]);
      expect(await controller.saveMethodCopy(input)).toBeNull();
      controller.setField('endWavelengthInput', baseFields.endWavelengthInput);
      controller.setField('wavelengthRows', baseFields.wavelengthRows);
      controller.setField('sampleTemplate', { ...working, rows: working.rows.map(row => row.id === select
        ? { ...row, dissolvedSolid: { ...row.dissolvedSolid!, preparationVolumeMl: '' } } : row) });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      controller.setField('sampleTemplate', { ...working, rows: working.rows.map(row => row.id === blank.id
        ? { ...row, dissolvedSolid: working.rows[0]!.dissolvedSolid } : row) });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();

      controller.setField('sampleTemplate', working);
      create.mockRejectedValueOnce(new Error('response lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const submitted = create.mock.calls[0]?.[0];
      expect(create.mock.calls[0]?.slice(1)).toEqual([undefined, 5]);
      expect(submitted).toMatchObject({ configuration: { ...source.configuration, sampleTemplate: working, calibration } });
      expect(submitted).not.toHaveProperty('preparedCalibrationEdits');
      expect(submitted).not.toHaveProperty('preparedQuantEdits');
      const late = replace(template, false, true);
      controller.setField('sampleTemplate', late);
      expect(await controller.saveMethodCopy({ name: 'Do not use the later request', description: '', folderId: 'late' })).not.toBeNull();
      expect(create.mock.calls[1]?.[0]).toBe(submitted);
      expect(create.mock.calls[1]?.slice(1)).toEqual([undefined, 5]);
      expect(controller.store.getState().fields.sampleTemplate).toBe(late);
      expect(controller.session.closeState()).toBe('dirty');
      expect(await controller.saveMethodCopy(input)).not.toBeNull();
      expect(create.mock.calls[2]).toHaveLength(1); // Sample only retains V1.
      expect(api.saveDraft).not.toHaveBeenCalled();
    });

    it('composes V6 model, Standard and Sample prep, existing response and exact optics with a frozen detached retry', async () => {
      const { source, template, calibration, controller, api, create } = fixture('ScanningQuant', 'DissolvedSolid', true, 2);
      const model = { ...calibration, type: 'MultiStandard', curveType: 'Linear', forceZero: false, factor: '052.0000' };
      source.configuration = { ...source.configuration, calibration: model } as typeof source.configuration;
      const older = { ...await api.getCapabilities(), quantPreparedQuantFieldsSaveAsVersion: 3, quantPreparedCompositionSaveAsVersion: 4,
        quantPreparedStandardControlSaveAsVersion: 5 };
      api.getCapabilities = vi.fn(async () => ({ ...older, quantPreparedWorkingCopySaveAsVersion: 6 }));
      const prep = { ...template, rows: template.rows.map((row, i) => i === 1 ? row : {
        ...row, dissolvedSolid: { ...row.dissolvedSolid!, weightMg: i === 0 ? '0019.25000' : '0018.00100' },
      }) };
      const edit = (doc: typeof controller) => {
        const fields = doc.store.getState().fields;
        doc.applyFields({ endWavelengthInput: '400.000000000000000000002', sampleTemplate: prep,
          scanningQuant: { ...fields.scanningQuant!, componentName: 'V6 analyte' },
          calibration: setStandard({ ...fields.calibration!, curveType: 'Quadratic', forceZero: true },
            model.standards[1]!.rowId, { response: '4.25000' }, true) });
      };
      const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => older) }));
      await old.load();
      edit(old);
      expect(await old.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();

      await controller.load();
      edit(controller);
      const before = controller.store.getState().fields;
      create.mockRejectedValueOnce(new Error('first response lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const submitted = create.mock.calls[0]?.[0];
      expect(create.mock.calls[0]?.slice(1)).toEqual([undefined, 6]);
      expect(submitted).toMatchObject({
        scanningQuantDecimalText: { ...source.scanningQuantDecimalText, endWavelengthNm: '400.000000000000000000002' },
        preparedQuantEdits: { editComponentName: true, editScanEnd: true, editScanStart: false, wavelengthIds: [] },
        preparedCalibrationModelEdits: { editCurveType: true, editForceZero: true, editStandardLevel: false,
          editFactor: false, editSlope: false, editIntercept: false },
        preparedCalibrationEdits: [{ rowId: model.standards[1]!.rowId, response: '4.25000', excluded: false }],
        configuration: { sampleTemplate: prep, quant: { componentName: 'V6 analyte' },
          calibration: { ...model, curveType: 'Quadratic', forceZero: true,
            standards: [model.standards[0], { ...model.standards[1], response: '4.25000' }] } },
      });
      const late = { ...before.calibration!, forceRecalibration: !model.forceRecalibration };
      controller.setField('calibration', late);
      expect(await controller.saveMethodCopy({ name: 'Not the frozen copy', description: '' })).not.toBeNull();
      expect(create.mock.calls[1]).toEqual([submitted, undefined, 6]);
      expect(create.mock.calls[1]?.[0]).toBe(submitted);
      expect(controller.store.getState().fields.calibration).toBe(late);
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).toHaveBeenCalledTimes(2);
      expect(api.saveDraft).not.toHaveBeenCalled();
      expect(controller.session.closeState()).toBe('dirty');
    });

    it('does not rewrite the selected prepared level to a stale projection or a dormant raw concentration', async () => {
      const { controller, source, calibration, api, create } = fixture('WavelengthQuant','DissolvedAndDilution', true, 2);
      const base = await api.getCapabilities();
      api.getCapabilities = vi.fn(async () => ({ ...base, quantPreparedWorkingCopySaveAsVersion: 6 }));
      await controller.load();
      const fields = controller.store.getState().fields;
      controller.setField('calibration', { ...fields.calibration!, standardLevel: '01.00000' });
      expect(await controller.saveMethodCopy(input)).not.toBeNull();
      expect(create.mock.calls[0]?.slice(1)).toEqual([undefined, 6]);
      expect(create.mock.calls[0]?.[0]).toMatchObject({ preparedCalibrationModelEdits: { editStandardLevel: true },
        wavelengthDecimalText: source.wavelengthDecimalText,
        configuration: { calibration: { ...calibration, standardLevel: '01.00000' } },
      });
      expect(api.validate).not.toHaveBeenCalled();
      expect(controller.store.getState().fields.calibration?.standardLevel).toBe('01.00000');
    });

    it.each([
      ['ScanningQuant', 'DissolvedSolid'], ['WavelengthQuant', 'DissolvedAndDilution'],
    ] as const)('stages first prepared responses in explicit order without changing the saved prefix: %s', async (type, mode) => {
      const { source, template, calibration, api, create, controller } = fixture(type, mode, true, 2);
      const a = crypto.randomUUID(), b = crypto.randomUUID();
      source.configuration.sampleTemplate = { ...template, rows: [...template.rows,
        { ...template.rows[0]!, id: a, sampleId: 'First response' }, { ...template.rows[0]!, id: b, sampleId: 'Explicit exclusion' }] };
      const old = { ...await api.getCapabilities(), quantPreparedWorkingCopySaveAsVersion: 6, quantPreparedWorkingCopySettingsVersion: 1 };
      api.getCapabilities = vi.fn(async () => ({ ...old, quantPreparedCalibrationAppendVersion: 1 }));
      const change = (doc: typeof controller) => {
        const fields = doc.store.getState().fields.calibration!;
        const editedExisting = setStandard({ ...fields, type: 'MultiStandard', curveType: 'Quadratic' },
          calibration.standards[1]!.rowId, { response: '4.5000' }, true);
        doc.setField('calibration', setStandard(setStandard(editedExisting, b, { excluded: true }), a, { response: '009.00000' }));
      };
      const previous = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => old) }));
      await previous.load();
      change(previous);
      expect(await previous.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();

      await controller.load();
      change(controller);
      const working = controller.store.getState().fields.calibration!;
      controller.setField('calibration', setStandard(working, calibration.standards[1]!.rowId, { response: '4.' }, true));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(controller.store.getState().actionError).toContain('Check existing standard responses and exclusions; Save As cannot remove existing response entries.');
      expect(create).not.toHaveBeenCalled();
      controller.setField('calibration', working);
      create.mockRejectedValueOnce(new Error('reply lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const original = create.mock.calls[0]?.[0];
      expect(create.mock.calls[0]?.slice(1)).toEqual([undefined, 6]);
      const appended = [{ rowId: b, response: null, excluded: true }, { rowId: a, response: '009.00000', excluded: false }];
      const updated = { ...calibration.standards[1]!, response: '4.5000' };
      expect(original).toMatchObject({ preparedCalibrationAppends: appended, preparedCalibrationEdits: [updated],
        preparedWorkingCopySettingsEdits: { calibration: { editType: true } },
        preparedCalibrationModelEdits: { editCurveType: true },
        configuration: { calibration: { standards: [calibration.standards[0], updated, ...appended] } },
      });
      const later = setStandard(controller.store.getState().fields.calibration!, a, { response: '009.00100' });
      controller.setField('calibration', later);
      expect(await controller.saveMethodCopy({ name: 'Do not overwrite the issued copy', description: '' })).not.toBeNull();
      expect(create.mock.calls[1]?.[0]).toBe(original);
      expect(controller.store.getState().fields.calibration).toBe(later);
      expect(create).toHaveBeenCalledTimes(2);
      expect(api.saveDraft).not.toHaveBeenCalled();
    });

    it('preserves the exact edited scan pair and active settings in V6 without expanding the older capability or retry scope', async () => {
      const { source, template, calibration, controller, api, create } = fixture('ScanningQuant', 'DissolvedAndDilution', true, 2);
      const model = { ...calibration, type: 'MultiStandard', factor: '000.40000' };
      source.configuration = { ...source.configuration, calibration: model } as typeof source.configuration;
      const legacy = { ...await api.getCapabilities(), quantPreparedWorkingCopySaveAsVersion: 6 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantPreparedWorkingCopySettingsVersion: 1 }));
      const change = (doc: typeof controller) => {
        const fields = doc.store.getState().fields;
        doc.applyFields({ intervalInput: '0.500000000000000000001',
          scanningQuant: { ...fields.scanningQuant!, speedInput: '720.000000000000000000001',
            signalStartNm: '260.000000000000000000002', ordinateMode: 'PeakHeight', signalEndNm: '315.123400',
            baselineMode: 'TwoPoint', basePoint1Nm: '250.10000', basePoint2Nm: '340.20000' },
          calibration: { ...fields.calibration!, type: 'Factor', r2Limit: '0.925000' } });
      };
      const previous = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      await previous.load();
      change(previous);
      expect(await previous.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();

      await controller.load();
      change(controller);
      create.mockRejectedValueOnce(new Error('reply lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const wire = create.mock.calls[0]?.[0];
      expect(create.mock.calls[0]?.slice(1)).toEqual([undefined, 6]);
      expect(wire).toMatchObject({
        preparedWorkingCopySettingsEdits: { scan: { editInterval: true, editSpeed: true, editOrdinateMode: true,
          editSignalStart: true, editSignalEnd: true, editBaselineMode: true, editBasePoint1: true, editBasePoint2: true },
          calibration: { editType: true, editR2Limit: true, editStandardTolerance: false, editControlTolerance: false } },
        configuration: { analyticalWavelengthNm: 260, sampleTemplate: template,
          quant: { signalStartNm: '260.000000000000000000002', signalEndNm: '315.123400', basePoint1Nm: '250.10000', basePoint2Nm: '340.20000' },
          calibration: { ...model, type: 'Factor', r2Limit: '0.925000' } },
        scanningQuantDecimalText: { ...source.scanningQuantDecimalText, analyticalWavelengthNm: '260.000000000000000000002',
          intervalNm: '0.500000000000000000001', speedNmPerMin: '720.000000000000000000001' },
      });
      expect(wire).not.toHaveProperty('preparedCalibrationModelEdits');
      expect(wire).not.toHaveProperty('preparedCalibrationEdits');
      const current = controller.store.getState().fields;
      const late = { ...current.calibration!, checkR2: false };
      controller.setField('calibration', late);
      expect(await controller.saveMethodCopy({ name: 'Not the issued copy', description: '' })).not.toBeNull();
      expect(create.mock.calls[1]?.[0]).toBe(wire);
      expect(create.mock.calls[1]?.slice(1)).toEqual([undefined, 6]);
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(controller.store.getState().fields.calibration).toBe(late);
      expect(create).toHaveBeenCalledTimes(2);
    });

    it('requires an authored level for a new Single model and only rebinds to an existing wavelength UUID', async () => {
      const { source, api, create, controller } = fixture('WavelengthQuant', 'DissolvedAndDilution', true, 2);
      if (source.configuration.methodType !== 'WavelengthQuant') throw new Error('expected a discrete fixture');
      const neighbor = crypto.randomUUID();
      source.configuration.wavelengths = [...source.configuration.wavelengths, { id: neighbor, wavelengthNm: 650 }];
      source.wavelengthDecimalText = [...source.wavelengthDecimalText!, { id: neighbor, text: '650.000000000000000000001' }];
      source.configuration.calibration = { ...source.configuration.calibration!, type: 'MultiStandard', standardLevel: null };
      const legacy = await api.getCapabilities();
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantPreparedWorkingCopySaveAsVersion: 6, quantPreparedWorkingCopySettingsVersion: 1 }));
      await controller.load();
      const fields = controller.store.getState().fields;
      controller.setField('calibration', { ...fields.calibration!, type: 'SingleStandard' });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(controller.store.getState().actionError).toContain('select a positive non-zero standard level on the Calibration page');
      controller.setField('calibration', { ...fields.calibration!, type: 'SingleStandard', standardLevel: '01.2500' });
      controller.setField('wavelengthQuant', { ...fields.wavelengthQuant!, analyticalWavelengthId: crypto.randomUUID() });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      controller.setField('wavelengthQuant', { ...fields.wavelengthQuant!, analyticalWavelengthId: neighbor });
      expect(await controller.saveMethodCopy(input)).not.toBeNull();
      expect(create.mock.calls[0]?.[0]).toMatchObject({
        preparedWorkingCopySettingsEdits: { calibration: { editType: true }, wavelength: { editAnalyticalWavelengthId: true } },
        preparedCalibrationModelEdits: { editStandardLevel: true },
        configuration: { analyticalWavelengthId: neighbor, wavelengths: source.configuration.wavelengths,
          calibration: { ...source.configuration.calibration, type: 'SingleStandard', standardLevel: '01.2500' } },
        wavelengthDecimalText: source.wavelengthDecimalText,
      });
    });

    it('explains invalid active calibration parameters without denying supported type changes or creating a copy', async () => {
      const { source, api, create, controller } = fixture('ScanningQuant', 'DissolvedSolid', true, 2);
      const legacy = { ...await api.getCapabilities(), quantPreparedWorkingCopySaveAsVersion: 6 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantPreparedWorkingCopySettingsVersion: 1 }));
      await controller.load();
      const change = (doc: typeof controller) => doc.setField('calibration', {
        ...doc.store.getState().fields.calibration!, type: 'Factor', factor: '0',
      });
      change(controller);
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const reason = controller.store.getState().actionError;
      expect(reason).toContain('Check parameters for the selected calibration type');
      expect(reason).toContain('factor');
      expect(reason).not.toContain('does not allow changing calibration type');
      expect(controller.store.getState().fields.calibration).toMatchObject({ type: 'Factor', factor: '0' });

      const previous = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      await previous.load();
      change(previous);
      expect(await previous.saveMethodCopy(input)).toBeNull();
      expect(previous.store.getState().actionError).toContain('does not allow changing calibration type');
      expect(create).not.toHaveBeenCalled();
    });

    it('explains that Wavelength Quant can rebind the analytical wavelength but cannot change its baseline', async () => {
      const { source, api, create, controller } = fixture('WavelengthQuant', 'DissolvedAndDilution', true, 2);
      if (source.configuration.methodType !== 'WavelengthQuant') throw new Error('expected a discrete fixture');
      const neighbor = crypto.randomUUID();
      source.configuration.wavelengths = [...source.configuration.wavelengths, { id: neighbor, wavelengthNm: 650 }];
      source.wavelengthDecimalText = [...source.wavelengthDecimalText!, { id: neighbor, text: '650' }];
      const legacy = { ...await api.getCapabilities(), quantPreparedWorkingCopySaveAsVersion: 6 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantPreparedWorkingCopySettingsVersion: 1 }));
      await controller.load();
      const fields = controller.store.getState().fields.wavelengthQuant!;
      controller.setField('wavelengthQuant', { ...fields, analyticalWavelengthId: neighbor,
        quant: { ...fields.quant!, baselineMode: 'OnePoint', basePoint1WavelengthId: neighbor } });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const reason = controller.store.getState().actionError;
      expect(reason).toContain('rebind the analytical wavelength to an existing point');
      expect(reason).toContain('baseline, signal type, and other quantitative changes are not allowed');
      expect(controller.store.getState().fields.wavelengthQuant?.analyticalWavelengthId).toBe(neighbor);
      expect(create).not.toHaveBeenCalled();
    });

    it.each(['OnePoint', 'TwoPoint', 'PeakHeight'] as const)('copies opted-in Wave %s on saved UUIDs only', async mode => {
      const { source, api, create, controller, editSample } = fixture('WavelengthQuant', 'DissolvedAndDilution', true, 2);
      if (source.configuration.methodType !== 'WavelengthQuant') throw new Error('expected a discrete fixture');
      const [a, b, c] = [crypto.randomUUID(), crypto.randomUUID(), crypto.randomUUID()];
      source.configuration.wavelengths = [...source.configuration.wavelengths,
        { id: a, wavelengthNm: 500 }, { id: b, wavelengthNm: 620 }, { id: c, wavelengthNm: 650 }];
      source.wavelengthDecimalText = [...source.wavelengthDecimalText!, { id: a, text: '500' },
        { id: b, text: '620.000000000000000000001' }, { id: c, text: '650.000000000000000000001' }];
      source.configuration.quant = { ...source.configuration.quant!, basePoint2WavelengthId: c, signalEndWavelengthId: b };
      const changed = mode === 'PeakHeight' ? { ordinateMode: mode, signalEndWavelengthId: c }
        : { baselineMode: mode, basePoint1WavelengthId: a, ...(mode === 'TwoPoint' ? { basePoint2WavelengthId: b } : {}) };
      const legacy = { ...await api.getCapabilities(), quantPreparedWorkingCopySaveAsVersion: 6, quantPreparedWorkingCopySettingsVersion: 1 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantPreparedWaveAnalysisVersion: 1 }));
      const previous = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      await previous.load();
      const previousFields = previous.store.getState().fields.wavelengthQuant!;
      previous.setField('wavelengthQuant', { ...previousFields, quant: { ...previousFields.quant!, ...changed } });
      expect(await previous.saveMethodCopy(input)).toBeNull();

      await controller.load();
      const oldFields = controller.store.getState().fields.wavelengthQuant!;
      const good = { ...oldFields, quant: { ...oldFields.quant!, ...changed } };
      controller.setField('wavelengthQuant', { ...good, quant: { ...good.quant!,
        ...(mode === 'PeakHeight' ? { signalEndWavelengthId: crypto.randomUUID() } : { basePoint1WavelengthId: crypto.randomUUID() }) } });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      controller.setField('wavelengthQuant', good);
      if (mode === 'TwoPoint') editSample('0017.2500');
      expect(create).not.toHaveBeenCalled();
      create.mockRejectedValueOnce(new Error('reply lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const original = create.mock.calls[0]?.[0];
      expect(create.mock.calls[0]?.slice(1)).toEqual([undefined, 6]);
      expect(original).toMatchObject({ wavelengthDecimalText: source.wavelengthDecimalText,
        preparedWorkingCopySettingsEdits: { wavelength: { editAnalyticalWavelengthId: false, analysis: {
          editBaselineMode: mode !== 'PeakHeight', editBasePoint1: mode !== 'PeakHeight', editBasePoint2: mode === 'TwoPoint',
          editOrdinateMode: mode === 'PeakHeight', editSignalEnd: mode === 'PeakHeight',
        } } }, configuration: { ...source.configuration, quant: { ...source.configuration.quant, ...changed },
          sampleTemplate: controller.store.getState().fields.sampleTemplate },
      });
      controller.setField('wavelengthQuant', oldFields);
      expect(await controller.saveMethodCopy({ ...input, name: 'Do not replace issued command' })).not.toBeNull();
      expect(create.mock.calls[1]?.[0]).toBe(original);
      expect(controller.store.getState().fields.wavelengthQuant).toBe(oldFields);
    });

    it.each(['OnePoint', 'TwoPoint', 'HeightToWavelength', 'HeightToArea', 'AreaEnd', 'WaveToArea', 'AreaToWavelength'] as const)(
      'includes only the current-capability Wave transition %s, preserves hidden references, and freezes retry', async scenario => {
      const { source, api, create, controller, editSample } = fixture('WavelengthQuant', 'DissolvedAndDilution', true, 2);
      if (source.configuration.methodType !== 'WavelengthQuant') throw new Error('expected Wave Quant');
      const first = crypto.randomUUID(), end = crypto.randomUUID(), other = crypto.randomUUID();
      source.configuration.wavelengths = [...source.configuration.wavelengths,
        { id: first, wavelengthNm: 500 }, { id: end, wavelengthNm: 650 }, { id: other, wavelengthNm: 620 }];
      source.wavelengthDecimalText = [...source.wavelengthDecimalText!,
        { id: first, text: '500' }, { id: end, text: '650.000000000000000000001' }, { id: other, text: '620' }];
      const baseline = scenario === 'OnePoint' || scenario === 'TwoPoint';
      const disablePeak = scenario === 'HeightToWavelength' || scenario === 'AreaToWavelength';
      const activatePeak = scenario === 'WaveToArea';
      source.configuration.quant = { ...source.configuration.quant!, baselineMode: baseline ? scenario : 'None',
        ordinateMode: baseline || activatePeak ? 'Wavelength'
          : scenario === 'AreaEnd' || scenario === 'AreaToWavelength' ? 'PeakArea' : 'PeakHeight',
        basePoint1WavelengthId: first, basePoint2WavelengthId: other, signalEndWavelengthId: activatePeak ? null : end };
      const change = baseline ? { baselineMode: 'None' as const }
        : disablePeak ? { ordinateMode: 'Wavelength' as const }
        : scenario === 'HeightToArea' ? { ordinateMode: 'PeakArea' as const }
        : activatePeak ? { ordinateMode: 'PeakArea' as const, signalEndWavelengthId: end } : { signalEndWavelengthId: other };
      const legacy = { ...await api.getCapabilities(), quantPreparedWorkingCopySaveAsVersion: 6,
        quantPreparedWorkingCopySettingsVersion: 1, quantPreparedWaveAnalysisVersion: 1 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantPreparedWaveAnalysisTransitionsVersion: 1 }));
      const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      await old.load();
      const oldQuant = old.store.getState().fields.wavelengthQuant!;
      old.setField('wavelengthQuant', { ...oldQuant, quant: { ...oldQuant.quant!, ...change } });
      expect(await old.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();

      await controller.load();
      const initial = controller.store.getState().fields.wavelengthQuant!;
      const expected = { ...initial.quant!, ...change };
      const forbidden = baseline ? { basePoint1WavelengthId: other }
        : disablePeak ? { signalEndWavelengthId: other } : { signalEndWavelengthId: crypto.randomUUID() };
      controller.setField('wavelengthQuant', { ...initial, quant: { ...expected, ...forbidden } });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      controller.setField('wavelengthQuant', { ...initial, quant: expected });
      if (scenario === 'HeightToArea') editSample('0017.2500');
      create.mockRejectedValueOnce(new Error('response lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const submitted = create.mock.calls[0]![0];
      expect(create.mock.calls[0]?.slice(1)).toEqual([undefined, 6]);
      expect(submitted).toMatchObject({
        configuration: { ...source.configuration, quant: { ...source.configuration.quant, ...change },
          sampleTemplate: controller.store.getState().fields.sampleTemplate },
        wavelengthDecimalText: source.wavelengthDecimalText,
        preparedWorkingCopySettingsEdits: { wavelength: { editAnalyticalWavelengthId: false, analysis: {
          editBaselineMode: baseline, editBasePoint1: false, editBasePoint2: false,
          editOrdinateMode: !baseline && scenario !== 'AreaEnd', editSignalEnd: scenario === 'AreaEnd' || activatePeak,
        } } },
      });
      controller.setField('wavelengthQuant', initial);
      expect(await controller.saveMethodCopy({ ...input, name: 'Do not replace issued command' })).not.toBeNull();
      expect(create.mock.calls[1]?.[0]).toBe(submitted);
      expect(controller.store.getState().fields.wavelengthQuant).toBe(initial);
    });

    it('copies only the opted-in dormant Wave ordinary Sample concentration and existing exact wavelength values', async () => {
      const { source, template, calibration, api, create, controller } = fixture('WavelengthQuant', 'DissolvedAndDilution');
      if (source.configuration.methodType !== 'WavelengthQuant') throw new Error('expected Wave Quant');
      const rowId = crypto.randomUUID();
      source.configuration = { ...source.configuration,
        wavelengths: [...source.configuration.wavelengths, { id: rowId, wavelengthNm: 650 }],
        sampleTemplate: { ...template, preparationMode: 'Concentration' } };
      source.wavelengthDecimalText = [...source.wavelengthDecimalText!, { id: rowId, text: '650.000000000000000000001' }];
      const legacy = { ...await api.getCapabilities(), quantManualDormantCopyVersion: 1, quantManualDormantAnalyteSaveAsVersion: 1 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantManualDormantSampleOpticsSaveAsVersion: 1 }));
      const change = (doc: typeof controller) => {
        const fields = doc.store.getState().fields;
        const rows = fields.sampleTemplate!.rows;
        const exact = fields.wavelengthRows!;
        expect(Number(exact[1]!.input)).toBe(Number('650.000000000000000000002'));
        doc.applyFields({
          sampleTemplate: { ...fields.sampleTemplate!, rows: rows.map((row, i) => i === 2
            ? { ...row, concentration: '0003.125000000000000000' } : row) },
          wavelengthRows: [exact[0]!, { ...exact[1]!, input: '650.000000000000000000002' }],
        });
      };
      const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      await old.load();
      change(old);
      expect(await old.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      await controller.load();
      change(controller);
      const working = controller.store.getState().fields;
      const expected = { ...source.configuration, sampleTemplate: working.sampleTemplate };
      controller.setField('sampleTemplate', { ...working.sampleTemplate!, rows: working.sampleTemplate!.rows.map((row, index) =>
        index === 0 ? { ...row, concentration: '9.0000' } : row) });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      controller.setField('sampleTemplate', { ...working.sampleTemplate!, rows: working.sampleTemplate!.rows.map((row, index) =>
        index === 2 ? { ...row, dissolvedSolid: { ...row.dissolvedSolid, weightMg: '0009.0000', preparationVolumeMl: '5.00' } } : row) });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      controller.setField('sampleTemplate', working.sampleTemplate);
      controller.setField('wavelengthRows', [...working.wavelengthRows!].reverse());
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      controller.setField('wavelengthRows', working.wavelengthRows);
      create.mockRejectedValueOnce(new Error('response lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const submitted = create.mock.calls[0]![0];
      expect(submitted.configuration).toEqual(expected);
      expect(submitted.configuration).toMatchObject({ calibration });
      expect(submitted.preparedQuantEdits).toBeUndefined();
      expect(submitted.preparedWaveDormantBaselineEditsVersion).toBeUndefined();
      expect(submitted.wavelengthDecimalText).toEqual([source.wavelengthDecimalText[0], { id: rowId, text: '650.000000000000000000002' }]);
      const later = { ...working.sampleTemplate!, rows: working.sampleTemplate!.rows.map((row, index) => index === 2
        ? { ...row, concentration: '4.0000' } : row) };
      controller.setField('sampleTemplate', later);
      expect(await controller.saveMethodCopy({ ...input, name: 'Do not replace issued command' })).not.toBeNull();
      expect(create.mock.calls[1]![0]).toBe(submitted);
      expect(controller.store.getState().fields.sampleTemplate).toEqual(later);
    });

    it.each([['OnePoint', false], ['TwoPoint', false], ['OnePoint', true], ['TwoPoint', true]] as const)(
      'copies only existing dormant Wave %s bindings (analytical edit=%s)', async (baselineMode, analyticalEdit) => {
      const { source, template, api, create, controller } = fixture('WavelengthQuant', 'DissolvedAndDilution');
      if (source.configuration.methodType !== 'WavelengthQuant' || !source.configuration.quant) throw new Error('expected Wave Quant');
      const firstId = source.configuration.wavelengths[0]!.id;
      const secondId = crypto.randomUUID();
      const thirdId = crypto.randomUUID();
      source.configuration = { ...source.configuration,
        wavelengths: [...source.configuration.wavelengths, { id: secondId, wavelengthNm: 650 }, { id: thirdId, wavelengthNm: 700 }],
        quant: { ...source.configuration.quant, baselineMode, basePoint1WavelengthId: firstId, basePoint2WavelengthId: secondId },
        sampleTemplate: { ...template, preparationMode: 'Concentration' } };
      source.wavelengthDecimalText = [...source.wavelengthDecimalText!, { id: secondId, text: '650.000000000000000000001' },
        { id: thirdId, text: '700' }];
      const legacy = { ...await api.getCapabilities(), quantManualDormantCopyVersion: 1 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, waveDormantBaselineEditsVersion: 1, waveDormantAnalyticalEditsVersion: 1 }));
      const edit = (doc: typeof controller, patch: Partial<NonNullable<NonNullable<ReturnType<typeof controller.store.getState>['fields']['wavelengthQuant']>['quant']>>, analyticalWavelengthId?: string) => {
        const fields = doc.store.getState().fields.wavelengthQuant!;
        doc.setField('wavelengthQuant', { ...fields, ...(analyticalWavelengthId === undefined ? {} : { analyticalWavelengthId }), quant: { ...fields.quant!, ...patch } });
      };
      const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: async () => legacy }));
      await old.load();
      edit(old, {}, secondId);
      expect(await old.saveMethodCopy(input)).toBeNull();
      edit(old, {}, firstId);
      edit(old, { basePoint1WavelengthId: thirdId });
      expect(await old.saveMethodCopy(input)).toBeNull();

      await controller.load();
      edit(controller, {}, crypto.randomUUID());
      expect(await controller.saveMethodCopy(input)).toBeNull();
      edit(controller, {}, firstId);
      edit(controller, { basePoint1WavelengthId: crypto.randomUUID() });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      edit(controller, { baselineMode: baselineMode === 'TwoPoint' ? 'OnePoint' : 'TwoPoint', basePoint1WavelengthId: thirdId });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      if (baselineMode === 'OnePoint') {
        edit(controller, { baselineMode, basePoint2WavelengthId: firstId });
        expect(await controller.saveMethodCopy(input)).toBeNull();
      }
      expect(create).not.toHaveBeenCalled();
      edit(controller, { baselineMode, basePoint1WavelengthId: thirdId,
        basePoint2WavelengthId: baselineMode === 'TwoPoint' ? firstId : secondId }, analyticalEdit ? secondId : firstId);
      create.mockRejectedValueOnce(new Error('response lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const submitted = create.mock.calls[0]![0];
      expect(submitted.configuration).toEqual({ ...source.configuration, analyticalWavelengthId: analyticalEdit ? secondId : firstId, quant: { ...source.configuration.quant,
        basePoint1WavelengthId: thirdId, basePoint2WavelengthId: baselineMode === 'TwoPoint' ? firstId : secondId } });
      expect(submitted.wavelengthDecimalText).toEqual(source.wavelengthDecimalText);
      expect(submitted.preparedWaveDormantBaselineEditsVersion).toBe(1);
      expect(submitted.preparedWaveDormantAnalyticalEditsVersion).toBe(analyticalEdit ? 1 : undefined);
      expect(submitted.preparedWorkingCopySettingsEdits).toBeUndefined();
      expect(create.mock.calls[0]![2]).toBeUndefined();
      edit(controller, { basePoint1WavelengthId: firstId });
      expect(await controller.saveMethodCopy(input)).not.toBeNull();
      expect(create.mock.calls[1]![0]).toBe(submitted);
      expect(api.saveDraft).not.toHaveBeenCalled();
    });

    it.each([false, true])('copies only applied table display changes when negotiated (dormant=%s)', async (dormant) => {
      const { source, template, api, controller, create } = fixture('ScanningQuant', 'DissolvedSolid');
      if (dormant) source.configuration = {
        ...source.configuration, sampleTemplate: { display: { columns: [{ columnId: 'comments', hidden: true }] }, ...template, preparationMode: 'Concentration' },
      };
      const legacy = { ...await api.getCapabilities(), quantPreparedWorkingCopySaveAsVersion: 6, quantManualDormantCopyVersion: 1 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantPreparedSampleDisplayEditsVersion: 1 }));
      const previous = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      const display = { columns: [{ columnId: 'description', hidden: true }] };
      const apply = (doc: typeof controller) => {
        const saved = doc.store.getState().fields.sampleTemplate!;
        doc.setField('sampleTemplate', { ...saved, display });
        return saved;
      };
      await previous.load();
      apply(previous);
      expect(await previous.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();

      await controller.load();
      const original = apply(controller);
      controller.setField('sampleTemplate', { ...original, columns: [...original.columns, {
        id: 'added', name: 'Not part of formatting', kind: 'DataEntry', fieldType: 'Text', unit: null, required: false, choices: [],
      }], display });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      controller.setField('sampleTemplate', { ...original, display });
      create.mockRejectedValueOnce(new Error('response lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const sent = create.mock.calls[0]![0];
      expect(sent).toMatchObject({ preparedSampleDisplayEditsVersion: 1,
        configuration: { ...source.configuration, sampleTemplate: { ...original, display } } });
      expect(sent.preparedSampleTextEditsVersion).toBeUndefined();
      expect(create.mock.calls[0]![2]).toBe(dormant ? undefined : 6);
      expect(await controller.saveMethodCopy({ ...input, name: 'Do not replace issued command' })).not.toBeNull();
      expect(create.mock.calls[1]![0]).toBe(sent);
      expect(source.configuration.sampleTemplate?.display).toEqual(original.display);
      expect(api.saveDraft).not.toHaveBeenCalled();
    });

    it.each([false, true])('copies ordinary Sample text without widening old-server behavior (dormant=%s)', async (dormant) => {
      const { source, template, api, controller, create } = fixture('ScanningQuant', 'DissolvedSolid');
      if (dormant) source.configuration = {
        ...source.configuration, sampleTemplate: { ...template, preparationMode: 'Concentration' },
      };
      const legacy = { ...await api.getCapabilities(), quantPreparedWorkingCopySaveAsVersion: 6, quantManualDormantCopyVersion: 1 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantPreparedSampleTextEditsVersion: 1 }));
      const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      const change = (doc: typeof controller, index: number) => {
        const current = doc.store.getState().fields.sampleTemplate!;
        doc.setField('sampleTemplate', { ...current, rows: current.rows.map((row, i) => i === index
          ? { ...row, sampleId: 'Retest sample', description: null, comments: '  Keep the authored spaces  ' } : row) });
      };
      await old.load();
      change(old, 2);
      expect(await old.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      await controller.load();
      const original = controller.store.getState().fields.sampleTemplate!;
      change(controller, 0);
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      controller.setField('sampleTemplate', original);
      change(controller, 2);
      const edited = controller.store.getState().fields.sampleTemplate!;
      create.mockRejectedValueOnce(new Error('response lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const command = create.mock.calls[0]![0];
      expect(command).toMatchObject({ preparedSampleTextEditsVersion: 1,
        configuration: { ...source.configuration, sampleTemplate: edited } });
      expect(create.mock.calls[0]![2]).toBe(dormant ? undefined : 6);
      expect(await controller.saveMethodCopy({ ...input, name: 'Do not replace issued command' })).not.toBeNull();
      expect(create.mock.calls[1]![0]).toBe(command);
      expect(api.saveDraft).not.toHaveBeenCalled();
    });

    it('copies the opted-in dormant Scan ordinary Sample concentration without widening other edits', async () => {
      const { source, template, api, create, controller } = fixture('ScanningQuant', 'DissolvedSolid');
      source.configuration = { ...source.configuration, sampleTemplate: { ...template, preparationMode: 'Concentration' } };
      const legacy = { ...await api.getCapabilities(), quantManualDormantCopyVersion: 1 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantManualDormantScanSampleSaveAsVersion: 1 }));
      const old = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      const change = (doc: typeof controller, index: number) => {
        const { sampleTemplate } = doc.store.getState().fields;
        doc.setField('sampleTemplate', { ...sampleTemplate!, rows: sampleTemplate!.rows.map((row, i) =>
          i === index ? { ...row, concentration: '0003.125000000000000000' } : row) });
      };
      await old.load();
      change(old, 2);
      expect(await old.saveMethodCopy(input)).toBeNull();
      await controller.load();
      const original = controller.store.getState().fields.sampleTemplate!;
      change(controller, 0);
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      controller.setField('sampleTemplate', original);
      change(controller, 2);
      const edited = controller.store.getState().fields.sampleTemplate!;
      create.mockRejectedValueOnce(new Error('response lost'));
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const command = create.mock.calls[0]![0];
      expect(command.configuration).toEqual({ ...source.configuration, sampleTemplate: edited });
      expect(command.scanningQuantDecimalText).toEqual(source.scanningQuantDecimalText);
      expect(source.configuration.sampleTemplate!.rows[2]!.concentration).toBe(original.rows[2]!.concentration);
      expect(await controller.saveMethodCopy({ ...input, name: 'Do not replace issued command' })).not.toBeNull();
      expect(create.mock.calls[1]![0]).toBe(command);
      expect(api.saveDraft).not.toHaveBeenCalled();
    });

    it('copies just the authored Wave analyte and active coefficient of the same dormant manual snapshot', async () => {
      const { source, template, calibration, api, create, controller } = fixture('WavelengthQuant', 'DissolvedAndDilution');
      if (source.configuration.methodType !== 'WavelengthQuant') throw new Error('expected Wave Quant');
      const baseCalibration = { ...calibration, type: 'Factor', factor: '000.40000' };
      source.configuration = { ...source.configuration, calibration: baseCalibration,
        sampleTemplate: { ...template, preparationMode: 'Concentration' } };
      const saved = source.configuration;
      const legacy = { ...await api.getCapabilities(), quantManualDormantCopyVersion: 1 };
      api.getCapabilities = vi.fn(async () => ({ ...legacy, quantManualDormantAnalyteSaveAsVersion: 1 }));
      const previous = createMethodEditorController(source.methodId, createFakeMethodApi({ ...api, getCapabilities: vi.fn(async () => legacy) }));
      const change = (doc: typeof controller, name: string) => {
        const fields = doc.store.getState().fields.wavelengthQuant!;
        doc.setField('wavelengthQuant', { ...fields, quant: { ...fields.quant!, componentName: name } });
      };
      await previous.load();
      change(previous, 'Authored analyte');
      expect(await previous.saveMethodCopy(input)).toBeNull();
      await controller.load();
      change(controller, '   ');
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(create).not.toHaveBeenCalled();
      change(controller, ' Authored analyte  ');
      controller.setField('calibration', { ...controller.store.getState().fields.calibration!, factor: '000.50000' });
      expect(await controller.saveMethodCopy(input)).not.toBeNull();
      expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
        configuration: { ...saved, quant: { ...saved.quant, componentName: 'Authored analyte' },
          calibration: { ...baseCalibration, factor: '000.50000' } }, wavelengthDecimalText: source.wavelengthDecimalText,
      }));
      expect(source.configuration).toBe(saved);
    });

    it.each([
      ['ScanningQuant', 'DissolvedSolid'], ['WavelengthQuant', 'DissolvedSolid'],
      ['ScanningQuant', 'DissolvedAndDilution'], ['WavelengthQuant', 'DissolvedAndDilution'],
    ] as const)('copies the exact applied ordinary sample edit for %s / %s', async (type, mode) => {
      const { source, template, calibration, controller, editSample, api, create } = fixture(type, mode);
      await controller.load();
      expect(controller.store.getState().loadState).toBe('ready');
      const release = controller.registerPendingEdit(() => editSample('0015.0010'));
      const created = await controller.saveMethodCopy(input);
      release();
      expect(created?.methodId).toBe('separate-copy');
      const locallyEdited = controller.store.getState().fields.sampleTemplate;
      expect(locallyEdited?.rows[2]?.dissolvedSolid?.weightMg).toBe('0015.0010');
      expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
        ...input, origin: { operation: 'SaveAs', sourceMethodId: source.methodId, sourceDraftVersion: 2 },
        configuration: { ...source.configuration, calibration, sampleTemplate: locallyEdited },
        ...(type === 'ScanningQuant' ? { scanningQuantDecimalText: source.scanningQuantDecimalText }
          : { wavelengthDecimalText: source.wavelengthDecimalText }),
      }));
      expect(source.configuration.sampleTemplate).toBe(template);
      expect(source.configuration.sampleTemplate?.rows[2]?.dissolvedSolid?.weightMg).toBe('0015.0000');
      expect(controller.store.getState().detail?.methodId).toBe(source.methodId);
      expect(controller.session.closeState()).toBe('dirty');
      expect(api.saveDraft).not.toHaveBeenCalled();
      expect(api.validate).not.toHaveBeenCalled();
    });

    it('fails closed on an old capability, incomplete sample, standard edit, dormant invalid optical or calibration text and conflict', async () => {
      const old = fixture('ScanningQuant', 'DissolvedSolid', false);
      await old.controller.load();
      old.editSample('0015.0010');
      expect(await old.controller.saveMethodCopy(input)).toBeNull();
      expect(old.controller.store.getState().actionError).toContain('This server does not support');
      expect(old.create).not.toHaveBeenCalled();

      const ready = fixture('ScanningQuant', 'DissolvedSolid');
      const { controller, editSample, create } = ready;
      await controller.load();
      editSample('0015.0010', '');
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(controller.store.getState().actionError).toContain('Complete preparation inputs');
      editSample('0015.0010');
      const { fields, detail } = controller.store.getState();
      const existing = fields.sampleTemplate!;
      const changed = { ...existing, rows: existing.rows.map((r, i) => i ? r : {
        ...r, dissolvedSolid: { ...r.dissolvedSolid!, weightMg: '0020.00' },
      }) };
      controller.setField('sampleTemplate', changed);
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(controller.store.getState().fields.sampleTemplate).toBe(changed);
      controller.setField('sampleTemplate', existing);

      controller.setField('scanningQuant', { ...fields.scanningQuant!, basePoint1Nm: '2e' });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(controller.store.getState().fields.scanningQuant?.basePoint1Nm).toBe('2e');
      controller.setField('scanningQuant', fields.scanningQuant);
      controller.setField('calibration', { ...fields.calibration!, factor: '2e' });
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(controller.store.getState().fields.calibration?.factor).toBe('2e');
      controller.setField('calibration', fields.calibration);

      controller.store.setState({ conflict: { methodId: detail!.methodId, operation: 'save', submittedDraftVersion: 2,
        localBase: detail!, serverDraft: { ...detail!, draftVersion: 3 } } });
      expect(ordinaryPreparedSaveAsUnavailableReason(controller.store.getState())).toContain('conflict-free');
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(await controller.saveAsNewDraft()).toBeNull();
      expect(create).not.toHaveBeenCalled();
    });

    it.each([
      ['ScanningQuant', 'DissolvedSolid'], ['WavelengthQuant', 'DissolvedSolid'],
      ['ScanningQuant', 'DissolvedAndDilution'], ['WavelengthQuant', 'DissolvedAndDilution'],
    ] as const)('writes only an explicitly cleared existing response through V2 for %s / %s', async (type, mode) => {
      const { source, controller, create, api } = fixture(type, mode, true, 2);
      await controller.load();
      const { fields } = controller.store.getState();
      const original = fields.calibration!;
      const [untouched, cleared] = original.standards;
      controller.setField('calibration', setStandard(original, cleared!.rowId, { response: '', excluded: true }, true));
      expect(await controller.saveMethodCopy(input)).toMatchObject({ methodId: 'separate-copy' });
      const submitted = create.mock.calls[0]![0];
      expect(submitted.preparedCalibrationEdits).toEqual([{ rowId: cleared!.rowId, response: null, excluded: true }]);
      expect(submitted.configuration).toEqual({
        ...source.configuration,
        calibration: { ...calibrationFieldsToSaved(source), standards: [untouched, { ...cleared, response: null, excluded: true }] },
      });
      expect(original.standards[1]?.response).toBe('4.0000');
      expect(controller.store.getState().fields.calibration?.standards.find(x => x.rowId === cleared!.rowId)?.response).toBe('');
      expect(api.saveDraft).not.toHaveBeenCalled();
    });

    function calibrationFieldsToSaved(source: WavelengthScanMethodDetail) {
      const config = source.configuration;
      return config.methodType === 'ScanningQuant' || config.methodType === 'WavelengthQuant' ? config.calibration : undefined;
    }

    it('keeps V1 unchanged and does not treat an absent working response entry as an explicit clear', async () => {
      for (const calibrationVersion of [undefined, 2]) {
        const { controller, create } = fixture('WavelengthQuant', 'DissolvedAndDilution', true, calibrationVersion);
        await controller.load();
        const original = controller.store.getState().fields.calibration!;
        controller.setField('calibration', setStandard(original, original.standards[1]!.rowId, { response: '' }, false));
        expect(await controller.saveMethodCopy(input)).toBeNull();
        expect(create).not.toHaveBeenCalled();
      }
    });

    it('does not show frozen prepared copy field errors on the edited working draft', async () => {
      const { controller, editSample, create } = fixture('WavelengthQuant', 'DissolvedAndDilution');
      const oldMessage = '原提交的样品制备体积已无效。';
      await controller.load();
      create.mockRejectedValueOnce(new Error('interrupted response')).mockRejectedValueOnce(new MethodCommandError(
        400, 'InvalidMethodDraft', oldMessage,
        [{ field: 'configuration.sampleTemplate.rows[2].dissolvedSolid', code: 'InvalidPreparation', message: oldMessage, severity: 'error' }],
      ));
      editSample('0015.0010');
      expect(await controller.saveMethodCopy(input)).toBeNull();
      const submitted = create.mock.calls[0]![0];
      editSample('0020.1000');
      const { fields } = controller.store.getState();
      const workingErrors = { 'configuration.calibration.standardLevel': '当前工作副本的校准问题' };
      controller.store.setState({ fieldErrors: workingErrors });
      expect(await controller.saveMethodCopy({ name: 'Later metadata', description: 'Ignored' })).toBeNull();
      expect(create.mock.calls[1]![0]).toBe(submitted);
      expect(controller.hasPendingPreparedSampleCopy()).toBe(false);
      const current = controller.store.getState();
      expect(current.actionError).toContain('Original sample preparation Save As request failed');
      expect(current.actionError).not.toContain(oldMessage);
      expect(current.fields).toBe(fields);
      expect(current.fieldErrors).toBe(workingErrors);
    });

    it('reconciles only the frozen prepared request after uncertainty and later incompatible edits', async () => {
      const { controller, editSample, create } = fixture('WavelengthQuant', 'DissolvedAndDilution');
      await controller.load();
      create.mockRejectedValueOnce(new Error('interrupted response'));
      editSample('0015.0010');
      expect(await controller.saveMethodCopy(input)).toBeNull();
      expect(controller.hasPendingPreparedSampleCopy()).toBe(true);
      const submitted = create.mock.calls[0]![0];
      editSample('0020.1000');
      const fields = controller.store.getState().fields;
      controller.setField('calibration', { ...fields.calibration!, factor: '2e' });
      expect(ordinaryPreparedSaveAsUnavailableReason(controller.store.getState())).toContain('Other unsaved');
      expect((await controller.saveMethodCopy({ name: 'Ignore later metadata', description: 'Ignored' }))?.methodId).toBe('separate-copy');
      expect(create.mock.calls[1]![0]).toBe(submitted);
      expect(submitted.configuration.sampleTemplate?.rows[2]?.dissolvedSolid?.weightMg).toBe('0015.0010');
      expect(controller.store.getState().fields.sampleTemplate?.rows[2]?.dissolvedSolid?.weightMg).toBe('0020.1000');
      expect(controller.store.getState().fields.calibration?.factor).toBe('2e');
      expect(controller.hasPendingPreparedSampleCopy()).toBe(false);
    });
  });

  it('optionally closes baseline switches in a Scan copy and freezes only the submitted configuration', async () => {
    const initial = makeMethodDetail();
    const source = { ...initial, configuration: { ...initial.configuration, use100Baseline: true, use0Baseline: true } };
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue(source);
    const api: MethodApiClient = createFakeMethodApi({
      getMethod: vi.fn(async () => source), getCapabilities: vi.fn(async () => capabilitiesFixture), create,
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const controller = createMethodEditorController(source.methodId, api);
    await controller.load();
    const input = { name: 'Scan copy', description: '' };
    controller.setField('startWavelengthInput', '701.25');
    expect(await controller.saveMethodCopy(input)).toEqual(source);
    const configuration = create.mock.calls[0]![0].configuration;
    expect(configuration).toMatchObject({ use100Baseline: true, use0Baseline: true, acquisition: { startWavelengthNm: 701.25 } });
    create.mockRejectedValueOnce(new Error('response interrupted'));
    expect(await controller.saveMethodCopy({ ...input, omitScanBaselines: true })).toBeNull();
    const pending = create.mock.calls[1]![0];
    expect(pending.configuration).toEqual({ ...configuration, use100Baseline: false, use0Baseline: false });
    expect(pending).not.toHaveProperty('omitScanBaselines');
    expect(controller.hasPendingOrdinaryCopyOptions()).toBe(true);
    controller.setField('startWavelengthInput', '712.25');
    expect(await controller.saveMethodCopy(input)).toEqual(source);
    expect(create.mock.calls[2]![0]).toBe(pending);
    expect(source.configuration).toMatchObject({ use100Baseline: true, use0Baseline: true });
    expect(controller.store.getState().fields).toMatchObject({ startWavelengthInput: '712.25', use100Baseline: true, use0Baseline: true });
    expect(api.saveDraft).not.toHaveBeenCalled();
  });

  it('saves an independent copy and reconciles an uncertain response without dropping source edits', async () => {
    const source = makeMethodDetail({ methodId: 'source', draftVersion: 3 });
    const copy = makeMethodDetail({ methodId: 'created-copy', folderId: 'staged-id', name: 'Copy from initial submission' });
    const create = vi.fn<MethodApiClient['create']>()
      .mockRejectedValueOnce(new Error('response interrupted')).mockResolvedValueOnce(copy);
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(async () => source), create,
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const controller = createMethodEditorController(source.methodId, api);
    await controller.load();
    controller.setField('startWavelengthInput', '701.25');
    const submitted = { name: copy.name, description: 'copy description', newFolder: { name: 'staged', parentFolderId: null } };
    expect(await controller.saveMethodCopy(submitted)).toBeNull();
    const payload = create.mock.calls[0][0];
    expect(payload).toMatchObject({
      ...submitted,
      origin: { operation: 'SaveAs', sourceMethodId: 'source', sourceDraftVersion: 3 },
      configuration: { acquisition: { startWavelengthNm: 701.25 } },
    });
    expect(payload.folderId).toBeUndefined();

    controller.setField('startWavelengthInput', '712.25');
    expect(await controller.saveMethodCopy({ name: 'Changed after interrupted response', description: '' })).toEqual(copy);
    expect(create.mock.calls[1][0]).toEqual(payload);
    expect(api.saveDraft).not.toHaveBeenCalled();
    expect(controller.store.getState().detail).toMatchObject({ methodId: 'source', draftVersion: 3 });
    expect(controller.store.getState().fields.startWavelengthInput).toBe('712.25');
    expect(controller.session.closeState()).toBe('dirty');
  });

  it.each(['MethodDestinationFolderConflict', 'DestinationFolderNotFound'])(
    'preserves input and retries with a new destination only after explicit recovery: %s', async (code) => {
      const saved = makeMethodDetail({ folderId: 'chosen-folder' });
      const failure = code === 'MethodDestinationFolderConflict'
        ? new MethodCommandError(409, code, '目录已存在')
        : new MethodCommandError(400, 'InvalidMethodDraft', '目录已消失',
            [{ severity: 'error', field: 'folderId', code, message: '目录已消失' }]);
      const create = vi.fn<MethodApiClient['create']>().mockRejectedValueOnce(failure).mockResolvedValueOnce(saved);
      const api: MethodApiClient = createFakeMethodApi({
        getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create,
        list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
      });
      const controller = createMethodEditorController({ name: 'Working draft', methodType: 'Scan',
        newFolder: { name: 'original folder', parentFolderId: null } }, api);
      await controller.load();
      controller.setField('startWavelengthInput', '701.25');
      expect(await controller.saveDraft()).toBe(false);
      expect(controller.store.getState().firstSaveRecovery).toMatchObject({ kind: 'destination' });
      controller.setField('startWavelengthInput', '711.25');
      await controller.validate();
      expect(controller.store.getState().firstSaveRecovery).toMatchObject({ kind: 'destination', message: expect.stringContaining('Change the save location') });
      expect(controller.store.getState().fields.startWavelengthInput).toBe('711.25');
      expect(await controller.saveDraft()).toBe(false);
      expect(create).toHaveBeenCalledTimes(1);

      expect(controller.setFirstSaveDestination({ folderId: 'chosen-folder' })).toBe(true);
      expect(await controller.saveDraft()).toBe(true);
      expect(create.mock.calls[1][0]).toMatchObject({ folderId: 'chosen-folder',
        configuration: { acquisition: { startWavelengthNm: 711.25 } } });
      expect(create.mock.calls[1][0].newFolder).toBeUndefined();
      expect(create.mock.calls[1][0].requestId).not.toBe(create.mock.calls[0][0].requestId);
    },
  );

  it('submits a Scanning Quant clone with the original exact values and a new identity', async () => {
    const exact = { startWavelengthNm: '200.00000000000000000000000001', endWavelengthNm: '400',
      intervalNm: '1', speedNmPerMin: '480.0000000000000000000000001', analyticalWavelengthNm: '255' };
    const source: WavelengthScanMethodDetail = {
      ...makeMethodDetail(), methodType: 'ScanningQuant', draftVersion: 5, acquisitionType: null,
      scanningQuantDecimalText: exact,
      configuration: { methodType: 'ScanningQuant', schemaVersion: 1, instrumentModel: 'Lambda 365+',
        acquisition: { startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480 },
        analyticalWavelengthNm: 255 },
    };
    expect(readMethodLibraryClone({ ...source, archivedAtUtc: source.updatedAtUtc })).toBeUndefined();
    expect(readMethodLibraryClone({ ...source, scanningQuantDecimalText: null })).toBeUndefined();
    const cloned = readMethodLibraryClone(source);
    expect(cloned).toBeDefined();
    const origin = { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: 5 };
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue(
      { ...source, methodId: 'new-copy', methodCode: 'M-9007', draftVersion: 1, name: 'Exact copy', origin },
    );
    const controller = createMethodEditorController({ ...cloned!, origin, name: 'Exact copy' }, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create,
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    expect(controller.store.getState()).toMatchObject({ methodId: '', fields: {
      startWavelengthInput: exact.startWavelengthNm, scanningQuant: { speedInput: exact.speedNmPerMin },
    } });
    expect(create).not.toHaveBeenCalled();
    expect(await controller.saveDraft()).toBe(true);
    expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ scanningQuantDecimalText: exact, origin }));
    expect(controller.store.getState().detail).toMatchObject({ methodId: 'new-copy', revisions: [] });
    expect(source.scanningQuantDecimalText).toEqual(exact);
  });

  it('keeps the Thermal model and exact stages in a detached clone and on its existing first-save command', async () => {
    const id = crypto.randomUUID();
    const exact = { wavelengthNm: '260.125000000000000000000001', ramp: [{
      id, startTemperatureC: '25.0000000000000000000000001', targetTemperatureC: '95',
      rampRateCPerMin: '2.3750000000000000000000001', intervalTemperatureC: '1', toleranceTemperatureC: '0.2',
      waitSeconds: '30.6250000000000000000000001', holdSeconds: '0.0000000000000000000000000001',
    }] };
    const source: WavelengthScanMethodDetail = {
      ...makeMethodDetail(), methodType: 'ThermalDenaturation', draftVersion: 6, acquisitionType: null, thermalDecimalText: exact,
      configuration: { methodType: 'ThermalDenaturation', instrumentModel: 'Lambda 365', schemaVersion: 1, wavelengthNm: 260.125,
        ramp: [{ id, startTemperatureC: 25, targetTemperatureC: 95, rampRateCPerMin: 2.375, intervalTemperatureC: 1,
          toleranceTemperatureC: 0.2, waitSeconds: 30.625, holdSeconds: 1e-28, cycles: 1 }] },
    };
    const origin = { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: 6 };
    const saved = { ...source, methodId: 'thermal-copy', methodCode: 'M-9010', draftVersion: 1, name: 'Thermal copy', origin };
    const create = vi.fn<MethodApiClient['create']>().mockRejectedValueOnce(new TypeError('Uncertain response')).mockResolvedValue(saved);
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create,
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const cloned = readMethodLibraryClone(source);
    expect(cloned).toBeDefined();
    const controller = createMethodEditorController({ ...cloned!, origin, name: 'Thermal copy' }, api);
    await controller.load();
    const local = controller.store.getState();
    expect(local).toMatchObject({ methodId: '', loadState: 'ready', detail: { configuration: { instrumentModel: 'Lambda 365' } },
      fields: { thermalWavelengthInput: exact.wavelengthNm, thermalRows: [{ id, savedSeconds: {
        waitSeconds: exact.ramp[0].waitSeconds, holdSeconds: exact.ramp[0].holdSeconds,
      } }] } });
    expect(local.detail?.thermalDecimalText?.ramp[0]).not.toBe(exact.ramp[0]);
    expect(create).not.toHaveBeenCalled();
    expect(await controller.saveDraft()).toBe(false);
    controller.setField('name', 'Retain subsequent unsaved edit');
    expect(await controller.saveDraft()).toBe(true);
    expect(create).toHaveBeenCalledTimes(2);
    expect(create.mock.calls[0][0]).toMatchObject({ name: 'Thermal copy', thermalDecimalText: exact, origin });
    expect(create.mock.calls[1][0]).toEqual(create.mock.calls[0][0]);
    expect(controller.store.getState()).toMatchObject({
      methodId: saved.methodId, detail: { thermalDecimalText: exact, revisions: [] },
      fields: { name: 'Retain subsequent unsaved edit' },
    });
    expect(source.thermalDecimalText).toBe(exact);
  });

  it.each([true, false])('clones verified Lambda 365+ Scanning Quant Sipper defaults (active: %s)', async (enabled) => {
    const quant = defaultScanningQuant('Lambda 365+');
    const sipper = { enabled, flush: false, fillSeconds: 2, purgeSeconds: 3, delaySeconds: 4, pumpSpeedRpm: 25 };
    const sipperDecimalText = {
      fillSeconds: '2.000000000000000000000000001', purgeSeconds: '3.000000000000000000000000001',
      delaySeconds: '4.000000000000000000000000001', pumpSpeedRpm: '25.0000000000000000000000001',
    };
    const scanningQuantDecimalText = { startWavelengthNm: '200', endWavelengthNm: '400', intervalNm: '1',
      speedNmPerMin: '480', analyticalWavelengthNm: '255.25' };
    const source: WavelengthScanMethodDetail = {
      ...makeMethodDetail(), methodType: 'ScanningQuant', draftVersion: 3, acquisitionType: null,
      configuration: { ...quant, analyticalWavelengthNm: 255.25, quant: { ...quant.quant!, signalStartNm: '255.25' },
        accessories: { sipper } }, scanningQuantDecimalText, sipperDecimalText,
    };
    const origin = { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: 3 } as const;
    const saved = { ...source, methodId: 'sipper-copy', draftVersion: 1, origin };
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue(saved);
    const clone = readMethodLibraryClone(source);
    expect(clone?.sipperDecimalText).toEqual(sipperDecimalText);
    expect(readMethodLibraryClone({ ...source, sipperDecimalText: undefined })).toBeUndefined();
    expect(readMethodLibraryClone({ ...source, sipperDecimalText: { ...sipperDecimalText, pumpSpeedRpm: '26' } })).toBeUndefined();
    expect(readMethodLibraryClone({ ...source, scanningQuantDecimalText: undefined })).toBeUndefined();
    expect(readMethodLibraryClone({ ...source, configuration: { ...source.configuration, instrumentModel: 'Lambda 45' } })).toBeUndefined();
    expect(readMethodLibraryClone({ ...source, configuration: { ...source.configuration,
      processing: { preProcessChain: [newProcessingStep('Difference', [])], postProcessChain: [] } } })).toBeUndefined();

    const controller = createMethodEditorController({ ...clone!, name: 'Precise Quant Sipper copy', origin }, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create,
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    expect(controller.store.getState()).toMatchObject({ methodId: '', loadState: 'ready', fields: { sipperDecimalText } });
    expect(controller.store.getState().fields.sipperDecimalText).not.toBe(sipperDecimalText);
    expect(create).not.toHaveBeenCalled();
    expect(await controller.saveDraft()).toBe(true);
    expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      name: 'Precise Quant Sipper copy', origin, scanningQuantDecimalText, sipperDecimalText,
      configuration: expect.objectContaining({ accessories: { sipper } }),
    }));
    expect(source.sipperDecimalText).toBe(sipperDecimalText);
  });

  it('clones a verified Wavelength Program S23 with exact defaults and the stable row override', async () => {
    const wavelengthId = crypto.randomUUID();
    const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const override = '108.001230000000000000000000000';
    const sample = { ...row, autoSampler: { position: 2, returnPosition: 'Original', probeDepthMmOverride: override } };
    const autoSampler = { enabled: true, model: 'S23', trayPositions: 96, autozeroPosition: 1, flush: false,
      probeDepthMm: 130, fillSeconds: 2, purgeSeconds: 3, delaySeconds: 4 };
    const autoSamplerDecimalText = { probeDepthMm: '130.0000000000000000000000001',
      fillSeconds: '2.000000000000000000000000001', purgeSeconds: '3.000000000000000000000000001',
      delaySeconds: '4.000000000000000000000000001' };
    const wavelengthDecimalText = [{ id: wavelengthId, text: '270.00000000000000000000000001' }];
    const configuration = { methodType: 'WavelengthProgram' as const, schemaVersion: 1, instrumentModel: 'Lambda 365+',
      wavelengths: [{ id: wavelengthId, wavelengthNm: 270 }], sampleTemplate: { ...template, rows: [sample] },
      accessories: { legacyAutoSampler: autoSampler } };
    const source: WavelengthScanMethodDetail = { ...makeMethodDetail(), methodType: 'WavelengthProgram', acquisitionType: null,
      draftVersion: 3, configuration, wavelengthDecimalText, autoSamplerDecimalText };
    const origin = { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: 3 } as const;
    const copy = { ...source, methodId: 'sampler-copy', draftVersion: 1, origin };
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue(copy);
    const clone = readMethodLibraryClone(source);
    expect(clone?.autoSamplerDecimalText).toEqual(autoSamplerDecimalText);
    for (const refused of [
      { ...source, autoSamplerDecimalText: undefined },
      { ...source, autoSamplerDecimalText: { ...autoSamplerDecimalText, probeDepthMm: '131' } },
      { ...source, autoSamplerDecimalText: { ...autoSamplerDecimalText, fillSeconds: undefined },
        configuration: { ...configuration, accessories: { legacyAutoSampler: { ...autoSampler, fillSeconds: undefined } } } },
      { ...source, autoSamplerDecimalText: undefined,
        configuration: { ...configuration, accessories: { legacyAutoSampler: { enabled: true, model: 'S23' } } } },
      { ...source, wavelengthDecimalText: undefined },
      { ...source, configuration: { ...configuration, accessories: { legacyAutoSampler: { ...autoSampler, model: 'S25' } } } },
      { ...source, configuration: { ...configuration, accessories: { legacyAutoSampler: { ...autoSampler, enabled: false } } } },
      { ...source, configuration: { ...configuration, accessories: { ...configuration.accessories, sipper: { enabled: false } } } },
      { ...source, configuration: { ...configuration,
        processing: { preProcessChain: [newProcessingStep('Equation', [])], postProcessChain: [] } } },
    ]) expect(readMethodLibraryClone(refused)).toBeUndefined();

    const controller = createMethodEditorController({ ...clone!, name: 'Exact S23 clone', origin }, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create,
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    expect(controller.store.getState()).toMatchObject({ methodId: '', loadState: 'ready',
      fields: { autoSamplerDecimalText, sampleTemplate: { rows: [sample] } } });
    expect(controller.store.getState().fields.sampleTemplate?.rows[0]).not.toBe(sample);
    expect(create).not.toHaveBeenCalled();
    expect(await controller.saveDraft()).toBe(true);
    expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      name: 'Exact S23 clone', origin, wavelengthDecimalText, autoSamplerDecimalText,
      configuration: expect.objectContaining({ sampleTemplate: configuration.sampleTemplate, accessories: configuration.accessories }),
    }));
    expect(source.configuration.sampleTemplate?.rows[0]).toBe(sample);
  });

  it('refuses newly supported clones with unprojected accessory decimals, including dormant values', () => {
    const source: WavelengthScanMethodDetail = { ...makeMethodDetail(), methodType: 'ScanningQuant',
      configuration: { methodType: 'ScanningQuant', schemaVersion: 1, instrumentModel: 'Lambda 365+',
        acquisition: { startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480 },
        analyticalWavelengthNm: 255 },
      scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400',
        intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '255' },
    };
    const withAccessory = (accessories: NonNullable<typeof source.configuration.accessories>) =>
      ({ ...source, configuration: { ...source.configuration, accessories } });
    expect(readMethodLibraryClone(withAccessory({ sipper: { enabled: true, pumpSpeedRpm: 25 } }))).toBeUndefined();
    expect(readMethodLibraryClone(withAccessory({ legacyAutoSampler: { enabled: false, probeDepthMm: 12 } }))).toBeUndefined();
    expect(readMethodLibraryClone(withAccessory({ peltier: {
      kind: 'PTCK', enabled: false, ptck: { correction: { waitMinutes: 0.5 } },
    } }))).toBeUndefined();

    const safe = withAccessory({ linearCellChanger: { enabled: true, slotCount: 8, enabledSlots: [1, 2], autozeroEveryCell: true } });
    expect(readMethodLibraryClone(safe)?.configuration.accessories).toEqual(safe.configuration.accessories);
  });

  it('leaves stale clone work intact and does not resurrect it with a different destination or source', async () => {
    const source = makeMethodDetail();
    const create = vi.fn<MethodApiClient['create']>().mockRejectedValue(
      new MethodCommandError(409, 'MethodCloneSourceChanged', '来源已更新'),
    );
    const controller = createMethodEditorController({ name: 'Clone', methodType: 'Scan', configuration: source.configuration,
      origin: { operation: 'Clone', sourceMethodId: source.methodId, sourceDraftVersion: 1 } }, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create,
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    controller.setField('startWavelengthInput', '708.25');
    expect(await controller.saveDraft()).toBe(false);
    expect(controller.store.getState().firstSaveRecovery).toMatchObject({ kind: 'clone-source' });
    controller.setField('startWavelengthInput', '718.25');
    await controller.validate();
    expect(controller.store.getState().firstSaveRecovery).toMatchObject({ kind: 'clone-source', message: expect.stringContaining('re-clone') });
    expect(controller.store.getState().fields.startWavelengthInput).toBe('718.25');
    expect(controller.setFirstSaveDestination({ folderId: null })).toBe(false);
    expect(await controller.saveDraft()).toBe(false);
    expect(create).toHaveBeenCalledTimes(1);
  });

  it('copies the local base, not the updated server snapshot, after a publish conflict', async () => {
    const local = makeMethodDetail({ draftVersion: 3 });
    const remote = makeMethodDetail({ draftVersion: 4,
      configuration: scanConfiguration({ ...local.configuration.acquisition!, startWavelengthNm: 720 }) });
    const created = makeMethodDetail({ methodId: 'copy-of-3' });
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue(created);
    const controller = createMethodEditorController(local.methodId, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(async () => local), create,
      list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
      publish: vi.fn(async () => { throw new MethodCommandError(409, 'MethodDraftVersionConflict', '发布冲突', [], 4, remote); }),
    }));
    await controller.load();
    expect(await controller.publish()).toBeNull();
    expect(controller.store.getState().conflict?.operation).toBe('publish');
    expect(await controller.saveAsNewDraft()).toEqual(created);
    expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      origin: { operation: 'SaveAs', sourceMethodId: local.methodId, sourceDraftVersion: 3 },
      configuration: expect.objectContaining({ acquisition: expect.objectContaining({ startWavelengthNm: 600 }) }),
    }));
  });

  it('only submits a staged method folder alongside its first method save', async () => {
    const saved = makeMethodDetail({ folderId: 'staged-id', name: 'Blank draft' });
    const create = vi.fn<MethodApiClient['create']>().mockResolvedValue(saved);
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(), create,
      list: vi.fn(), listFolders: vi.fn(), createFolder: vi.fn(),
      saveDraft: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const newFolder = { name: 'staged', parentFolderId: null };
    const controller = createMethodEditorController({ name: 'Blank draft', methodType: 'Scan', newFolder }, api);
    await controller.load();
    expect(create).not.toHaveBeenCalled();
    expect(api.createFolder).not.toHaveBeenCalled();

    expect(await controller.saveDraft()).toBe(true);
    expect(create).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ name: 'Blank draft', newFolder }), expect.any(Function));
    expect(create.mock.calls[0][0].folderId).toBeUndefined();
    expect(api.createFolder).not.toHaveBeenCalled();
    expect(controller.store.getState().detail?.folderId).toBe('staged-id');
  });

  it('undoes and redoes one composite working-copy edit without touching the other document', async () => {
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async (methodId) => makeMethodDetail({ methodId })),
      create: vi.fn(), list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(),
      publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const a = createMethodEditorController('a', api);
    const b = createMethodEditorController('b', api);
    await Promise.all([a.load(), b.load()]);
    a.applyFields({ startWavelengthInput: '712.', intervalInput: '0.5' });
    a.applyFields({ intervalInput: '0.5' }); // No-op cannot create history.
    b.setField('startWavelengthInput', '711');
    expect(a.store.getState().undoStack).toHaveLength(1);

    a.session.undo?.();
    expect(a.store.getState().fields).toMatchObject({ startWavelengthInput: '600', intervalInput: '1' });
    expect(a.session.closeState()).toBe('clean');
    expect(b.store.getState().fields.startWavelengthInput).toBe('711');

    a.session.redo?.();
    const restored = a.store.getState();
    expect(restored.fields).toMatchObject({ startWavelengthInput: '712.', intervalInput: '0.5' });
    expect(getMethodDraftIssues(restored.fields, restored.currentValidation, makeMethodDetail().configuration)).toEqual([
      expect.objectContaining({ field: 'startWavelengthNm', code: 'InvalidNumber' }),
    ]);
    expect(await a.session.save()).toBe(false);
    expect(api.saveDraft).not.toHaveBeenCalled();
    expect(a.store.getState().fields.startWavelengthInput).toBe('712.');
    a.session.undo?.();
    a.setField('startWavelengthInput', '713.25');
    expect(a.store.getState().redoStack).toHaveLength(0);
    a.session.redo?.();
    expect(a.store.getState().fields.startWavelengthInput).toBe('713.25');
  });

  it('ignores results from a validation generation superseded by undo', async () => {
    let respond!: (result: MethodValidationResult) => void;
    const pending = new Promise<MethodValidationResult>((resolve) => { respond = resolve; });
    const controller = createMethodEditorController('generation', createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => makeMethodDetail({ methodId: 'generation' })),
      create: vi.fn(), list: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(() => pending),
      publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    controller.setField('startWavelengthInput', '150');
    const submitted = controller.validate();
    controller.session.undo?.();
    respond({ isValid: false, expectedPointCount: null, effectiveLampSwitchWavelengthNm: null, issues: [{ field: 'startWavelengthNm', code: 'WavelengthOutOfRange', message: '越界', severity: 'error' }] });
    expect(await submitted).toBeNull();
    const state = controller.store.getState();
    expect(state.fields.startWavelengthInput).toBe('600');
    expect(getMethodDraftIssues(state.fields, state.currentValidation, makeMethodDetail().configuration)).toEqual([]);
    expect(state.fieldErrors).toEqual({});
  });

  it('flushes only its mounted inline edit before save, validate and undo, including stale registration cleanup', async () => {
    const saved = makeMethodDetail({ methodId: 'a', draftVersion: 2 });
    const saveDraft = vi.fn(async () => saved);
    const validate = vi.fn(async () => ({
      isValid: true, expectedPointCount: 213, effectiveLampSwitchWavelengthNm: 340, issues: [],
    }));
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async (methodId) => makeMethodDetail({ methodId })),
      create: vi.fn(), list: vi.fn(), saveDraft, validate,
      publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const a = createMethodEditorController('a', api);
    const b = createMethodEditorController('b', api);
    await Promise.all([a.load(), b.load()]);
    let buffered: string | undefined = '712.25';
    const flush = vi.fn(() => {
      if (buffered !== undefined) a.setField('startWavelengthInput', buffered);
      buffered = undefined;
    });
    const staleRegistration = a.registerPendingEdit(flush);
    const currentRegistration = a.registerPendingEdit(flush);
    staleRegistration(); // Same callback but distinct mounted registration.
    const otherFlush = vi.fn();
    b.registerPendingEdit(otherFlush);

    expect(await saveDocumentSession(a.session)).toBe(true);
    expect(saveDraft).toHaveBeenCalledWith('a', expect.objectContaining({
      configuration: expect.objectContaining({ acquisition: expect.objectContaining({ startWavelengthNm: 712.25 }) }),
    }));
    expect(flush).toHaveBeenCalledTimes(1);
    expect(otherFlush).not.toHaveBeenCalled();

    buffered = '713.25';
    expect((await a.validate())?.isValid).toBe(true);
    expect(validate).toHaveBeenCalledWith('a', expect.objectContaining({
      configuration: expect.objectContaining({ acquisition: expect.objectContaining({ startWavelengthNm: 713.25 }) }),
    }));

    buffered = '713.';
    a.session.undo?.();
    expect(a.store.getState().fields.startWavelengthInput).toBe('713.25');
    a.session.redo?.();
    expect(a.store.getState().fields.startWavelengthInput).toBe('713.');
    expect(otherFlush).not.toHaveBeenCalled();

    currentRegistration();
    flush.mockClear();
    a.session.commitPendingEdit();
    expect(flush).not.toHaveBeenCalled();
    a.registerPendingEdit(flush);
    a.session.release();
    a.session.commitPendingEdit();
    expect(flush).not.toHaveBeenCalled();
  });

  it('preserves half-typed cycle input in its history and rejects stale preview responses without overwriting Issues', async () => {
    let respond!: (value: MethodValidationResult) => void;
    const deferred = new Promise<MethodValidationResult>((resolve) => { respond = resolve; });
    const preview: MethodScanPreview = {
      startWavelengthNm: 600, endWavelengthNm: 400, scanSeconds: 25, totalSeconds: 75,
      totalIsLowerBound: true, pointsPerScan: 201, lampSwitchWavelengthNm: 340,
    };
    const result: MethodValidationResult = {
      isValid: true, expectedPointCount: 201, effectiveLampSwitchWavelengthNm: 340,
      issues: [], scanPreview: preview,
    };
    const previewScan = vi.fn().mockImplementationOnce(() => deferred).mockResolvedValue(result);
    const saveDraft = vi.fn();
    const controller = createMethodEditorController('cycles', createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => makeMethodDetail({ methodId: 'cycles' })),
      create: vi.fn(), list: vi.fn(), saveDraft, validate: vi.fn(), previewScan,
      publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    controller.applyFields({ cycleCountInput: '3', cycleMode: 'Timed' });
    const signal = new AbortController().signal;
    const stale = controller.requestScanPreview(signal);
    controller.setField('cycleIntervalInput', '10.');
    expect(await controller.saveDraft()).toBe(false);
    expect(saveDraft).not.toHaveBeenCalled();
    expect(controller.store.getState().currentValidation?.issues[0]?.field).toBe('configuration.cycles.interval');
    respond(result);
    await stale;
    expect(controller.store.getState().scanPreview).toBeNull();
    await controller.requestScanPreview(signal);
    expect(controller.store.getState().scanPreview).toMatchObject({ scanSeconds: 25, totalSeconds: null, totalIsLowerBound: false });
    expect(controller.store.getState().fields.cycleIntervalInput).toBe('10.');
    expect(controller.store.getState().currentValidation?.issues[0]?.field).toBe('configuration.cycles.interval');
    controller.session.undo?.();
    await controller.requestScanPreview(signal);
    expect(controller.store.getState().scanPreview?.totalSeconds).toBe(75);
    controller.session.redo?.();
    expect(controller.store.getState().fields.cycleIntervalInput).toBe('10.');
    controller.setField('startWavelengthInput', '600.');
    await controller.requestScanPreview(signal);
    expect(controller.store.getState().scanPreview).toBeNull();
    expect(previewScan).toHaveBeenCalledTimes(3);
  });

  it('replays an uncertain first save without overwriting newer edits or creating a second identity', async () => {
    const persisted = makeMethodDetail({ name: '首存草稿' });
    const create = vi.fn()
      .mockRejectedValueOnce(new TypeError('lost response'))
      .mockResolvedValueOnce(persisted);
    const controller = createMethodEditorController({ methodType: 'Scan', name: '首存草稿' }, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), create,
      list: vi.fn(), getMethod: vi.fn(), saveDraft: vi.fn(), validate: vi.fn(),
      publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    expect(await controller.saveDraft()).toBe(false);
    controller.setField('startWavelengthInput', '710');
    expect(await controller.saveDraft()).toBe(true);
    expect(create.mock.calls.map(([payload]) => payload)).toEqual([
      expect.objectContaining({ requestId: expect.any(String) }),
      create.mock.calls[0][0],
    ]);
    expect(controller.store.getState().methodId).toBe(persisted.methodId);
    expect(controller.store.getState().fields.startWavelengthInput).toBe('710');
    expect(controller.session.closeState()).toBe('dirty');
  });

  it('reuses an uncertain Save As request and retains later edits in the original draft', async () => {
    const persisted = makeMethodDetail({ methodId: 'method-copy', name: '副本' });
    const create = vi.fn().mockRejectedValueOnce(new TypeError('lost response')).mockResolvedValueOnce(persisted);
    const controller = createMethodEditorController('method-1', createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), create,
      list: vi.fn(), getMethod: vi.fn(async () => makeMethodDetail()), saveDraft: vi.fn(), validate: vi.fn(),
      publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    expect(await controller.saveAsNewDraft('副本')).toBeNull();
    controller.setField('startWavelengthInput', '710');
    expect(await controller.saveAsNewDraft('另一份')).toEqual(persisted);
    expect(create.mock.calls[1][0]).toEqual(create.mock.calls[0][0]);
    expect(create.mock.calls[0][0]).toMatchObject({ name: '副本', requestId: expect.any(String) });
    expect(controller.store.getState().methodId).toBe('method-1');
    expect(controller.store.getState().fields.startWavelengthInput).toBe('710');
    expect(controller.session.closeState()).toBe('dirty');
  });

  it('reconciles an uncertain publish with the same request and keeps newer edits on their original draft version', async () => {
    const draft = makeMethodDetail();
    const newerDraft = makeMethodDetail({ draftVersion: 2, name: '由另一个编辑器更改' });
    const revision: WavelengthScanMethodRevision = {
      revisionId: 'rev-1', methodId: draft.methodId, methodCode: draft.methodCode, methodName: draft.name, methodDescription: draft.description,
      acquisitionType: 'MpWavelengthScan', revisionNumber: 1, draftVersion: 1,
      parameters: draft.configuration.acquisition!, effectiveLampSwitchWavelengthNm: 340, expectedPointCount: 201,
      scanSpeedNmPerMin: 480, resultUnit: 'A', semanticDigest: 'original', publishedAtUtc: '2026-12-07T08:10:00Z',
    };
    let resolveReplay!: (value: WavelengthScanMethodRevision) => void;
    const publish = vi.fn()
      .mockRejectedValueOnce(new TypeError('lost response'))
      .mockImplementationOnce(() => new Promise<WavelengthScanMethodRevision>((resolve) => { resolveReplay = resolve; }));
    const saveDraft = vi.fn(async () => {
      throw new MethodCommandError(409, 'MethodDraftVersionConflict', '版本冲突', [], 2, newerDraft);
    });
    const controller = createMethodEditorController(draft.methodId, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn().mockResolvedValueOnce(draft).mockResolvedValueOnce(newerDraft),
      publish, saveDraft, create: vi.fn(), list: vi.fn(), validate: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    expect(await controller.publish()).toBeNull();
    const replay = controller.publish();
    controller.setField('startWavelengthInput', '710');
    resolveReplay(revision);
    expect(await replay).toEqual(revision);
    expect(publish.mock.calls[0]).toEqual([draft.methodId, 1, expect.any(String), draft.libraryVersion]);
    expect(publish.mock.calls[1]).toEqual(publish.mock.calls[0]);
    expect(controller.store.getState().detail?.draftVersion).toBe(1);
    expect(controller.store.getState().fields.startWavelengthInput).toBe('710');
    expect(await controller.saveDraft()).toBe(false);
    expect(saveDraft).toHaveBeenCalledWith(draft.methodId, expect.objectContaining({ expectedDraftVersion: 1 }));
  });

  it('drops an in-flight older preview when publish refresh adopts another editor’s newer draft', async () => {
    const draft = makeMethodDetail();
    const newerDraft = makeMethodDetail({ draftVersion: 2, configuration: {
      ...draft.configuration, acquisition: { ...draft.configuration.acquisition!, endWavelengthNm: 300 },
      cycles: { count: 3, mode: 'Timed', interval: 1, unit: 'min' },
    } });
    const initialPreview: MethodScanPreview = {
      startWavelengthNm: 600, endWavelengthNm: 400, scanSeconds: 25, totalSeconds: 25,
      totalIsLowerBound: false, pointsPerScan: 201, lampSwitchWavelengthNm: 340,
    };
    const refreshedPreview = {
      ...initialPreview, endWavelengthNm: 300, scanSeconds: 37.5, totalSeconds: 157.5, pointsPerScan: 301,
    };
    const previewResult = (preview: MethodScanPreview): MethodValidationResult => ({
      isValid: true, expectedPointCount: preview.pointsPerScan, effectiveLampSwitchWavelengthNm: 340,
      issues: [], scanPreview: preview,
    });
    let resolveOldPreview!: (value: MethodValidationResult) => void;
    const previewScan = vi.fn()
      .mockResolvedValueOnce(previewResult(initialPreview))
      .mockImplementationOnce(() => new Promise<MethodValidationResult>((resolve) => { resolveOldPreview = resolve; }))
      .mockResolvedValueOnce(previewResult(refreshedPreview));
    const revision: WavelengthScanMethodRevision = {
      revisionId: 'rev-1', methodId: draft.methodId, methodCode: draft.methodCode, methodName: draft.name, methodDescription: draft.description,
      acquisitionType: 'MpWavelengthScan', revisionNumber: 1, draftVersion: 1,
      parameters: draft.configuration.acquisition!, effectiveLampSwitchWavelengthNm: 340, expectedPointCount: 201,
      scanSpeedNmPerMin: 480, resultUnit: 'A', semanticDigest: 'original', publishedAtUtc: '2026-12-07T08:10:00Z',
    };
    const controller = createMethodEditorController(draft.methodId, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn().mockResolvedValueOnce(draft).mockResolvedValueOnce(newerDraft),
      publish: vi.fn(async () => revision), previewScan,
      saveDraft: vi.fn(), create: vi.fn(), list: vi.fn(), validate: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    const signal = new AbortController().signal;
    await controller.requestScanPreview(signal);
    expect(controller.store.getState().scanPreview).toEqual(initialPreview);
    const previousGeneration = controller.store.getState().editSeq;
    const stale = controller.requestScanPreview(signal);

    expect(await controller.publish()).toEqual(revision);
    const state = controller.store.getState();
    expect(state.detail?.draftVersion).toBe(2);
    expect(state.editSeq).toBe(previousGeneration + 1);
    expect(state.scanPreview).toBeNull();
    expect(state.fields).toMatchObject({ endWavelengthInput: '300', cycleCountInput: '3' });

    await controller.requestScanPreview(signal);
    resolveOldPreview(previewResult(initialPreview));
    await stale;
    expect(controller.store.getState().scanPreview).toEqual(refreshedPreview);
  });

  it('round-trips a large cycle interval without dropping optics, samples or processing', async () => {
    const draft = makeMethodDetail({ configuration: {
      ...makeMethodDetail().configuration, cycles: { count: 3, mode: 'Timed', interval: 1e+24, unit: 's' },
    } });
    const saveDraft = vi.fn<MethodApiClient['saveDraft']>(async (_, payload) => makeMethodDetail({
      draftVersion: 2, configuration: payload.configuration as ScanMethodDetail['configuration'],
    }));
    const controller = createMethodEditorController(draft.methodId, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => draft), publish: vi.fn(), saveDraft,
      create: vi.fn(), list: vi.fn(), validate: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    }));
    await controller.load();
    const interval = '1000000000000000000000000';
    expect(controller.store.getState().fields.cycleIntervalInput).toBe(interval);
    expect(controller.session.closeState()).toBe('clean');
    const { template } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
    const processing = { preProcessChain: [newProcessingStep('Smooth', [])], postProcessChain: [] };
    controller.applyFields({ endWavelengthInput: '310.5', sampleTemplate: template, processing, cycleCountInput: '5' });

    expect(await controller.saveDraft()).toBe(true);
    expect(saveDraft).toHaveBeenCalledWith(draft.methodId, expect.objectContaining({
      configuration: expect.objectContaining({
        acquisition: expect.objectContaining({ endWavelengthNm: 310.5 }),
        sampleTemplate: template, processing, cycles: { count: 5, mode: 'Timed', interval: 1e+24, unit: 's' },
      }),
    }));
    expect(controller.store.getState().fields.cycleIntervalInput).toBe(interval);
    expect(controller.session.closeState()).toBe('clean');
  });

  it('tracks dirty state, invalidates validation on edit, and prevents duplicate concurrent submissions', async () => {
    const detail = makeMethodDetail();
    let resolveSave!: (value: ScanMethodDetail) => void;
    const saveDraft = vi.fn(() => new Promise<ScanMethodDetail>((resolve) => {
      resolveSave = resolve;
    }));
    const validate = vi.fn(async (): Promise<MethodValidationResult> => ({
      isValid: true,
      expectedPointCount: 201,
      effectiveLampSwitchWavelengthNm: 340,
      issues: [],
    }));
    const publish = vi.fn(async (): Promise<WavelengthScanMethodRevision> => ({
      revisionId: 'rev-1',
      methodId: 'method-1',
      methodCode: 'M-001',
      methodName: '标准吸光度扫描',
      methodDescription: '初始说明',
      acquisitionType: 'MpWavelengthScan',
      revisionNumber: 1,
      draftVersion: 2,
      parameters: detail.configuration.acquisition!,
      effectiveLampSwitchWavelengthNm: 340,
      expectedPointCount: 201,
      scanSpeedNmPerMin: 480,
      resultUnit: 'A',
      semanticDigest: 'digest',
      publishedAtUtc: '2026-12-07T08:10:00Z',
    }));

    const onMetaChange = vi.fn();
    const controller = createMethodEditorController(
      'method-1',
      createFakeMethodApi({
        getCapabilities: vi.fn(async () => capabilitiesFixture),
        list: vi.fn(),
        create: vi.fn(),
        getMethod: vi.fn(async () => detail),
        saveDraft,
        validate,
        publish,
        listRevisions: vi.fn(),
        getRevision: vi.fn(),
      }),
      onMetaChange,
    );

    await controller.load();
    expect(controller.store.getState().loadState).toBe('ready');
    expect(controller.session.closeState()).toBe('clean');

    await controller.validate();
    expect(controller.store.getState().currentValidation?.isValid).toBe(true);

    controller.setField('startWavelengthInput', '700');
    expect(controller.session.closeState()).toBe('dirty');
    expect(controller.store.getState().currentValidation).toBeNull();
    expect(onMetaChange).toHaveBeenLastCalledWith({ title: '标准吸光度扫描', dirty: true });

    const p1 = controller.saveDraft();
    const p2 = controller.saveDraft();
    expect(saveDraft).toHaveBeenCalledTimes(1);
    expect(controller.session.closeState()).toBe('saving');

    resolveSave(makeMethodDetail({
      draftVersion: 2,
      configuration: scanConfiguration({ ...detail.configuration.acquisition!, startWavelengthNm: 700 }),
    }));
    expect(await p1).toBe(true);
    expect(await p2).toBe(false);
    expect(controller.session.closeState()).toBe('clean');
    expect(onMetaChange).toHaveBeenLastCalledWith({ title: '标准吸光度扫描', dirty: false });
  });

  it.each(['undone', 'raw edit', 'sample edit', 'accessory edit', 'exact accessory edit',
    'changed sample echo', 'changed accessory echo', 'reordered sample keys', 'reordered processing keys',
    'edited processing', 'different processing array order', 'omitted sample null', 'different exact sample text'] as const)(
    'settles an ordinary pending save without losing working inputs (%s)', async scenario => {
      const sourceTemplate = addSampleRow(EMPTY_SAMPLE_TEMPLATE).template;
      const high = 'f0000000-0000-4000-8000-000000000001', low = '10000000-0000-4000-8000-000000000001';
      const exactSample = '0.0250050000010000000001';
      const template: SampleTemplate = { ...sourceTemplate, columns: [
        { id: high, name: 'High key', kind: 'DataEntry', fieldType: 'Number', unit: null, required: false, choices: [] },
        { id: low, name: 'Low key', kind: 'DataEntry', fieldType: 'Number', unit: null, required: false, choices: [] },
      ], rows: [{ ...sourceTemplate.rows[0]!, cell: undefined, values: { [high]: exactSample, [low]: null } }] };
      const [smooth, derivative] = [newProcessingStep('Smooth', []), newProcessingStep('Derivative', [])];
      const processing = { preProcessChain: [{ ...smooth, parameters: { width: '5', smoothType: 'Triangular' } }, derivative], postProcessChain: [] };
      const accessories = { sipper: { enabled: false, fillSeconds: 2, flush: false } };
      const exact = { fillSeconds: '2.000000000000000000000000001' };
      const a = makeMethodDetail({ methodId: 'method-a',
        configuration: { ...makeMethodDetail().configuration, sampleTemplate: template, accessories, processing },
        sipperDecimalText: exact,
      });
      const b = makeMethodDetail({ methodId: 'method-b', name: 'Method B', draftVersion: 3 });
      let deliver!: (detail: ScanMethodDetail) => void;
      const saveDraft = vi.fn<MethodApiClient['saveDraft']>(() => new Promise<ScanMethodDetail>(resolve => { deliver = resolve; }));
      const api: MethodApiClient = createFakeMethodApi({
        getMethod: vi.fn(async id => id === a.methodId ? a : b), getCapabilities: vi.fn(async () => capabilitiesFixture),
        saveDraft, create: vi.fn(), list: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
      });
      const onMetaChange = vi.fn();
      const current = createMethodEditorController(a.methodId, api, onMetaChange);
      const other = createMethodEditorController(b.methodId, api);
      await Promise.all([current.load(), other.load()]);
      const otherBefore = other.store.getState();
      current.setField('name', 'Saved rename');
      const request = current.saveDraft();
      expect(saveDraft).toHaveBeenCalledTimes(1);
      current.setField('startWavelengthInput', '620.');
      if (scenario !== 'raw edit') current.session.undo?.();
      if (scenario === 'sample edit') current.setField('sampleTemplate', {
        ...template, rows: [{ ...template.rows[0]!, description: 'typed after send' }],
      });
      if (scenario === 'accessory edit') current.setField('accessories', { sipper: { ...accessories.sipper, flush: true } });
      if (scenario === 'exact accessory edit') current.setField('sipperDecimalText', { fillSeconds: '2.000000000000000000000000002' });
      if (scenario === 'edited processing') current.setField('processing', {
        ...processing, preProcessChain: [{ ...smooth, name: 'Edited while saving' }, derivative],
      });
      const working = current.store.getState();
      const configuration = saveDraft.mock.calls[0]![1].configuration;
      // A real response crosses JSON. Its values can match without sharing client object identity.
      const saved: ScanMethodDetail = JSON.parse(JSON.stringify({
        ...a, configuration, name: 'Saved rename', draftVersion: 2,
      }));
      if (scenario === 'changed sample echo') saved.configuration.sampleTemplate!.rows[0]!.description = 'distinct returned sample';
      if (scenario === 'changed accessory echo') saved.configuration.accessories!.sipper!.flush = true;
      if (scenario === 'reordered sample keys') saved.configuration.sampleTemplate!.rows[0]!.values = { [low]: null, [high]: exactSample };
      if (scenario === 'omitted sample null') delete saved.configuration.sampleTemplate!.rows[0]!.values[low];
      if (scenario === 'different exact sample text') saved.configuration.sampleTemplate!.rows[0]!.values[high] = '0.0250050000010000000002';
      if (scenario === 'reordered processing keys')
        saved.configuration.processing!.preProcessChain[0]!.parameters = { smoothType: 'Triangular', width: '5' };
      if (scenario === 'different processing array order') saved.configuration.processing!.preProcessChain.reverse();
      expect(saved.configuration.sampleTemplate).not.toBe(template);
      expect(saved.configuration.accessories).not.toBe(accessories);
      deliver(saved);

      expect(await request).toBe(true);
      expect(other.store.getState()).toBe(otherBefore);
      const settled = current.store.getState();
      expect(settled.detail?.draftVersion).toBe(2);
      expect(settled.undoStack).toBe(working.undoStack);
      expect(settled.redoStack).toBe(working.redoStack);
      expect(settled.fields.startWavelengthInput).toBe(scenario === 'raw edit' ? '620.' : '600');
      expect(settled.fields.sipperDecimalText).toBe(working.fields.sipperDecimalText);
      const dirty = !['undone', 'reordered sample keys', 'reordered processing keys'].includes(scenario);
      expect(current.session.closeState()).toBe(dirty ? 'dirty' : 'clean');
      expect(settled.fields.sampleTemplate).toBe(
        ['sample edit', 'changed sample echo', 'omitted sample null', 'different exact sample text'].includes(scenario)
          ? working.fields.sampleTemplate : saved.configuration.sampleTemplate);
      expect(settled.fields.accessories).toBe(scenario === 'accessory edit' || scenario === 'changed accessory echo'
        ? working.fields.accessories : saved.configuration.accessories);
      expect(settled.fields.processing).toBe(scenario === 'edited processing' || scenario === 'different processing array order'
        ? working.fields.processing : saved.configuration.processing);
      expect(onMetaChange).toHaveBeenLastCalledWith({ title: 'Saved rename', dirty });
      expect(settled.actionNotice).toBe(dirty
        ? 'Saved submitted draft (draft version 2). Working copy differs from the saved version.' : 'Draft saved (draft version 2).');
      if (!dirty) expect(await saveDocumentSession(current.session)).toBe(true);
      expect(saveDraft).toHaveBeenCalledTimes(1);
    });

  it.each(['undone', 'raw edit', 'dormant raw edit', 'sample edit', 'different echo', 'receipt', 'replay', 'not version one', 'origin',
    'different acknowledgement', 'changed accessory echo'] as const)(
    'settles only an acknowledged fresh Blank Scan POST without changing later input (%s)', async scenario => {
      const base = makeMethodDetail();
      const name = 'Blank Scan first save';
      const [high, low] = ['f0000000-0000-4000-8000-000000000001', '10000000-0000-4000-8000-000000000002'];
      const { template, row } = addSampleRow(EMPTY_SAMPLE_TEMPLATE);
      const samples = { ...template,
        columns: [high, low].map((id, i) => ({ id, name: 'Numeric ' + i, kind: 'DataEntry', fieldType: 'Number',
          unit: null, required: false, choices: [] })),
        rows: [{ ...row, values: { [high]: '0.0250050000010000000001', [low]: null } }],
      };
      const otherDetail = makeMethodDetail({ methodId: 'method-b', name: 'Unrelated', draftVersion: 4 });
      let deliver!: (detail: ScanMethodDetail) => void;
      let acknowledge: ((detail: WavelengthScanMethodDetail) => void) | undefined;
      const create = vi.fn((_payload: Parameters<MethodApiClient['create']>[0], directPost?: typeof acknowledge) => {
        acknowledge = directPost;
        return new Promise<ScanMethodDetail>(resolve => { deliver = resolve; });
      });
      if (scenario === 'replay') create.mockRejectedValueOnce(new TypeError('lost response and receipt'));
      const api: MethodApiClient = createFakeMethodApi({
        getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(async () => otherDetail),
        create, saveDraft: vi.fn(), list: vi.fn(), validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
      });
      const onMeta = vi.fn(), onPersisted = vi.fn();
      const controller = createMethodEditorController({ methodType: 'Scan', name }, api, onMeta, undefined, onPersisted);
      const other = createMethodEditorController(otherDetail.methodId, api);
      await Promise.all([controller.load(), other.load()]);
      const unrelated = other.store.getState();
      controller.setField('sampleTemplate', samples);
      if (scenario === 'changed accessory echo') controller.applyFields({
        accessories: { sipper: { enabled: false, fillSeconds: 2, flush: false } },
        sipperDecimalText: { fillSeconds: '2.000000000000000000000000001' },
      });
      if (scenario === 'replay') expect(await controller.saveDraft()).toBe(false);
      const submitted = controller.store.getState().fields;
      const request = saveDocumentSession(controller.session);
      expect(create).toHaveBeenCalledTimes(scenario === 'replay' ? 2 : 1);
      controller.setField('startWavelengthInput', '620.');
      if (scenario !== 'raw edit') controller.session.undo?.();
      if (scenario === 'dormant raw edit') controller.setField('cycleIntervalInput', '11.');
      if (scenario === 'sample edit') controller.setField('sampleTemplate', { ...samples,
        rows: [{ ...samples.rows[0]!, comments: 'Typed after POST' }] });
      const working = controller.store.getState();
      if (!['raw edit', 'dormant raw edit', 'sample edit'].includes(scenario)) expect(working.fields).toBe(submitted);
      const payload = create.mock.calls[0]![0];
      const saved: ScanMethodDetail = JSON.parse(JSON.stringify({ ...base,
        methodType: 'Scan', methodId: 'new-native-scan', name, description: null, configuration: payload.configuration,
        draftVersion: scenario === 'not version one' ? 2 : 1,
        ...(scenario === 'origin' ? { origin: { operation: 'Clone', sourceMethodId: 'unexpected', sourceDraftVersion: 1 } } : {}),
      }));
      saved.configuration.sampleTemplate!.rows[0]!.values = { [low]: null,
        [high]: scenario === 'different echo' ? '0.0250050000010000000002' : '0.0250050000010000000001' };
      if (scenario === 'changed accessory echo') saved.sipperDecimalText = { fillSeconds: '2.000000000000000000000000002' };
      if (scenario !== 'receipt') acknowledge?.(scenario === 'different acknowledgement' ? structuredClone(saved) : saved);
      deliver(saved);
      expect(await request).toBe(true);
      expect(onPersisted).toHaveBeenCalledExactlyOnceWith(saved);
      expect(other.store.getState()).toBe(unrelated);
      const settled = controller.store.getState();
      expect(settled.detail?.draftVersion).toBe(saved.draftVersion);
      expect(settled.fields.startWavelengthInput).toBe(scenario === 'raw edit' ? '620.' : '600');
      expect(settled.undoStack).toBe(working.undoStack);
      expect(settled.redoStack).toBe(working.redoStack);
      expect(settled.fields.sampleTemplate).toBe(scenario === 'undone' ? saved.configuration.sampleTemplate : working.fields.sampleTemplate);
      if (scenario === 'dormant raw edit') expect(settled.fields.cycleIntervalInput).toBe('11.');
      if (scenario === 'changed accessory echo') {
        expect(settled.fields.accessories).toBe(working.fields.accessories);
        expect(settled.fields.sipperDecimalText).toBe(working.fields.sipperDecimalText);
      }
      const dirty = scenario !== 'undone';
      expect(onMeta).toHaveBeenLastCalledWith({ title: name, dirty });
      expect(controller.session.closeState()).toBe(dirty ? 'dirty' : 'clean');
      if (!dirty) {
        expect(settled.actionNotice).toBe('Draft saved (draft version 1).');
        expect(await saveDocumentSession(controller.session)).toBe(true);
      }
      if (scenario === 'replay') {
        expect(create.mock.calls[1]![0]).toBe(payload);
        expect(acknowledge).toBeUndefined();
      }
      expect(api.saveDraft).not.toHaveBeenCalled();
    },
  );

  it('preserves newer edits made after submit when a late save succeeds', async () => {
    const detail = makeMethodDetail();
    let resolveSave!: (value: ScanMethodDetail) => void;
    const saveDraft = vi.fn(() => new Promise<ScanMethodDetail>((resolve) => {
      resolveSave = resolve;
    }));
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      list: vi.fn(),
      create: vi.fn(),
      getMethod: vi.fn(async () => detail),
      saveDraft,
      validate: vi.fn(),
      publish: vi.fn(),
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    });
    const controller = createMethodEditorController('method-1', api);
    await controller.load();

    controller.setField('startWavelengthInput', '700');
    const savePromise = controller.saveDraft();
    expect(saveDraft).toHaveBeenCalledWith('method-1', expect.objectContaining({
      expectedDraftVersion: 1,
      configuration: expect.objectContaining({ acquisition: expect.objectContaining({ startWavelengthNm: 700 }) }),
    }));

    // User continues editing while save is in flight.
    controller.setField('startWavelengthInput', '760');

    resolveSave(makeMethodDetail({
      draftVersion: 2,
      configuration: scanConfiguration({ ...detail.configuration.acquisition!, startWavelengthNm: 700 }),
    }));

    expect(await savePromise).toBe(true);
    expect(controller.store.getState().detail?.draftVersion).toBe(2);
    expect(controller.store.getState().fields.startWavelengthInput).toBe('760');
    expect(controller.session.closeState()).toBe('dirty');
  });

  it('captures 409 conflict snapshot on save or publish and supports dismiss, reload, and save-as-new-draft', async () => {
    const localBase = makeMethodDetail({ draftVersion: 1, methodType: 'Scan' });
    const serverLatest = makeMethodDetail({
      draftVersion: 2,
      name: '服务端已更新名称',
      methodType: localBase.methodType,
      configuration: scanConfiguration({ ...localBase.configuration.acquisition!, endWavelengthNm: 350 }),
    });
    const createdNew = makeMethodDetail({
      methodId: 'method-2',
      methodCode: 'M-002',
      name: '本地修改名称 (Copy)',
      methodType: localBase.methodType,
      draftVersion: 1,
      configuration: scanConfiguration({ ...localBase.configuration.acquisition!, startWavelengthNm: 720 }),
    });

    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      list: vi.fn(),
      create: vi.fn(async () => createdNew),
      getMethod: vi.fn()
        .mockResolvedValueOnce(localBase)
        .mockResolvedValueOnce(serverLatest),
      saveDraft: vi.fn(async () => {
        throw new MethodCommandError(409, 'MethodDraftVersionConflict', '版本冲突', [], 2, serverLatest);
      }),
      validate: vi.fn(),
      publish: vi.fn(async () => {
        throw new MethodCommandError(409, 'MethodDraftVersionConflict', '发布冲突', [], 2, serverLatest);
      }),
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    });

    const controller = createMethodEditorController('method-1', api);
    await controller.load();

    controller.setField('name', '本地修改名称');
    controller.setField('startWavelengthInput', '720');

    expect(await controller.saveDraft()).toBe(false);
    const conflictState = controller.store.getState();
    expect(conflictState.conflict).toMatchObject({
      operation: 'save',
      methodId: 'method-1',
      submittedDraftVersion: 1,
      localBase: expect.objectContaining({ draftVersion: 1 }),
      serverDraft: expect.objectContaining({ draftVersion: 2, name: '服务端已更新名称' }),
    });
    expect(conflictState.conflictDialogOpen).toBe(true);
    expect(conflictState.fields.startWavelengthInput).toBe('720');
    expect(controller.session.closeState()).toBe('dirty');

    // Dismiss preserves working copy and dirty state.
    controller.dismissConflictDialog();
    expect(controller.store.getState().conflictDialogOpen).toBe(false);
    expect(controller.store.getState().fields.startWavelengthInput).toBe('720');
    expect(controller.session.closeState()).toBe('dirty');

    // Reopen conflict dialog and save as new draft.
    controller.reopenConflictDialog();
    expect(controller.store.getState().conflictDialogOpen).toBe(true);

    const savedAsNew = await controller.saveAsNewDraft();
    expect(savedAsNew?.methodCode).toBe('M-002');
    expect(api.create).toHaveBeenCalledWith({
      name: '本地修改名称 (Copy)',
      description: '初始说明',
      origin: { operation: 'SaveAs', sourceMethodId: 'method-1', sourceDraftVersion: 1 },
      configuration: expect.objectContaining({ acquisition: expect.objectContaining({ startWavelengthNm: 720 }) }),
      requestId: expect.any(String),
    });
    expect(controller.store.getState().conflict).toBeNull();
    expect(controller.store.getState().detail?.draftVersion).toBe(2);
    expect(controller.session.closeState()).toBe('clean');

    // Reload from server also resets dirty state and conflict.
    controller.setField('startWavelengthInput', '810');
    expect(await controller.saveDraft()).toBe(false);
    expect(controller.store.getState().conflictDialogOpen).toBe(true);
    expect(await controller.reloadFromServer(2)).toBe(true);
    expect(controller.store.getState().conflict).toBeNull();
    expect(controller.store.getState().conflictDialogOpen).toBe(false);
    expect(controller.store.getState().fields.endWavelengthInput).toBe('350');
    expect(controller.session.closeState()).toBe('clean');
  });
});

describe('reviewed conflict reload', () => {
  async function fixture() {
    const base = makeMethodDetail();
    const remote = (draftVersion: number, wavelength: number) => makeMethodDetail({
      draftVersion, libraryVersion: 1, name: `Server v${draftVersion}`,
      configuration: scanConfiguration({ ...base.configuration.acquisition!, startWavelengthNm: wavelength }),
    });
    const reviewed = remote(2, 610);
    let rejectSave!: (reason: Error) => void;
    const rejectedSave = new Promise<never>((_, reject) => { rejectSave = reject; });
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture), getMethod: vi.fn(async () => base),
      list: vi.fn(), saveDraft: vi.fn(() => rejectedSave), create: vi.fn(),
      validate: vi.fn(), publish: vi.fn(), listRevisions: vi.fn(), getRevision: vi.fn(),
    });
    const controller = createMethodEditorController(base.methodId, api);
    await controller.load();
    controller.setField('startWavelengthInput', '620');
    const save = controller.saveDraft();
    controller.setField('startWavelengthInput', '600.');
    controller.setField('description', 'Pending redo content');
    controller.session.undo?.();
    rejectSave(new MethodCommandError(409, 'MethodDraftVersionConflict', '草稿冲突', [], 2, reviewed));
    expect(await save).toBe(false);
    const state = () => controller.store.getState();
    const before = state();
    expect(before.fields.startWavelengthInput).toBe('600.');
    expect(before.undoStack.length).toBeGreaterThan(0);
    expect(before.redoStack).toHaveLength(1);
    const expectWorkingCopyUnchanged = () => {
      for (const key of ['methodId', 'detail', 'fields', 'undoStack', 'redoStack', 'currentValidation',
        'fieldErrors', 'scanPreview', 'actionNotice', 'editSeq'] as const) expect(state()[key]).toBe(before[key]);
      expect(state().conflict?.localBase).toBe(before.conflict!.localBase);
      expect(state().busy).toBeNull();
      expect(controller.session.closeState()).toBe('dirty');
      expect(api.saveDraft).toHaveBeenCalledTimes(1);
      expect(api.create).not.toHaveBeenCalled();
    };
    return { controller, state, before, remote, reviewed, api, expectWorkingCopyUnchanged };
  }

  it('updates only the reviewed comparison for an advanced draft and accepts a fresh confirmation of that version', async () => {
    const { controller, state, before, remote, api, expectWorkingCopyUnchanged } = await fixture();
    const next = remote(3, 670);
    const lookup = vi.mocked(api.getMethod);
    lookup.mockResolvedValueOnce(next);
    expect(await controller.reloadFromServer(2)).toBe(false);
    expectWorkingCopyUnchanged();
    expect(state().conflict).toMatchObject({ operation: 'save', submittedDraftVersion: 1, serverDraft: next });
    expect(state().conflictDialogOpen).toBe(true);
    expect(state().conflictActionError).toContain('v3');

    expect(await controller.reloadFromServer(2)).toBe(false);
    expect(lookup).toHaveBeenCalledTimes(2); // Initial load and one confirmed GET only.
    expectWorkingCopyUnchanged();

    // Other library metadata can advance without changing the already approved draft version.
    lookup.mockResolvedValueOnce({ ...next, folderId: 'moved-folder', libraryVersion: 3 });
    expect(await controller.reloadFromServer(3)).toBe(true);
    expect(state().detail).toMatchObject({ draftVersion: 3, folderId: 'moved-folder', libraryVersion: 3 });
    expect(state().fields.startWavelengthInput).toBe('670');
    expect(state().conflict).toBeNull();
    expect(state().conflictDialogOpen).toBe(false);
    expect(state().editSeq).toBe(before.editSeq + 1);
    expect(state().undoStack).toEqual([]);
    expect(state().redoStack).toEqual([]);
    expect(controller.session.closeState()).toBe('clean');
    expect(api.saveDraft).toHaveBeenCalledTimes(1);
  });

  it.each(['older', 'different method', 'archived', 'unavailable'] as const)(
    'keeps the reviewed draft and raw working copy when the confirmation reads an %s result', async (kind) => {
      const { controller, state, before, remote, reviewed, api, expectWorkingCopyUnchanged } = await fixture();
      const lookup = vi.mocked(api.getMethod);
      if (kind === 'unavailable') lookup.mockRejectedValueOnce(new Error('unavailable'));
      else lookup.mockResolvedValueOnce(kind === 'older' ? remote(1, 600) : kind === 'different method'
        ? { ...reviewed, methodId: 'method-2' } : { ...reviewed, archivedAtUtc: reviewed.updatedAtUtc });
      expect(await controller.reloadFromServer(2)).toBe(false);
      expectWorkingCopyUnchanged();
      expect(state().conflict).toBe(before.conflict);
      expect(state().conflictDialogOpen).toBe(true);
      expect(state().conflictActionError).toContain('preserved');
    });

  it('ignores a delayed reload response when the comparison is no longer open', async () => {
    const { controller, state, before, reviewed, api, expectWorkingCopyUnchanged } = await fixture();
    let resolve!: (detail: ScanMethodDetail) => void;
    vi.mocked(api.getMethod).mockImplementationOnce(() => new Promise(ok => { resolve = ok; }));
    const reload = controller.reloadFromServer(2);
    expect(state().busy).toBe('reload');
    controller.dismissConflictDialog();
    controller.reopenConflictDialog();
    expect(state().conflictDialogOpen).toBe(false);
    resolve(reviewed);
    expect(await reload).toBe(false);
    expectWorkingCopyUnchanged();
    expect(state().conflict).toBe(before.conflict);
    expect(state().conflictDialogOpen).toBe(false);
    expect(state().conflictActionError).toBe('');
  });
});

describe('Slice 20a conflict precision and pending command error handling', () => {
  it.each([
    'ScanningQuant',
    'WavelengthProgram',
    'WavelengthQuant',
    'TimeDrive',
  ] as const)('catches UnsupportedMethodEditorError on %s saveDraft 409 without losing working copy', async (methodType) => {
    const wavelengthId = crypto.randomUUID();
    const detail: WavelengthScanMethodDetail = methodType === 'ScanningQuant'
      ? {
          ...makeMethodDetail(),
          methodType,
          acquisitionType: null,
          configuration: defaultScanningQuant('Lambda 365+'),
          scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400', intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '255' },
        }
      : methodType === 'TimeDrive'
        ? {
            ...makeMethodDetail(),
            methodType,
            acquisitionType: null,
            configuration: defaultTimeDrive('Lambda 365+'),
            timeDriveDecimalText: [
              { field: 'wavelengthNm', text: '340' },
              { field: 'durationSeconds', text: '600' },
              { field: 'intervalSeconds', text: '10' },
              { field: 'responseSeconds', text: '0.5' },
              { field: 'rate.startSeconds', text: '0' },
              { field: 'rate.endSeconds', text: '60' },
            ],
          }
        : methodType === 'WavelengthProgram'
          ? {
              ...makeMethodDetail(),
              methodType,
              acquisitionType: null,
              configuration: { methodType, schemaVersion: 1, instrumentModel: 'Lambda 365+', wavelengths: [{ id: wavelengthId, wavelengthNm: 260 }] },
              wavelengthDecimalText: [{ id: wavelengthId, text: '260' }],
            }
          : {
              ...makeMethodDetail(),
              methodType,
              acquisitionType: null,
              configuration: { methodType, schemaVersion: 1, instrumentModel: 'Lambda 365+', wavelengths: [{ id: wavelengthId, wavelengthNm: 260 }], analyticalWavelengthId: wavelengthId },
              wavelengthDecimalText: [{ id: wavelengthId, text: '260' }],
            };
    const conflictDraft: WavelengthScanMethodDetail = {
      ...detail,
      draftVersion: 2,
      scanningQuantDecimalText: undefined,
      wavelengthDecimalText: undefined,
      timeDriveDecimalText: undefined,
    };
    const saveDraft = vi.fn<MethodApiClient['saveDraft']>().mockRejectedValueOnce(
      new MethodCommandError(409, 'MethodDraftVersionConflict', '版本冲突', [], 2, conflictDraft),
    );
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => detail),
      create: vi.fn(),
      list: vi.fn(),
      saveDraft,
      validate: vi.fn(),
      publish: vi.fn(),
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    });
    const controller = createMethodEditorController(detail.methodId, api);
    await controller.load();
    controller.setField('name', '保留的本地名称');
    expect(await controller.saveDraft()).toBe(false);
    expect(controller.store.getState()).toMatchObject({
      busy: null,
      conflict: null,
      conflictDialogOpen: false,
      fields: { name: '保留的本地名称' },
      actionError: expect.stringContaining('Current edits are preserved'),
    });
  });

  it.each([
    'ScanningQuant',
    'ThermalDenaturation',
    'WavelengthProgram',
    'WavelengthQuant',
    'TimeDrive',
  ] as const)('catches UnsupportedMethodEditorError on %s publish 409 without losing working copy', async (methodType) => {
    const wavelengthId = crypto.randomUUID();
    const rowId = crypto.randomUUID();
    const detail: WavelengthScanMethodDetail = methodType === 'ScanningQuant'
      ? {
          ...makeMethodDetail(),
          methodType,
          acquisitionType: 'MpWavelengthScan',
          configuration: defaultScanningQuant('Lambda 365+'),
          scanningQuantDecimalText: { startWavelengthNm: '200', endWavelengthNm: '400', intervalNm: '1', speedNmPerMin: '480', analyticalWavelengthNm: '255' },
        }
      : methodType === 'ThermalDenaturation'
        ? {
            ...makeMethodDetail(),
            methodType,
            acquisitionType: 'MpWavelengthScan',
            configuration: {
              methodType,
              instrumentModel: 'Lambda 365+',
              schemaVersion: 1,
              wavelengthNm: 260,
              ramp: [{
                id: rowId,
                startTemperatureC: 25,
                targetTemperatureC: 95,
                rampRateCPerMin: 2,
                intervalTemperatureC: 1,
                toleranceTemperatureC: 0.2,
                waitSeconds: 30,
                holdSeconds: 0,
                cycles: 1,
              }],
            },
            thermalDecimalText: {
              wavelengthNm: '260',
              ramp: [{
                id: rowId,
                startTemperatureC: '25',
                targetTemperatureC: '95',
                rampRateCPerMin: '2',
                intervalTemperatureC: '1',
                toleranceTemperatureC: '0.2',
                waitSeconds: '30',
                holdSeconds: '0',
              }],
            },
          }
        : methodType === 'TimeDrive'
          ? {
              ...makeMethodDetail(),
              methodType,
              acquisitionType: 'MpWavelengthScan',
              configuration: defaultTimeDrive('Lambda 365+'),
              timeDriveDecimalText: [
                { field: 'wavelengthNm', text: '340' },
                { field: 'durationSeconds', text: '600' },
                { field: 'intervalSeconds', text: '10' },
                { field: 'responseSeconds', text: '0.5' },
                { field: 'rate.startSeconds', text: '0' },
                { field: 'rate.endSeconds', text: '60' },
              ],
            }
          : methodType === 'WavelengthProgram'
            ? {
                ...makeMethodDetail(),
                methodType,
                acquisitionType: 'MpWavelengthScan',
                configuration: { methodType, schemaVersion: 1, instrumentModel: 'Lambda 365+', wavelengths: [{ id: wavelengthId, wavelengthNm: 260 }] },
                wavelengthDecimalText: [{ id: wavelengthId, text: '260' }],
              }
            : {
                ...makeMethodDetail(),
                methodType,
                acquisitionType: 'MpWavelengthScan',
                configuration: { methodType, schemaVersion: 1, instrumentModel: 'Lambda 365+', wavelengths: [{ id: wavelengthId, wavelengthNm: 260 }], analyticalWavelengthId: wavelengthId },
                wavelengthDecimalText: [{ id: wavelengthId, text: '260' }],
              };
    const conflictDraft: WavelengthScanMethodDetail = {
      ...detail,
      draftVersion: 2,
      scanningQuantDecimalText: undefined,
      thermalDecimalText: undefined,
      wavelengthDecimalText: undefined,
      timeDriveDecimalText: undefined,
    };
    const publish = vi.fn<MethodApiClient['publish']>().mockRejectedValueOnce(
      new MethodCommandError(409, 'MethodDraftVersionConflict', '发布冲突', [], 2, conflictDraft),
    );
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => detail),
      create: vi.fn(),
      list: vi.fn(),
      saveDraft: vi.fn(),
      validate: vi.fn(),
      publish,
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    });
    const controller = createMethodEditorController(detail.methodId, api);
    await controller.load();
    const fieldsBefore = controller.store.getState().fields;
    expect(await controller.publish()).toBeNull();
    expect(controller.store.getState()).toMatchObject({
      busy: null,
      conflict: null,
      conflictDialogOpen: false,
      fields: fieldsBefore,
      actionError: expect.stringContaining('Current edits are preserved'),
    });
  });

  it('clears pendingSaveAs on non-MethodCreateRequestConflict 409 and keeps it frozen on MethodCreateRequestConflict', async () => {
    const source = makeMethodDetail();
    const created = makeMethodDetail({ methodId: 'copy-1', methodCode: 'M-002', name: '新副本' });
    const create = vi.fn<MethodApiClient['create']>()
      .mockRejectedValueOnce(new MethodCommandError(409, 'MethodDestinationFolderConflict', '目录冲突'))
      .mockRejectedValueOnce(new MethodCommandError(409, 'MethodCreateRequestConflict', '请求冲突'))
      .mockResolvedValueOnce(created);
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => source),
      create,
      list: vi.fn(),
      saveDraft: vi.fn(),
      validate: vi.fn(),
      publish: vi.fn(),
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    });
    const controller = createMethodEditorController(source.methodId, api);
    await controller.load();

    expect(await controller.saveAsNewDraft('第一次')).toBeNull();
    expect(controller.store.getState().conflictActionError).toBe('目录冲突');
    const firstPayload = create.mock.calls[0]![0];

    expect(await controller.saveAsNewDraft('第二次')).toBeNull();
    const secondPayload = create.mock.calls[1]![0];
    expect(secondPayload.name).toBe('第二次');
    expect(secondPayload.requestId).not.toBe(firstPayload.requestId);

    expect(await controller.saveAsNewDraft('第三次')).toEqual(created);
    expect(create.mock.calls[2]![0]).toEqual(secondPayload);
  });

  it('clears all four pending commands on direct 401 MethodCommandRequiresVerifiedIdentity', async () => {
    const unauthorized = () => new ApiError(401, 'MethodCommandRequiresVerifiedIdentity', '需要重新验证身份');

    // pendingFirstSave
    const savedFirst = makeMethodDetail({ methodId: 'first-1', name: '修改后的新方法' });
    const createFirst = vi.fn<MethodApiClient['create']>()
      .mockRejectedValueOnce(unauthorized())
      .mockResolvedValueOnce(savedFirst);
    const firstController = createMethodEditorController(
      { name: '新方法', methodType: 'Scan' },
      createFakeMethodApi({
        getCapabilities: vi.fn(async () => capabilitiesFixture),
        getMethod: vi.fn(),
        create: createFirst,
        list: vi.fn(),
        saveDraft: vi.fn(),
        validate: vi.fn(),
        publish: vi.fn(),
        listRevisions: vi.fn(),
        getRevision: vi.fn(),
      }),
    );
    await firstController.load();
    expect(await firstController.saveDraft()).toBe(false);
    expect(firstController.store.getState().actionError).toBe('需要重新验证身份');
    firstController.setField('name', '修改后的新方法');
    expect(await firstController.saveDraft()).toBe(true);
    expect(createFirst.mock.calls[1]![0].name).toBe('修改后的新方法');
    expect(createFirst.mock.calls[1]![0].requestId).not.toBe(createFirst.mock.calls[0]![0].requestId);

    // pendingPublication
    const existing = makeMethodDetail();
    const published: WavelengthScanMethodRevision = {
      revisionId: 'rev-1',
      methodId: existing.methodId,
      methodCode: existing.methodCode,
      methodName: existing.name,
      methodDescription: existing.description,
      acquisitionType: 'MpWavelengthScan',
      revisionNumber: 1,
      draftVersion: existing.draftVersion,
      parameters: existing.configuration.acquisition!,
      effectiveLampSwitchWavelengthNm: 340,
      expectedPointCount: 201,
      scanSpeedNmPerMin: 480,
      resultUnit: 'A',
      semanticDigest: 'digest',
      publishedAtUtc: '2026-12-07T09:00:00Z',
    };
    const publish = vi.fn<MethodApiClient['publish']>()
      .mockRejectedValueOnce(unauthorized())
      .mockResolvedValueOnce(published);
    const publishController = createMethodEditorController(existing.methodId, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => existing),
      create: vi.fn(),
      list: vi.fn(),
      saveDraft: vi.fn(),
      validate: vi.fn(),
      publish,
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    }));
    await publishController.load();
    expect(await publishController.publish()).toBeNull();
    expect(publishController.store.getState().actionError).toBe('需要重新验证身份');
    expect(await publishController.publish()).toEqual(published);
    expect(publish.mock.calls[1]![2]).not.toBe(publish.mock.calls[0]![2]);

    // pendingOrdinaryCopy
    const copied = makeMethodDetail({ methodId: 'copy-ord', name: '副本二' });
    const createCopy = vi.fn<MethodApiClient['create']>()
      .mockRejectedValueOnce(unauthorized())
      .mockResolvedValueOnce(copied);
    const copyController = createMethodEditorController(existing.methodId, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => existing),
      create: createCopy,
      list: vi.fn(),
      saveDraft: vi.fn(),
      validate: vi.fn(),
      publish: vi.fn(),
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    }));
    await copyController.load();
    expect(await copyController.saveMethodCopy({ name: '副本一', description: '' })).toBeNull();
    expect(copyController.store.getState().actionError).toBe('需要重新验证身份');
    expect(await copyController.saveMethodCopy({ name: '副本二', description: '' })).toEqual(copied);
    expect(createCopy.mock.calls[1]![0].name).toBe('副本二');
    expect(createCopy.mock.calls[1]![0].requestId).not.toBe(createCopy.mock.calls[0]![0].requestId);

    // pendingSaveAs
    const savedAs = makeMethodDetail({ methodId: 'copy-as', name: '另存二' });
    const createSaveAs = vi.fn<MethodApiClient['create']>()
      .mockRejectedValueOnce(unauthorized())
      .mockResolvedValueOnce(savedAs);
    const saveAsController = createMethodEditorController(existing.methodId, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => existing),
      create: createSaveAs,
      list: vi.fn(),
      saveDraft: vi.fn(),
      validate: vi.fn(),
      publish: vi.fn(),
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    }));
    await saveAsController.load();
    expect(await saveAsController.saveAsNewDraft('另存一')).toBeNull();
    expect(saveAsController.store.getState().conflictActionError).toBe('需要重新验证身份');
    expect(await saveAsController.saveAsNewDraft('另存二')).toEqual(savedAs);
    expect(createSaveAs.mock.calls[1]![0].name).toBe('另存二');
    expect(createSaveAs.mock.calls[1]![0].requestId).not.toBe(createSaveAs.mock.calls[0]![0].requestId);
  });

  it.each([
    'MethodReceiptRequiresVerifiedIdentity',
    'MethodCommandRequiresVerifiedIdentity',
  ] as const)('keeps pending commands frozen when lost-response receipt lookup returns 401 (%s)', async (receiptCode) => {
    const json = (status: number, body: unknown) => new Response(JSON.stringify(body), {
      status, headers: { 'content-type': 'application/json' },
    });
    const existing = makeMethodDetail();

    // pendingFirstSave via real MethodApiClient
    const firstRequests: { method: string; url: string; body?: Record<string, unknown> }[] = [];
    const firstFetch = vi.fn<typeof fetch>(async (input) => {
      const req = input as Request;
      const body = req.method === 'POST' ? await req.clone().json() as Record<string, unknown> : undefined;
      firstRequests.push({ method: req.method, url: req.url, body });
      if (firstRequests.length === 1) throw new TypeError('network error');
      if (firstRequests.length === 2) return json(401, { code: receiptCode, message: '回执需要验证身份' });
      return json(201, { ...existing, methodId: 'first-ok', name: body?.name });
    });
    const firstApi = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl: firstFetch }));
    const firstController = createMethodEditorController({ name: '原始新方法', methodType: 'Scan' }, createFakeMethodApi({
      ...firstApi,
      getCapabilities: vi.fn(async () => capabilitiesFixture),
    }));
    await firstController.load();
    expect(await firstController.saveDraft()).toBe(false);
    firstController.setField('name', '后续编辑不能混入重试');
    expect(await firstController.saveDraft()).toBe(true);
    expect(firstRequests.map(r => r.method)).toEqual(['POST', 'GET', 'POST']);
    expect(firstRequests[2]!.body?.requestId).toBe(firstRequests[0]!.body?.requestId);
    expect(firstRequests[2]!.body?.name).toBe('原始新方法');

    // pendingPublication via real MethodApiClient
    const pubRequests: { method: string; url: string; body?: Record<string, unknown> }[] = [];
    const pubFetch = vi.fn<typeof fetch>(async (input) => {
      const req = input as Request;
      const body = req.method === 'POST' ? await req.clone().json() as Record<string, unknown> : undefined;
      pubRequests.push({ method: req.method, url: req.url, body });
      if (req.method === 'GET' && !req.url.includes('/commands/')) return json(200, existing);
      if (pubRequests.length === 2) throw new TypeError('network error');
      if (pubRequests.length === 3) return json(401, { code: receiptCode, message: '回执需要验证身份' });
      return json(201, {
        revisionId: 'rev-1', methodId: existing.methodId, methodCode: existing.methodCode,
        methodName: existing.name, methodDescription: existing.description, acquisitionType: 'MpWavelengthScan',
        revisionNumber: 1, draftVersion: existing.draftVersion, parameters: existing.configuration.acquisition!,
        effectiveLampSwitchWavelengthNm: 340, expectedPointCount: 201, scanSpeedNmPerMin: 480,
        resultUnit: 'A', semanticDigest: 'digest', publishedAtUtc: '2026-12-07T09:00:00Z',
      });
    });
    const pubApi = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl: pubFetch }));
    const pubController = createMethodEditorController(existing.methodId, createFakeMethodApi({
      ...pubApi,
      getCapabilities: vi.fn(async () => capabilitiesFixture),
    }));
    await pubController.load();
    expect(await pubController.publish()).toBeNull();
    expect(await pubController.publish()).not.toBeNull();
    const pubPosts = pubRequests.filter(r => r.method === 'POST');
    expect(pubPosts).toHaveLength(2);
    expect(pubPosts[1]!.body?.requestId).toBe(pubPosts[0]!.body?.requestId);

    // pendingOrdinaryCopy via real MethodApiClient
    const copyRequests: { method: string; url: string; body?: Record<string, unknown> }[] = [];
    const copyFetch = vi.fn<typeof fetch>(async (input) => {
      const req = input as Request;
      const body = req.method === 'POST' ? await req.clone().json() as Record<string, unknown> : undefined;
      copyRequests.push({ method: req.method, url: req.url, body });
      if (req.method === 'GET' && !req.url.includes('/commands/')) return json(200, existing);
      if (copyRequests.length === 2) throw new TypeError('network error');
      if (copyRequests.length === 3) return json(401, { code: receiptCode, message: '回执需要验证身份' });
      return json(201, { ...existing, methodId: 'copy-ok', name: body?.name });
    });
    const copyApi = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl: copyFetch }));
    const copyController = createMethodEditorController(existing.methodId, createFakeMethodApi({
      ...copyApi,
      getCapabilities: vi.fn(async () => capabilitiesFixture),
    }));
    await copyController.load();
    expect(await copyController.saveMethodCopy({ name: '原始副本', description: '' })).toBeNull();
    expect(await copyController.saveMethodCopy({ name: '后续修改', description: '' })).not.toBeNull();
    const copyPosts = copyRequests.filter(r => r.method === 'POST');
    expect(copyPosts).toHaveLength(2);
    expect(copyPosts[1]!.body?.requestId).toBe(copyPosts[0]!.body?.requestId);
    expect(copyPosts[1]!.body?.name).toBe('原始副本');

    // pendingSaveAs via real MethodApiClient
    const saveAsRequests: { method: string; url: string; body?: Record<string, unknown> }[] = [];
    const saveAsFetch = vi.fn<typeof fetch>(async (input) => {
      const req = input as Request;
      const body = req.method === 'POST' ? await req.clone().json() as Record<string, unknown> : undefined;
      saveAsRequests.push({ method: req.method, url: req.url, body });
      if (req.method === 'GET' && !req.url.includes('/commands/')) return json(200, existing);
      if (saveAsRequests.length === 2) throw new TypeError('network error');
      if (saveAsRequests.length === 3) return json(401, { code: receiptCode, message: '回执需要验证身份' });
      return json(201, { ...existing, methodId: 'saveas-ok', name: body?.name });
    });
    const saveAsApi = createMethodApiClient(createApiClient({ baseUrl: 'https://example.test', fetchImpl: saveAsFetch }));
    const saveAsController = createMethodEditorController(existing.methodId, createFakeMethodApi({
      ...saveAsApi,
      getCapabilities: vi.fn(async () => capabilitiesFixture),
    }));
    await saveAsController.load();
    expect(await saveAsController.saveAsNewDraft('原始另存')).toBeNull();
    expect(await saveAsController.saveAsNewDraft('后续另存')).not.toBeNull();
    const saveAsPosts = saveAsRequests.filter(r => r.method === 'POST');
    expect(saveAsPosts).toHaveLength(2);
    expect(saveAsPosts[1]!.body?.requestId).toBe(saveAsPosts[0]!.body?.requestId);
    expect(saveAsPosts[1]!.body?.name).toBe('原始另存');
  });

  it('short-circuits saveDraft, publish, edits, and openFormatTable for archived methods with zero write calls', async () => {
    const archived = makeMethodDetail({
      archivedAtUtc: '2026-12-20T01:00:00Z',
    });
    const saveDraft = vi.fn<MethodApiClient['saveDraft']>();
    const publish = vi.fn<MethodApiClient['publish']>();
    const validate = vi.fn<MethodApiClient['validate']>();
    const create = vi.fn<MethodApiClient['create']>();
    const controller = createMethodEditorController(archived.methodId, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => archived),
      create,
      list: vi.fn(),
      saveDraft,
      validate,
      publish,
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    }));
    await controller.load();

    controller.setField('name', 'Attempted rename');
    expect(controller.store.getState().fields.name).toBe(archived.name);
    expect(controller.openFormatTable()).toBe(false);

    expect(await controller.saveDraft()).toBe(false);
    expect(controller.store.getState().actionError).toMatch(/archived/i);

    expect(await controller.publish()).toBeNull();
    expect(controller.store.getState().actionError).toMatch(/archived/i);

    expect(await controller.saveMethodCopy({
      name: 'Archived Copy',
      description: '',
      folderId: null,
    })).toBeNull();
    expect(controller.store.getState().actionError).toMatch(/archived/i);

    expect(await controller.saveAsNewDraft('Archived Draft Copy')).toBeNull();
    expect(controller.store.getState().actionError).toMatch(/archived/i);
    expect(controller.store.getState().conflictActionError).toMatch(/archived/i);

    // Undo and redo must be no-ops even if stacks contain entries.
    const editedFields = { ...controller.store.getState().fields, name: 'Stale Undo Entry' };
    controller.store.setState({ undoStack: [editedFields], redoStack: [editedFields] });
    controller.session.undo?.();
    expect(controller.store.getState().fields.name).toBe(archived.name);
    expect(controller.store.getState().undoStack).toHaveLength(1);
    controller.session.redo?.();
    expect(controller.store.getState().fields.name).toBe(archived.name);
    expect(controller.store.getState().redoStack).toHaveLength(1);

    expect(saveDraft).not.toHaveBeenCalled();
    expect(publish).not.toHaveBeenCalled();
    expect(validate).not.toHaveBeenCalled();
    expect(create).not.toHaveBeenCalled();
  });

  it('tracks dirty state and round-trips non-Scan optics, cycles, and baseline corrections on saveDraft', async () => {
    const baseDetail = makeMethodDetail();
    const wpDetail: WavelengthScanMethodDetail = {
      ...baseDetail,
      acquisitionType: null,
      wavelengthDecimalText: [
        { id: '11111111-1111-4111-8111-111111111111', text: '260' },
        { id: '22222222-2222-4222-8222-222222222222', text: '280' },
      ],
      configuration: {
        methodType: 'WavelengthProgram',
        schemaVersion: 1,
        instrumentModel: 'Lambda 365+',
        wavelengths: [
          { id: '11111111-1111-4111-8111-111111111111', wavelengthNm: 260 },
          { id: '22222222-2222-4222-8222-222222222222', wavelengthNm: 280 },
        ],
        optics: {
          measurementMode: 'Absorbance',
          slitBandwidthNm: 1,
          uvLampEnabled: true,
          visibleLampEnabled: true,
          lampSwitchWavelengthNm: 319.2,
        },
        cycles: { count: 2, mode: 'Timed', interval: 1, unit: 'min' },
        use100Baseline: true,
        use0Baseline: false,
      },
    };
    const initial = fieldsFromDetail(wpDetail);
    expect(isMethodDirty(wpDetail, initial)).toBe(false);
    expect(isMethodDirty(wpDetail, { ...initial, slitBandwidthNm: 2 })).toBe(true);
    expect(isMethodDirty(wpDetail, { ...initial, cycleCountInput: '3' })).toBe(true);
    expect(isMethodDirty(wpDetail, { ...initial, use0Baseline: true })).toBe(true);

    const saveDraft = vi.fn<MethodApiClient['saveDraft']>(async (_id, payload) => ({
      ...wpDetail,
      draftVersion: 2,
      configuration: payload.configuration,
      wavelengthDecimalText: payload.wavelengthDecimalText ?? wpDetail.wavelengthDecimalText,
    }));
    const controller = createMethodEditorController(wpDetail.methodId, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => wpDetail),
      create: vi.fn(),
      list: vi.fn(),
      saveDraft,
      validate: vi.fn(async () => ({ isValid: true, expectedPointCount: null, effectiveLampSwitchWavelengthNm: null, issues: [], scanPreview: null })),
      publish: vi.fn(),
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    }));
    await controller.load();
    controller.setField('slitBandwidthNm', 2);
    controller.setField('cycleCountInput', '4');
    controller.setField('use0Baseline', true);
    expect(await controller.saveDraft()).toBe(true);
    const saved = saveDraft.mock.calls[0]![1].configuration;
    expect(saved).toMatchObject({
      methodType: 'WavelengthProgram',
      optics: { measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true, visibleLampEnabled: true, lampSwitchWavelengthNm: 319.2 },
      cycles: { count: 4, mode: 'Timed', interval: 1, unit: 'min' },
      use100Baseline: true,
      use0Baseline: true,
    });
  });

  it('keeps legacy single-wavelength Thermal drafts lossless and round-trips multi-wavelength lists', async () => {
    const legacyThermal: WavelengthScanMethodDetail = {
      ...makeMethodDetail(),
      acquisitionType: null,
      thermalDecimalText: {
        wavelengthNm: '260',
        ramp: [{
          id: '33333333-3333-4333-8333-333333333333',
          startTemperatureC: '25',
          targetTemperatureC: '95',
          rampRateCPerMin: '1',
          intervalTemperatureC: '1',
          toleranceTemperatureC: '0.2',
          waitSeconds: '0',
          holdSeconds: '0',
        }],
      },
      configuration: {
        methodType: 'ThermalDenaturation',
        schemaVersion: 1,
        instrumentModel: 'Lambda 365+',
        wavelengthNm: 260,
        ramp: [{
          id: '33333333-3333-4333-8333-333333333333',
          startTemperatureC: 25,
          targetTemperatureC: 95,
          rampRateCPerMin: 1,
          intervalTemperatureC: 1,
          toleranceTemperatureC: 0.2,
          waitSeconds: 0,
          holdSeconds: 0,
          cycles: 1,
        }],
      },
    };
    const fields = fieldsFromDetail(legacyThermal);
    expect(isMethodDirty(legacyThermal, fields)).toBe(false);
    expect(fields.wavelengthRows).toHaveLength(1);
    expect(fields.wavelengthRows?.[0]?.input).toBe('260');

    const saveDraft = vi.fn<MethodApiClient['saveDraft']>(async (_id, payload) => ({
      ...legacyThermal,
      draftVersion: 2,
      configuration: payload.configuration,
      thermalDecimalText: payload.thermalDecimalText ?? legacyThermal.thermalDecimalText,
    }));
    const controller = createMethodEditorController(legacyThermal.methodId, createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilitiesFixture),
      getMethod: vi.fn(async () => legacyThermal),
      create: vi.fn(),
      list: vi.fn(),
      saveDraft,
      validate: vi.fn(async () => ({ isValid: true, expectedPointCount: null, effectiveLampSwitchWavelengthNm: null, issues: [], scanPreview: null })),
      publish: vi.fn(),
      listRevisions: vi.fn(),
      getRevision: vi.fn(),
    }));
    await controller.load();
    controller.setField('wavelengthRows', [
      { id: '11111111-1111-4111-8111-111111111111', input: '260' },
      { id: '22222222-2222-4222-8222-222222222222', input: '280' },
    ]);
    expect(await controller.saveDraft()).toBe(true);
    const saved = saveDraft.mock.calls[0]![1].configuration;
    expect(saved).toMatchObject({
      methodType: 'ThermalDenaturation',
      wavelengthNm: 260,
      wavelengths: [
        { id: '11111111-1111-4111-8111-111111111111', wavelengthNm: 260 },
        { id: '22222222-2222-4222-8222-222222222222', wavelengthNm: 280 },
      ],
    });
  });

  it('adapts non-Scan optics slit, lamp switch, and TimeDrive interval across instrument models', () => {
    const tdConfig = {
      methodType: 'TimeDrive',
      schemaVersion: 1,
      instrumentModel: 'Lambda 365+',
      wavelengthNm: 340,
      durationSeconds: 60,
      intervalSeconds: 5,
      responseSeconds: 1,
      optics: {
        measurementMode: 'Absorbance',
        slitBandwidthNm: 5,
        uvLampEnabled: true,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 319.2,
      },
    } as WavelengthScanMethodDetail['configuration'];

    const toNative = adaptConfigurationForModel(tdConfig, 'Lambda 35 Peak');
    expect(toNative.configuration).toMatchObject({
      instrumentModel: 'Lambda 35 Peak',
      optics: { slitBandwidthNm: 2, lampSwitchWavelengthNm: 340 },
    });
    expect(toNative.droppedItems).toEqual(expect.arrayContaining([
      expect.stringContaining('Slit bandwidth 5 nm'),
      expect.stringContaining('Lamp switch wavelength 319.2 nm'),
    ]));

    const fastNative = {
      ...tdConfig,
      instrumentModel: 'Lambda 35 Peak',
      intervalSeconds: 0.5,
      responseSeconds: 0.5,
      optics: {
        measurementMode: 'Absorbance',
        slitBandwidthNm: 4,
        uvLampEnabled: true,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 400,
      },
    } as WavelengthScanMethodDetail['configuration'];
    const toRef = adaptConfigurationForModel(fastNative, 'Lambda 365+');
    expect(toRef.configuration).toMatchObject({
      instrumentModel: 'Lambda 365+',
      intervalSeconds: 1,
      responseSeconds: 0.5,
      optics: { slitBandwidthNm: 1, lampSwitchWavelengthNm: 319.2 },
    });
    expect(toRef.droppedItems).toEqual(expect.arrayContaining([
      expect.stringContaining('Slit bandwidth 4 nm'),
      expect.stringContaining('Lamp switch wavelength 400 nm'),
      expect.stringContaining('TimeDrive interval 0.5 s'),
    ]));
  });
});
