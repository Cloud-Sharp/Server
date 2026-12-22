-- trash-lifecycle-ports seed. psql runs it with ON_ERROR_STOP; scenario parameters arrive as psql variables:
--   :live_files, :file_roots_per_day, :folder_roots_per_day, :wide_files, :failed_operations, :share_links, :audit_events
--
-- A steady state seen at 2026-12-22 00:00 UTC. Every day the users trash :file_roots_per_day files and
-- :folder_roots_per_day folders of 100 entries (root, 9 folders, 90 files); as much is purged every day.
--   TRASHED  days 0-30. Day 30 has just passed the 30-day trash retention (RP-77).
--   PURGED   days 0-30. Day 30 has just passed the 30-day metadata retention (RP-81). Their operations are kept for
--            14 days, so days 0-14 still reference a completed PURGE and day 14 is due (RP-80).
-- Mount 1 owns 40% of that, mounts 3-102 share the rest. Mount 2 has 20 trashed files and one trashed folder that holds
-- :wide_files files. Space 21 is DELETING. Rows of one tree are stored together, but trees are scattered over the heap.
BEGIN;
CREATE FUNCTION pg_temp.public_id(id bigint) RETURNS uuid LANGUAGE sql IMMUTABLE AS
$$ SELECT ('00000000-0000-7000-8000-' || lpad(to_hex(id), 12, '0'))::uuid $$;
CREATE FUNCTION pg_temp.days_ago(days numeric) RETURNS timestamptz LANGUAGE sql IMMUTABLE AS
$$ SELECT timestamptz '2026-12-22 00:00:00+00' - days * interval '1 day' $$;
-- The data below is consistent, so skip foreign key checks and allow the entry <-> operation reference cycle.
SET LOCAL session_replication_role = replica;

INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
VALUES (1, pg_temp.public_id(1), 'sqlbench@example.com', 'SQLBENCH@EXAMPLE.COM', 'sqlbench', now(), now());
INSERT INTO spaces (id, public_id, owner_user_id, name, status, deleting_at, created_at, updated_at)
SELECT s, pg_temp.public_id(s), 1, 'sqlbench space ' || s,
       CASE WHEN s = 21 THEN 'DELETING' ELSE 'ACTIVE' END::space_status_t, CASE WHEN s = 21 THEN now() END, now(), now()
FROM generate_series(1, 21) s;
INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
SELECT m, pg_temp.public_id(m), CASE WHEN m <= 2 THEN 1 ELSE 2 + (m - 3) / 5 END, 'sqlbench mount ' || m, 'PRIVATE', now(), now()
FROM generate_series(1, 102) m;

-- tree groups rows that are stored next to each other; root_id is null for live content.
CREATE TEMP TABLE seed_entries (
    id bigint PRIMARY KEY, mount_id bigint NOT NULL, parent_id bigint, is_file boolean NOT NULL, state text NOT NULL,
    tree bigint NOT NULL, root_id bigint, day numeric NOT NULL) ON COMMIT DROP;

-- Live folders: 2,000 in mount 1, 500 in mount 2 and 25 in every other mount. 40% / 10% / 50% of the live files.
INSERT INTO seed_entries SELECT 1000 + g, 1, NULL, false, 'ACTIVE', g, NULL, 400 FROM generate_series(1, 2000) g;
INSERT INTO seed_entries SELECT 3000 + g, 2, NULL, false, 'ACTIVE', g, NULL, 400 FROM generate_series(1, 500) g;
INSERT INTO seed_entries SELECT 10000 + m * 100 + g, m, NULL, false, 'ACTIVE', m * 100 + g, NULL, 400
FROM generate_series(3, 102) m CROSS JOIN generate_series(1, 25) g;
INSERT INTO seed_entries
SELECT 10000000 + g, mount_id,
       CASE mount_id WHEN 1 THEN 1001 + g % 2000 WHEN 2 THEN 3001 + g % 500 ELSE 10001 + mount_id * 100 + g % 25 END,
       true, 'ACTIVE', 10000000 + g, NULL, 40 + g % 360
FROM (SELECT g, CASE WHEN g % 10 < 4 THEN 1 WHEN g % 10 = 4 THEN 2 ELSE 3 + (g / 10) % 100 END AS mount_id
      FROM generate_series(1, :live_files) g) AS live;

