CREATE SCHEMA instruments;

CREATE SCHEMA measurement;

CREATE SCHEMA scientific_data;

CREATE TABLE instruments.host_registrations (
    device_host_id text NOT NULL,
    credential_fingerprint text,
    transport_mode text DEFAULT 'uds'::text NOT NULL,
    is_enabled boolean DEFAULT true NOT NULL,
    version bigint DEFAULT 1 NOT NULL,
    created_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    updated_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT host_registrations_version_check CHECK ((version >= 1))
);

CREATE TABLE instruments.instrument_operations (
    operation_id uuid NOT NULL,
    instrument_id text NOT NULL,
    device_command_id uuid NOT NULL,
    action_type text NOT NULL,
    action_version integer DEFAULT 1 NOT NULL,
    semantic_digest text NOT NULL,
    authority_epoch bigint NOT NULL,
    host_generation bigint DEFAULT 0 NOT NULL,
    connection_generation bigint DEFAULT 0 NOT NULL,
    state text NOT NULL,
    status_detail text,
    version bigint DEFAULT 1 NOT NULL,
    created_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    updated_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    connection_session_id text,
    access_session_id text,
    requires_recovery_confirmation boolean DEFAULT false NOT NULL,
    CONSTRAINT instrument_operations_action_version_check CHECK ((action_version >= 1)),
    CONSTRAINT instrument_operations_authority_epoch_check CHECK ((authority_epoch >= 1)),
    CONSTRAINT instrument_operations_connection_generation_check CHECK ((connection_generation >= 0)),
    CONSTRAINT instrument_operations_host_generation_check CHECK ((host_generation >= 0)),
    CONSTRAINT instrument_operations_state_check CHECK ((state = ANY (ARRAY['Prepared'::text, 'Armed'::text, 'Running'::text, 'Completed'::text, 'Interrupted'::text, 'Failed'::text, 'Unknown'::text]))),
    CONSTRAINT instrument_operations_version_check CHECK ((version >= 1))
);

CREATE TABLE instruments.instrument_runtime (
    instrument_id text NOT NULL,
    authority_epoch bigint DEFAULT 1 NOT NULL,
    host_generation bigint DEFAULT 0 NOT NULL,
    connection_generation bigint DEFAULT 0 NOT NULL,
    active_operation_id uuid,
    gate_state text DEFAULT 'BlockedReconciling'::text NOT NULL,
    gate_reason text,
    requires_operator_confirmation boolean DEFAULT false NOT NULL,
    version bigint DEFAULT 1 NOT NULL,
    updated_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT instrument_runtime_authority_epoch_check CHECK ((authority_epoch >= 1)),
    CONSTRAINT instrument_runtime_connection_generation_check CHECK ((connection_generation >= 0)),
    CONSTRAINT instrument_runtime_host_generation_check CHECK ((host_generation >= 0)),
    CONSTRAINT instrument_runtime_version_check CHECK ((version >= 1))
);

CREATE TABLE instruments.instruments (
    instrument_id text NOT NULL,
    device_host_id text NOT NULL,
    protocol_model text,
    serial_number text,
    firmware_version text,
    hardware_version text,
    is_enabled boolean DEFAULT true NOT NULL,
    version bigint DEFAULT 1 NOT NULL,
    created_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    updated_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    display_name text,
    host text,
    port integer,
    device_source text,
    tier text,
    location text,
    notes text,
    verified_at_utc timestamp with time zone,
    archived_at_utc timestamp with time zone,
    model text,
    CONSTRAINT ck_instruments_model_present CHECK (((model IS NOT NULL) OR (protocol_model IS NOT NULL))),
    CONSTRAINT ck_instruments_serial_protocol CHECK (((serial_number IS NULL) OR (protocol_model IS NOT NULL))),
    CONSTRAINT instruments_check CHECK (((verified_at_utc IS NULL) OR (serial_number IS NOT NULL))),
    CONSTRAINT instruments_device_source_check CHECK ((device_source = ANY (ARRAY['physical'::text, 'simulator'::text]))),
    CONSTRAINT instruments_location_check CHECK ((char_length(location) <= 128)),
    CONSTRAINT instruments_model_check CHECK (((char_length(model) >= 1) AND (char_length(model) <= 128))),
    CONSTRAINT instruments_notes_check CHECK ((char_length(notes) <= 512)),
    CONSTRAINT instruments_port_check CHECK (((port >= 1) AND (port <= 65535))),
    CONSTRAINT instruments_tier_check CHECK ((tier = ANY (ARRAY['high-end'::text, 'mid-range'::text]))),
    CONSTRAINT instruments_version_check CHECK ((version >= 1))
);

