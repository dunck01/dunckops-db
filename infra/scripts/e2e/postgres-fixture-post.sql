\set ON_ERROR_STOP on
BEGIN;
DO $guard$
BEGIN
  IF current_database() !~ '^e2e_fixture_[a-z0-9_]+$' THEN
    RAISE EXCEPTION 'fixture.database_not_authorized';
  END IF;
  IF NOT EXISTS (SELECT 1 FROM e2e_recovery_fixture.manifest WHERE phase = 'cut') OR
     EXISTS (SELECT 1 FROM e2e_recovery_fixture.manifest WHERE phase = 'post') THEN
    RAISE EXCEPTION 'fixture.invalid_phase';
  END IF;
END $guard$;
-- No deletes, no extension installation and no writes outside this new schema.
INSERT INTO e2e_recovery_fixture.items
SELECT n, 'committed-after-target-' || n::text FROM generate_series(102, 120) n;
UPDATE e2e_recovery_fixture.items SET payload = 'changed-after-target' WHERE id = 1;
INSERT INTO e2e_recovery_fixture.manifest
SELECT 'post', clock_timestamp(), pg_current_wal_insert_lsn(), count(*),
       md5(string_agg(id::text || ':' || payload, '|' ORDER BY id))
FROM e2e_recovery_fixture.items;
COMMIT;
SELECT phase, observed_at, expected_count, content_md5,
       clock_timestamp() AS observed_after_commit_at,
       pg_current_wal_flush_lsn() AS observed_after_commit_flush_lsn
FROM e2e_recovery_fixture.manifest ORDER BY observed_at;
