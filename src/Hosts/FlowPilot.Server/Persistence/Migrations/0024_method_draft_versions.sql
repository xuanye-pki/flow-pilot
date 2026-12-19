CREATE TABLE methods.wavelength_scan_method_draft_versions (
    method_id uuid NOT NULL REFERENCES methods.wavelength_scan_methods(method_id),
    draft_version bigint NOT NULL CHECK (draft_version > 0),
    name text NOT NULL,
    description text NULL,
    draft_configuration jsonb NOT NULL CHECK (jsonb_typeof(draft_configuration) = 'object'),
    saved_at_utc timestamptz NOT NULL,
    saved_by text NULL,
    PRIMARY KEY (method_id, draft_version)
);

-- Preserve the current snapshot of every 0023 method. Earlier overwritten drafts cannot be recovered here.
-- The legacy updated_at/by are last method metadata, not necessarily a draft-save time or author.
INSERT INTO methods.wavelength_scan_method_draft_versions (
    method_id, draft_version, name, description, draft_configuration, saved_at_utc, saved_by
)
SELECT method_id, draft_version, name, description, draft_configuration, updated_at_utc, updated_by
FROM methods.wavelength_scan_methods;
