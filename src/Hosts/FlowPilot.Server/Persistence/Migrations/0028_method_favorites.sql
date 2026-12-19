CREATE TABLE methods.method_favorites (
    issuer varchar(512) NOT NULL,
    subject varchar(512) NOT NULL,
    method_id uuid NOT NULL REFERENCES methods.wavelength_scan_methods(method_id) ON DELETE CASCADE,
    PRIMARY KEY (issuer, subject, method_id)
);
