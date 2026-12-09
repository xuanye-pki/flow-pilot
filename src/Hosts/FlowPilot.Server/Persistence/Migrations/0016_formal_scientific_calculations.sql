CREATE TABLE scientific_processing.calculation_executions (
    calculation_id uuid PRIMARY KEY,
    request_key text NOT NULL UNIQUE,
    basis jsonb NOT NULL,
    settlement jsonb,
    accepted_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_calculation_executions_pending
    ON scientific_processing.calculation_executions (accepted_at, calculation_id)
    WHERE settlement IS NULL;

CREATE TABLE scientific_data.calculation_artifacts (
    calculation_id uuid PRIMARY KEY,
    artifact_id uuid NOT NULL UNIQUE,
    format_id text NOT NULL,
    content_sha256 text NOT NULL,
    content bytea NOT NULL
);

-- Do not treat the empty test/development database baseline as permission to erase historical data.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM scientific_processing.workflow_colour_calculations)
        OR EXISTS (SELECT 1 FROM workflow.runs WHERE result_execution->>'calculationId' IS NOT NULL)
    THEN
        RAISE EXCEPTION 'Legacy POC calculation data is present; this migration requires an empty legacy result store.';
    END IF;
END;
$$;
DROP TABLE scientific_processing.workflow_colour_calculations;
