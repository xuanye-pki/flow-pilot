CREATE SCHEMA workflow;

CREATE TABLE workflow.definition_drafts (
    definition_id text NOT NULL,
    version bigint NOT NULL,
    definition jsonb NOT NULL,
    positions jsonb NOT NULL,
    format_version integer,
    CONSTRAINT definition_drafts_version_check CHECK ((version > 0))
);

CREATE TABLE workflow.definition_revisions (
    revision_id uuid NOT NULL,
    definition_id text NOT NULL,
    revision_number integer NOT NULL,
    draft_version bigint NOT NULL,
    execution_plan jsonb NOT NULL,
    published_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    published_by text,
    CONSTRAINT definition_revisions_draft_version_check CHECK ((draft_version > 0)),
    CONSTRAINT definition_revisions_revision_number_check CHECK ((revision_number > 0))
);

CREATE TABLE workflow.run_waits (
    wait_id uuid NOT NULL,
    run_id uuid NOT NULL,
    node_id text NOT NULL,
    node_title text NOT NULL,
    role text NOT NULL,
    instruction text NOT NULL,
    created_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    response_key uuid,
    operator_name text,
    confirmed_at_utc timestamp with time zone,
    next_node_id text,
    CONSTRAINT run_waits_check CHECK (((response_key IS NULL) = (operator_name IS NULL))),
    CONSTRAINT run_waits_check1 CHECK (((response_key IS NULL) = (confirmed_at_utc IS NULL))),
    CONSTRAINT run_waits_role_check CHECK ((role = ANY (ARRAY['preparation'::text, 'review'::text])))
);

CREATE TABLE workflow.runs (
    run_id uuid NOT NULL,
    revision_id uuid NOT NULL,
    sample_id uuid NOT NULL,
    sample_name text NOT NULL,
    status text NOT NULL,
    current_node_id text NOT NULL,
    preparation_wait_id uuid,
    preparation_response_key uuid,
    preparation_operator_name text,
    preparation_confirmed_at_utc timestamp with time zone,
    started_at_utc timestamp with time zone DEFAULT now() NOT NULL,
    scan_execution jsonb,
    result_execution jsonb,
    scan_executions jsonb DEFAULT '[]'::jsonb NOT NULL,
    calculation_executions jsonb DEFAULT '[]'::jsonb NOT NULL,
    registration_execution jsonb,
    sample_row_id uuid DEFAULT gen_random_uuid(),
    CONSTRAINT runs_check CHECK (((preparation_response_key IS NULL) = (preparation_operator_name IS NULL))),
    CONSTRAINT runs_check1 CHECK (((preparation_response_key IS NULL) = (preparation_confirmed_at_utc IS NULL))),
    CONSTRAINT runs_sample_name_check CHECK (((char_length(sample_name) >= 1) AND (char_length(sample_name) <= 200)))
);

ALTER TABLE ONLY workflow.definition_drafts
    ADD CONSTRAINT definition_drafts_pkey PRIMARY KEY (definition_id);

ALTER TABLE ONLY workflow.definition_revisions
    ADD CONSTRAINT definition_revisions_definition_id_draft_version_key UNIQUE (definition_id, draft_version);

ALTER TABLE ONLY workflow.definition_revisions
    ADD CONSTRAINT definition_revisions_definition_id_revision_number_key UNIQUE (definition_id, revision_number);

ALTER TABLE ONLY workflow.definition_revisions
    ADD CONSTRAINT definition_revisions_pkey PRIMARY KEY (revision_id);

ALTER TABLE ONLY workflow.run_waits
    ADD CONSTRAINT run_waits_pkey PRIMARY KEY (wait_id);

ALTER TABLE ONLY workflow.run_waits
    ADD CONSTRAINT run_waits_run_id_node_id_key UNIQUE (run_id, node_id);

ALTER TABLE ONLY workflow.run_waits
    ADD CONSTRAINT run_waits_run_id_wait_id_key UNIQUE (run_id, wait_id);

ALTER TABLE ONLY workflow.runs
    ADD CONSTRAINT runs_pkey PRIMARY KEY (run_id);

ALTER TABLE ONLY workflow.runs
    ADD CONSTRAINT runs_preparation_wait_id_key UNIQUE (preparation_wait_id);

ALTER TABLE ONLY workflow.runs
    ADD CONSTRAINT runs_run_id_sample_row_id_key UNIQUE (run_id, sample_row_id);

ALTER TABLE ONLY workflow.definition_revisions
    ADD CONSTRAINT definition_revisions_definition_id_fkey FOREIGN KEY (definition_id) REFERENCES workflow.definition_drafts(definition_id);

ALTER TABLE ONLY workflow.run_waits
    ADD CONSTRAINT run_waits_run_id_fkey FOREIGN KEY (run_id) REFERENCES workflow.runs(run_id);

ALTER TABLE ONLY workflow.runs
    ADD CONSTRAINT runs_revision_id_fkey FOREIGN KEY (revision_id) REFERENCES workflow.definition_revisions(revision_id);
