CREATE SCHEMA samples;

CREATE TABLE samples.confirmed_sample_inputs (
    run_id uuid NOT NULL,
    row_id uuid NOT NULL,
    wait_id uuid NOT NULL,
    response_key uuid NOT NULL,
    input_revision_id uuid NOT NULL,
    fields jsonb NOT NULL,
    CONSTRAINT confirmed_sample_inputs_fields_check CHECK (((jsonb_typeof(fields) = 'array'::text) AND (jsonb_array_length(fields) > 0)))
);

CREATE TABLE samples.samples (
    sample_id uuid NOT NULL,
    name text NOT NULL,
    created_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT samples_name_check CHECK (((char_length(name) >= 1) AND (char_length(name) <= 200)))
);

ALTER TABLE ONLY samples.confirmed_sample_inputs
    ADD CONSTRAINT confirmed_sample_inputs_input_revision_id_key UNIQUE (input_revision_id);

ALTER TABLE ONLY samples.confirmed_sample_inputs
    ADD CONSTRAINT confirmed_sample_inputs_pkey PRIMARY KEY (run_id);

ALTER TABLE ONLY samples.confirmed_sample_inputs
    ADD CONSTRAINT confirmed_sample_inputs_response_key_key UNIQUE (response_key);

ALTER TABLE ONLY samples.samples
    ADD CONSTRAINT samples_pkey PRIMARY KEY (sample_id);

ALTER TABLE ONLY samples.confirmed_sample_inputs
    ADD CONSTRAINT confirmed_sample_inputs_run_id_row_id_fkey FOREIGN KEY (run_id, row_id) REFERENCES workflow.runs(run_id, sample_row_id);

ALTER TABLE ONLY samples.confirmed_sample_inputs
    ADD CONSTRAINT confirmed_sample_inputs_run_id_wait_id_fkey FOREIGN KEY (run_id, wait_id) REFERENCES workflow.run_waits(run_id, wait_id);
