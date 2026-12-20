-- Bookkeeping only. The default startup path does not create example folders or drafts.
CREATE TABLE methods.method_library_examples (
    seed_version integer PRIMARY KEY,
    folders_created boolean NOT NULL,
    drafts_seeded boolean NOT NULL DEFAULT false
);
