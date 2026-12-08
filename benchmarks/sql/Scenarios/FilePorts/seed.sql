-- file-ports seed. psql runs it with ON_ERROR_STOP; scenario parameters arrive as psql variables:
--   :files, :backlog_files, :after_cutoff_files, :pending_metadata_files
-- Ids, PublicIds and timestamps are deterministic, and FilePortsScenario builds the same values:
--   entry PublicId        00000000-0000-7000-8000-<entry id as 12 hex digits>
--   file n (1..:files)    id 100000000 + n, created_at 2025-01-01 + (n / 2) * 2 minutes, so pairs share a timestamp
--   analyses of file n    MALWARE_SCAN 3n+1, METADATA 3n+2, THUMBNAIL 3n+3, planned one second after the file
--
-- 10 Spaces and 20 Mounts; Mount m belongs to Space (m + 1) / 2.
-- Mount 1: 50 top-level, 1,000 level-2 and 10,000 level-3 folders, and a chain under folder 1 down to depth 100
--          (900001..900099). It holds 62% of the files: about 3% at the top level, the rest in level-3 folders.
--          File 99000001 (n = 0) sits in folder 900099, below exactly 100 ancestors.
-- Mounts 2..20: 100 top-level folders each, sharing the other 38% of the files.
-- Scan status: the last :backlog_files files are PENDING (a scanner backlog), files 100001..110000 SKIPPED (scan was off),
-- every 251st MALICIOUS (every other one released), n % 307 = 5 FAILED, the rest PASSED.
-- Lifecycle: every 997th PURGING, every 97th PURGED, every 20th TRASHED, the rest ACTIVE.
-- Analyses: MALWARE_SCAN for every file that is not SKIPPED (in the backlog every 10th is PROCESSING, the rest PENDING),
-- METADATA for every file and THUMBNAIL for even n. The last :pending_metadata_files files still wait for both.
-- The last :after_cutoff_files backlog files were planned after the FL-08 cutoff that the scenario passes to RP-44.
BEGIN;

-- files.latest_*_analysis_id and file_analyses reference each other. The rows below are consistent by construction,
-- so FK triggers are skipped while loading instead of inserting files first and updating them afterwards, which would
-- leave half of the files heap dead. CHECK constraints and unique indexes still apply.
SET LOCAL session_replication_role = replica;

INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
VALUES (1, gen_random_uuid(), 'sqlbench@example.com', 'SQLBENCH@EXAMPLE.COM', 'sqlbench', now(), now());
INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
SELECT g, ('00000000-0000-7000-a000-' || lpad(to_hex(g), 12, '0'))::uuid, 1, 'space-' || g, now(), now()
FROM generate_series(1, 10) g;
INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
SELECT g, ('00000000-0000-7000-b000-' || lpad(to_hex(g), 12, '0'))::uuid, (g + 1) / 2, 'mount-' || g, 'PRIVATE', now(), now()
FROM generate_series(1, 20) g;

CREATE TEMP TABLE seed_folders (id bigint PRIMARY KEY, mount_id bigint NOT NULL, parent_id bigint);
INSERT INTO seed_folders SELECT g, 1, NULL FROM generate_series(1, 50) g;
INSERT INTO seed_folders SELECT g, 1, 1 + (g - 1001) / 20 FROM generate_series(1001, 2000) g;
INSERT INTO seed_folders SELECT g, 1, 1001 + (g - 10001) / 10 FROM generate_series(10001, 20000) g;
INSERT INTO seed_folders VALUES (900001, 1, 1);
INSERT INTO seed_folders SELECT g, 1, g - 1 FROM generate_series(900002, 900099) g;
INSERT INTO seed_folders SELECT m * 1000000 + g, m, NULL FROM generate_series(2, 20) m CROSS JOIN generate_series(1, 100) g;

INSERT INTO directory_entries (id, public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                               lifecycle_status, created_by_user_id, version, created_at, updated_at)
SELECT id, ('00000000-0000-7000-8000-' || lpad(to_hex(id), 12, '0'))::uuid, (mount_id + 1) / 2, mount_id, parent_id,
       'FOLDER', 'folder-' || id, 'FOLDER-' || id, 'ACTIVE', 1, 1,
       timestamptz '2024-12-01 00:00:00+00', timestamptz '2024-12-01 00:00:00+00'
FROM seed_folders;
INSERT INTO folders (id, mount_id) SELECT id, mount_id FROM seed_folders;

