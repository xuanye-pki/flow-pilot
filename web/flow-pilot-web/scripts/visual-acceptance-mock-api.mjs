import http from 'node:http';

const PORT = Number(process.env.MOCK_API_PORT || 5100);
const ALL_TYPES = [
  'Scan',
  'ScanningQuant',
  'WavelengthProgram',
  'WavelengthQuant',
  'TimeDrive',
  'ThermalDenaturation',
];

const methodCapabilities = [
  ...ALL_TYPES.map((methodType) => ({
    instrumentModel: 'Lambda 365+',
    tier: 'Reference',
    methodType,
    supported: true,
    editable: true,
    executable: false,
  })),
  ...ALL_TYPES.filter((t) => t !== 'ThermalDenaturation').map((methodType) => ({
    instrumentModel: 'Lambda 365',
    tier: 'Reference',
    methodType,
    supported: true,
    editable: true,
    executable: false,
  })),
  ...ALL_TYPES.filter((t) => t !== 'ThermalDenaturation').map((methodType) => ({
    instrumentModel: 'Lambda 35 Peak',
    tier: 'Native',
    methodType,
    supported: true,
    editable: true,
    executable: methodType === 'Scan',
  })),
];

const lambda35Capabilities = {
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
  linearCellChangerSlotCounts: [8],
  scanPeakThresholdPairVersion: 1,
  quantDissolvedSolidPreparationVersion: 1,
  quantPreparedCalibrationSaveAsVersion: 2,
  quantPreparedQuantFieldsSaveAsVersion: 3,
  quantPreparedCompositionSaveAsVersion: 4,
  quantPreparedStandardControlSaveAsVersion: 5,
  quantPreparedWorkingCopySaveAsVersion: 6,
  quantPreparedWorkingCopySettingsVersion: 1,
  quantPreparedSampleDisplayEditsVersion: 1,
  quantPreparedSampleTextEditsVersion: 1,
  speeds: [
    { code: 0, speedNmPerMin: 7.5, minIntervalNm: 0.05, maxIntervalNm: 10, label: '7.5 nm/min' },
    { code: 1, speedNmPerMin: 15, minIntervalNm: 0.05, maxIntervalNm: 10, label: '15 nm/min' },
    { code: 2, speedNmPerMin: 30, minIntervalNm: 0.05, maxIntervalNm: 10, label: '30 nm/min' },
    { code: 3, speedNmPerMin: 60, minIntervalNm: 0.05, maxIntervalNm: 10, label: '60 nm/min' },
    { code: 4, speedNmPerMin: 120, minIntervalNm: 0.05, maxIntervalNm: 10, label: '120 nm/min' },
    { code: 5, speedNmPerMin: 240, minIntervalNm: 0.1, maxIntervalNm: 10, label: '240 nm/min' },
    { code: 6, speedNmPerMin: 480, minIntervalNm: 0.2, maxIntervalNm: 10, label: '480 nm/min' },
    { code: 7, speedNmPerMin: 960, minIntervalNm: 0.5, maxIntervalNm: 10, label: '960 nm/min' },
  ],
  slits: [
    { bandwidthNm: 1.0, protocolPositionIndex: 1, label: '1.0 nm' },
  ],
  measurementModes: [
    { value: 'Absorbance', label: 'A', unit: 'A', enabled: true },
    { value: 'PercentTransmittance', label: '%T', unit: '%T', enabled: true },
    { value: 'PercentReflectance', label: '%R', unit: '%R', enabled: true },
    { value: 'E1', label: 'E1', unit: 'E', enabled: true },
    { value: 'E2', label: 'E2', unit: 'E', enabled: true },
  ],
  referenceAutoSampler: {
    models: [
      { model: 'S23', trayPositions: [21, 60, 90, 96], maxDepthMm: 152 },
      { model: 'S25', trayPositions: [21, 60, 90], maxDepthMm: 152 },
    ],
  },
  referenceFluidics: {
    sipperAvailable: false,
    sipperPumpSpeed: false,
    stirrerSpeeds: [],
  },
  referenceTemperature: null,
};

