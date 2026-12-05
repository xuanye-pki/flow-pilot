ALTER TABLE instruments.instruments RENAME COLUMN model TO protocol_model;

ALTER TABLE instruments.instruments
    ALTER COLUMN protocol_model DROP NOT NULL,
    ADD COLUMN model text CHECK (char_length(model) BETWEEN 1 AND 128),
    ADD CONSTRAINT ck_instruments_model_present CHECK (model IS NOT NULL OR protocol_model IS NOT NULL),
    ADD CONSTRAINT ck_instruments_serial_protocol CHECK (serial_number IS NULL OR protocol_model IS NOT NULL);
