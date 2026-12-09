ALTER TABLE scientific_processing.calculation_executions
    ADD COLUMN recovery jsonb,
    ADD COLUMN retries integer NOT NULL DEFAULT 0 CHECK (retries >= 0),
    ADD COLUMN next_attempt_at timestamptz;

CREATE INDEX ix_calculation_executions_recovery
    ON scientific_processing.calculation_executions (COALESCE(next_attempt_at, accepted_at), calculation_id)
    WHERE settlement IS NULL AND (recovery IS NULL OR next_attempt_at IS NOT NULL);