-- Trashed trees start at 100,000,000 and purged trees at 200,000,000: base + day * 1,000,000 + n * 1,000 + offset.
CREATE TEMP TABLE seed_roots ON COMMIT DROP AS
SELECT base + day * 1000000 + n * 1000 AS id, base, day, n, n <= :file_roots_per_day AS is_file,
       CASE WHEN n % 10 < 4 THEN 1 ELSE 3 + (day * 7 + n) % 100 END AS mount_id,
       day + n / 1000.0 AS age
FROM (VALUES (100000000::bigint), (200000000::bigint)) AS bases(base) CROSS JOIN generate_series(0, 30) day
CROSS JOIN generate_series(1, :file_roots_per_day + :folder_roots_per_day) n;
INSERT INTO seed_entries
SELECT id, mount_id, CASE WHEN mount_id = 1 THEN 1001 + n * 37 % 2000 ELSE 10001 + mount_id * 100 + n % 25 END,
       is_file, CASE base WHEN 100000000 THEN 'TRASHED' ELSE 'PURGED' END, id, id, age
FROM seed_roots;
INSERT INTO seed_entries
SELECT id + g, mount_id, id, false, CASE base WHEN 100000000 THEN 'TRASHED' ELSE 'PURGED' END, id, id, age
FROM seed_roots CROSS JOIN generate_series(1, 9) g WHERE NOT is_file;
INSERT INTO seed_entries
SELECT id + g, mount_id, id + g / 10, true, CASE base WHEN 100000000 THEN 'TRASHED' ELSE 'PURGED' END, id, id, age
FROM seed_roots CROSS JOIN generate_series(10, 99) g WHERE NOT is_file;
INSERT INTO seed_entries VALUES (300000000, 2, 3001, false, 'TRASHED', 300000000, 300000000, 5);
INSERT INTO seed_entries
SELECT 300000000 + g, 2, 300000000, true, 'TRASHED', 300000000, 300000000, 5 FROM generate_series(1, :wide_files) g;
INSERT INTO seed_entries
SELECT 310000000 + g, 2, 3001 + g, true, 'TRASHED', 310000000 + g, 310000000 + g, g FROM generate_series(1, 20) g;

-- An entry in the trash references its TRASH operation, a purged one its PURGE operation until RP-80 clears it.
INSERT INTO directory_entries (id, public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                               lifecycle_status, created_by_user_id, version, created_at, updated_at, trashed_at, purged_at,
                               trash_operation_id)
SELECT e.id, pg_temp.public_id(e.id), m.space_id, e.mount_id, e.parent_id,
       CASE WHEN is_file THEN 'FILE' ELSE 'FOLDER' END::directory_entry_type_t,
       'entry-' || md5(e.id::text), 'ENTRY-' || upper(md5(e.id::text)), e.state::content_lifecycle_status_t, 1, 1,
       pg_temp.days_ago(day + 60), pg_temp.days_ago(day),
       CASE e.state WHEN 'TRASHED' THEN pg_temp.days_ago(day) WHEN 'PURGED' THEN pg_temp.days_ago(day + 30) END,
       CASE e.state WHEN 'PURGED' THEN pg_temp.days_ago(day) END,
       CASE WHEN e.state = 'TRASHED' OR (e.state = 'PURGED' AND day < 15) THEN root_id END
FROM seed_entries e JOIN mounts m ON m.id = e.mount_id
ORDER BY hashint8(tree), e.id;
INSERT INTO folders (id, mount_id) SELECT id, mount_id FROM seed_entries WHERE NOT is_file ORDER BY hashint8(tree), id;
INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, scan_status, latest_metadata_analysis_id)
SELECT id, mount_id, 'local', 'objects/' || id, 1000 + abs(hashint8(id)) % 10000000, 'SKIPPED', id
FROM seed_entries WHERE is_file ORDER BY hashint8(tree), id;

-- Every file has one metadata result, and every third file one tag.
INSERT INTO file_analyses (id, public_id, file_id, mount_id, analysis_type, status, schema_version, execution_sequence, attempt,
                           result_json, created_at, started_at, completed_at)
SELECT id, pg_temp.public_id(id), id, mount_id, 'METADATA', 'COMPLETED', 1, 1, 1, '{"magikaGroup":"code"}',
       pg_temp.days_ago(day + 60), pg_temp.days_ago(day + 60), pg_temp.days_ago(day + 60)