CREATE TABLE instruments.technical_confirmation_operations (
    confirmation_id uuid NOT NULL,
    operation_id uuid NOT NULL
);

CREATE TABLE instruments.technical_confirmations (
    confirmation_id uuid NOT NULL,
    instrument_id text NOT NULL,
    operator_name text NOT NULL,
    reason text NOT NULL,
    expected_runtime_version bigint NOT NULL,
    resulting_runtime_version bigint NOT NULL,
    confirmed_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT technical_confirmations_expected_runtime_version_check CHECK ((expected_runtime_version >= 1)),
    CONSTRAINT technical_confirmations_resulting_runtime_version_check CHECK ((resulting_runtime_version >= 1))
);

CREATE TABLE instruments.workstation_selection (
    singleton boolean DEFAULT true NOT NULL,
    active_instrument_id text,
    last_instrument_id text,
    default_instrument_id text,
    CONSTRAINT workstation_selection_singleton_check CHECK (singleton)
);

CREATE TABLE measurement.acquisition_requests (
    request_id uuid NOT NULL,
    idempotency_key text NOT NULL,
    instrument_id text NOT NULL,
    sample_label text,
    method_snapshot_json jsonb NOT NULL,
    state text NOT NULL,
    version bigint DEFAULT 1 NOT NULL,
    created_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    updated_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT acquisition_requests_version_check CHECK ((version >= 1))
);

CREATE TABLE measurement.acquisitions (
    acquisition_id uuid NOT NULL,
    request_id uuid NOT NULL,
    instrument_id text NOT NULL,
    operation_id uuid,
    sample_label text,
    method_snapshot_json jsonb NOT NULL,
    coverage_state text NOT NULL,
    received_point_count integer DEFAULT 0 NOT NULL,
    expected_point_count integer NOT NULL,
    artifact_id uuid,
    state text NOT NULL,
    failure_reason text,
    version bigint DEFAULT 1 NOT NULL,
    created_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    updated_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    method_id uuid,
    method_revision_id uuid,
    method_revision_number integer,
    measurement_mode text DEFAULT 'Absorbance'::text NOT NULL,
    result_unit text DEFAULT 'A'::text NOT NULL,
    device_evidence_json jsonb,
    CONSTRAINT acquisitions_expected_point_count_check CHECK ((expected_point_count >= 0)),
    CONSTRAINT acquisitions_received_point_count_check CHECK ((received_point_count >= 0)),
    CONSTRAINT acquisitions_version_check CHECK ((version >= 1))
);

CREATE TABLE scientific_data.artifacts (
    artifact_id uuid NOT NULL,
    commit_operation_id uuid NOT NULL,
    format_id text NOT NULL,
    relative_path text NOT NULL,
    content_sha256 text NOT NULL,
    byte_length bigint NOT NULL,
    is_partial boolean DEFAULT false NOT NULL,
    point_count integer NOT NULL,
    created_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT artifacts_byte_length_check CHECK ((byte_length >= 0)),
    CONSTRAINT artifacts_point_count_check CHECK ((point_count >= 0))
);

CREATE TABLE scientific_data.calculation_artifacts (
    calculation_id uuid NOT NULL,
    artifact_id uuid NOT NULL,
    format_id text NOT NULL,
    content_sha256 text NOT NULL,
    content bytea NOT NULL
);

