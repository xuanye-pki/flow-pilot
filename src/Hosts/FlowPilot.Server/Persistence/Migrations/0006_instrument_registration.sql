ALTER TABLE instruments.instruments
    ADD COLUMN display_name text,
    ADD COLUMN host text,
    ADD COLUMN port integer CHECK (port BETWEEN 1 AND 65535);

CREATE TABLE instruments.workstation_selection (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    active_instrument_id text REFERENCES instruments.instruments(instrument_id),
    last_instrument_id text REFERENCES instruments.instruments(instrument_id)
);

INSERT INTO instruments.workstation_selection (active_instrument_id, last_instrument_id)
SELECT instrument_id, instrument_id
FROM instruments.instrument_runtime
WHERE active_operation_id IS NOT NULL OR requires_operator_confirmation
ORDER BY updated_at_utc DESC
LIMIT 1;
