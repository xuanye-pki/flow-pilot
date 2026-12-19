ALTER TABLE methods.wavelength_scan_method_revisions
    ADD COLUMN publication jsonb NULL CHECK (jsonb_typeof(publication) = 'object'),
    ADD UNIQUE (method_id, revision_id),
    ADD UNIQUE (method_id, draft_version, revision_id);

-- Previous Scan revisions did not store publication provenance. Do not manufacture it.
ALTER TABLE methods.wavelength_scan_methods
    ADD FOREIGN KEY (method_id, latest_published_revision_id)
        REFERENCES methods.wavelength_scan_method_revisions (method_id, revision_id);

CREATE TABLE methods.wavelength_scan_method_publish_receipts (
    actor_key text NOT NULL,
    request_id uuid NOT NULL,
    method_id uuid NOT NULL,
    draft_version bigint NOT NULL CHECK (draft_version > 0),
    revision_id uuid NOT NULL,
    PRIMARY KEY (actor_key, request_id),
    FOREIGN KEY (method_id, draft_version, revision_id)
        REFERENCES methods.wavelength_scan_method_revisions (method_id, draft_version, revision_id)
);
