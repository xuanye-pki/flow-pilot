-- Link copies to the exact committed source draft; do not rewrite legacy methods or receipts.
ALTER TABLE methods.wavelength_scan_methods
    ADD COLUMN copied_from_method_id uuid NULL,
    ADD COLUMN copied_from_draft_version bigint NULL,
    ADD COLUMN copy_operation text NULL,
    ADD CONSTRAINT method_copy_origin_complete CHECK (
        (copied_from_method_id IS NULL AND copied_from_draft_version IS NULL AND copy_operation IS NULL)
        OR (copied_from_method_id IS NOT NULL AND copied_from_draft_version IS NOT NULL
            AND copy_operation IS NOT NULL AND copy_operation IN ('Clone', 'SaveAs'))
    ),
    ADD CONSTRAINT method_copy_origin_draft_version_fkey
        FOREIGN KEY (copied_from_method_id, copied_from_draft_version)
        REFERENCES methods.wavelength_scan_method_draft_versions(method_id, draft_version);
