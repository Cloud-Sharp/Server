-- file-analysis-ports seed. psql runs it with ON_ERROR_STOP; scenario parameters arrive as psql variables:
--   :files, :failure_permille, :history
-- Ids, PublicIds and timestamps are deterministic, and FileAnalysisPortsScenario builds the same values:
--   file n (1..:files)    id 100000000 + n, its analyses finish around 2026-01-01 + n * 30 seconds
--   execution k of type t (0 MALWARE_SCAN, 1 METADATA, 2 THUMBNAIL) of file n
--                         id n * 60 + t * 20 + k, completed_at + t * 5 seconds + k minutes
--   analysis PublicId     00000000-0000-7000-9000-<analysis id as 12 hex digits>
--
-- 10 Spaces and 20 Mounts; Mount m belongs to Space (m + 1) / 2. Space 10 is DELETING.
-- Mount 1  50% of the files, :failure_permille of the latest executions failed.
-- Mount 2  10% of the files after an executor outage: 20% of the latest executions failed.
-- Mount 3  10% of the files, all retried by hand: :history failed METADATA executions before one that completed,
--          so nearly every FAILED row is superseded.
-- Mounts 4..20 share the rest with the same failure rate as Mount 1. Mount 4 is the small Mount of the cases.
-- A latest failure follows two failed automatic attempts. 2% of the other analyses completed on the second attempt.
-- One in five latest failures is PARTIAL, one in fifty was cancelled (ANALYSIS_SCAN_DISABLED).
-- Lifecycle: every 97th file PURGED, every 20th TRASHED, the rest ACTIVE.
-- The METADATA executions of the last 5,000 files are still PROCESSING; the write cases finish them.
BEGIN;
-- The data below is consistent, so skip foreign key checks while loading.
SET LOCAL session_replication_role = replica;

INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
VALUES (1, gen_random_uuid(), 'sqlbench@example.com', 'SQLBENCH@EXAMPLE.COM', 'sqlbench', now(), now());
INSERT INTO spaces (id, public_id, owner_user_id, name, status, deleting_at, created_at, updated_at)
SELECT g, ('00000000-0000-7000-a000-' || lpad(to_hex(g), 12, '0'))::uuid, 1, 'space-' || g,
       (CASE WHEN g = 10 THEN 'DELETING' ELSE 'ACTIVE' END)::space_status_t, CASE WHEN g = 10 THEN now() END, now(), now()
FROM generate_series(1, 10) g;
INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
SELECT g, ('00000000-0000-7000-b000-' || lpad(to_hex(g), 12, '0'))::uuid, (g + 1) / 2, 'mount-' || g, 'PRIVATE', now(), now()
FROM generate_series(1, 20) g;

CREATE TEMP TABLE seed_files ON COMMIT DROP AS
SELECT n, 100000000 + n AS id, mount_id, (mount_id + 1) / 2 AS space_id,
       timestamptz '2026-01-01 00:00:00+00' + n * interval '30 seconds' AS at,
       CASE WHEN n % 97 = 0 THEN 'PURGED' WHEN n % 20 = 0 THEN 'TRASHED' ELSE 'ACTIVE' END::content_lifecycle_status_t AS status
FROM (SELECT n, CASE WHEN n % 100 < 50 THEN 1 WHEN n % 100 < 60 THEN 2 WHEN n % 100 < 70 THEN 3
                     ELSE 4 + (n / 100 + n) % 17 END AS mount_id
      FROM generate_series(1, :files) n) AS placed;

INSERT INTO directory_entries (id, public_id, space_id, mount_id, entry_type, name, normalized_name, lifecycle_status,
                               created_by_user_id, version, created_at, updated_at, trashed_at, purged_at)
SELECT id, ('00000000-0000-7000-8000-' || lpad(to_hex(id), 12, '0'))::uuid, space_id, mount_id, 'FILE',
       'file-' || n || '.bin', 'FILE-' || n || '.BIN', status, 1, 1, at, at + interval '40 days',
       CASE WHEN status <> 'ACTIVE' THEN at + interval '1 day' END,
       CASE WHEN status = 'PURGED' THEN at + interval '31 days' END
FROM seed_files;
INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, scan_status)
SELECT id, mount_id, 'local', 'objects/' || id, 1000, 'PASSED' FROM seed_files;

INSERT INTO file_analyses (id, public_id, file_id, mount_id, analysis_type, status, schema_version, provider, model_version,
                           execution_sequence, job_id, result_json, error_code, attempt, created_at, started_at, completed_at)
SELECT id, ('00000000-0000-7000-9000-' || lpad(to_hex(id), 12, '0'))::uuid, file_id, mount_id, analysis_type,
       status::analysis_status_t, 1, 'executor', 'v1', k,
       ('00000000-0000-7000-a000-' || lpad(to_hex(id), 12, '0'))::uuid,
       CASE WHEN status IN ('COMPLETED', 'PARTIAL') THEN '{"magikaGroup":"code","previewKind":null}'::jsonb END,
       CASE WHEN status = 'PARTIAL' THEN 'ANALYSIS_SCAN_INCOMPLETE'
            WHEN status = 'FAILED' AND cancelled THEN 'ANALYSIS_SCAN_DISABLED'
            WHEN status = 'FAILED' THEN 'ANALYSIS_PROVIDER_FAILED' END,
       least(k, 3), done - interval '30 seconds', done - interval '20 seconds',
       CASE WHEN status <> 'PROCESSING' THEN done END
FROM (
    SELECT f.n * 60 + t * 20 + k AS id, f.id AS file_id, f.mount_id, k,
           (ARRAY['MALWARE_SCAN', 'METADATA', 'THUMBNAIL'])[t + 1]::analysis_type_t AS analysis_type,
           f.at + t * interval '5 seconds' + k * interval '1 minute' AS done,
           k > s.superseded AND s.dice / 5000 % 50 = 0 AS cancelled,
           CASE WHEN k <= s.superseded THEN 'FAILED'
                WHEN t = 1 AND f.n > :files - 5000 THEN 'PROCESSING'
                WHEN s.failed AND s.dice / 1000 % 5 = 1 THEN 'PARTIAL'
                WHEN s.failed THEN 'FAILED'
                ELSE 'COMPLETED' END AS status
    FROM seed_files f
    CROSS JOIN generate_series(0, 2) t
    CROSS JOIN LATERAL (SELECT abs(hashint8(f.n * 3 + t)::bigint) AS dice) d
    CROSS JOIN LATERAL (
        SELECT d.dice, failed, CASE WHEN f.mount_id = 3 AND t = 1 THEN :history
                                    WHEN failed THEN 2
                                    WHEN d.dice % 1000 >= 980 THEN 1
                                    ELSE 0 END AS superseded
        FROM (SELECT d.dice % 1000 < CASE f.mount_id WHEN 2 THEN 200 WHEN 3 THEN 1 ELSE :failure_permille END) AS r(failed)
    ) s
    CROSS JOIN LATERAL generate_series(1, s.superseded + 1) k
    WHERE t < 2 OR f.n % 2 = 0
) AS executions
ORDER BY done, id;

SELECT setval(pg_get_serial_sequence('directory_entries', 'id'), 200000000);
SELECT setval(pg_get_serial_sequence('file_analyses', 'id'), :files * 60 + 60);
COMMIT;
