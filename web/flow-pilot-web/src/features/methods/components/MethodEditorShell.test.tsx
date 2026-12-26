import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError, TransportError } from '../../../infrastructure/http/apiError';
import type { AutoZeroInstrumentResponse } from '../../instruments';
import type { AcquisitionRecord } from '../../measurement/acquisitionTypes';
import type {
  Lambda35PeakCapabilities,
  MethodApiClient,
  MethodLifecycleEvent,
  WavelengthScanMethodDetail,
  WavelengthScanMethodRevision,
} from '../api/methodApi';
import { createMethodEditorPort } from '../api/methodEditorPort';
import { changePeltier, defaultPeltier, peltierTextForSettings } from '../domain/methodTemperature';
import { createMethodEditorController, scanConfiguration, type ScanMethodDetail } from '../store/methodEditorStore';
import { createFakeMethodApi } from '../api/methodApiTestHelper';
import { MethodEditorWorkspace } from './MethodEditorWorkspace';

const capabilities: Lambda35PeakCapabilities = {
  targetModel: 'Lambda 35 Peak',
  linearCellChangerSlotCounts: [8],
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
  speeds: [{ code: 7, speedNmPerMin: 480, minIntervalNm: 0.2, maxIntervalNm: 10, label: '480 nm/min' }],
  slits: [{ bandwidthNm: 2, protocolPositionIndex: 2, label: '2.0 nm' }],
  measurementModes: [{ value: 'Absorbance', label: 'Absorbance (A)', unit: 'A', enabled: true }],
};

function makeDetail(overrides: Partial<WavelengthScanMethodDetail> = {}): WavelengthScanMethodDetail {
  return {
    methodId: 'm-1',
    methodCode: 'M-001',
    name: 'UV Scan A',
    description: 'Baseline scan',
    acquisitionType: 'MpWavelengthScan',
    methodType: 'Scan',
    draftVersion: 1,
    lifecycleStatus: 'draft',
    methodVersion: 1,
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
    createdAtUtc: '2026-12-20T00:00:00Z',
    updatedAtUtc: '2026-12-20T00:00:00Z',
    ...overrides,
  };
}

function makeReadyReadiness() {
  return {
    serverReachable: true,
    canAcceptNewWork: true,
    linkState: 'CONNECTED',
    canExecuteNewScan: true,
  };
}