function referenceScanProfile(targetModel = 'Lambda 365+') {
  const isPlus = targetModel === 'Lambda 365+';
  return {
    targetModel,
    linearCellChangerSlotCounts: [5, 8],
    defaults: {
      startWavelengthNm: 200,
      endWavelengthNm: 400,
      intervalNm: 1,
      speedNmPerMin: 480,
      measurementMode: 'Absorbance',
      slitBandwidthNm: 1,
      uvLampEnabled: true,
      visibleLampEnabled: true,
      lampSwitchWavelengthNm: 319.2,
    },
    speeds: [
      { speedNmPerMin: 120, minIntervalNm: 0.1, maxIntervalNm: 1, intervalsNm: [0.1, 0.2, 0.5, 1] },
      { speedNmPerMin: 240, minIntervalNm: 0.2, maxIntervalNm: 2, intervalsNm: [0.2, 0.5, 1, 2] },
      { speedNmPerMin: 480, minIntervalNm: 0.5, maxIntervalNm: 5, intervalsNm: [0.5, 1, 2, 5] },
      { speedNmPerMin: 960, minIntervalNm: 1, maxIntervalNm: 5, intervalsNm: [1, 2, 5] },
      { speedNmPerMin: 1920, minIntervalNm: 2, maxIntervalNm: 5, intervalsNm: [2, 5] },
    ],
    slits: [0.5, 1, 2, 5, 20],
    minLampSwitchWavelengthNm: 290,
    maxLampSwitchWavelengthNm: 370,
    referenceAutoSampler: {
      models: [
        { model: 'S23', trayPositions: [21, 60, 90, 96], maxDepthMm: 152 },
        { model: 'S25', trayPositions: [21, 60, 90], maxDepthMm: 152 },
      ],
    },
    referenceTemperature: {
      controllerKind: 'PTCK',
      linkedCellChangerSlotCounts: [1, 6],
      minTemperatureC: -5,
      maxTemperatureC: 100,
    },
    referenceFluidics: {
      sipperAvailable: true,
      sipperPumpSpeed: true,
      stirrerSpeeds: isPlus ? ['Stop', 'Low', 'Medium', 'High'] : [],
    },
  };
}

function makeStandardSamples() {
  return {
    rows: [
      { id: 's1', sampleId: 'Blank_TE', type: 'Blank', concentration: null, factor: '1', cell: 1, description: '', values: {} },
      { id: 's2', sampleId: 'STD_10', type: 'Standard', concentration: '10.0', factor: '1', cell: 2, description: '', values: {} },
      { id: 's3', sampleId: 'STD_50', type: 'Standard', concentration: '50.0', factor: '1', cell: 3, description: '', values: {} },
      { id: 's4', sampleId: 'STD_100', type: 'Standard', concentration: '100.0', factor: '1', cell: 4, description: '', values: {} },
      { id: 's5', sampleId: 'Sample_1', type: 'Sample', concentration: null, factor: '1', cell: 5, description: '', values: {} },
      { id: 's6', sampleId: 'Sample_2', type: 'Sample', concentration: null, factor: '1', cell: 6, description: '', values: {} },
      { id: 's7', sampleId: 'Control_QC', type: 'Control', concentration: '50.0', factor: '1', cell: 7, description: '', values: {} },
    ],
    columns: [],
  };
}

function makeNonQuantSamples() {
  return makeStandardSamples();
}

function defaultAccessories({ peltier = false, tempTarget = 25 } = {}) {
  return {
    linearCellChanger: {
      enabled: true,
      slotCount: peltier ? 1 : 8,
      enabledSlots: peltier ? [1] : [1, 2, 3, 4, 5, 6, 7, 8],
      autozeroEveryCell: true,
      autozeroCell: 1,
      description: '',
    },
    ...(peltier ? {
      peltier: {
        enabled: true,
        kind: 'PTCK',
        targetTemperatureC: tempTarget,
        description: '',
        ptck: {
          errorRangeC: 0.5,
          monitor: 'Block',
          displayBlock: true,
          displayProbe1: false,
          displayProbe2: false,
          predicted: false,
          correction: {
            probe: 'Probe 1',
            startC: 30,
            endC: 90,
            intervalC: 5,
            errorRangeC: 0.5,
            precise: false,
            rateCPerMin: 5,
            holdMinutes: 3,
            waitMinutes: 10,
          },
        },
      },
    } : {}),
  };
}

function defaultBaselineCorrection() {
  return {
    collectionType: 'AlwaysTaskStart',
    neverExpire: false,
    expireTime: 8,
    expireUnit: 'hours',
  };
}

function defaultOutputOptions() {
  return {
    precisionMode: 'Decimal',
    decimalPlaces: 4,
    sigFigs: 4,
    linearInterpolation: true,
    reportTemplate: 'Standard_Quant_Report_v2',
    printFreq: 'WhenTaskCompleted',
    saveToDb: true,
  };
}

const defaultSop = {
  title: 'SOP-UV-042 Nucleic Acid Concentration & Purity Assay (Rev 3.1)',
  content: '1. Warm up the deuterium lamp for at least 20 minutes.\n2. Set slit width to 1.0 nm and scan speed <= 480 nm/min.\n3. Verify calibration R² >= 0.995.',
};

const FOLDERS = [
  { folderId: 'f_qc_pharm_id', name: 'Pharma ID', parentFolderId: null, libraryVersion: 1 },
  { folderId: 'f_bio_na_dna', name: 'DNA', parentFolderId: null, libraryVersion: 1 },
  { folderId: 'f_qc_pharm_val', name: 'Validation', parentFolderId: null, libraryVersion: 1 },
  { folderId: 'f_bio_prot', name: 'Protein', parentFolderId: null, libraryVersion: 1 },
  { folderId: 'f_stab_kin', name: 'Kinetics', parentFolderId: null, libraryVersion: 1 },
  { folderId: 'f_bio_na_oligo', name: 'Oligo', parentFolderId: null, libraryVersion: 1 },
];

