import type { components } from '../../infrastructure/http/generated/schema';

export type DeviceHardwareIdentity = components['schemas']['DeviceHardwareIdentity'];
export type InstrumentCellChangerTelemetry = components['schemas']['InstrumentCellChangerTelemetryDto'];
export type InstrumentTelemetryAccessories = components['schemas']['InstrumentTelemetryAccessoriesDto'];
export type InstrumentTelemetry = components['schemas']['InstrumentTelemetryDto'];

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

export type HostBlockingReason = Omit<components['schemas']['HostBlockingReasonHttpDto'], 'code'> & {
  code: HostBlockingReasonCode | string;
};

export type PendingConfirmationOperation = components['schemas']['PendingConfirmationOperationHttpDto'];
export type LatestConfirmationSummary = components['schemas']['LatestConfirmationHttpDto'];
export type ServerPermitStatus = components['schemas']['ServerPermitHttpResponse'];

export type DeviceHostReadinessStatus = Omit<
  components['schemas']['DeviceHostReadinessHttpResponse'],
  'accessSessionId' | 'authorityEpoch' | 'instrumentLinkState' | 'blockingReasons'
> & {
  accessSessionId?: string | null;
  authorityEpoch?: number;
  instrumentLinkState: InstrumentLinkState | string;
  blockingReasons: HostBlockingReason[];
};

export type SystemStatusResponse = Omit<
  components['schemas']['SystemStatusHttpResponse'],
  'deviceHostReadiness'
> & {
  deviceHostReadiness: DeviceHostReadinessStatus;
};

export type ConfirmRecoveryPayload = components['schemas']['ConfirmRecoveryHttpRequest'];
export type RebuildInstrumentSessionPayload = components['schemas']['RebuildInstrumentSessionHttpRequest'];
export type RebuildInstrumentSessionResult = Omit<
  components['schemas']['RebuildInstrumentSessionHttpResponse'],
  'instrumentLinkState'
> & {
  instrumentLinkState: InstrumentLinkState | string;
};
