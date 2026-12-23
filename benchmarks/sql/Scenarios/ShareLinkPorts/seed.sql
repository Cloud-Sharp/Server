-- share-link-ports seed. psql runs it with ON_ERROR_STOP; scenario parameters arrive as psql variables:
--   :files, :links
--
-- A steady state seen at 2026-12-22 00:00 UTC. Links were created evenly over the last 365 days in id order, so created_at,
-- public_id and the heap order agree and the links of one mount are scattered over the heap.
--   Mount 1 owns 40% of the files and 10% of the links, mount 2 has 1/1000 of the links, mounts 3-102 share the rest.
--   Status: 60% ACTIVE, 5% DISABLED, 20% REVOKED, 15% EXPIRED. Ended links are kept for 90 days (SH-14), so revoked_at and
--   expires_at of ended links fall in the last 91 days: day 90-91 is due for RP-93. Half of the live links expire within
--   180 days and every 501st link that is live has just expired and is due for RP-91.
--   85% of the links share files, 15% share folders.
-- On top of that: 100 files in mount 3 with 10 live links each (RP-92 worst case), one file in mount 1 with 60 links, and
-- PURGED files of the last 31 days of which every 25th still has a link (RP-94).
BEGIN;
CREATE FUNCTION pg_temp.public_id(id bigint) RETURNS uuid LANGUAGE sql IMMUTABLE AS
$$ SELECT ('00000000-0000-7000-8000-' || lpad(to_hex(id), 12, '0'))::uuid $$;
CREATE FUNCTION pg_temp.days_ago(days numeric) RETURNS timestamptz LANGUAGE sql IMMUTABLE AS
$$ SELECT timestamptz '2026-12-22 00:00:00+00' - days * interval '1 day' $$;
-- Deterministic pseudo random number in [0, 1).
CREATE FUNCTION pg_temp.rnd(id bigint, salt integer) RETURNS numeric LANGUAGE sql IMMUTABLE AS
$$ SELECT (hashint8(id * 31 + salt)::bigint + 2147483648) / 4294967296.0 $$;
-- The data below is consistent, so skip foreign key checks.
SET LOCAL session_replication_role = replica;

INSERT INTO users (id, public_id, email, normalized_email, password_hash, display_name, created_at, updated_at)
SELECT u, pg_temp.public_id(u), 'user' || u || '@example.com', 'USER' || u || '@EXAMPLE.COM', 'sqlbench', 'User ' || u, now(), now()
FROM generate_series(1, 200) u;
INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
SELECT s, pg_temp.public_id(s), 1, 'sqlbench space ' || s, now(), now() FROM generate_series(1, 21) s;
INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
SELECT m, pg_temp.public_id(m), CASE WHEN m <= 2 THEN 1 ELSE 2 + (m - 3) / 5 END, 'sqlbench mount ' || m, 'PRIVATE', now(), now()
FROM generate_series(1, 102) m;

-- Folders: 5,000 in mount 1 (100 roots, 900 below them, 4,000 below those), 50 in every other mount, and a chain of 100
-- folders in mount 1 (900001-900100). Files sit in the third level of mount 1.
CREATE TEMP TABLE seed_entries (
    id bigint PRIMARY KEY, mount_id bigint NOT NULL, parent_id bigint, is_file boolean NOT NULL,
    purged_day numeric) ON COMMIT DROP;
INSERT INTO seed_entries SELECT 1000 + g, 1,
    CASE WHEN g <= 100 THEN NULL WHEN g <= 1000 THEN 1001 + g % 100 ELSE 1101 + g % 900 END, false FROM generate_series(1, 5000) g;
INSERT INTO seed_entries SELECT 10000 + m * 100 + g, m, CASE WHEN g > 10 THEN 10001 + m * 100 + g % 10 END, false
FROM generate_series(2, 102) m CROSS JOIN generate_series(1, 50) g;
INSERT INTO seed_entries SELECT 900000 + g, 1, CASE WHEN g > 1 THEN 900000 + g - 1 END, false FROM generate_series(1, 100) g;
INSERT INTO seed_entries
SELECT 10000000 + g, mount_id, CASE mount_id WHEN 1 THEN 2001 + g % 4000 ELSE 10011 + mount_id * 100 + g % 40 END, true
FROM (SELECT g, CASE WHEN g % 10 < 4 THEN 1 ELSE 2 + (g / 10 * 7 + g % 10) % 101 END AS mount_id FROM generate_series(1, :files) g) AS live;
INSERT INTO seed_entries VALUES (20000000, 1, 900100, true), (20000001, 1, 2001, true);
INSERT INTO seed_entries SELECT 30000000 + g, 3, 10311 + g % 40, true FROM generate_series(1, 100) g;
INSERT INTO seed_entries SELECT 40000000 + g, 1, 2001 + g % 4000, true, g / 500.0 FROM generate_series(1, 15500) g;

INSERT INTO directory_entries (id, public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                               lifecycle_status, created_by_user_id, version, created_at, updated_at, trashed_at, purged_at)
SELECT e.id, pg_temp.public_id(e.id), m.space_id, e.mount_id, e.parent_id,
       CASE WHEN is_file THEN 'FILE' ELSE 'FOLDER' END::directory_entry_type_t,
       'entry-' || md5(e.id::text), 'ENTRY-' || upper(md5(e.id::text)),
       CASE WHEN purged_day IS NULL THEN 'ACTIVE' ELSE 'PURGED' END::content_lifecycle_status_t, 1, 1,
       pg_temp.days_ago(400), pg_temp.days_ago(400), pg_temp.days_ago(purged_day + 30), pg_temp.days_ago(purged_day)
