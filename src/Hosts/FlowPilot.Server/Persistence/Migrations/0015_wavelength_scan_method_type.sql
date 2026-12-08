ALTER TABLE methods.wavelength_scan_methods
    ADD COLUMN method_type text NOT NULL DEFAULT 'Scan'
        CHECK (method_type IN ('Scan', 'ScanningQuant', 'Timedrive', 'WavelengthQuant', 'WavelengthProgram'));

ALTER TABLE methods.wavelength_scan_method_revisions
    ADD COLUMN method_type text NOT NULL DEFAULT 'Scan'
        CHECK (method_type IN ('Scan', 'ScanningQuant', 'Timedrive', 'WavelengthQuant', 'WavelengthProgram'));
