\set ON_ERROR_STOP on
BEGIN;
DO $guard$
BEGIN
  IF current_database() !~ '^e2e_fixture_[a-z0-9_]+$' THEN
    RAISE EXCEPTION 'fixture.database_not_authorized';
  END IF;
  IF NOT EXISTS (SELECT 1 FROM e2e_recovery_fixture.manifest WHERE phase = 'pre') OR
     EXISTS (SELECT 1 FROM e2e_recovery_fixture.manifest WHERE phase IN ('cut', 'post')) THEN
    RAISE EXCEPTION 'fixture.invalid_phase';
  END IF;
END $guard$;
-- Execute only after the coordinator has recorded a verified PRE full backup.
INSERT INTO e2e_recovery_fixture.items VALUES (101, 'committed-before-target');
INSERT INTO e2e_recovery_fixture.manifest
SELECT 'cut', clock_timestamp(), pg_current_wal_insert_lsn(), count(*),
       md5(string_agg(id::text || ':' || payload, '|' ORDER BY id))
FROM e2e_recovery_fixture.items;
COMMIT;
-- This is a post-commit observation, NOT a transaction commit timestamp or
-- proof that the target is recoverable. No POST transaction may start before
-- the coordinator captures and privately records this output.
SELECT phase, observed_at, expected_count, content_md5,
       clock_timestamp() AS candidate_target_time,
       pg_current_wal_flush_lsn() AS observed_after_commit_flush_lsn
FROM e2e_recovery_fixture.manifest WHERE phase = 'cut';