const WP_IDS = [
  '10000000-0000-4000-8000-000000000235',
  '10000000-0000-4000-8000-000000000257',
  '10000000-0000-4000-8000-000000000313',
  '10000000-0000-4000-8000-000000000350',
];
const WQ_IDS = [
  '20000000-0000-4000-8000-000000000562',
  '20000000-0000-4000-8000-000000000650',
];
const TH_IDS = [
  '30000000-0000-4000-8000-000000000260',
];
const TH_RAMP_ID = '40000000-0000-4000-8000-000000000001';

const METHODS = new Map([
  ['m-sc-001', {
    methodId: 'm-sc-001',
    methodCode: 'SC-103',
    name: 'Pharma_API_UVScan',
    description: 'Active pharmaceutical ingredient 190-600 nm pharmacopoeia identification scan',
    folderId: 'f_qc_pharm_id',
    methodType: 'Scan',
    acquisitionType: null,
    draftVersion: 1,
    libraryVersion: 1,
    lifecycleStatus: 'draft',
    methodVersion: 2,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    effectiveLampSwitchWavelengthNm: 319.2,
    createdAtUtc: '2026-12-12T03:25:09.000Z',
    updatedAtUtc: '2026-12-12T03:25:09.000Z',
    updatedBy: 'Wang_QC',
    configuration: {
      methodType: 'Scan',
      schemaVersion: 1,
      instrumentModel: 'Lambda 365',
      referenceAcquisition: {
        startWavelengthNm: 190,
        endWavelengthNm: 600,
        intervalNm: 0.5,
        speedNmPerMin: 240,
        measurementMode: 'Absorbance',
        slitBandwidthNm: 1.0,
        uvLampEnabled: true,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 319.2,
      },
      cycles: { count: 1, mode: 'Immediate', interval: 10, unit: 's' },
      sampleTemplate: makeNonQuantSamples('Factor'),
      accessories: defaultAccessories(),
      use100Baseline: true,
      use0Baseline: false,
      baselineCorrection: defaultBaselineCorrection(),
      outputOptions: defaultOutputOptions(),
      sop: defaultSop,
      processing: {
        preProcessChain: [
          {
            id: 'p1',
            type: 'Smooth',
            name: 'Smooth',
            enabled: true,
            dependsOn: [],
            parameters: { smoothType: 'SavitzkyGolay', width: '9', overRange: 'false', start: '190', end: '600' },
          },
          {
            id: 'p2',
            type: 'PeakTable',
            name: 'Peak Table',
            enabled: true,
            dependsOn: ['p1'],
            parameters: {
              thresholdA: '0.15',
              thresholdT: '1',
              start: '190',
              end: '600',
              peaks: 'true',
              bases: 'false',
              displayType: 'TopX',
              topCount: '5',
            },
          },
        ],
        postProcessChain: [],
      },
    },
  }],
  ['m-sq-001', {
    methodId: 'm-sq-001',
    methodCode: 'SQ-101',
    name: 'DNA_Purity_260_280',
    description: 'Nucleic acid 200-400 nm full scan with 260 nm peak height quantification and A260/A280 ratio',
    folderId: 'f_bio_na_dna',
    methodType: 'ScanningQuant',
    acquisitionType: null,
    draftVersion: 1,
    libraryVersion: 1,
    lifecycleStatus: 'draft',
    methodVersion: 1,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    effectiveLampSwitchWavelengthNm: 319.2,
    createdAtUtc: '2026-12-18T01:42:15.000Z',
    updatedAtUtc: '2026-12-18T01:42:15.000Z',
    updatedBy: 'Dr. Lin',
    scanningQuantDecimalText: {
      startWavelengthNm: '200',
      endWavelengthNm: '400',
      intervalNm: '1',
      speedNmPerMin: '480',
      analyticalWavelengthNm: '255',
    },
    configuration: {
      methodType: 'ScanningQuant',
      schemaVersion: 1,
      instrumentModel: 'Lambda 365+',
      acquisition: {
        startWavelengthNm: 200,
        endWavelengthNm: 400,
        intervalNm: 1,
        speedNmPerMin: 480,
      },
      analyticalWavelengthNm: 255,
      optics: {
        measurementMode: 'Absorbance',
        slitBandwidthNm: 1.0,
        uvLampEnabled: true,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 319.2,
      },
      cycles: { count: 1, mode: 'Immediate', interval: 10, unit: 's' },
      quant: {
        componentName: 'dsDNA',
        concentrationUnit: 'ng/µL',
        ordinateMode: 'PeakHeight',
        signalStartNm: 255,
        signalEndNm: 265,
        baselineMode: 'TwoPoint',
        basePoint1Nm: 230,
        basePoint2Nm: 320,
      },
      calibration: {
        type: 'MultiStandard',
        curveType: 'Linear',
        forceZero: false,
        forceRecalibration: true,
        recalDays: 7,
        checkR2: true,
        r2Limit: '0.995',
        checkStandardTolerance: true,
        standardTolerance: '5',
        checkControlTolerance: true,
        controlTolerance: '10',
        allowExtrapolation: false,
        factor: '50',
        slope: '1',
        intercept: '0',
        standardLevel: null,
        standards: [],
      },
      sampleTemplate: makeStandardSamples(),
      accessories: defaultAccessories(),
      use100Baseline: true,
      use0Baseline: false,
      baselineCorrection: defaultBaselineCorrection(),
      outputOptions: defaultOutputOptions(),
      sop: defaultSop,
      processing: {
        preProcessChain: [
          {
            id: 'p1',
            type: 'Smooth',
            name: 'Smooth',
            enabled: true,
            dependsOn: [],
            parameters: { smoothType: 'SavitzkyGolay', width: '9', overRange: 'false', start: '200', end: '400' },
          },
          {
            id: 'p2',
            type: 'Derivative',
            name: 'Derivative',
            enabled: false,
            dependsOn: ['p1'],
            parameters: { order: '1', width: '9', method: 'SavitzkyGolay' },
          },
        ],
        postProcessChain: [
          {
            id: 'p_post_1',
            type: 'Equation',
            name: 'Purity Ratio (A260/A280)',
            enabled: true,
            dependsOn: [],
            parameters: { variableName: 'Purity_260_280' },
            equation: {
              kind: 'Formula',
              text: 'Yval([All], 260) / Yval([All], 280)',
              operands: [],
              equationResult: {
                columnName: 'Purity_260_280',
                unit: 'ratio',
                color: '#167C80',
                decimalSetting: { mode: 'DecimalPlace', significantFigure: 4, decimalPlace: 2 },
              },
              condition: {
                condition: 'Purity_260_280',
                operator: 'Between',
                value1: '1.80',
                value2: '2.00',
                trueAction: { actionType: 'AddText', extra: '(Pass)', applyToRow: false, fillColor: 'positive' },
                falseAction: { actionType: 'AddText', extra: '(Check)', applyToRow: false, fillColor: 'caution' },
              },
            },
          },
        ],
      },
    },
  }],
  ['m-wp-001', {
    methodId: 'm-wp-001',
    methodCode: 'WP-106',
    name: 'USP_857_Photometric_Accuracy_Potassium_Dichromate_Validation_235_257_313_350nm_SiteB',
    description: 'Compendial USP <857> multi-wavelength photometric accuracy and linearity qualification',
    folderId: 'f_qc_pharm_val',
    methodType: 'WavelengthProgram',
    acquisitionType: null,
    draftVersion: 1,
    libraryVersion: 1,
    lifecycleStatus: 'draft',
    methodVersion: 4,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    effectiveLampSwitchWavelengthNm: 319.2,
    createdAtUtc: '2026-12-17T14:52:07.000Z',
    updatedAtUtc: '2026-12-17T14:52:07.000Z',
    updatedBy: 'QA_Chen',
    wavelengthDecimalText: [
      { id: WP_IDS[0], text: '235' },
      { id: WP_IDS[1], text: '257' },
      { id: WP_IDS[2], text: '313' },
      { id: WP_IDS[3], text: '350' },
    ],
    configuration: {
      methodType: 'WavelengthProgram',
      schemaVersion: 1,
      instrumentModel: 'Lambda 365+',
      wavelengths: [
        { id: WP_IDS[0], wavelengthNm: 235 },
        { id: WP_IDS[1], wavelengthNm: 257 },
        { id: WP_IDS[2], wavelengthNm: 313 },
        { id: WP_IDS[3], wavelengthNm: 350 },
      ],
      optics: {
        measurementMode: 'Absorbance',
        slitBandwidthNm: 1.0,
        uvLampEnabled: true,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 319.2,
      },
      cycles: { count: 1, mode: 'Immediate', interval: 5, unit: 's' },
      sampleTemplate: makeNonQuantSamples('Factor'),
      accessories: defaultAccessories(),
      use100Baseline: true,
      use0Baseline: false,
      baselineCorrection: defaultBaselineCorrection(),
      outputOptions: defaultOutputOptions(),
      sop: defaultSop,
      processing: {
        preProcessChain: [
          {
            id: 'p_usp_1',
            type: 'Equation',
            name: 'Absorbance Drift Check',
            enabled: true,
            dependsOn: [],
            parameters: { variableName: 'Drift_350' },
            equation: {
              kind: 'Formula',
              text: 'Yval([All], 350) - 0.858',
              operands: [],
              equationResult: {
                columnName: 'Drift_350',
                unit: 'A',
                color: '#167C80',
                decimalSetting: { mode: 'DecimalPlace', significantFigure: 4, decimalPlace: 4 },
              },
              condition: {
                condition: 'Drift_350',
                operator: 'Between',
                value1: '-0.01',
                value2: '0.01',
                trueAction: { actionType: 'AddText', extra: '(Pass)', applyToRow: false, fillColor: 'positive' },
                falseAction: { actionType: 'AddText', extra: '(OOS)', applyToRow: true, fillColor: 'negative' },
              },
            },
          },
        ],
        postProcessChain: [],
      },
    },
  }],
  ['m-wq-001', {
    methodId: 'm-wq-001',
    methodCode: 'WQ-102',
    name: 'Protein_BCA_562',
    description: 'BCA assay 562 nm fixed-wavelength protein quantification',
    folderId: 'f_bio_prot',
    methodType: 'WavelengthQuant',
    acquisitionType: null,
    draftVersion: 1,
    libraryVersion: 1,
    lifecycleStatus: 'draft',
    methodVersion: 3,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    effectiveLampSwitchWavelengthNm: null,
    createdAtUtc: '2026-12-15T08:10:42.000Z',
    updatedAtUtc: '2026-12-15T08:10:42.000Z',
    updatedBy: 'QA_Chen',
    wavelengthDecimalText: [
      { id: WQ_IDS[0], text: '562' },
      { id: WQ_IDS[1], text: '650' },
    ],
    configuration: {
      methodType: 'WavelengthQuant',
      schemaVersion: 1,
      instrumentModel: 'Lambda 365+',
      wavelengths: [
        { id: WQ_IDS[0], wavelengthNm: 562 },
        { id: WQ_IDS[1], wavelengthNm: 650 },
      ],
      analyticalWavelengthId: WQ_IDS[0],
      optics: {
        measurementMode: 'Absorbance',
        slitBandwidthNm: 2.0,
        uvLampEnabled: false,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 319.2,
      },
      cycles: { count: 1, mode: 'Immediate', interval: 10, unit: 's' },
      quant: {
        componentName: 'BSA Protein',
        concentrationUnit: 'mg/mL',
        ordinateMode: 'Wavelength',
        signalEndWavelengthId: null,
        baselineMode: 'OnePoint',
        basePoint1WavelengthId: WQ_IDS[1],
        basePoint2WavelengthId: null,
      },
      calibration: {
        type: 'MultiStandard',
        curveType: 'Quadratic',
        forceZero: false,
        forceRecalibration: true,
        recalDays: 1,
        checkR2: true,
        r2Limit: '0.998',
        checkStandardTolerance: true,
        standardTolerance: '3',
        checkControlTolerance: true,
        controlTolerance: '5',
        allowExtrapolation: false,
        factor: '1',
        slope: '1',
        intercept: '0',
        standardLevel: null,
        standards: [],
      },
      sampleTemplate: makeStandardSamples(),
      accessories: defaultAccessories(),
      use100Baseline: true,
      use0Baseline: false,
      baselineCorrection: defaultBaselineCorrection(),
      outputOptions: defaultOutputOptions(),
      sop: defaultSop,
      processing: {
        preProcessChain: [],
        postProcessChain: [
          {
            id: 'p_post_wq1',
            type: 'Equation',
            name: 'Corrected Absorbance',
            enabled: true,
            dependsOn: [],
            parameters: { variableName: 'Abs_Corr' },
            equation: {
              kind: 'Formula',
              text: 'Yval([All], 562) - Yval([All], 650)',
              operands: [],
              equationResult: {
                columnName: 'Abs_Corr',
                unit: 'A',
                color: '#167C80',
                decimalSetting: { mode: 'DecimalPlace', significantFigure: 4, decimalPlace: 4 },
              },
              condition: {
                condition: '',
                operator: '<>',
                value1: '',
                value2: '',
                trueAction: { actionType: 'None', extra: '', applyToRow: false, fillColor: 'positive' },
                falseAction: { actionType: 'None', extra: '', applyToRow: false, fillColor: 'negative' },
              },
            },
          },
        ],
      },
    },
  }],
  ['m-td-001', {
    methodId: 'm-td-001',
    methodCode: 'TD-104',
    name: 'Enzyme_Kinetics_340nm',
    description: 'NADH 340 nm enzyme kinetics 10-minute continuous monitoring with slope calculation',
    folderId: 'f_stab_kin',
    methodType: 'TimeDrive',
    acquisitionType: null,
    draftVersion: 1,
    libraryVersion: 1,
    lifecycleStatus: 'draft',
    methodVersion: 2,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    effectiveLampSwitchWavelengthNm: 319,
    createdAtUtc: '2026-12-10T06:05:33.000Z',
    updatedAtUtc: '2026-12-10T06:05:33.000Z',
    updatedBy: 'Dr. Lin',
    timeDriveDecimalText: [
      { field: 'wavelengthNm', text: '340' },
      { field: 'durationSeconds', text: '600' },
      { field: 'intervalSeconds', text: '10' },
      { field: 'responseSeconds', text: '0.5' },
      { field: 'rate.startSeconds', text: '0' },
      { field: 'rate.endSeconds', text: '60' },
      { field: 'rate.endpointSeconds', text: '60' },
      { field: 'rate.baselineStartSeconds', text: '0' },
      { field: 'rate.baselineEndSeconds', text: '10' },
      { field: 'rate.enzymeFactor', text: '1' },
      { field: 'rate.substrateMolarMass', text: '1' },
      { field: 'rate.substratePathLengthCm', text: '1' },
      { field: 'rate.substrateExtinction', text: '1' },
    ],
    configuration: {
      methodType: 'TimeDrive',
      schemaVersion: 1,
      instrumentModel: 'Lambda 35 Peak',
      wavelengthNm: 340,
      durationSeconds: 600,
      intervalSeconds: 10,
      responseSeconds: 0.5,
      durationDisplayUnit: 's',
      optics: {
        measurementMode: 'Absorbance',
        slitBandwidthNm: 1.0,
        uvLampEnabled: true,
        visibleLampEnabled: true,
        lampSwitchWavelengthNm: 319,
      },
      rate: {
        mode: 'Slope',
        startSeconds: 0,
        endSeconds: 60,
        endpointMode: 'Automatic',
        endpointSeconds: 60,
        useBaseline: false,
        baselineStartSeconds: 0,
        baselineEndSeconds: 10,
        calculateEnzyme: false,
        enzymeFactor: 1,
        enzymeName: 'Enzyme',
        enzymeUnit: 'U/L',
        calculateSubstrate: false,
        substrateName: 'Substrate',
        substrateUnit: 'mg/L',
        substrateMolarMass: 1,
        substratePathLengthCm: 1,
        substrateExtinction: 1,
      },
      sampleTemplate: makeNonQuantSamples('None'),
      accessories: defaultAccessories(),
      use100Baseline: true,
      use0Baseline: false,
      baselineCorrection: defaultBaselineCorrection(),
      outputOptions: defaultOutputOptions(),
      sop: defaultSop,
      processing: {
        preProcessChain: [
          {
            id: 'p_td_1',
            type: 'Smooth',
            name: 'Smooth',
            enabled: true,
            dependsOn: [],
            parameters: { smoothType: 'SavitzkyGolay', width: '9', overRange: 'false', start: '0', end: '600' },
          },
        ],
        postProcessChain: [],
      },
    },
  }],
  ['m-th-001', {
    methodId: 'm-th-001',
    methodCode: 'TH-105',
    name: 'Oligo_Tm_Ramp_260',
    description: '25°C to 95°C thermal ramp nucleic acid denaturation profile (Tm analysis)',
    folderId: 'f_bio_na_oligo',
    methodType: 'ThermalDenaturation',
    acquisitionType: null,
    draftVersion: 1,
    libraryVersion: 1,
    lifecycleStatus: 'draft',
    methodVersion: 1,
    hasUnpublishedChanges: true,
    latestPublishedRevision: null,
    revisions: [],
    effectiveLampSwitchWavelengthNm: null,
    createdAtUtc: '2026-12-08T10:30:18.000Z',
    updatedAtUtc: '2026-12-08T10:30:18.000Z',
    updatedBy: 'Liu_RD',
    peltierDecimalText: {
      targetTemperatureC: '95',
      ptck: {
        errorRangeC: '0.5',
        correction: {
          startC: '30',
          endC: '90',
          intervalC: '5',
          errorRangeC: '0.5',
          rateCPerMin: '5',
          holdMinutes: '3',
          waitMinutes: '10',
        },
      },
    },
    thermalDecimalText: {
      wavelengthNm: '260',
      wavelengths: [{ id: TH_IDS[0], text: '260' }],
      ramp: [{
        id: TH_RAMP_ID,
        startTemperatureC: '25',
        targetTemperatureC: '95',
        intervalTemperatureC: '1',
        toleranceTemperatureC: '0.2',
        rampRateCPerMin: '1',
        holdSeconds: '0',
        waitSeconds: '0',
      }],
    },
    configuration: {
      methodType: 'ThermalDenaturation',
      schemaVersion: 1,
      instrumentModel: 'Lambda 365+',
      wavelengthNm: 260,
      wavelengths: [{ id: TH_IDS[0], wavelengthNm: 260 }],
      optics: {
        measurementMode: 'Absorbance',
        slitBandwidthNm: 1.0,
        uvLampEnabled: true,
        visibleLampEnabled: false,
        lampSwitchWavelengthNm: 319.2,
      },
      ramp: [{
        id: TH_RAMP_ID,
        startTemperatureC: 25,
        targetTemperatureC: 95,
        intervalTemperatureC: 1,
        toleranceTemperatureC: 0.2,
        rampRateCPerMin: 1,
        holdSeconds: 0,
        waitSeconds: 0,
        cycles: 1,
      }],
      sampleTemplate: makeNonQuantSamples('Factor'),
      accessories: defaultAccessories({ peltier: true, tempTarget: 95 }),
      use100Baseline: true,
      use0Baseline: false,
      baselineCorrection: defaultBaselineCorrection(),
      outputOptions: defaultOutputOptions(),
      sop: defaultSop,
      processing: {
        preProcessChain: [
          {
            id: 'p_tm_1',
            type: 'Smooth',
            name: 'Smooth',
            enabled: true,
            dependsOn: [],
            parameters: { smoothType: 'SavitzkyGolay', width: '9', overRange: 'false', start: '25', end: '95' },
          },
          {
            id: 'p_tm_2',
            type: 'Derivative',
            name: 'Derivative',
            enabled: true,
            dependsOn: ['p_tm_1'],
            parameters: { order: '1', width: '9', method: 'SavitzkyGolay' },
          },
        ],
        postProcessChain: [],
      },
    },
  }],
]);

