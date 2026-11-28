-- 0003_s1_frozen_permit_sessions.sql
-- S1-R3: Persist frozen ConnectionSessionId and AccessSessionId alongside AuthorityEpoch
-- on instruments.instrument_operations when Armed is issued (ADR-0002 §3).

ALTER TABLE instruments.instrument_operations
    ADD COLUMN IF NOT EXISTS connection_session_id text NULL,
    ADD COLUMN IF NOT EXISTS access_session_id text NULL;
