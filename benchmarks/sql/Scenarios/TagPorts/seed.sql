-- tag-ports seed. psql runs it with ON_ERROR_STOP; scenario parameters arrive as psql variables: :tags, :files
-- Ids, PublicIds, names and timestamps are deterministic, and TagPortsScenario builds the same values:
--   tag n (1..6 * :tags)  id n, PublicId 00000000-0000-7000-9000-<n as 12 hex digits>,
--                         Space 1 when n % 6 = 0 (its k-th tag is n = 6k), otherwise one of 97 noise Spaces (2..98),
--                         DELETED when n % 7 = 0, created_at 2026-01-01 + (n / 12) * 2 seconds, so Space 1's tags
--                         6k and 6(k + 1) share a timestamp when k is even,
--                         normalized_name upper(first 6 hex digits of md5(n)) || '-' || n, so the NAME order is random.
--   The first 15 tags of every Space are automatic tags named after a Magika group (magika:image ... magika:unknown).
--   In Space 1 they are n = 6..90; magika:executable (n = 42) and magika:database (n = 84) are DELETED and keep their key.
--   file f (1..:files)    entry and file id f in Space 1, Mount 2 when f % 4 = 0, otherwise Mount 1.
-- Links of file f: f % 8 user links to skewed ACTIVE user tags of Space 1 (ordinal 16 + u^3 * (:tags - 16)),
-- one automatic link unless f % 10 = 0, and two removed links when f % 5 = 0. Rows are stored in the order the links
-- were added (up to 30 days after the file), so one file's links sit on different heap pages as they would in production.
BEGIN;

-- The rows below are consistent by construction. Skip per-row FK triggers for the bulk load; CHECK and unique
-- constraints still apply.
SET LOCAL session_replication_role = replica;

INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
VALUES (1, '00000000-0000-7000-a000-000000000001', 'sqlbench@example.com', 'SQLBENCH@EXAMPLE.COM', 'sqlbench', now(), now());
INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
SELECT g, ('00000000-0000-7000-b000-' || lpad(to_hex(g), 12, '0'))::uuid, 1, 'space-' || g, now(), now()
FROM generate_series(1, 98) g;
INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
SELECT g, ('00000000-0000-7000-c000-' || lpad(to_hex(g), 12, '0'))::uuid, 1, 'mount-' || g, 'PRIVATE', now(), now()
FROM generate_series(1, 2) g;

INSERT INTO directory_entries (id, public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                               lifecycle_status, created_by_user_id, version, created_at, updated_at)
SELECT f, ('00000000-0000-7000-8000-' || lpad(to_hex(f), 12, '0'))::uuid, 1, CASE WHEN f % 4 = 0 THEN 2 ELSE 1 END, NULL,
       'FILE', 'file-' || f || '.bin', 'FILE-' || f || '.BIN', 'ACTIVE', 1, 1,
       timestamptz '2026-01-01 00:00:00+00' + f * interval '1 second',
       timestamptz '2026-01-01 00:00:00+00' + f * interval '1 second'
FROM generate_series(1::bigint, :files) f;

INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, mime_type, scan_status)
SELECT f, CASE WHEN f % 4 = 0 THEN 2 ELSE 1 END, 'local', 'objects/' || f, (f * 7919) % 104857600,
       'application/octet-stream', 'PASSED'
FROM generate_series(1::bigint, :files) f;

CREATE TEMP TABLE seed_tags AS
SELECT n, space_id, deleted, created_at, row_number() OVER (PARTITION BY space_id ORDER BY n) AS ordinal
FROM (
    SELECT n, CASE WHEN n % 6 = 0 THEN 1 ELSE 2 + n % 97 END AS space_id, n % 7 = 0 AS deleted,
           timestamptz '2026-01-01 00:00:00+00' + (n / 12) * interval '2 seconds' AS created_at
    FROM generate_series(1::bigint, 6 * :tags) n
) AS t;

INSERT INTO tags (id, public_id, space_id, name, normalized_name, color, status, created_by_user_id, auto_tag_key,
                  version, created_at, updated_at, deleted_at)
