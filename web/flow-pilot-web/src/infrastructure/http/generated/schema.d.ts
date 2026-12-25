/* eslint-disable */
// Auto-generated from contracts/openapi.json by scripts/generate-openapi-types.mjs.
// Do not edit manually.

export interface paths {
  "/api/acquisitions": {
    get: operations["ListAcquisitions"];
    post: operations["StartAcquisition"];
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/acquisitions/{id}/stop": {
    post: operations["StopAcquisition"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/acquisitions/method-check": {
    get: operations["CheckMethodRevisionForAcquisition"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/acquisitions/by-idempotency-key": {
    get: operations["GetAcquisitionByIdempotencyKey"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/acquisitions/{id}": {
    get: operations["GetAcquisition"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/acquisitions/{id}/spectrum": {
    get: operations["GetAcquisitionSpectrum"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/acquisitions/{id}/sp": {
    get: operations["DownloadAcquisitionArtifact"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/acquisitions/{id}/artifact-info": {
    get: operations["GetAcquisitionArtifactInfo"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/system/status": {
    get: operations["GetSystemStatus"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/system/confirm-recovery": {
    post: operations["ConfirmRecovery"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/system/rebuild-instrument-session": {
    post: operations["RebuildInstrumentSession"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/instruments": {
    get: operations["ListInstruments"];
    post: operations["RegisterInstrument"];
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/instruments/{instrumentId}": {
    get: operations["GetInstrument"];
    put: operations["UpdateInstrument"];
    delete: operations["ArchiveInstrument"];
    post?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/instruments/selection": {
    put: operations["SelectInstrument"];
    delete: operations["ClearInstrumentSelection"];
    get?: never;
    post?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/instruments/test-connection": {
    post: operations["TestInstrumentConnection"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/instruments/autozero": {
    post: operations["AutoZeroInstrument"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/instruments/{instrumentId}/default": {
    put: operations["SetDefaultInstrument"];
    get?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/draft": {
    get: operations["GetChiantiWorkflowDraft"];
    put: operations["SaveChiantiWorkflowDraft"];
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/validate": {
    post: operations["ValidateChiantiWorkflowDefinition"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/revisions": {
    get: operations["ListChiantiWorkflowRevisions"];
    post: operations["PublishChiantiWorkflowRevision"];
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/revisions/latest": {
    get: operations["GetLatestChiantiWorkflowRevision"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/revisions/{revisionId}": {
    get: operations["GetChiantiWorkflowRevision"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/revisions/{revisionId}/nodes/{nodeId}/formula-trace": {
    get: operations["GetWorkflowRevisionFormulaTrace"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/folders": {
    get: operations["ListMethodFolders"];
    post: operations["CreateMethodFolder"];
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/folders/{folderId}": {
    put: operations["RenameMethodFolder"];
    delete: operations["DeleteMethodFolder"];
    get?: never;
    post?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/folders/{folderId}/parent": {
    put: operations["MoveMethodFolder"];
    get?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/folders/permissions": {
    get: operations["GetMethodFolderPermissions"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/folders/{folderId}/deletion-preview": {
    get: operations["GetMethodFolderDeleteImpact"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/folder": {
    put: operations["MoveMethodToFolder"];
    get?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/restore": {
    post: operations["RestoreMethod"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/unpublished": {
    delete: operations["DeleteUnpublishedMethod"];
    get?: never;
    put?: never;
    post?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/move": {
    post: operations["MoveMethods"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/draft/from-revision": {
    post: operations["EditMethodRevision"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/draft/discard": {
    post: operations["DiscardMethodDraft"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/library": {
    get: operations["BrowseMethodLibrary"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/favorite": {
    put: operations["SetMethodFavorite"];
    get?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/commands/create/{requestId}": {
    get: operations["GetCreateMethodReceipt"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/commands/publish/{requestId}": {
    get: operations["GetPublishMethodReceipt"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/processing-preview": {
    post: operations["PreviewMethodProcessing"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/equation-functions": {
    get: operations["ListMethodEquationFunctions"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/equation-preview": {
    post: operations["PreviewMethodEquation"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/equation-spectrum-preview": {
    post: operations["PreviewMethodEquationSpectrum"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/archive-preview": {
    get: operations["GetMethodArchivePreview"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}": {
    get: operations["GetMethod"];
    delete: operations["ArchiveMethod"];
    put?: never;
    post?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/lifecycle": {
    post: operations["TransitionMethodLifecycle"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/lifecycle-events": {
    get: operations["ListMethodLifecycleEvents"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/capabilities": {
    get: operations["GetMethodCapabilities"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/capabilities/lambda35-peak": {
    get: operations["GetLambda35PeakMethodCapabilities"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/capabilities/reference-scan": {
    get: operations["GetReferenceScanProfile"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods": {
    get: operations["ListMethods"];
    post: operations["CreateMethod"];
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/validate": {
    post: operations["ValidateCandidateMethodDraft"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/draft": {
    put: operations["SaveMethodDraft"];
    get?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/validate": {
    post: operations["ValidateMethodDraft"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/revisions": {
    post: operations["PublishMethodRevision"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/revisions": {
    get: operations["ListMethodRevisions"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/revisions/{revisionId}": {
    get: operations["GetMethodRevision"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/methods/{methodId}/processing-revisions/{revision}": {
    get: operations["GetMethodProcessingRevision"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/samples": {
    get: operations["ListSamples"];
    post: operations["CreateSample"];
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/samples/{sampleId}": {
    get: operations["GetSample"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/runs/scan-target": {
    get: operations["GetChiantiWorkflowScanTarget"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/runs": {
    get: operations["ListChiantiWorkflowRuns"];
    post: operations["StartChiantiWorkflowRun"];
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/runs/{runId}": {
    get: operations["GetChiantiWorkflowRun"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/runs/{runId}/result": {
    get: operations["GetChiantiWorkflowResult"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/runs/{runId}/results": {
    get: operations["GetChiantiWorkflowResults"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/runs/{runId}/nodes/{nodeId}/formula-trace": {
    get: operations["GetWorkflowRunFormulaTrace"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/runs/{runId}/results/{calculationId}/steps/{stepNumber}/formula-trace": {
    get: operations["GetWorkflowRegisteredResultFormulaTrace"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/runs/{runId}/scan": {
    post: operations["BeginChiantiWorkflowScan"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/workflows/chianti/runs/{runId}/waits/{waitId}/confirm": {
    post: operations["ConfirmChiantiWorkflowPreparation"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/scientific-calculations/configs": {
    get: operations["ListPublishedProcessingConfigs"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/scientific-calculations": {
    post: operations["SubmitScientificCalculation"];
    get?: never;
    put?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/scientific-calculations/{calculationId}": {
    get: operations["GetScientificCalculation"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
  "/api/scientific-calculations/{calculationId}/artifact": {
    get: operations["DownloadScientificCalculationArtifact"];
    put?: never;
    post?: never;
    delete?: never;
    options?: never;
    head?: never;
    patch?: never;
    trace?: never;
  };
}

export interface components {
  schemas: {
    AcquisitionListResult: {
      items: components["schemas"]["AcquisitionRecord"][];
      totalCount: number;
    };
    AcquisitionMethodCheckHttpResponse: {
      isCompatible: boolean;
      canStartAcquisition: boolean;
      targetInstrument: components["schemas"]["MethodCheckTargetInstrumentHttpDto"];
      revision: components["schemas"]["WavelengthScanMethodRevision"];
      compatibilityIssues: components["schemas"]["MethodCompatibilityIssueHttpDto"][];
      readinessBlockingReasons: components["schemas"]["MethodCompatibilityIssueHttpDto"][];
    };
    AcquisitionRecord: {
      acquisitionId: string;
      requestId: string;
      instrumentId: string;
      operationId: null | string;
      sampleLabel: null | string;
      methodSnapshot: components["schemas"]["PassiveScanMethodSnapshot"];
      coverageState: components["schemas"]["SpectrumCoverageState"];
      receivedPointCount: number;
      expectedPointCount: number;
      artifactId: null | string;
      state: components["schemas"]["AcquisitionState"];
      failureReason: null | string;
      version: number;
      createdAtUtc: string;
      updatedAtUtc: string;
      recoveryConfirmation?: null | components["schemas"]["RecoveryConfirmationInfo"];
      methodId?: null | string;
      methodCode?: null | string;
      methodName?: null | string;
      methodRevisionId?: null | string;
      methodRevisionNumber?: null | number;
      measurementMode?: string;
      resultUnit?: string;
      deviceEvidence?: null | components["schemas"]["OpticalVerificationEvidence"];
    };
    AcquisitionSpectrumHttpResponse: {
      acquisitionId: string;
      artifactId: null | string;
      isPartial: boolean;
      pointCount: number;
      xUnit: string;
      yUnit: string;
      points: components["schemas"]["SpectrumPointJsonDto"][];
    };
    AcquisitionState: "Accepted" | "Armed" | "Running" | "Completing" | "Completed" | "Interrupted" | "Failed" | "Unknown" | "Rejected";
    AcquisitionUpdatedHubEvent: {
      acquisitionId: string;
      instrumentId: string;
      state: components["schemas"]["AcquisitionState"];
      stateName: string;
      coverageState: components["schemas"]["SpectrumCoverageState"];
      coverageStateName: string;
      receivedPointCount: number;
      expectedPointCount: number;
      artifactId: null | string;
      failureReason: null | string;
      sampleLabel: null | string;
      version: number;
      updatedAtUtc: string;
    };
    ApiErrorResponse: {
      code: string;
      message: string;
    };
    ArchiveMethodRequest: {
      expectedMethodId: string;
      expectedVersion: components["schemas"]["MethodArchiveVersion"];
      expectedReferences: components["schemas"]["WorkflowMethodReferences"];
    };
    ArtifactInfoHttpResponse: {
      artifactId: string;
      formatId: string;
      contentSha256: string;
      byteLength: number;
      isPartial: boolean;
      pointCount: number;
      fileName: string;
      downloadUrl: string;
      createdAtUtc: string;
    };
    AutoSamplerDecimalText: {
      probeDepthMm?: null | string;
      fillSeconds?: null | string;
      purgeSeconds?: null | string;
      delaySeconds?: null | string;
    };
    AutoZeroInstrumentHttpRequest: {
      instrumentId?: null | string;
      mode?: null | string;
      idempotencyKey?: null | string;
      requestId?: null | string;
    };
    AutoZeroInstrumentHttpResponse: {
      operationId: null | string;
      deviceCommandId: null | string;
      mode: string;
      status: string;
      executionState: string;
      detail: null | string;
    };
    BeginScanRequest: {
      instrumentId: null | string;
    };
    CalculationArtifactState: "Available" | "NotPublished" | "Missing" | "Corrupt" | null;
    CalculationDiagnostic: {
      code: string;
      message: string;
    };
    CalculationExecution: {
      calculationId: string;
      requestId: null | string;
      workflow: null | components["schemas"]["WorkflowCalculationOrigin"];
      input: components["schemas"]["CalculationInput"];
      config: components["schemas"]["ProcessingConfigSnapshot"];
      status: string;
      result?: null | components["schemas"]["CalculationResult"];
      resultManifest?: null | components["schemas"]["CalculationResultManifest"];
      diagnostic?: null | components["schemas"]["CalculationDiagnostic"];
      recovery?: null | components["schemas"]["CalculationRecovery"];
      artifactState?: null | components["schemas"]["CalculationArtifactState"];
      provenance?: null | components["schemas"]["CalculationProvenance"];
    };
    CalculationInput: {
      artifactId: string;
      acquisitionId: string;
      operationId: string;
      contentSha256: string;
      pointCount: number;
      pathLengthMm: null | number;
      sampleInput?: null | components["schemas"]["CalculationSampleInput"];
    };
    CalculationOutput: {
      stepNumber: number;
      variableName: string;
      unit: null | string;
      value: number;
    };
    CalculationProvenance: {
      calculationId: string;
      attemptId: string;
      numericPolicy: string;
      steps: components["schemas"]["ExecutedStepVersion"][];
    };
    CalculationReading: {
      wavelengthNm: number;
      absorbance: number;
      normalizedAbsorbance: number;
    };
    CalculationRecovery: {
      state: string;
      diagnostic: components["schemas"]["CalculationDiagnostic"];
    };
    CalculationResult: {
      value: number;
      unit: null | string;
      readings: components["schemas"]["CalculationReading"][];
      scalarValues: Record<string, number>;
      provenance?: null | components["schemas"]["CalculationProvenance"];
      outputs?: null | components["schemas"]["CalculationOutput"][];
    };
    CalculationResultManifest: {
      artifactId: string;
      formatId: string;
      contentSha256: string;
      byteLength: number;
    };
    CalculationSampleField: {
      name: string;
      type: string;
      unit: null | string;
    };
    CalculationSampleInput: {
      analysisScopeId: string;
      rowId: string;
      inputRevisionId: string;
      fields: components["schemas"]["CalculationSampleValue"][];
    };
    CalculationSampleValue: {
      name: string;
      unit: null | string;
      value: number;
    };
    CalculationSpectrumDeclaration: {
      name: string;
      type: string;
      unit: string;
      sourceNodeId: string;
      sourcePortId: string;
    };
    ColourIntensityCalculation: {
      calculationId: string;
      input: components["schemas"]["ColourIntensityInput"];
      algorithmVersion: string;
      referencePathLengthMm: number;
      readings: components["schemas"]["CalculationReading"][];
      value: number;
      config: components["schemas"]["ProcessingConfigSnapshot"];
      resultManifest: components["schemas"]["CalculationResultManifest"];
    };
    ColourIntensityInput: {
      runId: string;
      calculationNodeId: string;
      acquisitionId: string;
      artifactId: string;
      operationId: string;
      contentSha256: string;
      pointCount: number;
      pathLengthMm: number;
    };
    ConfirmPreparationRequest: {
      responseKey: string;
      operatorName: null | string;
      instrumentId?: null | string;
      sampleInput?: null | components["schemas"]["WorkflowSampleInputSubmission"];
    };
    ConfirmRecoveryHttpRequest: {
      instrumentId?: null | string;
      operatorName: string;
      reason: string;
      expectedRuntimeVersion: number;
      confirmedOperationIds?: null | string[];
    };
    ConfirmRecoveryHttpResponse: {
      confirmationId: null | string;
      status: string;
      runtime: null | components["schemas"]["InstrumentRuntimeSnapshot"];
      confirmedOperationIds: string[];
      confirmedAtUtc: null | string;
    };
    ContinuousWavelengthSettings: {
      startWavelengthNm: number;
      endWavelengthNm: number;
      intervalNm: number;
      speedNmPerMin: number;
    };
    CreateMethodDraftRequest: {
      requestId: string;
      name: string;
      configuration: components["schemas"]["MethodConfiguration"];
      description?: null | string;
      folderId?: null | string;
      origin?: null | components["schemas"]["MethodDraftOrigin"];
      newFolder?: null | components["schemas"]["CreateMethodFolderRequest"];
      wavelengthDecimalText?: null | components["schemas"]["MethodWavelengthDecimalText"][];
      timeDriveDecimalText?: null | components["schemas"]["MethodTimeDriveDecimalText"][];
      scanningQuantDecimalText?: null | components["schemas"]["ScanningQuantDecimalText"];
      thermalDecimalText?: null | components["schemas"]["ThermalDecimalText"];
      sipperDecimalText?: null | components["schemas"]["SipperDecimalText"];
      autoSamplerDecimalText?: null | components["schemas"]["AutoSamplerDecimalText"];
      peltierDecimalText?: null | components["schemas"]["PeltierDecimalText"];
      preparedCalibrationEdits?: null | components["schemas"]["MethodPreparedCalibrationEdit"][];
      preparedQuantEdits?: null | components["schemas"]["MethodPreparedQuantEdits"];
      preparedCalibrationModelEdits?: null | components["schemas"]["MethodPreparedCalibrationModelEdits"];
      preparedWorkingCopySettingsEdits?: null | components["schemas"]["MethodPreparedWorkingCopySettingsEdits"];
      preparedCalibrationAppends?: null | components["schemas"]["MethodPreparedCalibrationEdit"][];
      preparedSampleTextEditsVersion?: null | number;
      preparedSampleDisplayEditsVersion?: null | number;
      preparedWaveDormantBaselineEditsVersion?: null | number;
      preparedWaveDormantAnalyticalEditsVersion?: null | number;
      instrumentTier?: string;
    };
    CreateMethodFolderRequest: {
      name: null | string;
      parentFolderId?: null | string;
    };
    CreateSampleRequest: {
      name: null | string;
    };
    CurrentInstrumentHttpResponse: {
      displayName: null | string;
      serialNumber: string;
    };
    DeleteMethodFolderRequest: {
      reassignFolderId: null | string;
      expectedImpact: components["schemas"]["MethodFolderDeleteImpact"];
    };
    DeviceHardwareIdentity: {
      serialNumber: string;
      model: string;
      firmwareVersion: string;
      hardwareVersion: string;
    };
    DeviceHostReadinessHttpResponse: {
      deviceHostId: null | string;
      hostSessionId: null | string;
      hostGeneration: number;
      connectionSessionId: null | string;
      connectionGeneration: number;
      accessGeneration: number;
      accessSessionId: null | string;
      authorityEpoch: number;
      controlStreamConnected: boolean;
      spectrumStreamConnected: boolean;
      controlConnectionId: null | string;
      spectrumConnectionId: null | string;
      instrumentLinkState: string;
      instrumentState: string;
      instrumentErrorCode: null | number;
      hardwareIdentity: null | components["schemas"]["DeviceHardwareIdentity"];
      canExecuteNewScan: boolean;
      pendingSpoolChunks: number;
      activeOperationId: null | string;
      blockingReasons: components["schemas"]["HostBlockingReasonHttpDto"][];
    };
    DiscardDraftRequest: {
      expectedLibraryVersion: number;
      expectedDraftVersion: number;
    };
    EditRevisionRequest: {
      expectedLibraryVersion: number;
      revisionId: string;
      replaceDraftVersion?: null | number;
    };
    EquationFunctionCapability: {
      name: string;
      category: string;
      spectrumUvMinArguments: number;
      spectrumUvMaxArguments: number;
      previewMaxArguments: null | number;
      previewSignature?: null | string;
      supportsOfflinePreview?: boolean;
    };
    EquationFunctionCatalogResponse: {
      version: string;
      functions: components["schemas"]["EquationFunctionCapability"][];
    };
    EquationPreviewDiagnostic: {
      code: string;
      message: string;
      start: number;
      length: number;
    };
    EquationPreviewInputRow: {
      sampleId: string;
      value: null | number;
    };
    EquationPreviewOperandValues: {
      name: string;
      scalar: null | number;
      rows: null | components["schemas"]["EquationPreviewInputRow"][];
    };
    EquationPreviewRequest: {
      equation: components["schemas"]["MethodEquationDefinition"];
      values: components["schemas"]["EquationPreviewOperandValues"][];
    };
    EquationPreviewResult: {
      state: string;
      target: string;
      shape?: null | string;
      scope?: null | string;
      unit?: null | string;
      scalar?: null | number;
      rows?: null | components["schemas"]["EquationPreviewRow"][];
      diagnostic?: null | components["schemas"]["EquationPreviewDiagnostic"];
    };
    EquationPreviewRow: {
      sampleId: string;
      value: null | number;
      diagnostic?: null | components["schemas"]["EquationPreviewDiagnostic"];
    };
    EquationSpectrumPreviewPoint: {
      x: number;
      y: number;
    };
    EquationSpectrumPreviewRequest: {
      formula: string;
      operandName: string;
      yUnit: "A" | "%T";
      points: components["schemas"]["EquationSpectrumPreviewPoint"][];
      preferDiscreteWavelengths?: boolean;
    };
    ExecutedStepVersion: {
      processorId: string;
      processorVersion: string;
      parserVersion: string;
      expressionSemanticsVersion: string;
      functions: components["schemas"]["FunctionVersion"][];
    };
    ExpressionStepSnapshot: {
      processorId: string;
      processorVersion: string;
      formulaRevision: string;
      formula: string;
      parserVersion: string;
      expressionSemanticsVersion: string;
      functions: components["schemas"]["FunctionVersion"][];
      bindings: components["schemas"]["ScalarBinding"][];
      output: string;
      outputUnit: null | string;
      registerResult?: null | boolean;
    };
    FormulaTraceActualInput: {
      name: string;
      unit: null | string;
      value: number;
    };
    FormulaTraceEquation: {
      name: string;
      expression: string;
      unit: null | string;
      registerResult: boolean;
    };
    FormulaTraceFunction: {
      name: string;
      arity: number;
      version: string;
    };
    FormulaTraceSampleField: {
      name: string;
      type: string;
      unit: null | string;
      source: string;
      fieldName: string;
    };
    FormulaTraceSpectrum: {
      name: string;
      type: string;
      unit: string;
      sourceNodeId: string;
      sourcePortId: string;
    };
    FormulaTraceVersion: {
      processorId: string;
      processorVersion: string;
      parserVersion: string;
      expressionSemanticsVersion: string;
      functions: components["schemas"]["FormulaTraceFunction"][];
    };
    FunctionVersion: {
      name: string;
      arity: number;
      version: string;
    };
    HostBlockingReasonHttpDto: {
      code: string;
      summary: string;
      nextStep: string;
    };
    IndependentCalculationRequest: {
      requestId: string;
      artifactId: string;
      configId: string;
      pathLengthMm: number;
    };
    InstrumentCellChangerTelemetryDto: {
      position: null | number;
      model: null | string;
    };
    InstrumentConnectionTest: {
      host?: null | string;
      port?: null | number;
      deviceSource?: null | string;
      instrumentId?: null | string;
      model?: null | string;
    };
    InstrumentConnectionVerification: {
      verificationId: string;
      model: null | string;
      protocolModel: string;
      serialNumber: string;
      firmwareVersion: string;
      hardwareVersion: string;
    };
    InstrumentRuntimeSnapshot: {
      instrumentId: string;
      deviceHostId: string;
      authorityEpoch: number;
      hostGeneration: number;
      connectionGeneration: number;
      activeOperationId: null | string;
      gateState: string;
      gateReason: null | string;
      requiresOperatorConfirmation: boolean;
      hasUnknownOperation: boolean;
      version: number;
      updatedAtUtc: string;
      canAcceptNewWork?: boolean;
    };
    InstrumentSelectionResult: {
      code?: null | string;
      message?: null | string;
      operationId?: null | string;
    };
    InstrumentTelemetryAccessoriesDto: {
      cellChanger?: null | components["schemas"]["InstrumentCellChangerTelemetryDto"];
    };
    InstrumentTelemetryDto: {
      wavelengthNm: null | number;
      measurementValue: null | number;
      ordinateUnit: string;
      sampleAdc: null | number;
      referenceAdc: null | number;
      slitWidthNm: null | number;
      slitUnit: string;
      uvLampOn: null | boolean;
      visibleLampOn: null | boolean;
      accessories?: null | components["schemas"]["InstrumentTelemetryAccessoriesDto"];
      observedAtUtc?: null | string;
    };
    InstrumentTelemetryUpdatedHubEvent: {
      instrumentId: string;
      telemetry: null | components["schemas"]["InstrumentTelemetryDto"];
      timestampUtc: string;
    };
    Lambda35PeakCapabilities: {
      targetModel: string;
      acquisitionType: string;
      minWavelengthNm: number;
      maxWavelengthNm: number;
      wavelengthMaxDecimals: number;
      minIntervalNm: number;
      maxIntervalNm: number;
      intervalMaxDecimals: number;
      maxExpectedPointCount: number;
      minLampSwitchWavelengthNm: number;
      maxLampSwitchWavelengthNm: number;
      defaultLampSwitchWavelengthNm: number;
      speeds: components["schemas"]["Lambda35PeakSpeedCapability"][];
      slits: components["schemas"]["Lambda35PeakSlitCapability"][];
      measurementModes: components["schemas"]["Lambda35PeakMeasurementModeCapability"][];
      linearCellChangerSlotCounts?: null | number[];
      referenceTemperature?: null | components["schemas"]["ReferenceTemperatureCapability"];
      referenceAutoSampler?: null | components["schemas"]["ReferenceAutoSamplerCapability"];
      referenceFluidics?: null | components["schemas"]["ReferenceFluidicsCapability"];
      quantDissolvedSolidPreparationVersion?: null | number;
      quantDissolvedAndDilutionPreparationVersion?: null | number;
      scanPeakThresholdPairVersion?: null | number;
      quantDissolvedSolidCloneVersion?: null | number;
      quantDissolvedAndDilutionCloneVersion?: null | number;
      quantPreparedSampleSaveAsVersion?: null | number;
      quantPreparedCalibrationSaveAsVersion?: null | number;
      quantManualConcentrationCopyVersion?: null | number;
      quantManualDormantCopyVersion?: null | number;
      quantPreparedQuantFieldsSaveAsVersion?: null | number;
      quantPreparedCompositionSaveAsVersion?: null | number;
      quantPreparedStandardControlSaveAsVersion?: null | number;
      quantPreparedWorkingCopySaveAsVersion?: null | number;
      quantPreparedWorkingCopySettingsVersion?: null | number;
      quantPreparedCalibrationAppendVersion?: null | number;
      quantPreparedWaveAnalysisVersion?: null | number;
      quantManualDormantAnalyteSaveAsVersion?: null | number;
      quantPreparedWaveAnalysisTransitionsVersion?: null | number;
      quantManualDormantSampleOpticsSaveAsVersion?: null | number;
      quantManualDormantScanSampleSaveAsVersion?: null | number;
      quantPreparedSampleTextEditsVersion?: null | number;
      quantPreparedSampleDisplayEditsVersion?: null | number;
      waveDormantBaselineEditsVersion?: null | number;
      waveDormantAnalyticalEditsVersion?: null | number;
    };
    Lambda35PeakMeasurementModeCapability: {
      value: string;
      label: string;
      unit: string;
      enabled: boolean;
    };
    Lambda35PeakSlitCapability: {
      bandwidthNm: number;
      protocolPositionIndex: number;
      label: string;
    };
    Lambda35PeakSpeedCapability: {
      code: number;
      speedNmPerMin: number;
      minIntervalNm: number;
      maxIntervalNm: number;
      label: string;
    };
    LatestConfirmationHttpDto: {
      confirmationId: string;
      operatorName: string;
      reason: string;
      resultingRuntimeVersion: number;
      confirmedAtUtc: string;
    };
    LegacyAutoSamplerSettings: {
      enabled: boolean;
      model?: null | string;
      trayPositions?: null | number;
      autozeroPosition?: null | number;
      probeDepthMm?: null | number;
      flush?: null | boolean;
      fillSeconds?: null | number;
      purgeSeconds?: null | number;
      delaySeconds?: null | number;
      description?: null | string;
    };
    LinearCellChangerSettings: {
      enabled: boolean;
      slotCount: number;
      enabledSlots: number[];
      autozeroEveryCell: boolean;
      autozeroCell?: null | number;
      description?: null | string;
    };
    MethodAccessories: {
      linearCellChanger?: null | components["schemas"]["LinearCellChangerSettings"];
      legacyAutoSampler?: null | components["schemas"]["LegacyAutoSamplerSettings"];
      peltier?: null | components["schemas"]["MethodPeltierSettings"];
      sipper?: null | components["schemas"]["MethodSipperSettings"];
      stirrer?: null | components["schemas"]["MethodStirrerSettings"];
    };
    MethodArchivePreview: {
      methodId: string;
      name: string;
      version: components["schemas"]["MethodArchiveVersion"];
      references: components["schemas"]["WorkflowMethodReferences"];
    };
    MethodArchiveReceipt: {
      methodId: string;
      archivedAtUtc: string;
      archivedBy: string;
    };
    MethodArchiveVersion: {
      draftVersion: number;
      libraryVersion: number;
      folderId: null | string;
      latestPublishedRevisionId: null | string;
    };
    MethodBaselineCorrectionSettings: {
      collectionType: string;
      neverExpire: boolean;
      expireUnit: string;
      expireTime?: null | number;
    };
    MethodCalibrationCoordinate: {
      concentration: number;
      response: number;
    };
    MethodCalibrationPoint: {
      rowId: string;
      concentration: number;
      response: number;
      residual: null | number;
    };
    MethodCalibrationPreview: {
      status: string;
      coefficients: null | number[];
      rSquared: null | number;
      rSquaredMeetsLimit: null | boolean;
      points: components["schemas"]["MethodCalibrationPoint"][];
      curve: components["schemas"]["MethodCalibrationCoordinate"][];
    };
    MethodCalibrationSettings: {
      type: string;
      curveType: string;
      forceZero: boolean;
      factor: string;
      slope: string;
      intercept: string;
      forceRecalibration: boolean;
      recalDays: number;
      checkR2: boolean;
      r2Limit: string;
      checkStandardTolerance: boolean;
      standardTolerance: string;
      checkControlTolerance: boolean;
      controlTolerance: string;
      allowExtrapolation: boolean;
      standardLevel: null | string;
      standards: components["schemas"]["MethodCalibrationStandard"][];
    };
    MethodCalibrationStandard: {
      rowId: string;
      response: null | string;
      excluded: boolean;
    };
    MethodCapability: {
      instrumentModel: string;
      instrumentTier: string;
      methodType: string;
      preProcess: string[];
      postProcess: string[];
      maxSteps: number;
    };
    MethodCheckTargetInstrumentHttpDto: {
      instrumentId: null | string;
      displayName: null | string;
      model: null | string;
      protocolModel: null | string;
      serialNumber: null | string;
      isEnabled: boolean;
      isVerified: boolean;
      instrumentLinkState: string;
      instrumentState: string;
      canAcceptNewWork: boolean;
    };
    MethodCompatibilityIssueHttpDto: {
      code: string;
      message: string;
      field?: null | string;
    };
    MethodConfiguration: components["schemas"]["MethodConfigurationScanMethodConfiguration"] | components["schemas"]["MethodConfigurationScanningQuantMethodConfiguration"] | components["schemas"]["MethodConfigurationWavelengthProgramMethodConfiguration"] | components["schemas"]["MethodConfigurationWavelengthQuantMethodConfiguration"] | components["schemas"]["MethodConfigurationTimeDriveMethodConfiguration"] | components["schemas"]["MethodConfigurationThermalDenaturationMethodConfiguration"];
    MethodConfigurationScanMethodConfiguration: {
      methodType: "Scan";
      acquisition?: null | components["schemas"]["MpWavelengthScanParameters"];
      referenceAcquisition?: null | components["schemas"]["ReferenceScanAcquisition"];
      cycles?: null | components["schemas"]["ScanCycleSettings"];
      schemaVersion: number;
      instrumentModel: string;
      sampleTemplate?: null | components["schemas"]["MethodSampleTemplate"];
      processing?: null | components["schemas"]["MethodProcessingConfiguration"];
      accessories?: null | components["schemas"]["MethodAccessories"];
      use100Baseline?: boolean;
      use0Baseline?: boolean;
      baselineCorrection?: null | components["schemas"]["MethodBaselineCorrectionSettings"];
      outputOptions?: null | components["schemas"]["MethodOutputOptionsSettings"];
      sop?: null | components["schemas"]["MethodSopSettings"];
    };
    MethodConfigurationScanningQuantMethodConfiguration: {
      methodType: "ScanningQuant";
      acquisition: components["schemas"]["ContinuousWavelengthSettings"];
      analyticalWavelengthNm: number;
      quant?: null | components["schemas"]["ScanningQuantSettings"];
      calibration?: null | components["schemas"]["MethodCalibrationSettings"];
      optics?: null | components["schemas"]["MethodOpticsSettings"];
      cycles?: null | components["schemas"]["ScanCycleSettings"];
      schemaVersion: number;
      instrumentModel: string;
      sampleTemplate?: null | components["schemas"]["MethodSampleTemplate"];
      processing?: null | components["schemas"]["MethodProcessingConfiguration"];
      accessories?: null | components["schemas"]["MethodAccessories"];
      use100Baseline?: boolean;
      use0Baseline?: boolean;
      baselineCorrection?: null | components["schemas"]["MethodBaselineCorrectionSettings"];
      outputOptions?: null | components["schemas"]["MethodOutputOptionsSettings"];
      sop?: null | components["schemas"]["MethodSopSettings"];
    };
    MethodConfigurationThermalDenaturationMethodConfiguration: {
      methodType: "ThermalDenaturation";
      wavelengthNm: number;
      ramp: components["schemas"]["MethodThermalRampStage"][];
      wavelengths?: null | components["schemas"]["MethodWavelength"][];
      optics?: null | components["schemas"]["MethodOpticsSettings"];
      schemaVersion: number;
      instrumentModel: string;
      sampleTemplate?: null | components["schemas"]["MethodSampleTemplate"];
      processing?: null | components["schemas"]["MethodProcessingConfiguration"];
      accessories?: null | components["schemas"]["MethodAccessories"];
      use100Baseline?: boolean;
      use0Baseline?: boolean;
      baselineCorrection?: null | components["schemas"]["MethodBaselineCorrectionSettings"];
      outputOptions?: null | components["schemas"]["MethodOutputOptionsSettings"];
      sop?: null | components["schemas"]["MethodSopSettings"];
    };
    MethodConfigurationTimeDriveMethodConfiguration: {
      methodType: "TimeDrive";
      wavelengthNm: number;
      durationSeconds: number;
      intervalSeconds: number;
      responseSeconds: number;
      durationDisplayUnit?: null | string;
      rate?: null | components["schemas"]["TimeDriveRateSettings"];
      optics?: null | components["schemas"]["MethodOpticsSettings"];
      schemaVersion: number;
      instrumentModel: string;
      sampleTemplate?: null | components["schemas"]["MethodSampleTemplate"];
      processing?: null | components["schemas"]["MethodProcessingConfiguration"];
      accessories?: null | components["schemas"]["MethodAccessories"];
      use100Baseline?: boolean;
      use0Baseline?: boolean;
      baselineCorrection?: null | components["schemas"]["MethodBaselineCorrectionSettings"];
      outputOptions?: null | components["schemas"]["MethodOutputOptionsSettings"];
      sop?: null | components["schemas"]["MethodSopSettings"];
    };
    MethodConfigurationWavelengthProgramMethodConfiguration: {
      methodType: "WavelengthProgram";
      wavelengths: components["schemas"]["MethodWavelength"][];
      optics?: null | components["schemas"]["MethodOpticsSettings"];
      cycles?: null | components["schemas"]["ScanCycleSettings"];
      schemaVersion: number;
      instrumentModel: string;
      sampleTemplate?: null | components["schemas"]["MethodSampleTemplate"];
      processing?: null | components["schemas"]["MethodProcessingConfiguration"];
      accessories?: null | components["schemas"]["MethodAccessories"];
      use100Baseline?: boolean;
      use0Baseline?: boolean;
      baselineCorrection?: null | components["schemas"]["MethodBaselineCorrectionSettings"];
      outputOptions?: null | components["schemas"]["MethodOutputOptionsSettings"];
      sop?: null | components["schemas"]["MethodSopSettings"];
    };
    MethodConfigurationWavelengthQuantMethodConfiguration: {
      methodType: "WavelengthQuant";
      wavelengths: components["schemas"]["MethodWavelength"][];
      analyticalWavelengthId: string;
      quant?: null | components["schemas"]["WavelengthQuantSettings"];
      calibration?: null | components["schemas"]["MethodCalibrationSettings"];
      optics?: null | components["schemas"]["MethodOpticsSettings"];
      cycles?: null | components["schemas"]["ScanCycleSettings"];
      schemaVersion: number;
      instrumentModel: string;
      sampleTemplate?: null | components["schemas"]["MethodSampleTemplate"];
      processing?: null | components["schemas"]["MethodProcessingConfiguration"];
      accessories?: null | components["schemas"]["MethodAccessories"];
      use100Baseline?: boolean;
      use0Baseline?: boolean;
      baselineCorrection?: null | components["schemas"]["MethodBaselineCorrectionSettings"];
      outputOptions?: null | components["schemas"]["MethodOutputOptionsSettings"];
      sop?: null | components["schemas"]["MethodSopSettings"];
    };
    MethodDilutionInputs: {
      aliquotVolumeMl: null | string;
      finalVolumeMl: null | string;
    };
    MethodDissolvedSolidInputs: {
      weightMg: null | string;
      preparationVolumeMl: null | string;
      dilution?: null | components["schemas"]["MethodDilutionInputs"];
    };
    MethodDraftConflict: {
      code: string;
      currentDraftVersion: number;
      currentDraft: components["schemas"]["WavelengthScanMethodDetail"];
    };
    MethodDraftOrigin: {
      operation: string;
      sourceMethodId: string;
      sourceDraftVersion: number;
    };
    MethodEquationCondition: {
      targetVariable: null | string;
      operator: string;
      value1: null | string;
      value2: null | string;
      trueAction: components["schemas"]["MethodEquationConditionAction"];
      falseAction: components["schemas"]["MethodEquationConditionAction"];
    };
    MethodEquationConditionAction: {
      actionType: string;
      extra?: null | string;
      applyToRow?: boolean;
      fillColor?: null | string;
    };
    MethodEquationDecimalSetting: {
      mode: string;
      significantFigure: number;
      decimalPlace: number;
    };
    MethodEquationDefinition: {
      kind: string;
      text: string;
      operands: components["schemas"]["MethodEquationOperand"][];
      equationResult?: null | components["schemas"]["MethodEquationResultColumn"];
      condition?: null | components["schemas"]["MethodEquationCondition"];
    };
    MethodEquationOperand: {
      name: string;
      shape: string;
      scope: string;
      unit?: null | string;
      isResult?: boolean;
    };
    MethodEquationResultColumn: {
      columnName: string;
      unit?: null | string;
      color?: null | string;
      decimalSetting?: null | components["schemas"]["MethodEquationDecimalSetting"];
    };
    MethodFolderDeleteImpact: {
      folderIds: string[];
      methodIds: string[];
    };
    MethodFolderPermissions: {
      canDelete: boolean;
    };
    MethodFolderSummary: {
      folderId: string;
      parentFolderId: null | string;
      name: string;
      libraryVersion: number;
    };
    MethodLibraryFolderCount: {
      folderId: null | string;
      methodCount: number;
      favoriteCount: number;
    };
    MethodLibraryItem: {
      method: components["schemas"]["WavelengthScanMethodSummary"];
      instrumentModel: null | string;
      isFavorite: boolean;
    };
    MethodLibraryPage: {
      items: components["schemas"]["MethodLibraryItem"][];
      totalCount: number;
      canFavorite: boolean;
      folderCounts: components["schemas"]["MethodLibraryFolderCount"][];
      canArchive?: boolean;
    };
    MethodLibraryVersionConflict: {
      code: string;
      message: string;
      currentLibraryVersion?: null | number;
      currentFolder?: null | components["schemas"]["MethodFolderSummary"];
      currentMethod?: null | components["schemas"]["WavelengthScanMethodSummary"];
    };
    MethodLifecycleConflict: {
      code: string;
      message: string;
      currentMethodVersion?: null | number;
      currentDraftVersion?: null | number;
      currentLifecycleStatus?: null | string;
      currentMethod?: null | components["schemas"]["WavelengthScanMethodDetail"];
    };
    MethodLifecycleEvent: {
      eventId: string;
      methodId: string;
      action: string;
      fromStatus: string;
      toStatus: string;
      fromVersion: number;
      toVersion: number;
      draftVersion: number;
      revisionId: null | string;
      actorName: string;
      authMode: string;
      reason: string;
      requestId: null | string;
      createdAtUtc: string;
    };
    MethodLifecycleTransitionRequest: {
      action: string;
      expectedMethodVersion: number;
      expectedDraftVersion: number;
      reason: string;
      actorName?: null | string;
      requestId?: null | string;
    };
    MethodLifecycleTransitionResponse: {
      method: components["schemas"]["WavelengthScanMethodDetail"];
      event: components["schemas"]["MethodLifecycleEvent"];
    };
    MethodOpticsSettings: {
      measurementMode: string;
      slitBandwidthNm: number;
      uvLampEnabled: boolean;
      visibleLampEnabled: boolean;
      lampSwitchWavelengthNm?: null | number;
    };
    MethodOutputOptionsSettings: {
      reportTemplate: string;
      printFreq: string;
      saveToDb: boolean;
      precisionMode: string;
      decimalPlaces: number;
      sigFigs: number;
      linearInterpolation: boolean;
    };
    MethodPeltierSettings: {
      enabled: boolean;
      kind: string;
      targetTemperatureC?: null | number;
      description?: null | string;
      routine?: null | components["schemas"]["RoutinePeltierSettings"];
      ptck?: null | components["schemas"]["PtckPeltierSettings"];
    };
    MethodPreparationOverrides: {
      weightMg?: null | string;
      preparationVolumeMl?: null | string;
      aliquotVolumeMl?: null | string;
      finalVolumeMl?: null | string;
      substrateConcentration?: null | string;
      startingVolumeMl?: null | string;
      addedVolumeMl?: null | string;
    };
    MethodPreparedCalibrationEdit: {
      rowId: string;
      response: null | string;
      excluded: boolean;
    };
    MethodPreparedCalibrationModelEdits: {
      editCurveType: boolean;
      editForceZero: boolean;
      editStandardLevel: boolean;
      editFactor: boolean;
      editSlope: boolean;
      editIntercept: boolean;
    };
    MethodPreparedCalibrationSettingsEdits: {
      editType: boolean;
      editR2Limit: boolean;
      editStandardTolerance: boolean;
      editControlTolerance: boolean;
    };
    MethodPreparedQuantEdits: {
      editComponentName: boolean;
      editScanStart: boolean;
      editScanEnd: boolean;
      wavelengthIds: string[];
    };
    MethodPreparedScanSettingsEdits: {
      editInterval: boolean;
      editSpeed: boolean;
      editOrdinateMode: boolean;
      editSignalStart: boolean;
      editSignalEnd: boolean;
      editBaselineMode: boolean;
      editBasePoint1: boolean;
      editBasePoint2: boolean;
    };
    MethodPreparedWaveAnalysisEdits: {
      editBaselineMode: boolean;
      editBasePoint1: boolean;
      editBasePoint2: boolean;
      editOrdinateMode: boolean;
      editSignalEnd: boolean;
    };
    MethodPreparedWavelengthSettingsEdits: {
      editAnalyticalWavelengthId: boolean;
      analysis?: null | components["schemas"]["MethodPreparedWaveAnalysisEdits"];
    };
    MethodPreparedWorkingCopySettingsEdits: {
      calibration?: null | components["schemas"]["MethodPreparedCalibrationSettingsEdits"];
      scan?: null | components["schemas"]["MethodPreparedScanSettingsEdits"];
      wavelength?: null | components["schemas"]["MethodPreparedWavelengthSettingsEdits"];
    };
    MethodProcessingConfiguration: {
      preProcessChain: components["schemas"]["MethodProcessingStep"][];
      postProcessChain: components["schemas"]["MethodProcessingStep"][];
    };
    MethodProcessingPreviewRequest: {
      acquisitionId: string;
      steps: components["schemas"]["MethodProcessingStep"][];
      throughStepId?: null | string;
    };
    MethodProcessingPreviewResponse: {
      acquisitionId: string;
      artifactId: string;
      xUnit: string;
      yUnit: string;
      raw: components["schemas"]["SpectralPreviewPoint"][];
      output: null | components["schemas"]["SpectralPreviewPoint"][];
      rawOverlayCompatible: boolean;
      issue: null | components["schemas"]["SpectralPreviewIssue"];
      references: null | components["schemas"]["MethodProcessingReferenceEvidence"][];
      transformOutput: null | components["schemas"]["SpectralPreviewOutputInfo"];
      peakTable: null | components["schemas"]["SpectralPreviewPeakTable"];
    };
    MethodProcessingReferenceEvidence: {
      stepId: string;
      acquisitionId: string;
      artifactId: string;
      formatId: string;
      contentSha256: string;
      differenceFactor: null | number;
    };
    MethodProcessingRevision: {
      methodId: string;
      revision: string;
      firstSavedDraftVersion: number;
      firstSavedAtUtc: string;
      configuration: components["schemas"]["MethodProcessingConfiguration"];
    };
    MethodProcessingSource: {
      bindingMode: string;
      methodRevisionId: string;
      methodId: string;
      methodName: string;
      methodRevisionNumber: number;
      instrumentModel: string;
      methodType: string;
    };
    MethodProcessingStep: {
      id: string;
      type: string;
      enabled: boolean;
      dependsOn: string[];
      parameters: Record<string, string>;
      equation?: null | components["schemas"]["MethodEquationDefinition"];
      name?: null | string;
    };
    MethodPublicationSnapshot: {
      draftVersion: number;
      publishedAtUtc: string;
      sourceSemanticDigest: string;
      methodDescription: null | string;
      acquisitionType: string;
      configurationSchemaVersion: null | number;
      instrumentModel: null | string;
      capabilityVersion: null | string;
      validationVersion: null | string;
      publishedBy: null | string;
      publishedSlitPositionIndex?: null | number;
    };
    MethodPublishConflict: {
      code: string;
      currentDraftVersion?: null | number;
      currentDraft?: null | components["schemas"]["WavelengthScanMethodDetail"];
      message?: null | string;
    };
    MethodRevisionResourceReference: {
      purpose: string;
      resourceId: string;
      version: string;
      contentDigest: string;
    };
    MethodSampleAutoSampler: {
      position?: null | number;
      returnPosition?: null | string;
      probeDepthMmOverride?: null | string;
      fillSecondsOverride?: null | string;
      purgeSecondsOverride?: null | string;
      delaySecondsOverride?: null | string;
    };
    MethodSampleColumnDisplay: {
      columnId: string;
      hidden?: boolean;
      precisionMode?: null | string;
      digits?: null | number;
    };
    MethodSampleDefaultVolumes: {
      preparationVolumeMl?: null | number;
      aliquotVolumeMl?: null | number;
      finalVolumeMl?: null | number;
      startingVolumeMl?: null | number;
      addedVolumeMl?: null | number;
    };
    MethodSampleSipper: {
      fillSecondsOverride?: null | string;
      purgeSecondsOverride?: null | string;
      delaySecondsOverride?: null | string;
    };
    MethodSampleTableDisplay: {
      columns: components["schemas"]["MethodSampleColumnDisplay"][];
    };
    MethodSampleTableFormatSettings: {
      autoId?: null | boolean;
      sampleIdPrefix?: null | string;
      designMode?: null | string;
      sequenceOrder?: null | string;
      controlAtStart?: null | boolean;
      controlEveryRows?: null | number;
      controlAtEnd?: null | boolean;
      defaultVolumes?: null | components["schemas"]["MethodSampleDefaultVolumes"];
      requireComplete?: null | boolean;
    };
    MethodSampleTemplate: {
      rows: components["schemas"]["MethodSampleTemplateRow"][];
      columns: components["schemas"]["MethodSampleTemplateColumn"][];
      display?: null | components["schemas"]["MethodSampleTableDisplay"];
      preparationMode?: null | string;
      replicatesPerSample?: null | number;
      formatSettings?: null | components["schemas"]["MethodSampleTableFormatSettings"];
    };
    MethodSampleTemplateColumn: {
      id: string;
      name: string;
      kind: string;
      fieldType: string;
      unit: null | string;
      required: boolean;
      choices: string[];
      dataProtection?: boolean;
    };
    MethodSampleTemplateRow: {
      id: string;
      groupId: null | string;
      sampleId: string;
      type: string;
      description: null | string;
      comments: null | string;
      concentration: null | string;
      factor: null | string;
      values: Record<string, null | string>;
      cell?: null | number;
      targetTemperatureCOverride?: null | string;
      autoSampler?: null | components["schemas"]["MethodSampleAutoSampler"];
      sipper?: null | components["schemas"]["MethodSampleSipper"];
      dissolvedSolid?: null | components["schemas"]["MethodDissolvedSolidInputs"];
      preparationOverrides?: null | components["schemas"]["MethodPreparationOverrides"];
    };
    MethodScanPreview: {
      startWavelengthNm: number;
      endWavelengthNm: number;
      scanSeconds: number;
      totalSeconds: null | number;
      totalIsLowerBound: boolean;
      pointsPerScan: number;
      lampSwitchWavelengthNm: null | number;
    };
    MethodSipperSettings: {
      enabled: boolean;
      flush?: null | boolean;
      promptBeforeFlushing?: null | boolean;
      fillSeconds?: null | number;
      purgeSeconds?: null | number;
      delaySeconds?: null | number;
      pumpSpeedRpm?: null | number;
      description?: null | string;
    };
    MethodSopSettings: {
      title?: null | string;
      content?: null | string;
    };
    MethodStirrerSettings: {
      enabled: boolean;
      speed?: null | string;
      description?: null | string;
    };
    MethodThermalRampDecimalText: {
      id: string;
      targetTemperatureC: string;
      rampRateCPerMin: string;
      holdSeconds?: null | string;
      startTemperatureC?: null | string;
      intervalTemperatureC?: null | string;
      toleranceTemperatureC?: null | string;
      waitSeconds?: null | string;
    };
    MethodThermalRampStage: {
      id: string;
      targetTemperatureC: number;
      rampRateCPerMin: number;
      holdSeconds: null | number;
      startTemperatureC?: null | number;
      intervalTemperatureC?: null | number;
      toleranceTemperatureC?: null | number;
      waitSeconds?: null | number;
      cycles?: null | number;
    };
    MethodTimeDriveDecimalText: {
      field: string;
      text: string;
    };
    MethodValidationError: {
      code: string;
      issues: components["schemas"]["MethodValidationIssue"][];
    };
    MethodValidationIssue: {
      field: string;
      code: string;
      message: string;
      severity: string;
    };
    MethodValidationResult: {
      isValid: boolean;
      expectedPointCount: null | number;
      effectiveLampSwitchWavelengthNm: null | number;
      issues: components["schemas"]["MethodValidationIssue"][];
      scanPreview?: null | components["schemas"]["MethodScanPreview"];
      calibrationPreview?: null | components["schemas"]["MethodCalibrationPreview"];
      effectiveSampleConcentrations?: null | Record<string, string>;
    };
    MethodVersionTarget: {
      methodId: string;
      expectedLibraryVersion: number;
    };
    MethodWavelength: {
      id: string;
      wavelengthNm: number;
    };
    MethodWavelengthDecimalText: {
      id: string;
      text: string;
    };
    MoveMethodFolderRequest: {
      parentFolderId: null | string;
      expectedLibraryVersion: number;
    };
    MoveMethodRequest: {
      folderId: null | string;
      expectedLibraryVersion: number;
    };
    MoveMethodsRequest: {
      targets: components["schemas"]["MethodVersionTarget"][];
      folderId: null | string;
    };
    MpWavelengthScanParameters: {
      startWavelengthNm: number;
      endWavelengthNm: number;
      intervalNm: number;
      scanSpeedCode: number;
      measurementMode: string;
      slitBandwidthNm: number;
      uvLampEnabled: boolean;
      visibleLampEnabled: boolean;
      lampSwitchWavelengthNm: null | number;
    };
    OpticalVerificationEvidence: {
      stage: string;
      blockingReason: null | string;
      slitApplied: boolean;
      verifiedSlitPositionIndex: null | number;
      verifiedSlitBandwidthNm: null | number;
      lampsApplied: boolean;
      verifiedUvLampEnabled: null | boolean;
      verifiedVisibleLampEnabled: null | boolean;
      lampSwitchApplied: boolean;
      verifiedLampSwitchWavelengthNm: null | number;
      speedApplied: boolean;
      verifiedScanSpeedCode: null | number;
      readinessVerified: boolean;
      baselineOrReferenceVerified: boolean;
      unverifiedFields: string[];
      observedAtUtc: null | string;
    };
    PassiveScanMethodSnapshot: {
      startWavelengthNm: number;
      endWavelengthNm: number;
      intervalNm: number;
      scanSpeedCode: number;
      expectedPointCount: number;
      actionType: string;
      actionVersion: number;
      semanticDigest: string;
      sourceKind?: string;
      methodId?: null | string;
      methodCode?: null | string;
      methodName?: null | string;
      methodRevisionId?: null | string;
      methodRevisionNumber?: null | number;
      scanSpeedNmPerMin?: null | number;
      measurementMode?: string;
      resultUnit?: string;
      slitBandwidthNm?: null | number;
      slitPositionIndex?: null | number;
      uvLampEnabled?: null | boolean;
      visibleLampEnabled?: null | boolean;
      lampSwitchWavelengthNm?: null | number;
      effectiveLampSwitchWavelengthNm?: null | number;
      methodPublication?: null | components["schemas"]["MethodPublicationSnapshot"];
    };
    PeltierDecimalText: {
      targetTemperatureC?: null | string;
      ptck?: null | components["schemas"]["PtckDecimalText"];
    };
    PendingConfirmationOperationHttpDto: {
      operationId: string;
      deviceCommandId: string;
      actionType: string;
      authorityEpoch: number;
      hostGeneration: number;
      connectionGeneration: number;
      state: string;
      statusDetail: null | string;
      updatedAtUtc: string;
      acquisitionId?: null | string;
      sampleLabel?: null | string;
      coverageState?: null | string;
      receivedPointCount?: null | number;
      expectedPointCount?: null | number;
    };
    ProblemDetails: {
      type?: null | string;
      title?: null | string;
      status?: null | number;
      detail?: null | string;
      instance?: null | string;
    };
    ProcessingConfigSnapshot: {
      configId: string;
      formulaRevision: string;
      numericPolicy: string;
      referencePathLengthMm: null | number;
      steps: components["schemas"]["ExpressionStepSnapshot"][];
      formatVersion?: null | number;
      spectrum?: null | components["schemas"]["CalculationSpectrumDeclaration"];
      sampleFields?: null | components["schemas"]["CalculationSampleField"][];
      methodSource?: null | components["schemas"]["MethodProcessingSource"];
    };
    PtckCorrectionDecimalText: {
      startC?: null | string;
      endC?: null | string;
      intervalC?: null | string;
      errorRangeC?: null | string;
      rateCPerMin?: null | string;
      holdMinutes?: null | string;
      waitMinutes?: null | string;
    };
    PtckDecimalText: {
      errorRangeC?: null | string;
      correction?: null | components["schemas"]["PtckCorrectionDecimalText"];
    };
    PtckPeltierSettings: {
      errorRangeC?: null | number;
      monitor?: null | string;
      displayBlock?: boolean;
      displayProbe1?: boolean;
      displayProbe2?: boolean;
      predicted?: boolean;
      correction?: null | components["schemas"]["PtckTemperatureCorrection"];
    };
    PtckTemperatureCorrection: {
      startC?: null | number;
      endC?: null | number;
      intervalC?: null | number;
      errorRangeC?: null | number;
      probe?: null | string;
      precise?: boolean;
      rateCPerMin?: null | number;
      holdMinutes?: null | number;
      waitMinutes?: null | number;
    };
    PublishedProcessingConfigSummary: {
      configId: string;
      displayName: string;
      formulaRevision: string;
      outputUnit: string;
      referencePathLengthMm: number;
    };
    PublishWavelengthScanMethodRequest: {
      expectedDraftVersion: number;
      requestId: string;
      expectedLibraryVersion?: null | number;
    };
    PublishWorkflowRequest: {
      expectedVersion: number;
    };
    RebuildInstrumentSessionHttpRequest: {
      instrumentId?: null | string;
      reason?: null | string;
    };
    RebuildInstrumentSessionHttpResponse: {
      accepted: boolean;
      succeeded: boolean;
      connectionSessionId: null | string;
      connectionGeneration: number;
      instrumentLinkState: string;
      detail: null | string;
    };
    RecoveryConfirmationInfo: {
      confirmationId: string;
      operatorName: string;
      reason: string;
      confirmedAtUtc: string;
    };
    ReferenceAutoSamplerCapability: {
      models: components["schemas"]["ReferenceAutoSamplerModel"][];
      minProbeDepthMm: number;
      maxProbeDepthMm: number;
      minDurationSeconds: number;
      maxDurationSeconds: number;
    };
    ReferenceAutoSamplerModel: {
      model: string;
      trayPositions: number[];
    };
    ReferenceFluidicsCapability: {
      sipperAvailable: boolean;
      sipperPumpSpeed: null | components["schemas"]["ReferenceSipperPumpSpeed"];
      stirrerSpeeds: string[];
    };
    ReferenceScanAcquisition: {
      startWavelengthNm: number;
      endWavelengthNm: number;
      intervalNm: number;
      speedNmPerMin: number;
      measurementMode: string;
      slitBandwidthNm: number;
      uvLampEnabled: boolean;
      visibleLampEnabled: boolean;
      lampSwitchWavelengthNm: null | number;
    };
    ReferenceScanProfile: {
      targetModel: string;
      defaults: components["schemas"]["ReferenceScanAcquisition"];
      speeds: components["schemas"]["ReferenceScanSpeed"][];
      slits: number[];
      minLampSwitchWavelengthNm: number;
      maxLampSwitchWavelengthNm: number;
      linearCellChangerSlotCounts?: null | number[];
      referenceTemperature?: null | components["schemas"]["ReferenceTemperatureCapability"];
      referenceAutoSampler?: null | components["schemas"]["ReferenceAutoSamplerCapability"];
      referenceFluidics?: null | components["schemas"]["ReferenceFluidicsCapability"];
    };
    ReferenceScanSpeed: {
      speedNmPerMin: number;
      minIntervalNm: number;
      maxIntervalNm: number;
      intervalsNm?: null | number[];
    };
    ReferenceSipperPumpSpeed: {
      minRpm: number;
      maxRpm: number;
    };
    ReferenceTemperatureCapability: {
      controllerKind: string;
      linkedCellChangerSlotCounts: number[];
    };
    RegisteredInstrument: {
      instrumentId: string;
      displayName: null | string;
      model: null | string;
      serialNumber: null | string;
      host: null | string;
      port: null | number;
      isEnabled: boolean;
      deviceSource?: null | string;
      tier?: null | string;
      location?: null | string;
      notes?: null | string;
      verifiedAtUtc?: null | string;
      archivedAtUtc?: null | string;
      protocolModel?: null | string;
      canConnect?: boolean;
      hasConnectionDetails?: boolean;
    };
    RegisterInstrument: {
      displayName?: null | string;
      model?: null | string;
      serialNumber?: null | string;
      host?: null | string;
      port?: null | number;
      deviceSource?: null | string;
      tier?: null | string;
      location?: null | string;
      notes?: null | string;
      verificationId?: null | string;
    };
    RenameMethodFolderRequest: {
      name: null | string;
      expectedLibraryVersion: number;
    };
    RestoreMethodRequest: {
      expectedLibraryVersion: number;
      name: string;
      folderId: null | string;
    };
    RoutinePeltierSettings: {
      temperatureControl: boolean;
      externalProbe: boolean;
    };
    SampleRecord: {
      sampleId: string;
      name: string;
    };
    SaveMethodDraftRequest: {
      expectedDraftVersion: number;
      name: string;
      configuration: components["schemas"]["MethodConfiguration"];
      description?: null | string;
      wavelengthDecimalText?: null | components["schemas"]["MethodWavelengthDecimalText"][];
      timeDriveDecimalText?: null | components["schemas"]["MethodTimeDriveDecimalText"][];
      scanningQuantDecimalText?: null | components["schemas"]["ScanningQuantDecimalText"];
      thermalDecimalText?: null | components["schemas"]["ThermalDecimalText"];
      sipperDecimalText?: null | components["schemas"]["SipperDecimalText"];
      autoSamplerDecimalText?: null | components["schemas"]["AutoSamplerDecimalText"];
      peltierDecimalText?: null | components["schemas"]["PeltierDecimalText"];
      expectedLibraryVersion?: null | number;
    };
    SaveWorkflowDraft: {
      expectedVersion: number;
      definition: components["schemas"]["WorkflowDefinition"];
      positions: Record<string, components["schemas"]["WorkflowPosition"]>;
    };
    ScalarBinding: {
      name: string;
      source: string;
      unit: string;
      wavelengthNm?: null | number;
    };
    ScanCycleSettings: {
      count: number;
      mode: string;
      interval?: null | number;
      unit?: null | string;
    };
    ScanningQuantDecimalText: {
      startWavelengthNm: string;
      endWavelengthNm: string;
      intervalNm: string;
      speedNmPerMin: string;
      analyticalWavelengthNm: string;
    };
    ScanningQuantSettings: {
      componentName: string;
      concentrationUnit: string;
      ordinateMode: string;
      signalStartNm: string;
      signalEndNm: null | string;
      baselineMode: string;
      basePoint1Nm: null | string;
      basePoint2Nm: null | string;
    };
    ScanRevisionPublication: {
      configuration: components["schemas"]["MethodConfiguration"];
      scanSpeedNmPerMin: number;
      resultUnit: string;
      capabilityVersion: string;
      validationVersion: string;
      processingAlgorithmVersion: null | string;
      resourceReferences: components["schemas"]["MethodRevisionResourceReference"][];
      publishedBy: null | string;
      slitPositionIndex?: null | number;
      processingRevision?: null | string;
    };
    ScanTargetResponse: {
      target: null | components["schemas"]["WorkflowScanTarget"];
    };
    SelectInstrumentHttpRequest: {
      instrumentId?: null | string;
    };
    ServerPermitHttpResponse: {
      canAcceptNewWork: boolean;
      persistenceConfigured: boolean;
      gateState: string;
      gateReason: null | string;
      isStartupReconciled: boolean;
      isCommunicationHealthy: boolean;
      requiresOperatorConfirmation: boolean;
      hasUnknownOperation: boolean;
      authorityEpoch: number;
      runtimeVersion: null | number;
      activeOperationId: null | string;
      canSubmitConfirmation: boolean;
      pendingConfirmationOperations: components["schemas"]["PendingConfirmationOperationHttpDto"][];
      latestConfirmation: null | components["schemas"]["LatestConfirmationHttpDto"];
    };
    SetMethodFavoriteRequest: {
      isFavorite: boolean;
    };
    SipperDecimalText: {
      fillSeconds?: null | string;
      purgeSeconds?: null | string;
      delaySeconds?: null | string;
      pumpSpeedRpm?: null | string;
    };
    SpectralPreviewIssue: {
      code: string;
      message: string;
      stepId?: null | string;
    };
    SpectralPreviewOutputInfo: {
      xUnit: string;
      yUnit: string;
      derivedGrid: boolean;
      derivedSignal: boolean;
    };
    SpectralPreviewPeakRow: {
      x: number;
      y: number;
      kind: string;
      position: string;
    };
    SpectralPreviewPeakTable: {
      stepId: string;
      basis: components["schemas"]["SpectralPreviewOutputInfo"];
      rows: components["schemas"]["SpectralPreviewPeakRow"][];
      canHighlight: boolean;
      xDecimals: number;
      yDecimals: number;
      xSignificantFigures?: null | number;
      ySignificantFigures?: null | number;
    };
    SpectralPreviewPoint: {
      x: number;
      y: null | number;
    };
    SpectrumChunkStagedHubEvent: {
      acquisitionId: string;
      startIndex: number;
      points: components["schemas"]["SpectrumPointJsonDto"][];
      totalReceivedPoints: number;
      yUnit?: null | string;
    };
    SpectrumCoverageState: "None" | "Partial" | "Full";
    SpectrumPointJsonDto: {
      wavelengthNm: number;
      signalValue: null | number;
    };
    StartAcquisitionHttpRequest: {
      idempotencyKey?: null | string;
      instrumentId?: null | string;
      startWavelengthNm: number;
      endWavelengthNm: number;
      intervalNm: number;
      scanSpeedCode?: null | number;
      sampleLabel?: null | string;
      methodRevisionId?: null | string;
    };
    StartWorkflowRunRequest: {
      sampleId: string;
      revisionId: string;
    };
    StopAcquisitionHttpRequest: {
      reason?: null | string;
    };
    StopAcquisitionHttpResponse: {
      status: string;
      detail: null | string;
      acquisition: null | components["schemas"]["AcquisitionRecord"];
    };
    SystemStatusChangedHubEvent: {
      instrumentId: string;
      gateState: string;
      reason: null | string;
      timestampUtc: string;
    };
    SystemStatusHttpResponse: {
      instrumentId: string;
      canAcceptNewWork: boolean;
      serverPermit: components["schemas"]["ServerPermitHttpResponse"];
      deviceHostReadiness: components["schemas"]["DeviceHostReadinessHttpResponse"];
      instrumentSelection?: null | components["schemas"]["WorkstationInstrumentSelection"];
      currentInstrument?: null | components["schemas"]["CurrentInstrumentHttpResponse"];
      telemetry?: null | components["schemas"]["InstrumentTelemetryDto"];
    };
    ThermalDecimalText: {
      wavelengthNm: string;
      ramp: components["schemas"]["MethodThermalRampDecimalText"][];
      wavelengths?: null | components["schemas"]["MethodWavelengthDecimalText"][];
    };
    TimeDriveRateSettings: {
      mode: string;
      startSeconds?: null | number;
      endSeconds?: null | number;
      endpointSeconds?: null | number;
      baselineStartSeconds?: null | number;
      baselineEndSeconds?: null | number;
      enzymeFactor?: null | number;
      substrateMolarMass?: null | number;
      substratePathLengthCm?: null | number;
      substrateExtinction?: null | number;
      useBaseline?: boolean;
      calculateEnzyme?: boolean;
      calculateSubstrate?: boolean;
      endpointMode?: null | string;
      enzymeName?: null | string;
      enzymeUnit?: null | string;
      substrateName?: null | string;
      substrateUnit?: null | string;
    };
    UpdateInstrument: {
      displayName?: null | string;
      host?: null | string;
      port?: null | number;
      isEnabled?: null | boolean;
      deviceSource?: null | string;
      tier?: null | string;
      location?: null | string;
      notes?: null | string;
      verificationId?: null | string;
    };
    ValidateMethodDraftRequest: {
      name: string;
      configuration: components["schemas"]["MethodConfiguration"];
      description?: null | string;
      wavelengthDecimalText?: null | components["schemas"]["MethodWavelengthDecimalText"][];
      timeDriveDecimalText?: null | components["schemas"]["MethodTimeDriveDecimalText"][];
      scanningQuantDecimalText?: null | components["schemas"]["ScanningQuantDecimalText"];
      thermalDecimalText?: null | components["schemas"]["ThermalDecimalText"];
      sipperDecimalText?: null | components["schemas"]["SipperDecimalText"];
      autoSamplerDecimalText?: null | components["schemas"]["AutoSamplerDecimalText"];
      peltierDecimalText?: null | components["schemas"]["PeltierDecimalText"];
    };
    WavelengthQuantSettings: {
      componentName: string;
      concentrationUnit: string;
      ordinateMode: string;
      baselineMode: string;
      signalEndWavelengthId: null | string;
      basePoint1WavelengthId: null | string;
      basePoint2WavelengthId: null | string;
    };
    WavelengthScanMethodDetail: {
      methodId: string;
      methodCode: string;
      name: string;
      description: null | string;
      acquisitionType: null | string;
      draftVersion: number;
      configuration: components["schemas"]["MethodConfiguration"];
      effectiveLampSwitchWavelengthNm: null | number;
      hasUnpublishedChanges: boolean;
      latestPublishedRevision: null | components["schemas"]["WavelengthScanMethodRevisionSummary"];
      revisions: components["schemas"]["WavelengthScanMethodRevisionSummary"][];
      createdAtUtc: string;
      updatedAtUtc: string;
      methodType?: string;
      folderId?: null | string;
      updatedBy?: null | string;
      processingRevision?: null | string;
      origin?: null | components["schemas"]["MethodDraftOrigin"];
      archivedAtUtc?: null | string;
      wavelengthDecimalText?: null | components["schemas"]["MethodWavelengthDecimalText"][];
      libraryVersion?: null | number;
      timeDriveDecimalText?: null | components["schemas"]["MethodTimeDriveDecimalText"][];
      scanningQuantDecimalText?: null | components["schemas"]["ScanningQuantDecimalText"];
      thermalDecimalText?: null | components["schemas"]["ThermalDecimalText"];
      sipperDecimalText?: null | components["schemas"]["SipperDecimalText"];
      autoSamplerDecimalText?: null | components["schemas"]["AutoSamplerDecimalText"];
      peltierDecimalText?: null | components["schemas"]["PeltierDecimalText"];
      lifecycleStatus?: null | string;
      methodVersion?: null | number;
    };
    WavelengthScanMethodRevision: {
      revisionId: string;
      methodId: string;
      methodCode: string;
      methodName: string;
      methodDescription: null | string;
      acquisitionType: null | string;
      revisionNumber: number;
      draftVersion: number;
      parameters: null | components["schemas"]["MpWavelengthScanParameters"];
      effectiveLampSwitchWavelengthNm: null | number;
      expectedPointCount: null | number;
      scanSpeedNmPerMin: null | number;
      resultUnit: null | string;
      semanticDigest: string;
      publishedAtUtc: string;
      methodType?: string;
      publication?: null | components["schemas"]["ScanRevisionPublication"];
      configuration?: null | components["schemas"]["MethodConfiguration"];
      baseRevisionId?: null | string;
    };
    WavelengthScanMethodRevisionSummary: {
      revisionId: string;
      methodId: string;
      methodCode: string;
      methodName: string;
      acquisitionType: null | string;
      revisionNumber: number;
      draftVersion: number;
      parameters: null | components["schemas"]["MpWavelengthScanParameters"];
      effectiveLampSwitchWavelengthNm: null | number;
      expectedPointCount: null | number;
      scanSpeedNmPerMin: null | number;
      resultUnit: null | string;
      publishedAtUtc: string;
      methodType?: string;
      isArchived?: boolean;
      baseRevisionId?: null | string;
    };
    WavelengthScanMethodSummary: {
      methodId: string;
      methodCode: string;
      name: string;
      description: null | string;
      acquisitionType: null | string;
      draftVersion: number;
      latestPublishedRevisionNumber: null | number;
      latestPublishedRevisionId: null | string;
      latestPublishedAtUtc: null | string;
      hasUnpublishedChanges: boolean;
      updatedAtUtc: string;
      methodType?: string;
      folderId?: null | string;
      updatedBy?: null | string;
      libraryVersion?: number;
      lifecycleStatus?: string;
      methodVersion?: number;
    };
    WorkflowBinding: {
      from: components["schemas"]["WorkflowPortReference"];
      to: components["schemas"]["WorkflowPortReference"];
    };
    WorkflowCalculationExecution: {
      nodeId: string;
      nodeTitle: string;
      configId: string;
      pathLengthMm: null | number;
      sourceNodeId: string;
      calculationId: null | string;
      status: string;
      failureCode?: null | string;
      reason?: null | string;
    };
    WorkflowCalculationOrigin: {
      runId: string;
      calculationNodeId: string;
      acquisitionId: string;
      operationId: string;
      pointCount: number;
      instrumentId: string;
    };
    WorkflowConfirmedSampleInput: {
      rowId: string;
      inputRevisionId: string;
      fields: components["schemas"]["WorkflowSampleValue"][];
    };
    WorkflowDefinition: {
      schemaVersion: number;
      definitionId: string;
      title: string;
      nodes: components["schemas"]["WorkflowNode"][];
      edges: components["schemas"]["WorkflowEdge"][];
      bindings: components["schemas"]["WorkflowBinding"][];
    };
    WorkflowDefinitionError: {
      code: string;
      issues: components["schemas"]["WorkflowIssue"][];
    };
    WorkflowDraft: {
      version: number;
      definition: components["schemas"]["WorkflowDefinition"];
      positions: Record<string, components["schemas"]["WorkflowPosition"]>;
      latestRevision: null | components["schemas"]["WorkflowRevisionSummary"];
    };
    WorkflowDraftConflict: {
      code: string;
      currentVersion: number;
    };
    WorkflowDraftMethodReference: {
      definitionId: string;
      version: number;
    };
    WorkflowEdge: {
      id: string;
      source: string;
      target: string;
    };
    WorkflowEquation: {
      name: string;
      expression: string;
      registerResult: boolean;
      unit?: null | string;
    };
    WorkflowExecutionFormulaTrace: {
      status: string;
      actualInputs?: components["schemas"]["FormulaTraceActualInput"][];
      executedVersions?: components["schemas"]["FormulaTraceVersion"][];
      nodeId: string;
      spectrum: components["schemas"]["FormulaTraceSpectrum"];
      sampleFields: components["schemas"]["FormulaTraceSampleField"][];
      steps: components["schemas"]["FormulaTraceEquation"][];
      formulaRevision: string;
      formatVersion: number;
      numericPolicy: string;
      frozenVersion: components["schemas"]["FormulaTraceVersion"];
      methodBinding: null | components["schemas"]["WorkflowProcessingMethodBinding"];
    };
    WorkflowExecutionPlan: {
      title: string;
      steps: components["schemas"]["WorkflowPlanStep"][];
      bindings: components["schemas"]["WorkflowBinding"][];
      formatVersion: number;
      sampleFields: components["schemas"]["WorkflowNumericVariable"][];
    };
    WorkflowFormula: {
      numericVariables: components["schemas"]["WorkflowNumericVariable"][];
      steps: components["schemas"]["WorkflowEquation"][];
      spectrumName?: string;
    };
    WorkflowFormulaTrace: {
      nodeId: string;
      spectrum: components["schemas"]["FormulaTraceSpectrum"];
      sampleFields: components["schemas"]["FormulaTraceSampleField"][];
      steps: components["schemas"]["FormulaTraceEquation"][];
      formulaRevision: string;
      formatVersion: number;
      numericPolicy: string;
      frozenVersion: components["schemas"]["FormulaTraceVersion"];
      methodBinding: null | components["schemas"]["WorkflowProcessingMethodBinding"];
    };
    WorkflowFunctionVersion: {
      name: string;
      arity: number;
      version: string;
    };
    WorkflowIssue: {
      code: string;
      message: string;
      nodeId?: null | string;
      edgeId?: null | string;
      binding?: null | components["schemas"]["WorkflowBinding"];
      stepNumber?: null | number;
      variableRow?: null | number;
      field?: null | string;
      start?: null | number;
      length?: null | number;
    };
    WorkflowManualConfirmation: {
      instruction: string;
      role?: string;
    };
    WorkflowMethodReferences: {
      publishedWorkflowRevisionIds: string[];
      drafts: components["schemas"]["WorkflowDraftMethodReference"][];
    };
    WorkflowNode: {
      id: string;
      title: string;
      typeId: string;
      typeVersion: string;
      config: components["schemas"]["WorkflowFormula"] | Record<string, unknown>;
    };
    WorkflowNumericVariable: {
      name: string;
      type: string;
      unit?: null | string;
    };
    WorkflowPlanStep: {
      id: string;
      title: string;
      typeId: string;
      typeVersion: string;
      manualConfirmation?: null | components["schemas"]["WorkflowManualConfirmation"];
      scan?: null | components["schemas"]["WorkflowScan"];
      processing?: null | components["schemas"]["WorkflowProcessing"];
    };
    WorkflowPortReference: {
      nodeId: string;
      portId: string;
    };
    WorkflowPosition: {
      x: number;
      y: number;
    };
    WorkflowPreparationReceipt: {
      runId: string;
      waitId: string;
      responseKey: string;
      operatorName: string;
      confirmedAtUtc: string;
      nextNodeId: string;
      sampleInput?: null | components["schemas"]["WorkflowConfirmedSampleInput"];
    };
    WorkflowPreparationWait: {
      waitId: string;
      instruction: string;
      receipt?: null | components["schemas"]["WorkflowPreparationReceipt"];
    };
    WorkflowProcessing: {
      configId: string;
      displayName: string;
      formulaRevision: string;
      outputUnit: null | string;
      pathlengthMm?: null | number;
      processingConfigSnapshot?: null | components["schemas"]["WorkflowProcessingConfigSnapshot"];
    };
    WorkflowProcessingConfigSnapshot: {
      formatVersion: number;
      configId: string;
      formulaRevision: string;
      spectrum: components["schemas"]["WorkflowSpectrumDeclaration"];
      sampleFields: components["schemas"]["WorkflowNumericVariable"][];
      steps: components["schemas"]["WorkflowEquation"][];
      numericPolicy: string;
      processorId: string;
      processorVersion: string;
      parserVersion: string;
      expressionSemanticsVersion: string;
      functions: components["schemas"]["WorkflowFunctionVersion"][];
      methodBinding?: null | components["schemas"]["WorkflowProcessingMethodBinding"];
    };
    WorkflowProcessingMethodBinding: {
      bindingMode: string;
      methodRevisionId: string;
      methodId: string;
      methodName: string;
      methodRevisionNumber: number;
      instrumentModel: string;
      methodType: string;
    };
    WorkflowRegisteredAcquisition: {
      scanNodeId: string;
      scanNodeTitle: string;
      acquisitionId: string;
      requestId: string;
      operationId: null | string;
      instrumentId: string;
      artifactId: null | string;
      receivedPointCount: number;
      expectedPointCount: number;
      methodSnapshot: components["schemas"]["PassiveScanMethodSnapshot"];
    };
    WorkflowRegisteredConfirmation: {
      nodeId: string;
      nodeTitle: string;
      role: string;
      instruction: string;
      waitId: string;
      responseKey: string;
      operatorName: string;
      confirmedAtUtc: string;
      nextNodeId: string;
    };
    WorkflowRegisteredResult: {
      calculationNodeId: string;
      calculationNodeTitle: string;
      calculationId: string;
      input: components["schemas"]["CalculationInput"];
      config: components["schemas"]["ProcessingConfigSnapshot"];
      result: components["schemas"]["CalculationResult"];
      resultManifest: components["schemas"]["CalculationResultManifest"];
      provenance: null | components["schemas"]["CalculationProvenance"];
      stepNumber?: null | number;
      variableName?: null | string;
    };
    WorkflowRegisteredStep: {
      calculationId: string;
      calculationNodeId: string;
      stepNumber: number;
      variableName: string;
    };
    WorkflowRegistrationExecution: {
      nodeId: string;
      registeredAtUtc: string;
      calculationIds: string[];
      steps?: null | components["schemas"]["WorkflowRegisteredStep"][];
    };
    WorkflowRegistrationRecord: {
      runId: string;
      sample: components["schemas"]["WorkflowSampleSnapshot"];
      revision: components["schemas"]["WorkflowRevisionSummary"];
      workflowTitle: string;
      registrationNodeId: string;
      registeredAtUtc: string;
      acquisitions: components["schemas"]["WorkflowRegisteredAcquisition"][];
      results: components["schemas"]["WorkflowRegisteredResult"][];
      confirmations: components["schemas"]["WorkflowRegisteredConfirmation"][];
    };
    WorkflowResultExecution: {
      calculationId: null | string;
      failureCode?: null | string;
      reason?: null | string;
    };
    WorkflowRevision: {
      revisionId: string;
      definitionId: string;
      revisionNumber: number;
      draftVersion: number;
      publishedAtUtc: string;
      plan: components["schemas"]["WorkflowExecutionPlan"];
      publishedBy?: null | string;
    };
    WorkflowRevisionSummary: {
      revisionId: string;
      definitionId: string;
      revisionNumber: number;
      draftVersion: number;
      publishedAtUtc: string;
      publishedBy?: null | string;
    };
    WorkflowRun: {
      runId: string;
      sample: components["schemas"]["WorkflowSampleSnapshot"];
      revision: components["schemas"]["WorkflowRevisionSummary"];
      workflowTitle: string;
      status: components["schemas"]["WorkflowRunStatus"];
      currentStep: components["schemas"]["WorkflowPlanStep"];
      preparation: null | components["schemas"]["WorkflowPreparationWait"];
      startedAtUtc: string;
      scan?: null | components["schemas"]["WorkflowScanExecution"];
      result?: null | components["schemas"]["WorkflowResultExecution"];
      currentWait?: null | components["schemas"]["WorkflowRunWait"];
      waits?: null | components["schemas"]["WorkflowRunWait"][];
      scans?: null | components["schemas"]["WorkflowScanExecution"][];
      calculations?: null | components["schemas"]["WorkflowCalculationExecution"][];
      registration?: null | components["schemas"]["WorkflowRegistrationExecution"];
    };
    WorkflowRunStatus: "WaitingForPreparation" | "WaitingForReview" | "PendingScan" | "ScanNeedsAttention" | "PendingCalculation" | "CalculationNeedsAttention" | "PendingRegistration" | "Completed";
    WorkflowRunSummary: {
      runId: string;
      sample: components["schemas"]["WorkflowSampleSnapshot"];
      revisionNumber: number;
      status: components["schemas"]["WorkflowRunStatus"];
      startedAtUtc: string;
    };
    WorkflowRunWait: {
      waitId: string;
      nodeId: string;
      nodeTitle: string;
      role: string;
      instruction: string;
      receipt?: null | components["schemas"]["WorkflowPreparationReceipt"];
      sampleRow?: null | components["schemas"]["WorkflowSampleRow"];
    };
    WorkflowSampleInputSubmission: {
      rowId: string;
      fields: components["schemas"]["WorkflowSampleValue"][];
    };
    WorkflowSampleRow: {
      analysisScopeId: string;
      rowId: string;
      fields: components["schemas"]["WorkflowNumericVariable"][];
    };
    WorkflowSampleSnapshot: {
      sampleId: string;
      name: string;
    };
    WorkflowSampleValue: {
      name: string;
      unit: null | string;
      value: number;
    };
    WorkflowScan: {
      methodRevisionId: string;
      methodId: string;
      methodCode: string;
      methodName: string;
      methodRevisionNumber: number;
      startNm: number;
      endNm: number;
      intervalNm: number;
      speedCode: number;
      measurementMode: string;
      resultUnit: string;
      expectedPointCount: number;
    };
    WorkflowScanEvidence: {
      acquisitionId: string;
      requestId: string;
      operationId: null | string;
      acquisitionState: string;
      coverageState: string;
      receivedPointCount: number;
      expectedPointCount: number;
      artifactId: null | string;
    };
    WorkflowScanExecution: {
      idempotencyKey: string;
      target: components["schemas"]["WorkflowScanTarget"];
      parameters: components["schemas"]["WorkflowScan"];
      phase: components["schemas"]["WorkflowScanPhase"];
      claimedAtUtc: string;
      evidence?: null | components["schemas"]["WorkflowScanEvidence"];
      output?: null | components["schemas"]["WorkflowScanOutput"];
      failureCode?: null | string;
      reason?: null | string;
      nodeId?: string;
    };
    WorkflowScanOutput: {
      acquisitionId: string;
      artifactId: string;
    };
    WorkflowScanPhase: "Submitting" | "Acquiring" | "AwaitingArtifact" | "NeedsAttention" | "HandedOff";
    WorkflowScanTarget: {
      instrumentId: string;
      displayName: null | string;
      serialNumber: string;
      isSimulated: boolean;
    };
    WorkflowSpectrumDeclaration: {
      name: string;
      type: string;
      unit: string;
      source: components["schemas"]["WorkflowPortReference"];
    };
    WorkflowValidationResult: {
      issues: components["schemas"]["WorkflowIssue"][];
    };
    WorkstationInstrumentSelection: {
      activeInstrumentId: null | string;
      lastInstrumentId: null | string;
      defaultInstrumentId?: null | string;
    };
  };
}

export interface operations {
  ListAcquisitions: {
    parameters: {
      query?: {
        limit?: number;
        offset?: number;
      };
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["AcquisitionListResult"];
        };
      };
      503: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/problem+json": components["schemas"]["ProblemDetails"];
        };
      };
    };
  };
  StartAcquisition: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["StartAcquisitionHttpRequest"];
      };
    };
    responses: {
      202: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["AcquisitionRecord"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      503: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/problem+json": components["schemas"]["ProblemDetails"];
        };
      };
    };
  };
  StopAcquisition: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        id: string;
      };
      cookie?: never;
    };
    requestBody?: {
      content: {
        "application/json": null | components["schemas"]["StopAcquisitionHttpRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["StopAcquisitionHttpResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      503: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/problem+json": components["schemas"]["ProblemDetails"];
        };
      };
    };
  };
  CheckMethodRevisionForAcquisition: {
    parameters: {
      query: {
        methodRevisionId: string;
        instrumentId?: string;
      };
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["AcquisitionMethodCheckHttpResponse"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      503: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/problem+json": components["schemas"]["ProblemDetails"];
        };
      };
    };
  };
  GetAcquisitionByIdempotencyKey: {
    parameters: {
      query: {
        idempotencyKey: string;
      };
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["AcquisitionRecord"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      503: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/problem+json": components["schemas"]["ProblemDetails"];
        };
      };
    };
  };
  GetAcquisition: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        id: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["AcquisitionRecord"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      503: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/problem+json": components["schemas"]["ProblemDetails"];
        };
      };
    };
  };
  GetAcquisitionSpectrum: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        id: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["AcquisitionSpectrumHttpResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      503: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/problem+json": components["schemas"]["ProblemDetails"];
        };
      };
    };
  };
  DownloadAcquisitionArtifact: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        id: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/octet-stream": string | Blob;
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      503: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/problem+json": components["schemas"]["ProblemDetails"];
        };
      };
    };
  };
  GetAcquisitionArtifactInfo: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        id: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ArtifactInfoHttpResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      503: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/problem+json": components["schemas"]["ProblemDetails"];
        };
      };
    };
  };
  GetSystemStatus: {
    parameters: {
      query?: {
        instrumentId?: string;
      };
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["SystemStatusHttpResponse"];
        };
      };
    };
  };
  ConfirmRecovery: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["ConfirmRecoveryHttpRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ConfirmRecoveryHttpResponse"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      503: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/problem+json": components["schemas"]["ProblemDetails"];
        };
      };
    };
  };
  RebuildInstrumentSession: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: {
      content: {
        "application/json": components["schemas"]["RebuildInstrumentSessionHttpRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["RebuildInstrumentSessionHttpResponse"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  ListInstruments: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["RegisteredInstrument"][];
        };
      };
    };
  };
  RegisterInstrument: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["RegisterInstrument"];
      };
    };
    responses: {
      201: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["RegisteredInstrument"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetInstrument: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        instrumentId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["RegisteredInstrument"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
    };
  };
  UpdateInstrument: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        instrumentId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["UpdateInstrument"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["RegisteredInstrument"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  ArchiveInstrument: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        instrumentId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      204: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  SelectInstrument: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["SelectInstrumentHttpRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkstationInstrumentSelection"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["InstrumentSelectionResult"];
        };
      };
    };
  };
  ClearInstrumentSelection: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkstationInstrumentSelection"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["InstrumentSelectionResult"];
        };
      };
    };
  };
  TestInstrumentConnection: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["InstrumentConnectionTest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["InstrumentConnectionVerification"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  AutoZeroInstrument: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: {
      content: {
        "application/json": components["schemas"]["AutoZeroInstrumentHttpRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["AutoZeroInstrumentHttpResponse"];
        };
      };
      202: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["AutoZeroInstrumentHttpResponse"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["AutoZeroInstrumentHttpResponse"];
        };
      };
    };
  };
  SetDefaultInstrument: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        instrumentId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkstationInstrumentSelection"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetChiantiWorkflowDraft: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowDraft"];
        };
      };
      422: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  SaveChiantiWorkflowDraft: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["SaveWorkflowDraft"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowDraft"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowDefinitionError"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowDraftConflict"];
        };
      };
      422: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  ValidateChiantiWorkflowDefinition: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["WorkflowDefinition"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowValidationResult"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowDefinitionError"];
        };
      };
    };
  };
  ListChiantiWorkflowRevisions: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowRevisionSummary"][];
        };
      };
      422: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  PublishChiantiWorkflowRevision: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["PublishWorkflowRequest"];
      };
    };
    responses: {
      201: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowRevision"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowDefinitionError"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowDraftConflict"];
        };
      };
      422: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetLatestChiantiWorkflowRevision: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowRevision"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      422: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetChiantiWorkflowRevision: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        revisionId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowRevision"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      422: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetWorkflowRevisionFormulaTrace: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        revisionId: string;
        nodeId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowFormulaTrace"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      422: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  ListMethodFolders: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodFolderSummary"][];
        };
      };
    };
  };
  CreateMethodFolder: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["CreateMethodFolderRequest"];
      };
    };
    responses: {
      201: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodFolderSummary"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  RenameMethodFolder: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        folderId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["RenameMethodFolderRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodFolderSummary"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodLibraryVersionConflict"];
        };
      };
    };
  };
  DeleteMethodFolder: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        folderId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["DeleteMethodFolderRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodFolderDeleteImpact"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      403: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  MoveMethodFolder: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        folderId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["MoveMethodFolderRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodFolderSummary"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodLibraryVersionConflict"];
        };
      };
    };
  };
  GetMethodFolderPermissions: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodFolderPermissions"];
        };
      };
    };
  };
  GetMethodFolderDeleteImpact: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        folderId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodFolderDeleteImpact"];
        };
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      403: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  MoveMethodToFolder: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["MoveMethodRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WavelengthScanMethodSummary"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodLibraryVersionConflict"];
        };
      };
    };
  };
  RestoreMethod: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["RestoreMethodRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
    };
  };
  DeleteUnpublishedMethod: {
    parameters: {
      query: {
        expectedLibraryVersion: number;
      };
      header?: never;
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
    };
  };
  MoveMethods: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["MoveMethodsRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
    };
  };
  EditMethodRevision: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["EditRevisionRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
    };
  };
  DiscardMethodDraft: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["DiscardDraftRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
    };
  };
  BrowseMethodLibrary: {
    parameters: {
      query?: {
        Query?: string;
        FolderOnly?: boolean;
        IncludeDescendants?: boolean;
        SearchMetadata?: boolean;
        FolderId?: string;
        MethodType?: string;
        Status?: string;
        FavoritesOnly?: boolean;
        Sort?: string;
        Descending?: boolean;
        Page?: number;
        PageSize?: number;
        LifecycleStatus?: string;
        ArchivedOnly?: boolean;
      };
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodLibraryPage"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  SetMethodFavorite: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["SetMethodFavoriteRequest"];
      };
    };
    responses: {
      204: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetCreateMethodReceipt: {
    parameters: {
      query?: never;
      header?: {
        "X-FlowPilot-Peak-Thresholds"?: string;
        "X-FlowPilot-Quant-Preparation"?: string;
        "X-FlowPilot-Quant-Dilution"?: string;
      };
      path: {
        requestId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WavelengthScanMethodDetail"];
        };
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetPublishMethodReceipt: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        requestId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WavelengthScanMethodRevision"];
        };
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  PreviewMethodProcessing: {
    parameters: {
      query?: never;
      header?: {
        "X-FlowPilot-Peak-Thresholds"?: string;
      };
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["MethodProcessingPreviewRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodProcessingPreviewResponse"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      422: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  ListMethodEquationFunctions: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["EquationFunctionCatalogResponse"];
        };
      };
    };
  };
  PreviewMethodEquation: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["EquationPreviewRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["EquationPreviewResult"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  PreviewMethodEquationSpectrum: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["EquationSpectrumPreviewRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["EquationPreviewResult"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      413: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      415: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
    };
  };
  GetMethodArchivePreview: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodArchivePreview"];
        };
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      403: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetMethod: {
    parameters: {
      query?: never;
      header?: {
        "X-FlowPilot-Peak-Thresholds"?: string;
        "X-FlowPilot-Quant-Preparation"?: string;
        "X-FlowPilot-Quant-Dilution"?: string;
      };
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WavelengthScanMethodDetail"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  ArchiveMethod: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["ArchiveMethodRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodArchiveReceipt"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      403: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  TransitionMethodLifecycle: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["MethodLifecycleTransitionRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodLifecycleTransitionResponse"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodValidationError"];
        };
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodLifecycleConflict"];
        };
      };
    };
  };
  ListMethodLifecycleEvents: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodLifecycleEvent"][];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetMethodCapabilities: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodCapability"][];
        };
      };
    };
  };
  GetLambda35PeakMethodCapabilities: {
    parameters: {
      query?: never;
      header?: {
        "X-FlowPilot-Peak-Thresholds"?: string;
      };
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["Lambda35PeakCapabilities"];
        };
      };
    };
  };
  GetReferenceScanProfile: {
    parameters: {
      query: {
        instrumentModel: string;
      };
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ReferenceScanProfile"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content?: never;
      };
    };
  };
  ListMethods: {
    parameters: {
      query?: {
        query?: string;
      };
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WavelengthScanMethodSummary"][];
        };
      };
    };
  };
  CreateMethod: {
    parameters: {
      query?: never;
      header?: {
        "X-FlowPilot-Peak-Thresholds"?: string;
        "X-FlowPilot-Quant-Preparation"?: string;
        "X-FlowPilot-Quant-Dilution"?: string;
        "X-FlowPilot-Prepared-Sample-Save-As"?: string;
        "X-FlowPilot-Manual-Dormant-Copy"?: string;
      };
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["CreateMethodDraftRequest"];
      };
    };
    responses: {
      201: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WavelengthScanMethodDetail"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodValidationError"];
        };
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  ValidateCandidateMethodDraft: {
    parameters: {
      query?: never;
      header?: {
        "X-FlowPilot-Peak-Thresholds"?: string;
        "X-FlowPilot-Quant-Preparation"?: string;
        "X-FlowPilot-Quant-Dilution"?: string;
      };
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["ValidateMethodDraftRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodValidationResult"];
        };
      };
    };
  };
  SaveMethodDraft: {
    parameters: {
      query?: never;
      header?: {
        "X-FlowPilot-Peak-Thresholds"?: string;
        "X-FlowPilot-Quant-Preparation"?: string;
        "X-FlowPilot-Quant-Dilution"?: string;
      };
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["SaveMethodDraftRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WavelengthScanMethodDetail"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodValidationError"];
        };
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodDraftConflict"];
        };
      };
    };
  };
  ValidateMethodDraft: {
    parameters: {
      query?: never;
      header?: {
        "X-FlowPilot-Peak-Thresholds"?: string;
        "X-FlowPilot-Quant-Preparation"?: string;
        "X-FlowPilot-Quant-Dilution"?: string;
      };
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody?: {
      content: {
        "application/json": null | components["schemas"]["ValidateMethodDraftRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodValidationResult"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  PublishMethodRevision: {
    parameters: {
      query?: never;
      header?: {
        "X-FlowPilot-Peak-Thresholds"?: string;
        "X-FlowPilot-Quant-Preparation"?: string;
        "X-FlowPilot-Quant-Dilution"?: string;
      };
      path: {
        methodId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["PublishWavelengthScanMethodRequest"];
      };
    };
    responses: {
      201: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WavelengthScanMethodRevision"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodValidationError"];
        };
      };
      401: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodPublishConflict"];
        };
      };
    };
  };
  ListMethodRevisions: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WavelengthScanMethodRevisionSummary"][];
        };
      };
    };
  };
  GetMethodRevision: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        revisionId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WavelengthScanMethodRevision"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetMethodProcessingRevision: {
    parameters: {
      query?: never;
      header?: {
        "X-FlowPilot-Peak-Thresholds"?: string;
      };
      path: {
        methodId: string;
        revision: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["MethodProcessingRevision"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  ListSamples: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["SampleRecord"][];
        };
      };
    };
  };
  CreateSample: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["CreateSampleRequest"];
      };
    };
    responses: {
      201: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["SampleRecord"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetSample: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        sampleId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["SampleRecord"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetChiantiWorkflowScanTarget: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ScanTargetResponse"];
        };
      };
    };
  };
  ListChiantiWorkflowRuns: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowRunSummary"][];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  StartChiantiWorkflowRun: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["StartWorkflowRunRequest"];
      };
    };
    responses: {
      201: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowRun"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetChiantiWorkflowRun: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        runId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowRun"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetChiantiWorkflowResult: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        runId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ColourIntensityCalculation"];
        };
      };
      403: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetChiantiWorkflowResults: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        runId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowRegistrationRecord"];
        };
      };
      403: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetWorkflowRunFormulaTrace: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        runId: string;
        nodeId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowExecutionFormulaTrace"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetWorkflowRegisteredResultFormulaTrace: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        runId: string;
        calculationId: string;
        stepNumber: number;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowExecutionFormulaTrace"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  BeginChiantiWorkflowScan: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        runId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["BeginScanRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowRun"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  ConfirmChiantiWorkflowPreparation: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        runId: string;
        waitId: string;
      };
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["ConfirmPreparationRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["WorkflowPreparationReceipt"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  ListPublishedProcessingConfigs: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["PublishedProcessingConfigSummary"][];
        };
      };
      403: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  SubmitScientificCalculation: {
    parameters: {
      query?: never;
      header?: never;
      path?: never;
      cookie?: never;
    };
    requestBody: {
      content: {
        "application/json": components["schemas"]["IndependentCalculationRequest"];
      };
    };
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["CalculationExecution"];
        };
      };
      400: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      403: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  GetScientificCalculation: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        calculationId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["CalculationExecution"];
        };
      };
      403: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
  DownloadScientificCalculationArtifact: {
    parameters: {
      query?: never;
      header?: never;
      path: {
        calculationId: string;
      };
      cookie?: never;
    };
    requestBody?: never;
    responses: {
      200: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["CalculationResult"];
        };
      };
      403: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      404: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
      409: {
        headers: {
          [name: string]: unknown;
        };
        content: {
          "application/json": components["schemas"]["ApiErrorResponse"];
        };
      };
    };
  };
}