FROM seed_entries WHERE is_file ORDER BY hashint8(tree), id;
INSERT INTO tags (id, public_id, space_id, name, normalized_name, color, created_by_user_id, created_at, updated_at)
SELECT s, pg_temp.public_id(s), s, 'tag', 'TAG', '#112233', 1, now(), now() FROM generate_series(1, 21) s;
INSERT INTO file_tags (space_id, mount_id, file_id, tag_id, created_by_user_id, created_at)
SELECT m.space_id, e.mount_id, e.id, m.space_id, 1, pg_temp.days_ago(day + 60)
FROM seed_entries e JOIN mounts m ON m.id = e.mount_id WHERE is_file AND e.id % 3 = 0 ORDER BY hashint8(tree), e.id;

-- Operation IDs equal the root entry ID. Purged roots of day 0 also keep the completed TRASH that nothing references.
CREATE TEMP TABLE seed_operations ON COMMIT DROP AS
SELECT id, mount_id, 'TRASH' AS operation_type, id AS target_id, is_file, 'COMPLETED' AS status, day AS age
FROM seed_entries WHERE id = root_id AND state = 'TRASHED'
UNION ALL
SELECT id, mount_id, 'PURGE', id, is_file, 'COMPLETED', day FROM seed_entries WHERE id = root_id AND state = 'PURGED' AND day < 15
UNION ALL
SELECT id + 500, mount_id, 'TRASH', id, is_file, 'COMPLETED', day + 30 FROM seed_entries
WHERE id = root_id AND state = 'PURGED' AND day < 1
UNION ALL
SELECT 400000000 + g, e.mount_id, 'RESTORE', e.id, true, 'COMPLETED', g % 15 FROM generate_series(1, 1500) g
JOIN seed_entries e ON e.id = 10000000 + g * 7
UNION ALL
SELECT 500000000 + g, e.mount_id, 'TRASH', e.id, true, 'FAILED', g % 90 + g / 10000.0 FROM generate_series(1, :failed_operations) g
JOIN seed_entries e ON e.id = 10020000 + g * 3;
INSERT INTO trash_operations (id, public_id, space_id, mount_id, requested_by_user_id, operation_type, target_type, file_id,
                              folder_id, status, attempt, last_error_code, created_at, updated_at, started_at, completed_at)
SELECT o.id, pg_temp.public_id(o.id), m.space_id, o.mount_id, CASE WHEN o.operation_type <> 'PURGE' THEN 1 END,
       o.operation_type::trash_operation_type_t, CASE WHEN is_file THEN 'FILE' ELSE 'FOLDER' END::target_type_t,
       CASE WHEN is_file THEN target_id END, CASE WHEN NOT is_file THEN target_id END, o.status::trash_operation_status_t, 1,
       CASE WHEN o.status = 'FAILED' THEN 'TRASH_RETRY_EXHAUSTED' END, pg_temp.days_ago(age), pg_temp.days_ago(age),
       pg_temp.days_ago(age), pg_temp.days_ago(age)
FROM seed_operations o JOIN mounts m ON m.id = o.mount_id ORDER BY age DESC, o.id;

-- Links on live files, plus 20 on file roots whose metadata is due.
INSERT INTO share_links (public_id, space_id, mount_id, created_by_user_id, token_hash, target_type, file_id, created_at, updated_at)
SELECT pg_temp.public_id(e.id), m.space_id, e.mount_id, 1, md5(e.id::text) || md5('sqlbench' || e.id), 'FILE', e.id, now(), now()
FROM seed_entries e JOIN mounts m ON m.id = e.mount_id
WHERE e.id BETWEEN 10000001 AND 10000000 + :share_links
   OR e.id IN (SELECT 230000000 + g * 1000 FROM generate_series(1, 20) g);
INSERT INTO audit_events (event_id, event_type, actor_type, actor_user_id, actor_public_id, subject_type, subject_public_id, space_id,
                          space_public_id, outcome, metadata_json, occurred_at, created_at)
SELECT gen_random_uuid(), 'TRASH_OPERATION_REQUESTED', 'USER', 1, pg_temp.public_id(1), 'FILE', gen_random_uuid(), 1 + g % 21,
       pg_temp.public_id(1 + g % 21), 'SUCCESS', '{}', pg_temp.days_ago(365.0 * (:audit_events - g) / :audit_events), now()
FROM generate_series(1, :audit_events) g;

SELECT setval(pg_get_serial_sequence('directory_entries', 'id'), 600000000);
SELECT setval(pg_get_serial_sequence('trash_operations', 'id'), 600000000);
SELECT setval(pg_get_serial_sequence('file_analyses', 'id'), 600000000);
COMMIT;