function setupWorkspace(options: {
  initial?: WavelengthScanMethodDetail | ScanMethodDetail;
  onAutoZero?: (req: { instrumentId?: string | null; mode?: string | null; idempotencyKey?: string | null }) => Promise<AutoZeroInstrumentResponse>;
  onStartAcquisition?: () => Promise<AcquisitionRecord>;
  configureApi?: (api: MethodApiClient) => void;
} = {}) {
  let current: WavelengthScanMethodDetail | ScanMethodDetail = structuredClone(options.initial ?? makeDetail());
  const events: MethodLifecycleEvent[] = [];

  const api: MethodApiClient = createFakeMethodApi({
    getCapabilities: vi.fn(async () => capabilities),
    list: vi.fn(async () => []),
    create: vi.fn(),
    getMethod: vi.fn(async () => structuredClone(current) as WavelengthScanMethodDetail),
    saveDraft: vi.fn(async (_id, payload) => {
      current = {
        ...current,
        name: payload.name,
        description: payload.description ?? null,
        draftVersion: current.draftVersion + 1,
        configuration: payload.configuration,
        hasUnpublishedChanges: true,
      };
      return structuredClone(current) as WavelengthScanMethodDetail;
    }),
    validate: vi.fn(async () => ({
      isValid: true,
      expectedPointCount: 201,
      effectiveLampSwitchWavelengthNm: 340,
      issues: [],
    })),
    publish: vi.fn(async (_id, expectedDraftVersion) => {
      const params = current.configuration.methodType === 'Scan' ? current.configuration.acquisition! : null!;
      const rev: WavelengthScanMethodRevision = {
        revisionId: `rev-${current.revisions.length + 1}`,
        methodId: current.methodId,
        methodCode: current.methodCode,
        methodName: current.name,
        methodDescription: current.description ?? null,
        acquisitionType: 'MpWavelengthScan',
        methodType: 'Scan',
        revisionNumber: current.revisions.length + 1,
        draftVersion: expectedDraftVersion,
        parameters: structuredClone(params),
        effectiveLampSwitchWavelengthNm: 340,
        expectedPointCount: 201,
        scanSpeedNmPerMin: 480,
        resultUnit: 'A',
        semanticDigest: 'd1',
        publishedAtUtc: '2026-12-20T01:00:00Z',
      };
      const summary = {
        revisionId: rev.revisionId,
        methodId: rev.methodId,
        methodCode: rev.methodCode,
        methodName: rev.methodName,
        acquisitionType: rev.acquisitionType,
        methodType: rev.methodType,
        revisionNumber: rev.revisionNumber,
        draftVersion: rev.draftVersion,
        parameters: rev.parameters,
        effectiveLampSwitchWavelengthNm: rev.effectiveLampSwitchWavelengthNm,
        expectedPointCount: rev.expectedPointCount,
        scanSpeedNmPerMin: rev.scanSpeedNmPerMin,
        resultUnit: rev.resultUnit,
        publishedAtUtc: rev.publishedAtUtc,
      };
      current = {
        ...current,
        hasUnpublishedChanges: false,
        latestPublishedRevision: summary,
        revisions: [summary, ...current.revisions],
      };
      return rev;
    }),
    transitionLifecycle: vi.fn(async (_id, req) => {
      const fromStatus = current.lifecycleStatus ?? 'draft';
      const fromVersion = current.methodVersion ?? 1;
      const toStatus = req.action === 'lock' ? 'locked'
        : req.action === 'review' ? 'reviewed'
          : req.action === 'approve' ? 'approved'
            : 'unlocked';
      const toVersion = req.action === 'unlock' ? fromVersion + 1 : fromVersion;
      current = { ...current, lifecycleStatus: toStatus, methodVersion: toVersion };
      const event: MethodLifecycleEvent = {
        eventId: crypto.randomUUID(),
        methodId: current.methodId,
        action: req.action,
        fromStatus,
        toStatus,
        fromVersion,
        toVersion,
        draftVersion: current.draftVersion,
        revisionId: current.latestPublishedRevision?.revisionId ?? null,
        actorName: req.actorName ?? 'operator',
        authMode: 'pre_security',
        reason: req.reason,
        requestId: req.requestId ?? null,
        createdAtUtc: '2026-12-20T02:00:00Z',
      };
      events.unshift(event);
      return { method: structuredClone(current) as WavelengthScanMethodDetail, event };
    }),
    listLifecycleEvents: vi.fn(async () => structuredClone(events)),
  });
  options.configureApi?.(api);

  const controller = createMethodEditorController(current.methodId, createMethodEditorPort(api));
  const queryClient = new QueryClient();
  const onAutoZero = options.onAutoZero ? vi.fn(options.onAutoZero) : vi.fn(async () => ({
    operationId: 'op-az-1',
    deviceCommandId: 'cmd-az-1',
    mode: 'Percent100',
    status: 'Completed',
    executionState: 'Completed',
    detail: null,
  }));
  const onStartAcquisition = options.onStartAcquisition ? vi.fn(options.onStartAcquisition) : vi.fn(async () => ({
    acquisitionId: 'acq-1',
    instrumentId: 'inst-1',
    state: 'Accepted',
    coverageState: 'None',
    createdAtUtc: '2026-12-20T03:00:00Z',
    updatedAtUtc: '2026-12-20T03:00:00Z',
    expectedPointCount: 201,
    receivedPointCount: 0,
    startWavelengthNm: 600,
    endWavelengthNm: 400,
    intervalNm: 1,
    resultUnit: 'A',
  } as unknown as AcquisitionRecord));

  render(
    <QueryClientProvider client={queryClient}>
      <MethodEditorWorkspace
        controller={controller}
        instrumentId="inst-1"
        instrumentReadiness={makeReadyReadiness()}
        methodFolderApi={api}
        onBackToLibrary={vi.fn()}
        onAutoZero={onAutoZero}
        onStartAcquisition={onStartAcquisition}
        onOpenRevision={vi.fn()}
      />
    </QueryClientProvider>,
  );

  return { api, controller, onAutoZero, onStartAcquisition, getCurrent: () => current };
}