SELECT t.n, ('00000000-0000-7000-9000-' || lpad(to_hex(t.n), 12, '0'))::uuid, t.space_id,
       coalesce(g.name, lower(substr(md5(t.n::text), 1, 6)) || '-' || t.n),
       coalesce(upper(g.name), upper(substr(md5(t.n::text), 1, 6)) || '-' || t.n),
       '#' || upper(substr(md5('color-' || t.n), 1, 6)),
       CASE WHEN t.deleted THEN 'DELETED' ELSE 'ACTIVE' END::tag_status_t,
       CASE WHEN g.name IS NULL THEN 1 END,
       'magika:' || g.name,
       CASE WHEN t.deleted THEN 2 ELSE 1 END,
       t.created_at,
       CASE WHEN t.deleted THEN t.created_at + interval '1 day' ELSE t.created_at END,
       CASE WHEN t.deleted THEN t.created_at + interval '1 day' END
FROM seed_tags t
LEFT JOIN (VALUES (1, 'image'), (2, 'video'), (3, 'audio'), (4, 'document'), (5, 'code'), (6, 'text'),
                  (7, 'executable'), (8, 'archive'), (9, 'font'), (10, 'spreadsheet'), (11, 'presentation'),
                  (12, 'ebook'), (13, 'model'), (14, 'database'), (15, 'unknown')) AS g(ordinal, name)
    ON g.ordinal = t.ordinal
ORDER BY t.n;

-- A user pick k is a Space 1 tag ordinal in 16..:tags; ordinals divisible by 7 are DELETED tags, so they move to k - 1.
CREATE TEMP TABLE seed_links AS
SELECT DISTINCT ON (f, tag_id) f, tag_id, 1::bigint AS created_by_user_id, created_at, NULL::timestamptz AS deleted_at
FROM (
    SELECT f, j, 6 * CASE WHEN k % 7 = 0 THEN k - 1 ELSE k END AS tag_id,
           timestamptz '2026-01-01 00:00:00+00' + f * interval '1 second'
               + ((f * 31 + j * 17) % 43200) * interval '1 minute' AS created_at
    FROM generate_series(1::bigint, :files) f
    CROSS JOIN LATERAL generate_series(0, f % 8 - 1) j
    CROSS JOIN LATERAL (
        SELECT 16 + floor(power(((f * 7919 + j * 104729) % 1000003) / 1000003.0, 3) * (:tags - 16))::bigint AS k
    ) AS pick
) AS user_links
ORDER BY f, tag_id, j;

INSERT INTO seed_links
SELECT f, 6 * CASE WHEN 1 + f % 13 = 7 THEN 15 ELSE 1 + f % 13 END, NULL::bigint,
       timestamptz '2026-01-01 00:00:00+00' + f * interval '1 second' + interval '1 minute', NULL::timestamptz
FROM generate_series(1::bigint, :files) f
WHERE f % 10 <> 0;

INSERT INTO seed_links
SELECT f, 6 * CASE WHEN k % 7 = 0 THEN k - 1 ELSE k END, 1::bigint, created_at, created_at + interval '1 day'
FROM (
    SELECT f, timestamptz '2026-01-01 00:00:00+00' + f * interval '1 second'
                  + ((f * 37 + j * 13) % 43200) * interval '1 minute' AS created_at,
           16 + floor(power(((f * 6151 + j * 92821) % 1000003) / 1000003.0, 3) * (:tags - 16))::bigint AS k
    FROM generate_series(5::bigint, :files, 5) f
    CROSS JOIN generate_series(10, 11) j
) AS removed;

INSERT INTO file_tags (space_id, mount_id, file_id, tag_id, created_by_user_id, created_at, deleted_at)
SELECT 1, CASE WHEN f % 4 = 0 THEN 2 ELSE 1 END, f, tag_id, created_by_user_id, created_at, deleted_at
FROM seed_links
ORDER BY created_at, f, tag_id;

SELECT setval(pg_get_serial_sequence('users', 'id'), 1);
SELECT setval(pg_get_serial_sequence('spaces', 'id'), 98);
SELECT setval(pg_get_serial_sequence('mounts', 'id'), 2);
SELECT setval(pg_get_serial_sequence('directory_entries', 'id'), :files);
SELECT setval(pg_get_serial_sequence('tags', 'id'), 6 * :tags);

COMMIT;
