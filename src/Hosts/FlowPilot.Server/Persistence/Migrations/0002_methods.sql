CREATE SCHEMA methods;

CREATE TABLE methods.method_folders (
    folder_id uuid PRIMARY KEY,
    parent_folder_id uuid REFERENCES methods.method_folders CHECK (parent_folder_id <> folder_id),
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 200),
    library_version bigint NOT NULL DEFAULT 1 CHECK (library_version > 0)
);
CREATE UNIQUE INDEX uq_folder_sibling_name ON methods.method_folders
    (parent_folder_id, lower(btrim(name))) NULLS NOT DISTINCT;

CREATE TABLE methods.methods (
    method_id uuid PRIMARY KEY,
    folder_id uuid REFERENCES methods.method_folders,
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 200),
    description text,
    instrument_tier text NOT NULL DEFAULT 'mid-range' CHECK (instrument_tier = 'mid-range'),
    instrument_model text NOT NULL CHECK (instrument_model IN ('Lambda 35 Peak','Lambda 365','Lambda 365+')),
    method_type text NOT NULL CHECK (method_type IN ('Scan','ScanningQuant','WavelengthProgram',
        'WavelengthQuant','TimeDrive','ThermalDenaturation')),
    acquisition_type text,
    copied_from_method_id uuid CHECK (copied_from_method_id <> method_id),
    copied_from_draft_version bigint CHECK (copied_from_draft_version > 0),
    source_revision_id uuid CHECK (source_revision_id IS NULL OR copied_from_method_id IS NOT NULL),
    copy_operation text,
    library_version bigint NOT NULL DEFAULT 1 CHECK (library_version > 0),
    draft_version bigint NOT NULL DEFAULT 1 CHECK (draft_version > 0),
    lifecycle_status text NOT NULL DEFAULT 'draft'
        CHECK (lifecycle_status IN ('draft','unlocked','locked','reviewed','approved')),
    method_version integer NOT NULL DEFAULT 1 CHECK (method_version > 0),
    approvals jsonb NOT NULL DEFAULT '[]' CHECK (jsonb_typeof(approvals) = 'array'),
    created_at_utc timestamptz NOT NULL DEFAULT now(),
    updated_at_utc timestamptz NOT NULL DEFAULT now(),
    updated_by text,
    archived_at_utc timestamptz,
    archived_by text,
    CHECK ((archived_at_utc IS NULL) = (archived_by IS NULL)),
    UNIQUE (method_id, method_type, instrument_model, instrument_tier)
);
CREATE UNIQUE INDEX uq_active_method_name ON methods.methods
    (folder_id, lower(btrim(name))) NULLS NOT DISTINCT WHERE archived_at_utc IS NULL;
CREATE INDEX ix_methods_folder ON methods.methods(folder_id);
CREATE INDEX ix_active_methods_model_type ON methods.methods(instrument_tier, instrument_model, method_type)
    WHERE archived_at_utc IS NULL;

