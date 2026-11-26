-- S1 initial multi-schema persistence foundation (ADR-0005).
-- Fixed cross-record row lock order in S1 short transactions:
--   measurement.acquisition_requests / measurement.acquisitions
--   -> instruments.instrument_runtime
--   -> instruments.instrument_operations
--   -> scientific_data.commit_operations

CREATE SCHEMA IF NOT EXISTS measurement;
CREATE SCHEMA IF NOT EXISTS instruments;
CREATE SCHEMA IF NOT EXISTS scientific_data;

-- ============================================================================
-- Schema: measurement
-- ============================================================================

CREATE TABLE IF NOT EXISTS measurement.acquisition_requests (
    request_id           uuid        PRIMARY KEY,
    idempotency_key      text        NOT NULL,
    instrument_id        text        NOT NULL,
    sample_label         text        NULL,
    method_snapshot_json jsonb       NOT NULL,
    state                text        NOT NULL,
    version              bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at_utc       timestamptz NOT NULL DEFAULT now(),
    updated_at_utc       timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_acquisition_requests_idempotency_key UNIQUE (idempotency_key)
);

CREATE TABLE IF NOT EXISTS measurement.acquisitions (
    acquisition_id       uuid        PRIMARY KEY,
    request_id           uuid        NOT NULL REFERENCES measurement.acquisition_requests(request_id),
    instrument_id        text        NOT NULL,
    operation_id         uuid        NULL,
    sample_label         text        NULL,
    method_snapshot_json jsonb       NOT NULL,
    coverage_state       text        NOT NULL,
    received_point_count integer     NOT NULL DEFAULT 0 CHECK (received_point_count >= 0),
    expected_point_count integer     NOT NULL CHECK (expected_point_count >= 0),
    artifact_id          uuid        NULL,
    state                text        NOT NULL,
    failure_reason       text        NULL,
    version              bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at_utc       timestamptz NOT NULL DEFAULT now(),
    updated_at_utc       timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_acquisitions_request_id UNIQUE (request_id),
    CONSTRAINT uq_acquisitions_operation_id UNIQUE (operation_id)
);

CREATE INDEX IF NOT EXISTS ix_acquisitions_instrument_created
    ON measurement.acquisitions (instrument_id, created_at_utc DESC);

-- ============================================================================
-- Schema: instruments
-- ============================================================================

