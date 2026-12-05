ALTER TABLE instruments.instruments
    ALTER COLUMN serial_number DROP NOT NULL,
    ADD COLUMN device_source text CHECK (device_source IN ('physical', 'simulator')),
    ADD COLUMN tier text CHECK (tier IN ('high-end', 'mid-range')),
    ADD COLUMN location text CHECK (char_length(location) <= 128),
    ADD COLUMN notes text CHECK (char_length(notes) <= 512),
    ADD COLUMN verified_at_utc timestamptz CHECK (verified_at_utc IS NULL OR serial_number IS NOT NULL),
    ADD COLUMN archived_at_utc timestamptz;

ALTER TABLE instruments.workstation_selection
    ADD COLUMN default_instrument_id text REFERENCES instruments.instruments(instrument_id);
