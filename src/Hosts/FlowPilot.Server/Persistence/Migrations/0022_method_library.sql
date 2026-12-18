CREATE TABLE methods.method_folders (
    folder_id uuid PRIMARY KEY,
    parent_folder_id uuid NULL REFERENCES methods.method_folders (folder_id),
    name text NOT NULL CHECK (char_length(name) BETWEEN 1 AND 200),
    CHECK (folder_id IS DISTINCT FROM parent_folder_id)
);

CREATE UNIQUE INDEX ux_method_folders_root_name
    ON methods.method_folders (lower(name)) WHERE parent_folder_id IS NULL;
CREATE UNIQUE INDEX ux_method_folders_sibling_name
    ON methods.method_folders (parent_folder_id, lower(name)) WHERE parent_folder_id IS NOT NULL;

ALTER TABLE methods.wavelength_scan_methods
    ADD COLUMN folder_id uuid NULL REFERENCES methods.method_folders (folder_id),
    ADD COLUMN updated_by text NULL;

CREATE INDEX ix_wavelength_scan_methods_folder_id ON methods.wavelength_scan_methods (folder_id);
