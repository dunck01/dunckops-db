\set ON_ERROR_STOP on
-- Read-only and suitable for the UI SQL client on an approved fixture restore.
SELECT current_database() AS database_name, pg_is_in_recovery() AS in_recovery,
       count(*) AS row_count,
       md5(string_agg(id::text || ':' || payload, '|' ORDER BY id)) AS content_md5,
       count(*) FILTER (WHERE id = 101) AS before_target_marker,
       count(*) FILTER (WHERE id BETWEEN 102 AND 120) AS after_target_markers,
       count(*) FILTER (WHERE id = 1 AND payload = 'changed-after-target') AS after_target_update
FROM e2e_recovery_fixture.items;
