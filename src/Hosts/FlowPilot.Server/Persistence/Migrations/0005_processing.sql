CREATE SCHEMA scientific_processing;

CREATE TABLE scientific_processing.calculation_executions (
    calculation_id uuid NOT NULL,
    request_key text NOT NULL,
    basis jsonb NOT NULL,
    settlement jsonb,
    accepted_at timestamp with time zone DEFAULT now() NOT NULL,
    recovery jsonb,
    retries integer DEFAULT 0 NOT NULL,
    next_attempt_at timestamp with time zone,
    CONSTRAINT calculation_executions_retries_check CHECK ((retries >= 0))
);

ALTER TABLE ONLY scientific_processing.calculation_executions
    ADD CONSTRAINT calculation_executions_pkey PRIMARY KEY (calculation_id);

ALTER TABLE ONLY scientific_processing.calculation_executions
    ADD CONSTRAINT calculation_executions_request_key_key UNIQUE (request_key);

CREATE INDEX ix_calculation_executions_recovery ON scientific_processing.calculation_executions USING btree (COALESCE(next_attempt_at, accepted_at), calculation_id) WHERE ((settlement IS NULL) AND ((recovery IS NULL) OR (next_attempt_at IS NOT NULL)));
