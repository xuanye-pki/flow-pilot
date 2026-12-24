CREATE TABLE methods.method_lifecycle_events (
    event_id uuid PRIMARY KEY,
    method_id uuid NOT NULL REFERENCES methods.wavelength_scan_methods (method_id),
    action text NOT NULL CHECK (action IN ('lock', 'unlock', 'review', 'approve')),
    from_status text NOT NULL CHECK (from_status IN ('draft', 'unlocked', 'locked', 'reviewed', 'approved')),
    to_status text NOT NULL CHECK (to_status IN ('draft', 'unlocked', 'locked', 'reviewed', 'approved')),
    from_version integer NOT NULL CHECK (from_version > 0),
    to_version integer NOT NULL CHECK (to_version > 0),
    draft_version bigint NOT NULL CHECK (draft_version > 0),
    revision_id uuid NULL,
    actor_name text NOT NULL CHECK (length(btrim(actor_name)) > 0 AND length(actor_name) <= 128),
    actor_issuer text NULL,
    actor_subject text NULL,
    auth_mode text NOT NULL CHECK (auth_mode IN ('verified', 'pre_security')),
    reason text NOT NULL CHECK (length(btrim(reason)) > 0 AND length(reason) <= 500),
    request_id uuid NULL,
    request_digest bytea NULL,
    created_at_utc timestamptz NOT NULL DEFAULT NOW(),
    CHECK (
        (action = 'unlock' AND to_status = 'unlocked' AND to_version = from_version + 1)
        OR (action <> 'unlock' AND to_version = from_version)
    ),
    CHECK (
        (auth_mode = 'verified' AND actor_issuer IS NOT NULL AND actor_subject IS NOT NULL)
        OR (auth_mode = 'pre_security' AND actor_issuer IS NULL AND actor_subject IS NULL)
    ),
    FOREIGN KEY (method_id, revision_id)
        REFERENCES methods.wavelength_scan_method_revisions (method_id, revision_id)
);

CREATE UNIQUE INDEX ux_method_lifecycle_events_request_id
    ON methods.method_lifecycle_events (request_id)
    WHERE request_id IS NOT NULL;

CREATE INDEX ix_method_lifecycle_events_method_created
    ON methods.method_lifecycle_events (method_id, created_at_utc DESC, event_id DESC);
