CREATE SCHEMA IF NOT EXISTS workflow;

CREATE TABLE IF NOT EXISTS workflow.definition_drafts (
    definition_id text PRIMARY KEY,
    version bigint NOT NULL CHECK (version > 0),
    definition jsonb NOT NULL,
    positions jsonb NOT NULL
);

CREATE TABLE IF NOT EXISTS workflow.definition_revisions (
    revision_id uuid PRIMARY KEY,
    definition_id text NOT NULL REFERENCES workflow.definition_drafts (definition_id),
    revision_number integer NOT NULL CHECK (revision_number > 0),
    draft_version bigint NOT NULL CHECK (draft_version > 0),
    execution_plan jsonb NOT NULL,
    published_at_utc timestamptz NOT NULL DEFAULT NOW(),
    UNIQUE (definition_id, revision_number),
    UNIQUE (definition_id, draft_version)
);