function summaryOf(detail) {
  return {
    methodId: detail.methodId,
    methodCode: detail.methodCode,
    name: detail.name,
    description: detail.description,
    folderId: detail.folderId,
    methodType: detail.methodType,
    instrumentModel: detail.configuration.instrumentModel,
    acquisitionType: detail.acquisitionType,
    draftVersion: detail.draftVersion,
    libraryVersion: detail.libraryVersion,
    lifecycleStatus: detail.lifecycleStatus,
    methodVersion: detail.methodVersion,
    hasUnpublishedChanges: detail.hasUnpublishedChanges,
    latestPublishedRevision: detail.latestPublishedRevision,
    isFavorite: false,
    updatedBy: detail.updatedBy,
    createdAtUtc: detail.createdAtUtc,
    updatedAtUtc: detail.updatedAtUtc,
    archivedAtUtc: null,
  };
}

function computeScanPreview(cfg) {
  const acq = cfg.referenceAcquisition || cfg.acquisition;
  if (!acq) return null;
  const start = Number(acq.startWavelengthNm);
  const end = Number(acq.endWavelengthNm);
  const interval = Number(acq.intervalNm);
  const speed = Number(acq.speedNmPerMin || acq.scanSpeedCode || 480);
  if (![start, end, interval, speed].every(Number.isFinite) || interval <= 0 || speed <= 0 || start === end) return null;
  const span = Math.abs(end - start);
  const pointsPerScan = Math.floor(span / interval + 1e-9) + 1;
  const scanSeconds = (span / speed) * 60;
  const cycles = cfg.cycles;
  const count = Number(cycles?.count || 1);
  let totalSeconds = scanSeconds;
  let totalIsLowerBound = false;
  if (count > 1) {
    if (cycles?.mode === 'Timed') {
      const period = Number(cycles.interval || 10) * (cycles.unit === 'min' ? 60 : 1);
      totalSeconds = (count - 1) * Math.max(period, scanSeconds) + scanSeconds;
      totalIsLowerBound = period <= scanSeconds;
    } else {
      totalSeconds = count * scanSeconds;
    }
  }
  const optics = cfg.optics || acq;
  const lampSwitch = optics.uvLampEnabled && optics.visibleLampEnabled ? Number(optics.lampSwitchWavelengthNm ?? 319.2) : null;
  return {
    startWavelengthNm: start,
    endWavelengthNm: end,
    pointsPerScan,
    scanSeconds,
    totalSeconds,
    totalIsLowerBound,
    lampSwitchWavelengthNm: Number.isFinite(lampSwitch) ? lampSwitch : null,
  };
}

