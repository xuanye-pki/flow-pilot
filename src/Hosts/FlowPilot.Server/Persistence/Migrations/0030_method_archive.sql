ALTER TABLE methods.wavelength_scan_methods
    ADD COLUMN archived_at_utc timestamptz NULL,
    ADD COLUMN archived_by text NULL,
    ADD CONSTRAINT ck_method_archive_actor
        CHECK ((archived_at_utc IS NULL) = (archived_by IS NULL));
