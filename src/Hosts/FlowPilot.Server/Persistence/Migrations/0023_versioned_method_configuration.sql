-- The six-type configuration model deliberately does not reinterpret old label-only drafts.
-- On a nonempty installation, preserve all data and require a separate migration decision.
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM methods.wavelength_scan_methods) THEN
        RAISE EXCEPTION 'Flow Pilot method configuration v1 requires a new development database; existing methods were not changed.';
    END IF;
END $$;

ALTER TABLE methods.wavelength_scan_methods
    RENAME COLUMN draft_parameters TO draft_configuration;

ALTER TABLE methods.wavelength_scan_methods
    ALTER COLUMN acquisition_type DROP NOT NULL,
    ALTER COLUMN method_type DROP DEFAULT,
    DROP CONSTRAINT wavelength_scan_methods_method_type_check,
    ADD COLUMN create_request_id uuid NOT NULL UNIQUE,
    ADD COLUMN create_request jsonb NOT NULL,
    ADD COLUMN create_response jsonb NOT NULL
        CHECK (jsonb_typeof(create_response) = 'object' AND (create_response -> 'draftVersion') IS NOT DISTINCT FROM '1'::jsonb),
    ADD CONSTRAINT method_configuration_v1 CHECK (
        jsonb_typeof(draft_configuration) = 'object'
        AND draft_configuration ?& ARRAY['schemaVersion', 'methodType', 'instrumentModel']
        AND draft_configuration -> 'schemaVersion' = '1'::jsonb
        AND draft_configuration ->> 'methodType' IS NOT NULL
        AND draft_configuration ->> 'instrumentModel' IS NOT NULL
        AND draft_configuration ->> 'methodType' = method_type
        AND draft_configuration ->> 'instrumentModel' IN ('Lambda 365+', 'Lambda 365', 'Lambda 35 Peak', 'Lambda 45')
        AND method_type IN ('Scan', 'ScanningQuant', 'WavelengthProgram', 'WavelengthQuant', 'TimeDrive', 'ThermalDenaturation')
        AND (method_type <> 'Scan' OR draft_configuration ->> 'instrumentModel' = 'Lambda 35 Peak')
        AND (method_type <> 'ThermalDenaturation' OR draft_configuration ->> 'instrumentModel' <> 'Lambda 35 Peak')
        AND (acquisition_type IS NULL OR (
            method_type = 'Scan' AND draft_configuration ->> 'instrumentModel' = 'Lambda 35 Peak'
        ))
    );

ALTER TABLE methods.wavelength_scan_method_revisions
    ALTER COLUMN method_type DROP DEFAULT,
    DROP CONSTRAINT wavelength_scan_method_revisions_method_type_check,
    ADD CONSTRAINT published_scan_projection_only CHECK (method_type = 'Scan');
