ALTER TABLE methods.wavelength_scan_methods
    ADD COLUMN lifecycle_status text NOT NULL DEFAULT 'draft'
        CHECK (lifecycle_status IN ('draft', 'unlocked', 'locked', 'reviewed', 'approved')),
    ADD COLUMN method_version integer NOT NULL DEFAULT 1 CHECK (method_version > 0);
