-- 0004_s1_unknown_recovery_confirmations.sql
-- S1-R6: Support one-time anti-blind-sign PreSecurityTechnicalConfirmation for Unknown
-- and recovery-affected operations without mutating historical Unknown state (ADR-0005).

ALTER TABLE instruments.instrument_operations
    ADD COLUMN IF NOT EXISTS requires_recovery_confirmation boolean NOT NULL DEFAULT false;

CREATE TABLE IF NOT EXISTS instruments.technical_confirmation_operations (
    confirmation_id uuid NOT NULL REFERENCES instruments.technical_confirmations(confirmation_id),
    operation_id    uuid NOT NULL REFERENCES instruments.instrument_operations(operation_id),
    PRIMARY KEY (confirmation_id, operation_id)
);

CREATE INDEX IF NOT EXISTS ix_technical_confirmation_operations_operation_id
    ON instruments.technical_confirmation_operations (operation_id);
