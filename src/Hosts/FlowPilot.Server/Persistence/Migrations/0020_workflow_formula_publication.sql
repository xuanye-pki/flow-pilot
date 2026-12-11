-- Leave existing drafts unversioned. Do not backfill workflow definitions or discard outstanding runs.
ALTER TABLE workflow.definition_drafts
    ADD COLUMN format_version integer;

ALTER TABLE workflow.definition_revisions
    ADD COLUMN published_by text;