CREATE TABLE IF NOT EXISTS instruments.host_registrations (
    device_host_id         text        PRIMARY KEY,
    credential_fingerprint text        NULL,
    transport_mode         text        NOT NULL DEFAULT 'uds',
    is_enabled             boolean     NOT NULL DEFAULT true,
    version                bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at_utc         timestamptz NOT NULL DEFAULT now(),
    updated_at_utc         timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS instruments.instruments (
    instrument_id    text        PRIMARY KEY,
    device_host_id   text        NOT NULL REFERENCES instruments.host_registrations(device_host_id),
    model            text        NOT NULL,
    serial_number    text        NOT NULL,
    firmware_version text        NULL,
    hardware_version text        NULL,
    is_enabled       boolean     NOT NULL DEFAULT true,
    version          bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at_utc   timestamptz NOT NULL DEFAULT now(),
    updated_at_utc   timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_instruments_model_serial UNIQUE (model, serial_number)
);

CREATE TABLE IF NOT EXISTS instruments.instrument_runtime (
    instrument_id                  text        PRIMARY KEY REFERENCES instruments.instruments(instrument_id),
    authority_epoch                bigint      NOT NULL DEFAULT 1 CHECK (authority_epoch >= 1),
    host_generation                bigint      NOT NULL DEFAULT 0 CHECK (host_generation >= 0),
    connection_generation          bigint      NOT NULL DEFAULT 0 CHECK (connection_generation >= 0),
    active_operation_id            uuid        NULL,
    gate_state                     text        NOT NULL DEFAULT 'BlockedReconciling',
    gate_reason                    text        NULL,
    requires_operator_confirmation boolean     NOT NULL DEFAULT false,
    version                        bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    updated_at_utc                 timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS instruments.instrument_operations (
    operation_id          uuid        PRIMARY KEY,
    instrument_id         text        NOT NULL REFERENCES instruments.instruments(instrument_id),
    device_command_id     uuid        NOT NULL,
    action_type           text        NOT NULL,
    action_version        integer     NOT NULL DEFAULT 1 CHECK (action_version >= 1),
    semantic_digest       text        NOT NULL,
    authority_epoch       bigint      NOT NULL CHECK (authority_epoch >= 1),
    host_generation       bigint      NOT NULL DEFAULT 0 CHECK (host_generation >= 0),
    connection_generation bigint      NOT NULL DEFAULT 0 CHECK (connection_generation >= 0),
    state                 text        NOT NULL CHECK (state IN ('Prepared', 'Armed', 'Running', 'Completed', 'Interrupted', 'Failed', 'Unknown')),
    status_detail         text        NULL,
    version               bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at_utc        timestamptz NOT NULL DEFAULT now(),
    updated_at_utc        timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_instrument_operations_device_command_id UNIQUE (device_command_id)
);

CREATE INDEX IF NOT EXISTS ix_instrument_operations_instrument_state
    ON instruments.instrument_operations (instrument_id, state, created_at_utc DESC);

CREATE TABLE IF NOT EXISTS instruments.technical_confirmations (
    confirmation_id           uuid        PRIMARY KEY,
    instrument_id             text        NOT NULL REFERENCES instruments.instruments(instrument_id),
    operator_name             text        NOT NULL,
    reason                    text        NOT NULL,
    expected_runtime_version  bigint      NOT NULL CHECK (expected_runtime_version >= 1),
    resulting_runtime_version bigint      NOT NULL CHECK (resulting_runtime_version >= 1),
    confirmed_at_utc          timestamptz NOT NULL DEFAULT now()
);

-- ============================================================================
-- Schema: scientific_data
-- ============================================================================

CREATE TABLE IF NOT EXISTS scientific_data.commit_operations (
    commit_operation_id     uuid        PRIMARY KEY,
    operation_id            uuid        NOT NULL,
    artifact_date_partition text        NOT NULL CHECK (artifact_date_partition ~ '^[0-9]{4}/(0[1-9]|1[0-2])$'),
    state                   text        NOT NULL CHECK (state IN ('Staging', 'Sealing', 'Committed', 'ClosedFailed')),
    artifact_id             uuid        NULL,
    content_sha256          text        NULL,
    staging_path            text        NOT NULL,
    version                 bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at_utc          timestamptz NOT NULL DEFAULT now(),
    updated_at_utc          timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_commit_operations_operation_id
    ON scientific_data.commit_operations (operation_id);

CREATE TABLE IF NOT EXISTS scientific_data.staging_chunks (
    commit_operation_id uuid        NOT NULL REFERENCES scientific_data.commit_operations(commit_operation_id),
    stream_id           text        NOT NULL,
    chunk_index         integer     NOT NULL CHECK (chunk_index >= 0),
    start_index         integer     NOT NULL CHECK (start_index >= 0),
    point_count         integer     NOT NULL CHECK (point_count >= 0),
    chunk_sha256        text        NOT NULL,
    byte_offset         bigint      NOT NULL CHECK (byte_offset >= 0),
    byte_length         integer     NOT NULL CHECK (byte_length >= 0),
    received_at_utc     timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (commit_operation_id, stream_id, chunk_index)
);

CREATE TABLE IF NOT EXISTS scientific_data.artifacts (
    artifact_id         uuid        PRIMARY KEY,
    commit_operation_id uuid        NOT NULL REFERENCES scientific_data.commit_operations(commit_operation_id),
    format_id           text        NOT NULL,
    relative_path       text        NOT NULL,
    content_sha256      text        NOT NULL,
    byte_length         bigint      NOT NULL CHECK (byte_length >= 0),
    is_partial          boolean     NOT NULL DEFAULT false,
    point_count         integer     NOT NULL CHECK (point_count >= 0),
    created_at_utc      timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_artifacts_commit_operation_id UNIQUE (commit_operation_id),
    CONSTRAINT uq_artifacts_relative_path UNIQUE (relative_path)
);