function sendJson(res, status, data, extraHeaders = {}) {
  const body = JSON.stringify(data);
  res.writeHead(status, {
    'content-type': 'application/json; charset=utf-8',
    'cache-control': 'no-store',
    'X-FlowPilot-Peak-Thresholds': '1',
    ...extraHeaders,
  });
  res.end(body);
}

function readBody(req) {
  return new Promise((resolve) => {
    let raw = '';
    req.on('data', (chunk) => { raw += chunk; });
    req.on('end', () => {
      try { resolve(raw ? JSON.parse(raw) : {}); } catch { resolve({}); }
    });
  });
}

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url || '/', `http://127.0.0.1:${PORT}`);
  const { pathname, searchParams } = url;

  if (req.method === 'GET' && pathname === '/api/system/status') {
    return sendJson(res, 200, {
      instrumentId: 'sim-lambda-365p',
      canAcceptNewWork: false,
      serverPermit: {
        canAcceptNewWork: false,
        persistenceConfigured: true,
        gateState: 'Ready',
        gateReason: null,
        isStartupReconciled: true,
        isCommunicationHealthy: true,
        requiresOperatorConfirmation: false,
        hasUnknownOperation: false,
        authorityEpoch: 1,
        runtimeVersion: 1,
        activeOperationId: null,
        canSubmitConfirmation: false,
        pendingConfirmationOperations: [],
        latestConfirmation: null,
      },
      deviceHostReadiness: {
        deviceHostId: null,
        hostSessionId: null,
        hostGeneration: 1,
        connectionSessionId: null,
        connectionGeneration: 1,
        accessGeneration: 1,
        accessSessionId: null,
        authorityEpoch: 1,
        controlStreamConnected: false,
        spectrumStreamConnected: false,
        controlConnectionId: null,
        spectrumConnectionId: null,
        instrumentLinkState: 'Disconnected',
        instrumentState: 'Idle',
        instrumentErrorCode: null,
        hardwareIdentity: null,
        canExecuteNewScan: false,
        pendingSpoolChunks: 0,
        activeOperationId: null,
        blockingReasons: [],
      },
      instrumentSelection: null,
      currentInstrument: null,
      telemetry: null,
    });
  }
  if (req.method === 'GET' && pathname === '/api/instruments') {
    return sendJson(res, 200, []);
  }
  if (req.method === 'GET' && pathname === '/api/acquisitions') {
    return sendJson(res, 200, []);
  }
  if (req.method === 'GET' && pathname === '/api/methods/folders') {
    return sendJson(res, 200, FOLDERS);
  }
  if (req.method === 'GET' && pathname === '/api/methods/folders/permissions') {
    return sendJson(res, 200, { canDelete: true });
  }
  if (req.method === 'GET' && pathname === '/api/methods/library') {
    const items = [...METHODS.values()].map((detail) => ({
      method: summaryOf(detail),
      instrumentModel: detail.configuration.instrumentModel,
      isFavorite: false,
    }));
    return sendJson(res, 200, {
      items,
      totalCount: items.length,
      canFavorite: true,
      folderCounts: FOLDERS.map((f) => ({
        folderId: f.folderId,
        methodCount: items.filter((i) => i.method.folderId === f.folderId).length,
        favoriteCount: 0,
      })),
      canArchive: false,
    });
  }
  if (req.method === 'GET' && pathname === '/api/methods') {
    return sendJson(res, 200, [...METHODS.values()].map(summaryOf));
  }
  if (req.method === 'GET' && pathname === '/api/methods/capabilities') {
    return sendJson(res, 200, methodCapabilities);
  }
  if (req.method === 'GET' && pathname === '/api/methods/capabilities/lambda35-peak') {
    return sendJson(res, 200, lambda35Capabilities);
  }
  if (req.method === 'GET' && pathname === '/api/methods/capabilities/reference-scan') {
    const model = searchParams.get('instrumentModel') || 'Lambda 365+';
    if (model !== 'Lambda 365+' && model !== 'Lambda 365') {
      return sendJson(res, 404, { code: 'NotFound', message: 'No reference profile' });
    }
    return sendJson(res, 200, referenceScanProfile(model));
  }
  if (req.method === 'GET' && pathname === '/api/methods/revisions') {
    return sendJson(res, 200, []);
  }
  if (req.method === 'GET' && pathname.startsWith('/api/methods/')) {
    const parts = pathname.split('/').filter(Boolean);
    const id = parts[2];
    if (parts.length === 3 && METHODS.has(id)) {
      return sendJson(res, 200, METHODS.get(id));
    }
    if (parts.length === 4 && parts[3] === 'lifecycle-events' && METHODS.has(id)) {
      return sendJson(res, 200, []);
    }
  }
  if (req.method === 'POST' && (pathname === '/api/methods/validate' || /^\/api\/methods\/[^/]+\/validate$/u.test(pathname))) {
    const body = await readBody(req);
    const cfg = body.configuration || {};
    const scanPreview = computeScanPreview(cfg);
    return sendJson(res, 200, {
      isValid: true,
      expectedPointCount: scanPreview?.pointsPerScan ?? null,
      effectiveLampSwitchWavelengthNm: scanPreview?.lampSwitchWavelengthNm ?? null,
      issues: [],
      scanPreview,
      calibrationPreview: {
        status: 'IncompleteStandards',
        points: [],
        curve: [],
        coefficients: null,
        rSquared: null,
        rSquaredMeetsLimit: null,
      },
      effectiveSampleConcentrations: null,
    });
  }
  if (req.method === 'POST' && pathname === '/api/methods/equation-preview') {
    const body = await readBody(req);
    return sendJson(res, 200, {
      state: 'Ready',
      target: 'SampleResult',
      unit: body?.equation?.equationResult?.unit || null,
      scalar: null,
      rows: [],
      diagnostic: null,
    });
  }
  console.log(`MOCK 404: ${req.method} ${pathname}`);
  return sendJson(res, 404, { code: 'NotFound', message: `Unhandled ${req.method} ${pathname}` });
});

server.listen(PORT, '127.0.0.1', () => {
  console.log(`Visual acceptance mock API listening on http://127.0.0.1:${PORT}`);
});
