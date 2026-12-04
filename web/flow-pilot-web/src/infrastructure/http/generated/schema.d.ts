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
    post?: never;
    delete?: never;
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
}

export interface components {
  schemas: {
    AcquisitionListResult: {
      items: components["schemas"]["AcquisitionRecord"][];
      totalCount: number;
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
    AcquisitionState: number;
    ApiErrorResponse: {
      code: string;
      message: string;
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
    CurrentInstrumentHttpResponse: {
      displayName: null | string;
      serialNumber: string;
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
    HostBlockingReasonHttpDto: {
      code: string;
      summary: string;
      nextStep: string;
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
    LatestConfirmationHttpDto: {
      confirmationId: string;
      operatorName: string;
      reason: string;
      resultingRuntimeVersion: number;
      confirmedAtUtc: string;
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
    RegisteredInstrument: {
      instrumentId: string;
      displayName: null | string;
      model: string;
      serialNumber: string;
      host: null | string;
      port: null | number;
      isEnabled: boolean;
      canConnect?: boolean;
      hasConnectionDetails?: boolean;
    };
    RegisterInstrument: {
      displayName?: null | string;
      model?: null | string;
      serialNumber?: null | string;
      host?: null | string;
      port?: null | number;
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
    SpectrumCoverageState: number;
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
    };
    StopAcquisitionHttpRequest: {
      reason?: null | string;
    };
    StopAcquisitionHttpResponse: {
      status: string;
      detail: null | string;
      acquisition: null | components["schemas"]["AcquisitionRecord"];
    };
    SystemStatusHttpResponse: {
      instrumentId: string;
      canAcceptNewWork: boolean;
      serverPermit: components["schemas"]["ServerPermitHttpResponse"];
      deviceHostReadiness: components["schemas"]["DeviceHostReadinessHttpResponse"];
      instrumentSelection?: null | components["schemas"]["WorkstationInstrumentSelection"];
      currentInstrument?: null | components["schemas"]["CurrentInstrumentHttpResponse"];
    };
    UpdateInstrument: {
      displayName?: null | string;
      host?: null | string;
      port?: null | number;
      isEnabled?: null | boolean;
    };
    WorkstationInstrumentSelection: {
      activeInstrumentId: null | string;
      lastInstrumentId: null | string;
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
}
