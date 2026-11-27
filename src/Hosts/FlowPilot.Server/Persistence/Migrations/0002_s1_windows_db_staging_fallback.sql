-- 0002_s1_windows_db_staging_fallback.sql
-- Additive migration supporting database-persisted staging chunk payloads when
-- IDurableFilePublisher.RequiresDatabaseStagingFallback is true (e.g. unverified Windows NTFS hosts).

ALTER TABLE scientific_data.staging_chunks
    ADD COLUMN IF NOT EXISTS payload_bytes bytea NULL;
