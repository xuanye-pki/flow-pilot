CREATE SCHEMA IF NOT EXISTS samples;
CREATE SCHEMA IF NOT EXISTS workflow;
CREATE SCHEMA IF NOT EXISTS scientific_processing;

CREATE TABLE IF NOT EXISTS samples.chianti_samples (
    sample_id uuid PRIMARY KEY,
    number text NOT NULL,
    name text NOT NULL
);

CREATE TABLE IF NOT EXISTS workflow.chianti_published (
    revision integer PRIMARY KEY,
    document jsonb NOT NULL
);

CREATE TABLE IF NOT EXISTS workflow.chianti_runs (
    run_id uuid PRIMARY KEY,
    state text NOT NULL,
    started_at_utc timestamptz NOT NULL,
    last_checked_at_utc timestamptz NOT NULL DEFAULT now(),
    document jsonb NOT NULL
);

CREATE INDEX IF NOT EXISTS chianti_runs_active ON workflow.chianti_runs (last_checked_at_utc, started_at_utc, run_id)
    WHERE state IN ('Scanning', 'Calculating');

CREATE UNIQUE INDEX IF NOT EXISTS chianti_run_result ON workflow.chianti_runs ((document #>> '{registration,resultId}'))
    WHERE state = 'Completed';

CREATE TABLE IF NOT EXISTS scientific_processing.colour_intensity_calculations (
    calculation_id uuid PRIMARY KEY,
    document jsonb NOT NULL
);
