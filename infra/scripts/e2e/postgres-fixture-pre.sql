\set ON_ERROR_STOP on
BEGIN;
DO $guard$
BEGIN
  IF current_database() !~ '^e2e_fixture_[a-z0-9_]+$' THEN
    RAISE EXCEPTION 'fixture.database_not_authorized';
  END IF;
END $guard$;
-- Deliberately no IF NOT EXISTS/upsert: a second execution must fail, not
-- silently reseed or overwrite a fixture whose first outcome was uncertain.
CREATE SCHEMA e2e_recovery_fixture;
CREATE TABLE e2e_recovery_fixture.items (id integer PRIMARY KEY, payload text NOT NULL);
CREATE TABLE e2e_recovery_fixture.manifest (
  phase text PRIMARY KEY,
  observed_at timestamptz NOT NULL,
  observed_insert_lsn pg_lsn NOT NULL,
  expected_count bigint NOT NULL,
  content_md5 text NOT NULL
);
INSERT INTO e2e_recovery_fixture.items
SELECT n, 'synthetic-' || lpad(n::text, 3, '0') FROM generate_series(1, 100) n;
INSERT INTO e2e_recovery_fixture.manifest
SELECT 'pre', clock_timestamp(), pg_current_wal_insert_lsn(), count(*),
       md5(string_agg(id::text || ':' || payload, '|' ORDER BY id))
FROM e2e_recovery_fixture.items;
COMMIT;
SELECT phase, observed_at, expected_count, content_md5,
       clock_timestamp() AS observed_after_commit_at,
       pg_current_wal_flush_lsn() AS observed_after_commit_flush_lsn
FROM e2e_recovery_fixture.manifest WHERE phase = 'pre';
