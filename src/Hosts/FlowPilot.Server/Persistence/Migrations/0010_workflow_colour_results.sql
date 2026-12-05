CREATE SCHEMA IF NOT EXISTS scientific_processing;

CREATE TABLE scientific_processing.workflow_colour_calculations (
    calculation_id uuid PRIMARY KEY,
    run_id uuid NOT NULL,
    calculation_node_id text NOT NULL,
    calculation jsonb NOT NULL,
    UNIQUE (run_id, calculation_node_id)
);

ALTER TABLE workflow.runs ADD COLUMN result_execution jsonb;
