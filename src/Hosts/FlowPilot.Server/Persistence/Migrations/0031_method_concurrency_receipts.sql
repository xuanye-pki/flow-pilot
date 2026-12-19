ALTER TABLE methods.wavelength_scan_methods
    ADD COLUMN library_version bigint NOT NULL DEFAULT 1 CHECK (library_version > 0);

ALTER TABLE methods.method_folders
    ADD COLUMN library_version bigint NOT NULL DEFAULT 1 CHECK (library_version > 0);

-- Preserve legacy receipts, but do not assign them an issuer after the fact.
ALTER TABLE methods.wavelength_scan_methods
    DROP CONSTRAINT wavelength_scan_methods_create_request_id_key,
    ADD COLUMN create_issuer text NULL,
    ADD COLUMN create_subject text NULL,
    ADD COLUMN create_request_digest bytea NULL,
    ADD CONSTRAINT method_create_receipt_scope CHECK (
        (create_issuer IS NULL AND create_subject IS NULL AND create_request_digest IS NULL)
        OR (create_issuer IS NOT NULL AND create_subject IS NOT NULL AND create_request_digest IS NOT NULL
            AND octet_length(create_request_digest) = 32)
    ),
    ADD CONSTRAINT method_create_receipt_identity
        UNIQUE NULLS NOT DISTINCT (create_request_id, create_issuer, create_subject);

ALTER TABLE methods.wavelength_scan_method_publish_receipts
    DROP CONSTRAINT wavelength_scan_method_publish_receipts_pkey,
    ADD COLUMN issuer text NULL,
    ADD COLUMN subject text NULL,
    ADD COLUMN request_digest bytea NULL,
    ADD CONSTRAINT method_publish_receipt_scope CHECK (
        (actor_key <> 'verified' AND issuer IS NULL AND subject IS NULL AND request_digest IS NULL)
        OR (actor_key = 'verified' AND issuer IS NOT NULL AND subject IS NOT NULL AND request_digest IS NOT NULL
            AND octet_length(request_digest) = 32)
    ),
    ADD CONSTRAINT method_publish_receipt_identity
        UNIQUE NULLS NOT DISTINCT (request_id, issuer, subject, actor_key);