CREATE TEMP TABLE seed_files AS
SELECT f.n, f.id, f.mount_id, (f.mount_id + 1) / 2 AS space_id, f.parent_id, f.created_at,
       CASE WHEN f.n = 0 THEN 'PASSED'
            WHEN f.n > :files - :backlog_files THEN 'PENDING'
            WHEN f.n BETWEEN 100001 AND 110000 THEN 'SKIPPED'
            WHEN f.n % 251 = 0 THEN 'MALICIOUS'
            WHEN f.n % 307 = 5 THEN 'FAILED'
            ELSE 'PASSED' END::file_scan_status_t AS scan_status,
       CASE WHEN f.n = 0 THEN 'ACTIVE'
            WHEN f.n % 997 = 0 THEN 'PURGING'
            WHEN f.n % 97 = 0 THEN 'PURGED'
            WHEN f.n % 20 = 0 THEN 'TRASHED'
            ELSE 'ACTIVE' END::content_lifecycle_status_t AS lifecycle_status
FROM (
    SELECT n, 100000000 + n AS id,
           CASE WHEN n % 100 < 62 THEN 1 ELSE 2 + n % 19 END AS mount_id,
           CASE WHEN n % 100 >= 62 THEN (2 + n % 19) * 1000000 + 1 + (n / 19) % 100
                WHEN n % 50 = 1 THEN NULL
                ELSE 10001 + n % 10000 END AS parent_id,
           timestamptz '2025-01-01 00:00:00+00' + (n / 2) * interval '2 minutes' AS created_at
    FROM generate_series(1, :files) n
    UNION ALL
    SELECT 0, 99000001, 1, 900099, timestamptz '2025-01-01 00:00:00+00'
) AS f;

INSERT INTO directory_entries (id, public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                               lifecycle_status, created_by_user_id, version, created_at, updated_at, trashed_at, purged_at)
SELECT id, ('00000000-0000-7000-8000-' || lpad(to_hex(id), 12, '0'))::uuid, space_id, mount_id, parent_id, 'FILE',
       'file-' || n || '.bin', 'FILE-' || n || '.BIN', lifecycle_status, 1, 1,
       created_at, created_at + interval '40 days',
       CASE WHEN lifecycle_status <> 'ACTIVE' THEN created_at + interval '1 day' END,
       CASE WHEN lifecycle_status = 'PURGED' THEN created_at + interval '31 days' END
FROM seed_files;

INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, mime_type, checksum_sha256, scan_status,
                   malware_released_at, latest_metadata_analysis_id, latest_thumbnail_analysis_id)
SELECT id, mount_id, 'local', 'objects/' || id, (n::bigint * 7919) % 104857600, 'application/octet-stream',
       lpad(to_hex(id), 64, '0'), scan_status,
       CASE WHEN scan_status = 'MALICIOUS' AND (n / 251) % 2 = 0 THEN created_at + interval '3 days' END,
       CASE WHEN n <= :files - :pending_metadata_files THEN 3 * n + 2 END,
       CASE WHEN n % 2 = 0 AND n <= :files - :pending_metadata_files THEN 3 * n + 3 END
FROM seed_files;

INSERT INTO file_analyses (id, public_id, file_id, mount_id, analysis_type, status, schema_version, execution_sequence,
                           result_json, error_code, attempt, created_at, started_at, completed_at)
SELECT a.id, ('00000000-0000-7000-9000-' || lpad(to_hex(a.id), 12, '0'))::uuid, f.id, f.mount_id, a.analysis_type, a.status,
       1, 1,
       CASE WHEN a.status = 'COMPLETED' THEN '{}'::jsonb END,
       CASE WHEN a.status = 'FAILED' THEN 'SCAN_ERROR' END,
       CASE WHEN a.status = 'PENDING' THEN 0 ELSE 1 END,
       f.created_at + interval '1 second',
       CASE WHEN a.status <> 'PENDING' THEN f.created_at + interval '10 seconds' END,
       CASE WHEN a.status IN ('COMPLETED', 'FAILED') THEN f.created_at + interval '20 seconds' END
FROM seed_files f
CROSS JOIN LATERAL (VALUES
    (3 * f.n + 1, 'MALWARE_SCAN'::analysis_type_t,
     CASE WHEN f.scan_status = 'SKIPPED' THEN NULL
          WHEN f.scan_status = 'FAILED' THEN 'FAILED'
          WHEN f.scan_status = 'PENDING' THEN CASE WHEN f.n % 10 = 0 THEN 'PROCESSING' ELSE 'PENDING' END
          ELSE 'COMPLETED' END::analysis_status_t),
    (3 * f.n + 2, 'METADATA'::analysis_type_t,
     CASE WHEN f.n > :files - :pending_metadata_files THEN 'PENDING' ELSE 'COMPLETED' END::analysis_status_t),
    (3 * f.n + 3, 'THUMBNAIL'::analysis_type_t,
     CASE WHEN f.n % 2 = 1 THEN NULL
          WHEN f.n > :files - :pending_metadata_files THEN 'PENDING'
          ELSE 'COMPLETED' END::analysis_status_t)
) AS a(id, analysis_type, status)
WHERE a.status IS NOT NULL;

SELECT setval(pg_get_serial_sequence('directory_entries', 'id'), 200000000);
SELECT setval(pg_get_serial_sequence('file_analyses', 'id'), 3 * :files + 3);

COMMIT;