FROM seed_entries e JOIN mounts m ON m.id = e.mount_id ORDER BY hashint8(e.id);
INSERT INTO folders (id, mount_id) SELECT id, mount_id FROM seed_entries WHERE NOT is_file ORDER BY hashint8(id);
INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, mime_type, scan_status)
SELECT id, mount_id, 'local', 'objects/' || id, 1000 + abs(hashint8(id)) % 10000000, 'text/plain', 'SKIPPED'
FROM seed_entries WHERE is_file ORDER BY hashint8(id);

-- Pick the target first; it decides the mount. Positions pair links with random entries of the same mount.
CREATE TEMP TABLE seed_targets ON COMMIT DROP AS
SELECT id, mount_id, is_file, row_number() OVER (PARTITION BY mount_id, is_file ORDER BY hashint8(id * 7)) - 1 AS position,
       count(*) OVER (PARTITION BY mount_id, is_file) AS total
FROM seed_entries WHERE purged_day IS NULL AND id < 20000000;
CREATE INDEX ON seed_targets (mount_id, is_file, position);
ANALYZE seed_targets;
CREATE TEMP TABLE seed_links ON COMMIT DROP AS
SELECT l.g AS id, l.mount_id, t.id AS target_id, l.is_file, 365.0 * (:links - l.g + 1) / :links AS age,
       pg_temp.rnd(l.g, 1) AS status_rnd, pg_temp.rnd(l.g, 2) AS time_rnd, l.g % 501 = 0 AS due
FROM (SELECT g, CASE WHEN g % 10 = 0 THEN 1 WHEN g % 1000 = 1 THEN 2 ELSE 3 + hashint8(g)::bigint % 50 + 50 END AS mount_id,
             pg_temp.rnd(g, 3) >= 0.15 AS is_file
      FROM generate_series(1, :links) g) AS l
JOIN (SELECT DISTINCT mount_id, is_file, total FROM seed_targets) AS c ON c.mount_id = l.mount_id AND c.is_file = l.is_file
JOIN seed_targets t ON t.mount_id = l.mount_id AND t.is_file = l.is_file AND t.position = l.g * 13 % c.total;
-- 10 live links on each of 100 files in mount 3, 60 links on one file in mount 1, links on purged files.
INSERT INTO seed_links SELECT :links + g, 3, 30000001 + g % 100, true, 0.5 - g / 10000.0, 0, 0.9, false FROM generate_series(1, 1000) g;
INSERT INTO seed_links SELECT :links + 1000 + g, 1, 20000001, true, 0.3 - g / 10000.0, pg_temp.rnd(g, 4), 0.9, false FROM generate_series(1, 60) g;
INSERT INTO seed_links SELECT :links + 1060 + g, 1, 20000000, true, 0.2 - g / 10000.0, 0, 0.9, false FROM generate_series(1, 1) g;
INSERT INTO seed_links SELECT :links + 1100 + g, 1, 40000000 + g * 25, true, 0.1 - g / 100000.0, 0.7, 0.01, false FROM generate_series(1, 620) g;

INSERT INTO share_links (id, public_id, space_id, mount_id, created_by_user_id, token_hash, title, password_hash, target_type,
                         file_id, folder_id, status, expires_at, max_download_count, download_attempt_count,
                         download_completed_count, version, created_at, updated_at, last_accessed_at, disabled_at, revoked_at)
SELECT l.id, pg_temp.public_id(l.id), m.space_id, l.mount_id, 1 + abs(hashint8(l.id)) % 200,
       left(md5(l.id::text) || md5('sqlbench' || l.id), 43), 'Shared item ' || l.id,
       CASE WHEN pg_temp.rnd(l.id, 6) < 0.2 THEN repeat(md5(l.id::text), 3) END,
       CASE WHEN is_file THEN 'FILE' ELSE 'FOLDER' END::target_type_t,
       CASE WHEN is_file THEN target_id END, CASE WHEN NOT is_file THEN target_id END, s.status::share_link_status_t,
       CASE WHEN s.status = 'EXPIRED' THEN pg_temp.days_ago(time_rnd * least(91, age))
            WHEN s.status IN ('ACTIVE', 'DISABLED') AND due THEN pg_temp.days_ago(least(0.05, age / 2) * time_rnd)
            WHEN pg_temp.rnd(l.id, 5) < 0.5 THEN pg_temp.days_ago(-180 * time_rnd - 0.001) END,
       CASE WHEN pg_temp.rnd(l.id, 7) < 0.25 THEN 1000 END, 20, 10, 1, pg_temp.days_ago(age), pg_temp.days_ago(age * time_rnd),
       pg_temp.days_ago(age * time_rnd), CASE WHEN s.status = 'DISABLED' THEN pg_temp.days_ago(age * time_rnd) END,
       CASE WHEN s.status = 'REVOKED' THEN pg_temp.days_ago(time_rnd * least(91, age)) END
FROM seed_links l JOIN mounts m ON m.id = l.mount_id
CROSS JOIN LATERAL (SELECT CASE WHEN status_rnd < 0.60 THEN 'ACTIVE' WHEN status_rnd < 0.65 THEN 'DISABLED'
                                WHEN status_rnd < 0.85 THEN 'REVOKED' ELSE 'EXPIRED' END AS status) AS s
ORDER BY l.id;

SELECT setval(pg_get_serial_sequence('directory_entries', 'id'), 600000000);
SELECT setval(pg_get_serial_sequence('share_links', 'id'), 600000000);
COMMIT;
