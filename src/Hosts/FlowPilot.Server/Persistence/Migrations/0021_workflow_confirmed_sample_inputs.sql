ALTER TABLE workflow.runs ADD COLUMN sample_row_id uuid;
ALTER TABLE workflow.runs ALTER COLUMN sample_row_id SET DEFAULT gen_random_uuid();
ALTER TABLE workflow.runs ADD UNIQUE (run_id, sample_row_id);
ALTER TABLE workflow.run_waits ADD UNIQUE (run_id, wait_id);

CREATE TABLE samples.confirmed_sample_inputs (
    run_id uuid PRIMARY KEY,
    row_id uuid NOT NULL,
    wait_id uuid NOT NULL,
    response_key uuid NOT NULL UNIQUE,
    input_revision_id uuid NOT NULL UNIQUE,
    fields jsonb NOT NULL CHECK (jsonb_typeof(fields) = 'array' AND jsonb_array_length(fields) > 0),
    FOREIGN KEY (run_id, row_id) REFERENCES workflow.runs (run_id, sample_row_id),
    FOREIGN KEY (run_id, wait_id) REFERENCES workflow.run_waits (run_id, wait_id)
);
