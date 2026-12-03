import type { WorkstationInstrumentSelection } from '../instruments/instrumentApi';

export interface DeviceHardwareIdentity {
  serialNumber: string;
  model: string;
  firmwareVersion: string;
  hardwareVersion: string;
}

export type InstrumentLinkState =
  | 'UNSPECIFIED'
  | 'CONNECTED'
  | 'RECONNECTING_FAST'
  | 'OFFLINE_RETRYING'
  | 'POLLING_TIMEOUT_HOLD'
  | 'HARDWARE_IDENTITY_MISMATCH'
  | 'NOT_SELECTED';

export type HostBlockingReasonCode =
  | 'UNSPECIFIED'
  | 'INSTRUMENT_RECONNECTING'
  | 'INSTRUMENT_OFFLINE'
  | 'INSTRUMENT_POLLING_TIMEOUT_HOLD'
  | 'INSTRUMENT_NOT_IDLE'
  | 'HARDWARE_IDENTITY_MISMATCH'
  | 'ACTIVE_OPERATION_IN_PROGRESS'
  | 'PENDING_SPOOL_BACKLOG'
  | 'UNCONFIRMED_UNKNOWN_OPERATION'
  | 'RECOVERY_CONFIRMATION_REQUIRED'
  | 'INSUFFICIENT_STORAGE_SPACE'
  | 'CONFIRMATION_SYNC_PENDING'
  | 'SHUTTING_DOWN'
  | 'INSTRUMENT_NOT_SELECTED';

export interface HostBlockingReason {
  code: HostBlockingReasonCode | string;
  summary: string;
  nextStep: string;
}

export interface PendingConfirmationOperation {
  operationId: string;
  deviceCommandId: string;
  actionType: string;
  authorityEpoch: number;
  hostGeneration: number;
  connectionGeneration: number;
  state: string;
  statusDetail: string | null;
  updatedAtUtc: string;
  acquisitionId?: string | null;
  sampleLabel?: string | null;
  coverageState?: string | null;
  receivedPointCount?: number | null;
  expectedPointCount?: number | null;
}

export interface LatestConfirmationSummary {
  confirmationId: string;
  operatorName: string;
  reason: string;
  resultingRuntimeVersion: number;
  confirmedAtUtc: string;
}

export interface ServerPermitStatus {
  canAcceptNewWork: boolean;
  persistenceConfigured: boolean;
  gateState: string;
  gateReason: string | null;
  isStartupReconciled: boolean;
  isCommunicationHealthy: boolean;
  requiresOperatorConfirmation: boolean;
  hasUnknownOperation: boolean;
  authorityEpoch: number;
  runtimeVersion: number | null;
  activeOperationId: string | null;
  canSubmitConfirmation: boolean;
  pendingConfirmationOperations: PendingConfirmationOperation[];
  latestConfirmation: LatestConfirmationSummary | null;
}

export interface DeviceHostReadinessStatus {
  deviceHostId: string | null;
  hostSessionId: string | null;
  hostGeneration: number;
  connectionSessionId: string | null;
  connectionGeneration: number;
  accessGeneration: number;
  accessSessionId?: string | null;
  authorityEpoch?: number;
  controlStreamConnected: boolean;
  spectrumStreamConnected: boolean;
  controlConnectionId: string | null;
  spectrumConnectionId: string | null;
  instrumentLinkState: InstrumentLinkState | string;
  instrumentState: string;
  instrumentErrorCode: number | null;
  hardwareIdentity: DeviceHardwareIdentity | null;
  canExecuteNewScan: boolean;
  pendingSpoolChunks: number;
  activeOperationId: string | null;
  blockingReasons: HostBlockingReason[];
}

export interface SystemStatusResponse {
  instrumentId: string;
  canAcceptNewWork: boolean;
  serverPermit: ServerPermitStatus;
  deviceHostReadiness: DeviceHostReadinessStatus;
  instrumentSelection?: WorkstationInstrumentSelection | null;
  currentInstrument?: { displayName: string | null; serialNumber: string } | null;
}

export interface ConfirmRecoveryPayload {
  instrumentId?: string;
  operatorName: string;
  reason: string;
  expectedRuntimeVersion: number;
  confirmedOperationIds: string[];
}

export interface RebuildInstrumentSessionPayload {
  instrumentId?: string;
  reason?: string;
}

export interface RebuildInstrumentSessionResult {
  accepted: boolean;
  succeeded: boolean;
  connectionSessionId: string | null;
  connectionGeneration: number;
  instrumentLinkState: InstrumentLinkState | string;
  detail: string | null;
}