CREATE FUNCTION methods.valid_configuration(c jsonb) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$
    SELECT (jsonb_typeof(c) = 'object' AND NOT (c ? 'instrumentModel' OR c ? 'instrumentTier')
        AND c->'schemaVersion' = '1'::jsonb AND c->>'schemaVersion' = '1'
        AND jsonb_typeof(c->'methodType') = 'string'
        AND jsonb_typeof(c#>'{processing,preProcessChain}') = 'array'
        AND jsonb_typeof(c#>'{processing,postProcessChain}') = 'array') IS TRUE
$$;

CREATE TABLE methods.method_revisions (
    revision_id uuid PRIMARY KEY,
    method_id uuid NOT NULL,
    method_name text NOT NULL CHECK (btrim(method_name) <> ''),
    method_description text,
    instrument_tier text NOT NULL DEFAULT 'mid-range',
    instrument_model text NOT NULL,
    method_type text NOT NULL,
    FOREIGN KEY (method_id, method_type, instrument_model, instrument_tier)
        REFERENCES methods.methods(method_id, method_type, instrument_model, instrument_tier),
    revision_number integer NOT NULL CHECK (revision_number > 0),
    draft_version bigint NOT NULL CHECK (draft_version > 0),
    base_revision_id uuid CHECK (base_revision_id <> revision_id),
    UNIQUE (method_id, revision_id),
    UNIQUE (method_id, revision_number),
    UNIQUE (method_id, draft_version),
    FOREIGN KEY (method_id, base_revision_id) REFERENCES methods.method_revisions(method_id, revision_id),
    configuration jsonb NOT NULL CHECK (methods.valid_configuration(configuration)
        AND configuration->>'methodType' = method_type),
    published_at_utc timestamptz NOT NULL DEFAULT now(),
    published_by text,
    semantic_digest text NOT NULL,
    acquisition_type text,
    parameters jsonb,
    effective_lamp_switch_wavelength_nm integer,
    expected_point_count integer CHECK (expected_point_count > 0),
    publication jsonb,
    CHECK (acquisition_type IS NULL OR (acquisition_type = 'MpWavelengthScan' AND method_type = 'Scan'
        AND instrument_model = 'Lambda 35 Peak' AND parameters IS NOT NULL
        AND expected_point_count IS NOT NULL AND publication IS NOT NULL))
);
ALTER TABLE methods.methods ADD FOREIGN KEY (copied_from_method_id, source_revision_id)
    REFERENCES methods.method_revisions(method_id, revision_id);

CREATE FUNCTION methods.reject_revision_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Published method revisions are immutable';
END
$$;
CREATE TRIGGER immutable_revision BEFORE UPDATE OR DELETE ON methods.method_revisions
    FOR EACH ROW EXECUTE FUNCTION methods.reject_revision_change();

CREATE TABLE methods.method_drafts (
    method_id uuid PRIMARY KEY REFERENCES methods.methods ON DELETE CASCADE,
    draft_version bigint NOT NULL CHECK (draft_version > 0),
    base_revision_id uuid,
    FOREIGN KEY (method_id, base_revision_id) REFERENCES methods.method_revisions(method_id, revision_id),
    configuration jsonb NOT NULL CHECK (methods.valid_configuration(configuration)),
    updated_at_utc timestamptz NOT NULL DEFAULT now(),
    updated_by text
);

CREATE TABLE methods.method_favorites (
    issuer varchar(512) NOT NULL,
    subject varchar(512) NOT NULL,
    method_id uuid NOT NULL REFERENCES methods.methods ON DELETE CASCADE,
    PRIMARY KEY (issuer, subject, method_id)
);
CREATE INDEX ix_favorites_method ON methods.method_favorites(method_id);

CREATE TABLE methods.method_create_receipts (
    create_request_id uuid NOT NULL,
    create_request jsonb NOT NULL,
    create_response jsonb NOT NULL,
    create_issuer text,
    create_subject text,
    create_request_digest bytea,
    CHECK ((create_issuer IS NULL) = (create_subject IS NULL)
        AND (create_issuer IS NULL) = (create_request_digest IS NULL)),
    UNIQUE NULLS NOT DISTINCT (create_issuer, create_subject, create_request_id)
);
CREATE TABLE methods.method_publish_receipts (
    actor_key text NOT NULL,
    expected_library_version bigint,
    request_id uuid NOT NULL,
    method_id uuid NOT NULL,
    draft_version bigint NOT NULL CHECK (draft_version > 0),
    revision_id uuid NOT NULL,
    issuer text,
    subject text,
    request_digest bytea,
    CHECK ((actor_key = 'verified') = (issuer IS NOT NULL)
        AND (issuer IS NULL) = (subject IS NULL) AND (issuer IS NULL) = (request_digest IS NULL)),
    FOREIGN KEY (method_id, revision_id) REFERENCES methods.method_revisions(method_id, revision_id),
    UNIQUE NULLS NOT DISTINCT (actor_key, issuer, subject, request_id)
);

-- The optional wire section and a pair of empty chains represent the same editor state.
CREATE FUNCTION methods.editor_configuration(c jsonb) RETURNS jsonb LANGUAGE sql IMMUTABLE AS $$
    SELECT CASE WHEN c->'processing' = '{"preProcessChain":[],"postProcessChain":[]}'::jsonb
        THEN c - 'processing' ELSE c END
$$;

-- The editor can open a published version without creating a draft.
CREATE VIEW methods.method_heads AS
SELECT m.*, method_id::text AS method_code,
    EXISTS (SELECT FROM methods.method_drafts d WHERE d.method_id = m.method_id) AS has_draft,
    methods.editor_configuration(COALESCE((SELECT configuration FROM methods.method_drafts d WHERE d.method_id = m.method_id),
        (SELECT configuration FROM methods.method_revisions r WHERE r.method_id = m.method_id
            ORDER BY revision_number DESC LIMIT 1))) || jsonb_build_object('instrumentModel', instrument_model) AS draft_configuration,
    (SELECT revision_id FROM methods.method_revisions r WHERE r.method_id = m.method_id ORDER BY revision_number DESC LIMIT 1) AS latest_published_revision_id,
    (SELECT max(revision_number) FROM methods.method_revisions r WHERE r.method_id = m.method_id) AS latest_published_revision_number,
    (SELECT draft_version FROM methods.method_revisions r WHERE r.method_id = m.method_id ORDER BY revision_number DESC LIMIT 1) AS latest_published_draft_version,
    (SELECT published_at_utc FROM methods.method_revisions r WHERE r.method_id = m.method_id ORDER BY revision_number DESC LIMIT 1) AS latest_published_at_utc
FROM methods.methods m;

CREATE VIEW methods.method_approvals AS
SELECT m.method_id, a.*
FROM methods.methods m CROSS JOIN LATERAL jsonb_to_recordset(m.approvals) AS a(
    event_id uuid, action text, from_status text, to_status text, from_version integer,
    to_version integer, draft_version bigint, revision_id uuid, actor_name text, actor_issuer text,
    actor_subject text, auth_mode text, reason text, request_id uuid, request_digest bytea,
    created_at_utc timestamptz);
