-- Pre-0019 workflow drafts, revisions and runs are not supported by the new execution model.
-- Use a fresh workflow database for this upgrade; do not upgrade in place if those records must remain usable.
ALTER TABLE workflow.runs
    ALTER COLUMN preparation_wait_id DROP NOT NULL;

CREATE TABLE IF NOT EXISTS workflow.run_waits (
    wait_id uuid PRIMARY KEY,
    run_id uuid NOT NULL REFERENCES workflow.runs (run_id),
    node_id text NOT NULL,
    node_title text NOT NULL,
    role text NOT NULL CHECK (role IN ('preparation', 'review')),
    instruction text NOT NULL,
    created_at_utc timestamptz NOT NULL DEFAULT NOW(),
    response_key uuid,
    operator_name text,
    confirmed_at_utc timestamptz,
    next_node_id text,
    UNIQUE (run_id, node_id),
    CHECK ((response_key IS NULL) = (operator_name IS NULL)),
    CHECK ((response_key IS NULL) = (confirmed_at_utc IS NULL))
);

ALTER TABLE workflow.runs
    ADD COLUMN IF NOT EXISTS scan_executions jsonb NOT NULL DEFAULT '[]'::jsonb,
    ADD COLUMN IF NOT EXISTS calculation_executions jsonb NOT NULL DEFAULT '[]'::jsonb,
    ADD COLUMN IF NOT EXISTS registration_execution jsonb;