describe('MethodEditorWorkspace Step 4 shell', () => {
  it('renders 4-tab RightContextDock and persists SOP edits with Save draft', async () => {
    const user = userEvent.setup();
    const { api, controller, getCurrent } = setupWorkspace();

    const dock = within(await screen.findByRole('complementary', { name: 'Method inspector' }));
    expect(dock.getByRole('tab', { name: 'Preview' })).toBeVisible();
    expect(dock.getByRole('tab', { name: 'Inspector' })).toBeVisible();
    expect(dock.getByRole('tab', { name: 'SOP' })).toBeVisible();
    expect(dock.getByRole('tab', { name: 'Issues (0)' })).toBeVisible();

    await user.click(dock.getByRole('tab', { name: 'SOP' }));
    const titleInput = dock.getByRole('textbox', { name: /SOP Title/i });
    const contentInput = dock.getByRole('textbox', { name: /SOP Content/i });
    await user.type(titleInput, 'Lamp Warm-up');
    await user.type(contentInput, 'Warm up 20 min.');
    expect(controller.store.getState().fields.sop).toEqual({
      title: 'Lamp Warm-up',
      content: 'Warm up 20 min.',
    });
    expect(titleInput).toHaveValue('Lamp Warm-up');
    expect(contentInput).toHaveValue('Warm up 20 min.');

    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(api.saveDraft).toHaveBeenCalledTimes(1));
    expect(getCurrent().configuration.sop).toEqual({
      title: 'Lamp Warm-up',
      content: 'Warm up 20 min.',
    });
  });

  it('completes Lock -> Review -> Approve -> Unlock lifecycle transitions via MethodESignDialog', async () => {
    const user = userEvent.setup();
    const { api } = setupWorkspace();

    await screen.findByRole('heading', { name: 'UV Scan A' });

    const sign = async (buttonName: string, reason: string) => {
      await user.click(screen.getByRole('button', { name: buttonName }));
      const dialog = within(await screen.findByRole('dialog'));
      await user.click(dialog.getByRole('textbox', { name: /Actor name/i }));
      await user.paste('qa_user');
      await user.click(dialog.getByRole('textbox', { name: /Reason/i }));
      await user.paste(reason);
      await user.click(dialog.getByRole('button', { name: 'Confirm' }));
      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
      expect(vi.mocked(api.transitionLifecycle).mock.lastCall?.[1]).toMatchObject({
        actorName: 'qa_user', reason,
      });
    };

    await sign('Lock (ES)', 'Freeze for review');
    expect(screen.getByText(/Read-only \(Locked\)/)).toBeVisible();
    expect(screen.getByRole('button', { name: 'Review' })).toBeVisible();
    expect(screen.getByRole('button', { name: 'Approve' })).toBeVisible();

    await sign('Review', 'QA checked');
    expect(screen.getByText(/Read-only \(Reviewed\)/)).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Review' })).not.toBeInTheDocument();

    await sign('Approve', 'Release approved');
    expect(screen.getByText(/Read-only \(Approved\)/)).toBeVisible();

    await sign('Unlock', 'Need revision');
    expect(screen.getAllByText('v2').length).toBeGreaterThan(0);
    expect(screen.queryByText(/Read-only \(/)).not.toBeInTheDocument();
    expect(api.transitionLifecycle).toHaveBeenCalledTimes(4);
  });

  it('surfaces AutoZero Unknown outcome with operationId and NEVER auto-retries', async () => {
    const user = userEvent.setup();
    const { onAutoZero } = setupWorkspace({
      onAutoZero: async () => ({
        operationId: 'op-unknown-999',
        deviceCommandId: 'cmd-999',
        mode: 'Percent100',
        status: 'Unknown',
        executionState: 'Unknown',
        detail: 'Timeout waiting for device',
      }),
    });

    await screen.findByRole('heading', { name: 'UV Scan A' });
    await user.click(screen.getByRole('button', { name: 'AutoZero' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('UNKNOWN');
    expect(alert).toHaveTextContent('op-unknown-999');
    expect(alert).toHaveTextContent(/Do NOT retry/i);
    expect(onAutoZero).toHaveBeenCalledTimes(1);
  });

  it('treats AutoZero timeout TransportError as Unknown without retrying', async () => {
    const user = userEvent.setup();
    const { onAutoZero } = setupWorkspace({
      onAutoZero: async () => {
        throw new TransportError('timeout', new Error('timed out'));
      },
    });

    await screen.findByRole('heading', { name: 'UV Scan A' });
    await user.click(screen.getByRole('button', { name: 'AutoZero' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('UNKNOWN');
    expect(alert).toHaveTextContent(/Do NOT retry/i);
    expect(onAutoZero).toHaveBeenCalledTimes(1);
  });

  it('publishes before Start acquisition when unpublished, and reuses published revision when clean', async () => {
    const user = userEvent.setup();
    const { api, onStartAcquisition } = setupWorkspace();

    await screen.findByRole('heading', { name: 'UV Scan A' });
    await user.click(screen.getByRole('button', { name: 'Start acquisition (F5)' }));

    await waitFor(() => expect(onStartAcquisition).toHaveBeenCalledTimes(1));
    expect(api.publish).toHaveBeenCalledTimes(1);
    expect(onStartAcquisition).toHaveBeenCalledWith(expect.objectContaining({
      methodRevisionId: 'rev-1',
      instrumentId: 'inst-1',
      startWavelengthNm: 600,
      endWavelengthNm: 400,
      intervalNm: 1,
      scanSpeedCode: 7,
    }));

    await user.click(screen.getByRole('button', { name: 'Start acquisition (F5)' }));
    await waitFor(() => expect(onStartAcquisition).toHaveBeenCalledTimes(2));
    expect(api.publish).toHaveBeenCalledTimes(1);
  });

  it('blocks standalone Start acquisition for multi-sample, replicate, or control templates without degrading', async () => {
    const rowA = {
      id: '11111111-1111-4111-8111-111111111111', groupId: null, sampleId: 'A', type: 'Sample',
      description: '', comments: '', concentration: null, factor: '1', values: {},
    };
    const rowB = {
      id: '22222222-2222-4222-8222-222222222222', groupId: null, sampleId: 'B', type: 'Sample',
      description: '', comments: '', concentration: null, factor: '1', values: {},
    };
    const base = makeDetail();
    const { onStartAcquisition } = setupWorkspace({
      initial: {
        ...base,
        configuration: { ...base.configuration, sampleTemplate: { rows: [rowA, rowB], columns: [] } },
      },
    });
    await screen.findByRole('heading', { name: 'UV Scan A' });
    const startBtn = screen.getByRole('button', { name: 'Start acquisition (F5)' });
    expect(startBtn).toBeDisabled();
    expect(onStartAcquisition).not.toHaveBeenCalled();
  });

  it('surfaces server MultiSampleAcquisitionNotSupported error clearly', async () => {
    const user = userEvent.setup();
    setupWorkspace({
      onStartAcquisition: async () => {
        throw new ApiError(400, 'MultiSampleAcquisitionNotSupported', 'Multi-sample scan is not supported');
      },
    });
    await screen.findByRole('heading', { name: 'UV Scan A' });
    await user.click(screen.getByRole('button', { name: 'Start acquisition (F5)' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('MultiSampleAcquisitionNotSupported');
    expect(alert).toHaveTextContent('Multi-sample scan is not supported');
  });

  it('displays operationId for AutoZero 202 pending and guards stale responses after instrument switch', async () => {
    const user = userEvent.setup();
    let resolveAutoZero!: (value: AutoZeroInstrumentResponse) => void;
    const onAutoZero = vi.fn(() => new Promise<AutoZeroInstrumentResponse>((resolve) => {
      resolveAutoZero = resolve;
    }));
    const detail = makeDetail();
    const api: MethodApiClient = createFakeMethodApi({
      getCapabilities: vi.fn(async () => capabilities),
      getMethod: vi.fn(async () => structuredClone(detail)),
    });
    const controller = createMethodEditorController(detail.methodId, createMethodEditorPort(api));
    const queryClient = new QueryClient();
    const { rerender } = render(
      <QueryClientProvider client={queryClient}>
        <MethodEditorWorkspace
          controller={controller}
          instrumentId="inst-A"
          instrumentReadiness={makeReadyReadiness()}
          onAutoZero={onAutoZero}
          onOpenRevision={vi.fn()}
        />
      </QueryClientProvider>,
    );
    await screen.findByRole('heading', { name: 'UV Scan A' });
    await user.click(screen.getByRole('button', { name: 'AutoZero' }));
    expect(onAutoZero).toHaveBeenCalledWith(expect.objectContaining({ instrumentId: 'inst-A' }));

    rerender(
      <QueryClientProvider client={queryClient}>
        <MethodEditorWorkspace
          controller={controller}
          instrumentId="inst-B"
          instrumentReadiness={makeReadyReadiness()}
          onAutoZero={onAutoZero}
          onOpenRevision={vi.fn()}
        />
      </QueryClientProvider>,
    );

    resolveAutoZero({
      operationId: 'op-stale-42',
      deviceCommandId: 'cmd-42',
      mode: 'Percent100',
      status: 'Accepted',
      executionState: 'InFlight',
      detail: null,
    });

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('op-stale-42');
    expect(alert).toHaveTextContent(/previous instrument or session/i);
    expect(alert).not.toHaveTextContent(/completed/i);
  });

  it('opens a controlled method read-only while keeping Save as available', async () => {
    const user = userEvent.setup();
    const name = 'Approved scan';
    const { api } = setupWorkspace({
      initial: makeDetail({ name, lifecycleStatus: 'approved', methodVersion: 2 }),
    });
    await user.click(await screen.findByRole('button', { name: 'General' }));
    expect(screen.getByDisplayValue(name)).toBeDisabled();
    expect(screen.getByText(/Read-only \(Approved\)/)).toBeVisible();
    expect(screen.getAllByText('v2').length).toBeGreaterThan(0);
    for (const label of ['Save draft', 'Undo', 'Redo'])
      expect(screen.getByRole('button', { name: label })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Save As' })).toBeEnabled();
    expect(api.saveDraft).not.toHaveBeenCalled();
  });

  it('renders Output & Display Options as draft metadata with live precision preview', async () => {
    const user = userEvent.setup();
    const saved = makeDetail({ name: 'Output availability QA' });
    const { api, getCurrent } = setupWorkspace({ initial: saved });
    const nav = within(await screen.findByRole('navigation', { name: 'Method Sections' }));
    const section = nav.getByRole('button', { name: /^Output & Options$/u });
    await user.click(section);
    expect(section).toHaveAttribute('aria-current', 'page');

    const output = within(screen.getByRole('region', { name: 'Output & Display Options' }));
    expect(output.queryByText(/not yet consumed by execution or report generation/u)).not.toBeInTheDocument();
    expect(output.getByText('Report & Archiving')).toBeVisible();
    expect(output.getByText('Numeric Precision & Interpolation')).toBeVisible();
    expect(output.getByText('12.3456789 → 12.3457')).toBeVisible();

    expect(screen.getByRole('button', { name: 'Save draft' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Undo' })).toBeDisabled();
    await user.click(nav.getByRole('button', { name: /^Sample Info/ }));
    expect(screen.queryByRole('region', { name: 'Output & Display Options' })).not.toBeInTheDocument();
    await user.click(section);
    expect(screen.getByRole('region', { name: 'Output & Display Options' })).toBeVisible();
    expect(api.create).not.toHaveBeenCalled();
    expect(api.saveDraft).not.toHaveBeenCalled();
    expect(getCurrent()).toEqual(saved);
  });

  it('passes methodType to EquationTextDialog so Scan equations show Processing (#43)', async () => {
    const user = userEvent.setup();
    const base = makeDetail();
    setupWorkspace({
      initial: {
        ...base,
        methodId: 'eq-1',
        methodCode: 'M-EQ1',
        name: '公式链方法',
        description: null,
        folderId: null,
        configuration: {
          ...base.configuration,
          processing: {
            preProcessChain: [{
              id: 'step-eq-1',
              type: 'Equation',
              name: 'Custom Eq',
              enabled: true,
              dependsOn: [],
              parameters: { variableName: 'EqOut' },
              equation: { kind: 'Formula', text: '1 + 2', operands: [] },
            }],
            postProcessChain: [],
          },
        },
      },
    });
    const nav = within(await screen.findByRole('navigation', { name: 'Method Sections' }));
    await user.click(nav.getByRole('button', { name: /^Processing/ }));
    await user.click(await screen.findByRole('button', { name: 'Expand' }));

    const dialog = within(await screen.findByRole('dialog', { name: /Equation Studio/i }));
    expect(dialog.getByText('Processing')).toBeInTheDocument();
    expect(dialog.queryByText('Pre-Processing')).not.toBeInTheDocument();
  });

  it('opens Format Table when locating displayColumn or replicates issues (#19, #45)', async () => {
    const user = userEvent.setup();
    const base = makeDetail();
    setupWorkspace({
      initial: {
        ...base,
        methodId: 'fmt-issue-1',
        methodCode: 'M-FMT',
        name: '格式问题方法',
        description: null,
        folderId: null,
        configuration: {
          ...base.configuration,
          sampleTemplate: {
            rows: [],
            columns: [],
            replicatesPerSample: 2,
            display: { columns: [{ columnId: 'factor', precisionMode: 'DecimalPlaces', digits: 2 }] },
          },
        },
      },
      configureApi: (api) => {
        vi.mocked(api.validate).mockResolvedValueOnce({
          isValid: false,
          expectedPointCount: 201,
          effectiveLampSwitchWavelengthNm: 340,
          issues: [
            {
              severity: 'error',
              field: 'configuration.sampleTemplate.display.columns[0].digits',
              code: 'InvalidDisplayDigits',
              message: '显示小数位数无效。',
            },
            {
              severity: 'error',
              field: 'configuration.sampleTemplate.replicatesPerSample',
              code: 'InvalidReplicates',
              message: '重复次数无效。',
            },
          ],
        });
      },
    });
    await user.click(await screen.findByRole('button', { name: 'Validate' }));

    const inspector = () => within(screen.getByRole('complementary', { name: 'Method inspector' }));
    await user.click(await inspector().findByRole('button', { name: /显示小数位数无效/ }));
    expect(await screen.findByRole('heading', { name: 'Format Table · Samples' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Columns' })).toHaveAttribute('aria-selected', 'true');

    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    const nav = within(screen.getByRole('navigation', { name: 'Method Sections' }));
    expect(nav.getByRole('button', { name: /^Sample Info/ })).toHaveAttribute('aria-current', 'page');
    await user.click(inspector().getByRole('tab', { name: /^Issues \(/ }));
    await user.click(await inspector().findByRole('button', { name: /重复次数无效/ }));
    expect(await screen.findByRole('heading', { name: 'Format Table · Samples' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Table settings' })).toHaveAttribute('aria-selected', 'true');
  });

  it('allows switching accessory panes to inspect an archived method while keeping controls disabled', async () => {
    const user = userEvent.setup();
    const model = 'Lambda 365+';
    const accessories = changePeltier({}, { ...defaultPeltier('PTCK'), enabled: true, targetTemperatureC: -4 },
      { controllerKind: 'PTCK', linkedCellChangerSlotCounts: [1, 6] }, [5, 8]);
    const referenceAcquisition = {
      startWavelengthNm: 200, endWavelengthNm: 400, intervalNm: 1, speedNmPerMin: 480,
      measurementMode: 'Absorbance', slitBandwidthNm: 2, uvLampEnabled: true, visibleLampEnabled: true,
      lampSwitchWavelengthNm: 340,
    };
    const archivedRoutine: ScanMethodDetail = {
      methodId: 'archived-routine', methodCode: 'M-ARCR', name: '已归档附件方法', description: null,
      methodType: 'Scan', acquisitionType: null, draftVersion: 1, hasUnpublishedChanges: false,
      effectiveLampSwitchWavelengthNm: null, latestPublishedRevision: null, revisions: [],
      archivedAtUtc: '2026-12-20T01:00:00Z',
      createdAtUtc: '2026-12-20T01:00:00Z', updatedAtUtc: '2026-12-20T01:00:00Z',
      peltierDecimalText: peltierTextForSettings(accessories.peltier),
      configuration: {
        methodType: 'Scan', schemaVersion: 1, instrumentModel: model, referenceAcquisition,
        accessories,
      },
    };
    setupWorkspace({
      initial: archivedRoutine,
      configureApi: (api) => {
        api.getReferenceScanProfile = vi.fn(async () => ({
          targetModel: model, defaults: referenceAcquisition, speeds: [], slits: [2],
          minLampSwitchWavelengthNm: 280, maxLampSwitchWavelengthNm: 450, linearCellChangerSlotCounts: [8],
          referenceTemperature: { controllerKind: 'PTCK', linkedCellChangerSlotCounts: [1, 6] },
        }));
      },
    });
    const nav = within(await screen.findByRole('navigation', { name: 'Method Sections' }));
    await user.click(nav.getByRole('button', { name: /^Accessories/ }));

    const accessoryMenu = within(screen.getByRole('group', { name: 'Accessory selection' }));
    const routineTab = accessoryMenu.getByRole('button', { name: /Peltier/i });
    const cellChangerTab = accessoryMenu.getByRole('button', { name: /Cell Changer/i });
    expect(routineTab).toBeEnabled();
    expect(cellChangerTab).toBeEnabled();
    expect(cellChangerTab).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('switch', { name: 'Enable Cell Changer' })).toBeDisabled();

    await user.click(routineTab);
    expect(routineTab).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('textbox', { name: 'Target Temperature' })).toBeDisabled();
  });
});