CREATE TABLE scientific_data.commit_operations (
    commit_operation_id uuid NOT NULL,
    operation_id uuid NOT NULL,
    artifact_date_partition text NOT NULL,
    state text NOT NULL,
    artifact_id uuid,
    content_sha256 text,
    staging_path text NOT NULL,
    version bigint DEFAULT 1 NOT NULL,
    created_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    updated_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT commit_operations_artifact_date_partition_check CHECK ((artifact_date_partition ~ '^[0-9]{4}/(0[1-9]|1[0-2])$'::text)),
    CONSTRAINT commit_operations_state_check CHECK ((state = ANY (ARRAY['Staging'::text, 'Sealing'::text, 'Committed'::text, 'ClosedFailed'::text]))),
    CONSTRAINT commit_operations_version_check CHECK ((version >= 1))
);

CREATE TABLE scientific_data.staging_chunks (
    commit_operation_id uuid NOT NULL,
    stream_id text NOT NULL,
    chunk_index integer NOT NULL,
    start_index integer NOT NULL,
    point_count integer NOT NULL,
    chunk_sha256 text NOT NULL,
    byte_offset bigint NOT NULL,
    byte_length integer NOT NULL,
    received_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    payload_bytes bytea,
    CONSTRAINT staging_chunks_byte_length_check CHECK ((byte_length >= 0)),
    CONSTRAINT staging_chunks_byte_offset_check CHECK ((byte_offset >= 0)),
    CONSTRAINT staging_chunks_chunk_index_check CHECK ((chunk_index >= 0)),
    CONSTRAINT staging_chunks_point_count_check CHECK ((point_count >= 0)),
    CONSTRAINT staging_chunks_start_index_check CHECK ((start_index >= 0))
);

ALTER TABLE ONLY instruments.host_registrations
    ADD CONSTRAINT host_registrations_pkey PRIMARY KEY (device_host_id);

ALTER TABLE ONLY instruments.instrument_operations
    ADD CONSTRAINT instrument_operations_pkey PRIMARY KEY (operation_id);

ALTER TABLE ONLY instruments.instrument_runtime
    ADD CONSTRAINT instrument_runtime_pkey PRIMARY KEY (instrument_id);

ALTER TABLE ONLY instruments.instruments
    ADD CONSTRAINT instruments_pkey PRIMARY KEY (instrument_id);

ALTER TABLE ONLY instruments.technical_confirmation_operations
    ADD CONSTRAINT technical_confirmation_operations_pkey PRIMARY KEY (confirmation_id, operation_id);

ALTER TABLE ONLY instruments.technical_confirmations
    ADD CONSTRAINT technical_confirmations_pkey PRIMARY KEY (confirmation_id);

ALTER TABLE ONLY instruments.instrument_operations
    ADD CONSTRAINT uq_instrument_operations_device_command_id UNIQUE (device_command_id);

ALTER TABLE ONLY instruments.instruments
    ADD CONSTRAINT uq_instruments_model_serial UNIQUE (protocol_model, serial_number);

ALTER TABLE ONLY instruments.workstation_selection
    ADD CONSTRAINT workstation_selection_pkey PRIMARY KEY (singleton);

ALTER TABLE ONLY measurement.acquisition_requests
    ADD CONSTRAINT acquisition_requests_pkey PRIMARY KEY (request_id);

ALTER TABLE ONLY measurement.acquisitions
    ADD CONSTRAINT acquisitions_pkey PRIMARY KEY (acquisition_id);

ALTER TABLE ONLY measurement.acquisition_requests
    ADD CONSTRAINT uq_acquisition_requests_idempotency_key UNIQUE (idempotency_key);

ALTER TABLE ONLY measurement.acquisitions
    ADD CONSTRAINT uq_acquisitions_operation_id UNIQUE (operation_id);

ALTER TABLE ONLY measurement.acquisitions
    ADD CONSTRAINT uq_acquisitions_request_id UNIQUE (request_id);

ALTER TABLE ONLY scientific_data.artifacts
    ADD CONSTRAINT artifacts_pkey PRIMARY KEY (artifact_id);

ALTER TABLE ONLY scientific_data.calculation_artifacts
    ADD CONSTRAINT calculation_artifacts_artifact_id_key UNIQUE (artifact_id);

ALTER TABLE ONLY scientific_data.calculation_artifacts
    ADD CONSTRAINT calculation_artifacts_pkey PRIMARY KEY (calculation_id);

