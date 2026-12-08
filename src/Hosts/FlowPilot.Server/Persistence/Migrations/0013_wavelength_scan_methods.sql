CREATE SCHEMA IF NOT EXISTS methods;

CREATE SEQUENCE IF NOT EXISTS methods.wavelength_scan_method_code_seq
    AS bigint
    START WITH 1
    INCREMENT BY 1;

CREATE TABLE IF NOT EXISTS methods.wavelength_scan_methods (
    method_id uuid PRIMARY KEY,
    method_code text NOT NULL UNIQUE,
    acquisition_type text NOT NULL CHECK (acquisition_type = 'MpWavelengthScan'),
    name text NOT NULL,
    description text NULL,
    draft_version bigint NOT NULL CHECK (draft_version > 0),
    draft_parameters jsonb NOT NULL,
    latest_published_revision_id uuid NULL,
    latest_published_revision_number integer NULL,
    latest_published_draft_version bigint NULL,
    latest_published_at_utc timestamptz NULL,
    created_at_utc timestamptz NOT NULL DEFAULT NOW(),
    updated_at_utc timestamptz NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS methods.wavelength_scan_method_revisions (
    revision_id uuid PRIMARY KEY,
    method_id uuid NOT NULL REFERENCES methods.wavelength_scan_methods (method_id),
    method_code text NOT NULL,
    method_name text NOT NULL,
    method_description text NULL,
    acquisition_type text NOT NULL CHECK (acquisition_type = 'MpWavelengthScan'),
    revision_number integer NOT NULL CHECK (revision_number > 0),
    draft_version bigint NOT NULL CHECK (draft_version > 0),
    parameters jsonb NOT NULL,
    effective_lamp_switch_wavelength_nm integer NULL,
    expected_point_count integer NOT NULL CHECK (expected_point_count > 0),
    semantic_digest text NOT NULL,
    published_at_utc timestamptz NOT NULL DEFAULT NOW(),
    UNIQUE (method_id, revision_number),
    UNIQUE (method_id, draft_version)
);

CREATE INDEX IF NOT EXISTS ix_wavelength_scan_methods_updated_at
    ON methods.wavelength_scan_methods (updated_at_utc DESC);

CREATE INDEX IF NOT EXISTS ix_wavelength_scan_method_revisions_published_at
    ON methods.wavelength_scan_method_revisions (published_at_utc DESC);
