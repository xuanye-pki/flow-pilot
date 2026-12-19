-- Permit validated offline Scan drafts for the three reference models.
-- The native acquisition column and immutable published revisions remain restricted.
ALTER TABLE methods.wavelength_scan_methods
    DROP CONSTRAINT method_configuration_v1,
    ADD CONSTRAINT method_configuration_v1 CHECK (
        jsonb_typeof(draft_configuration) = 'object'
        AND draft_configuration ?& ARRAY['schemaVersion', 'methodType', 'instrumentModel']
        AND draft_configuration -> 'schemaVersion' = '1'::jsonb
        AND draft_configuration ->> 'methodType' IS NOT NULL
        AND draft_configuration ->> 'instrumentModel' IS NOT NULL
        AND draft_configuration ->> 'methodType' = method_type
        AND draft_configuration ->> 'instrumentModel' IN ('Lambda 365+', 'Lambda 365', 'Lambda 35 Peak', 'Lambda 45')
        AND method_type IN ('Scan', 'ScanningQuant', 'WavelengthProgram', 'WavelengthQuant', 'TimeDrive', 'ThermalDenaturation')
        AND (method_type <> 'Scan' OR CASE
            WHEN draft_configuration ->> 'instrumentModel' = 'Lambda 35 Peak' THEN
                jsonb_typeof(draft_configuration -> 'acquisition') IS NOT DISTINCT FROM 'object'
                AND NOT (draft_configuration ? 'referenceAcquisition')
            ELSE
                jsonb_typeof(draft_configuration -> 'referenceAcquisition') IS NOT DISTINCT FROM 'object'
                AND NOT (draft_configuration ? 'acquisition')
        END)
        AND (method_type <> 'ThermalDenaturation' OR draft_configuration ->> 'instrumentModel' <> 'Lambda 35 Peak')
        AND (acquisition_type IS NULL OR (
            method_type = 'Scan' AND draft_configuration ->> 'instrumentModel' = 'Lambda 35 Peak'
        ))
    );