ALTER TABLE ONLY scientific_data.commit_operations
    ADD CONSTRAINT commit_operations_pkey PRIMARY KEY (commit_operation_id);

ALTER TABLE ONLY scientific_data.staging_chunks
    ADD CONSTRAINT staging_chunks_pkey PRIMARY KEY (commit_operation_id, stream_id, chunk_index);

ALTER TABLE ONLY scientific_data.artifacts
    ADD CONSTRAINT uq_artifacts_commit_operation_id UNIQUE (commit_operation_id);

ALTER TABLE ONLY scientific_data.artifacts
    ADD CONSTRAINT uq_artifacts_relative_path UNIQUE (relative_path);

CREATE INDEX ix_instrument_operations_instrument_state ON instruments.instrument_operations USING btree (instrument_id, state, created_at_utc DESC);

CREATE INDEX ix_technical_confirmation_operations_operation_id ON instruments.technical_confirmation_operations USING btree (operation_id);

CREATE INDEX ix_acquisitions_instrument_created ON measurement.acquisitions USING btree (instrument_id, created_at_utc DESC);

CREATE INDEX ix_acquisitions_method_revision_id ON measurement.acquisitions USING btree (method_revision_id) WHERE (method_revision_id IS NOT NULL);

CREATE INDEX ix_commit_operations_operation_id ON scientific_data.commit_operations USING btree (operation_id);

ALTER TABLE ONLY instruments.instrument_operations
    ADD CONSTRAINT instrument_operations_instrument_id_fkey FOREIGN KEY (instrument_id) REFERENCES instruments.instruments(instrument_id);

ALTER TABLE ONLY instruments.instrument_runtime
    ADD CONSTRAINT instrument_runtime_instrument_id_fkey FOREIGN KEY (instrument_id) REFERENCES instruments.instruments(instrument_id);

ALTER TABLE ONLY instruments.instruments
    ADD CONSTRAINT instruments_device_host_id_fkey FOREIGN KEY (device_host_id) REFERENCES instruments.host_registrations(device_host_id);

ALTER TABLE ONLY instruments.technical_confirmation_operations
    ADD CONSTRAINT technical_confirmation_operations_confirmation_id_fkey FOREIGN KEY (confirmation_id) REFERENCES instruments.technical_confirmations(confirmation_id);

ALTER TABLE ONLY instruments.technical_confirmation_operations
    ADD CONSTRAINT technical_confirmation_operations_operation_id_fkey FOREIGN KEY (operation_id) REFERENCES instruments.instrument_operations(operation_id);

ALTER TABLE ONLY instruments.technical_confirmations
    ADD CONSTRAINT technical_confirmations_instrument_id_fkey FOREIGN KEY (instrument_id) REFERENCES instruments.instruments(instrument_id);

ALTER TABLE ONLY instruments.workstation_selection
    ADD CONSTRAINT workstation_selection_active_instrument_id_fkey FOREIGN KEY (active_instrument_id) REFERENCES instruments.instruments(instrument_id);

ALTER TABLE ONLY instruments.workstation_selection
    ADD CONSTRAINT workstation_selection_default_instrument_id_fkey FOREIGN KEY (default_instrument_id) REFERENCES instruments.instruments(instrument_id);

ALTER TABLE ONLY instruments.workstation_selection
    ADD CONSTRAINT workstation_selection_last_instrument_id_fkey FOREIGN KEY (last_instrument_id) REFERENCES instruments.instruments(instrument_id);

ALTER TABLE ONLY measurement.acquisitions
    ADD CONSTRAINT acquisitions_request_id_fkey FOREIGN KEY (request_id) REFERENCES measurement.acquisition_requests(request_id);

ALTER TABLE ONLY scientific_data.artifacts
    ADD CONSTRAINT artifacts_commit_operation_id_fkey FOREIGN KEY (commit_operation_id) REFERENCES scientific_data.commit_operations(commit_operation_id);

ALTER TABLE ONLY scientific_data.staging_chunks
    ADD CONSTRAINT staging_chunks_commit_operation_id_fkey FOREIGN KEY (commit_operation_id) REFERENCES scientific_data.commit_operations(commit_operation_id);
