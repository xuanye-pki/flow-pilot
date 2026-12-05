CREATE SCHEMA IF NOT EXISTS samples;

CREATE TABLE samples.samples (
    sample_id uuid PRIMARY KEY,
    name text NOT NULL CHECK (char_length(name) BETWEEN 1 AND 200),
    created_at_utc timestamptz NOT NULL DEFAULT NOW()
);

CREATE TABLE workflow.runs (
    run_id uuid PRIMARY KEY,
    revision_id uuid NOT NULL REFERENCES workflow.definition_revisions (revision_id),
    sample_id uuid NOT NULL,
    sample_name text NOT NULL CHECK (char_length(sample_name) BETWEEN 1 AND 200),
    status text NOT NULL,
    current_node_id text NOT NULL,
    preparation_wait_id uuid NOT NULL UNIQUE,
    preparation_response_key uuid,
    preparation_operator_name text,
    preparation_confirmed_at_utc timestamptz,
    started_at_utc timestamptz NOT NULL DEFAULT NOW(),
    CHECK ((preparation_response_key IS NULL) = (preparation_operator_name IS NULL)),
    CHECK ((preparation_response_key IS NULL) = (preparation_confirmed_at_utc IS NULL))
);
