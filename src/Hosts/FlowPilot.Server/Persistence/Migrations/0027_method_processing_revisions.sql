-- Processing configuration versions are immutable content identities, independently of
-- acquisition publication. Existing drafts predate processing configuration and remain null.
ALTER TABLE methods.wavelength_scan_methods
    ADD COLUMN processing_revision text NULL;

ALTER TABLE methods.wavelength_scan_method_draft_versions
    ADD COLUMN processing_revision text NULL;

CREATE INDEX ix_method_draft_versions_processing_revision
    ON methods.wavelength_scan_method_draft_versions (method_id, processing_revision, draft_version)
    WHERE processing_revision IS NOT NULL;
