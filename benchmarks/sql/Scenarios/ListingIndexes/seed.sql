-- Space 1 has 1M entries across two mounts and 10k tags. Space 2 adds 50k entries and 1k tags.
-- The first mount has 30 root folders, 20k root files and 100k files directly under folder 1.
BEGIN;

INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
VALUES (1, gen_random_uuid(), 'sqlbench@example.com', 'SQLBENCH@EXAMPLE.COM', 'sqlbench', now(), now());
INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
SELECT n, gen_random_uuid(), 1, 'space-' || n, now(), now() FROM generate_series(1, 2) n;
INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
SELECT n, gen_random_uuid(), (n + 1) / 2, 'mount-' || n, 'PRIVATE', now(), now() FROM generate_series(1, 3) n;

-- The parent and subtype rows below match by construction. Skip per-row FK triggers for the bulk load.
SET LOCAL session_replication_role = replica;
WITH entries AS (
    SELECT n,
           CASE WHEN n <= 800000 THEN 1 WHEN n <= 1000000 THEN 2 ELSE 3 END AS mount_id,
           CASE WHEN n <= 30 THEN NULL
                WHEN n <= 1030 THEN 2
                WHEN n <= 101030 THEN 1
                WHEN n <= 121030 THEN NULL
                WHEN n <= 800000 THEN 31 + n % 1000 END AS parent_id,
           CASE WHEN n <= 1030 THEN 'ACTIVE'
                WHEN n % 20 = 0 THEN 'TRASHED'
                WHEN n % 101 = 0 THEN 'TRASHING'
                WHEN n % 103 = 0 THEN 'RESTORING'
                ELSE 'ACTIVE' END::content_lifecycle_status_t AS status,
           timestamptz '2026-01-01 00:00:00+00' + (n / 4) * interval '1 second' AS changed
    FROM generate_series(1, 1050000) n
)
INSERT INTO directory_entries (id, public_id, space_id, mount_id, parent_folder_id, entry_type, name,
                               normalized_name, lifecycle_status, created_by_user_id, created_at, updated_at, trashed_at)
SELECT n, ('00000000-0000-7000-8000-' || lpad(to_hex(n), 12, '0'))::uuid, (mount_id + 1) / 2, mount_id, parent_id,
       CASE WHEN n <= 1030 THEN 'FOLDER' ELSE 'FILE' END::directory_entry_type_t,
       'entry-' || n, 'ENTRY-' || n, status, 1, changed - interval '1 day', changed,
       CASE WHEN status IN ('TRASHED', 'RESTORING') THEN changed END
FROM entries;

INSERT INTO folders (id, mount_id) SELECT id, mount_id FROM directory_entries WHERE entry_type = 'FOLDER';
INSERT INTO files (id, mount_id, storage_object_key, size_bytes, mime_type, scan_status)
SELECT id, mount_id, 'objects/' || id, id * 7919 % 104857600, 'application/octet-stream', 'PASSED'
FROM directory_entries WHERE entry_type = 'FILE';

INSERT INTO tags (id, public_id, space_id, name, normalized_name, color, status, created_by_user_id,
                  created_at, updated_at, deleted_at)
SELECT n, ('00000000-0000-7000-9000-' || lpad(to_hex(n), 12, '0'))::uuid, CASE WHEN n <= 10000 THEN 1 ELSE 2 END,
       'tag-' || n, 'TAG-' || n, '#123ABC', CASE WHEN n % 20 = 0 THEN 'DELETED' ELSE 'ACTIVE' END::tag_status_t,
       1, created, created + interval '1 day', CASE WHEN n % 20 = 0 THEN created + interval '1 day' END
FROM (SELECT n, timestamptz '2026-01-01 00:00:00+00' + (n / 4) * interval '1 second' AS created
      FROM generate_series(1, 11000) n) tags;

SELECT setval(pg_get_serial_sequence('users', 'id'), 1);
SELECT setval(pg_get_serial_sequence('spaces', 'id'), 2);
SELECT setval(pg_get_serial_sequence('mounts', 'id'), 3);
SELECT setval(pg_get_serial_sequence('directory_entries', 'id'), 1050000);
SELECT setval(pg_get_serial_sequence('tags', 'id'), 11000);
COMMIT;
