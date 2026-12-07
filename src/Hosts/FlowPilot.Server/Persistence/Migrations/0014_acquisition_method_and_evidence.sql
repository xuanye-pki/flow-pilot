ALTER TABLE measurement.acquisitions
    ADD COLUMN IF NOT EXISTS method_id uuid NULL,
    ADD COLUMN IF NOT EXISTS method_revision_id uuid NULL,
    ADD COLUMN IF NOT EXISTS method_revision_number integer NULL,
    ADD COLUMN IF NOT EXISTS measurement_mode text NOT NULL DEFAULT 'Absorbance',
    ADD COLUMN IF NOT EXISTS result_unit text NOT NULL DEFAULT 'A',
    ADD COLUMN IF NOT EXISTS device_evidence_json jsonb NULL;

CREATE INDEX IF NOT EXISTS ix_acquisitions_method_revision_id
    ON measurement.acquisitions (method_revision_id)
    WHERE method_revision_id IS NOT NULL;
