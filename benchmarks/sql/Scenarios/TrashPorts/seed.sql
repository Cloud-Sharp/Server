-- trash-ports seed. psql runs it with ON_ERROR_STOP; scenario parameters arrive as psql variables:
--   :folders_per_tree, :files_per_folder, :wide_files, :other_files, :other_mount_files
--
-- Space 1, user 1. Mount 1 holds eight trees that stop at different points of a trash operation, plus unrelated content.
-- The root of tree t is t * 1,000,000. Trees 1-6 have 50 level-1 folders (root + 1..50), :folders_per_tree level-2
-- folders (root + 1001..) and :files_per_folder files in every level-2 folder. Trees 7-8 hold :wide_files files
-- directly in the root. "Half" always means the half that the walk reaches first, as the worker leaves it.
--   1 TRASH, nothing moved yet                                       operation 30001
--   2 TRASH, every folder and half of the files moved                30002
--   3 TRASH, only the root is left                                   30003
--   4 RESTORE of 30004, every folder and half of the files restored  30005
--   5 PURGE, half of the folders purged with their files             30006
--   6 PURGE, every file and half of the folders purged               30007
--   7 TRASH, 80% of the files in one folder moved                    30008
--   8 PURGE, 80% of the files in one folder purged                   30009
-- Mount 1 also has 1,000 folders at depth 3 with :other_files ACTIVE files, 20,000 finished operations and
-- 200 exhausted ones on those files. Mount 2 holds :other_mount_files ACTIVE files.
BEGIN;
CREATE FUNCTION pg_temp.public_id(id bigint) RETURNS uuid LANGUAGE sql IMMUTABLE AS
$$ SELECT ('00000000-0000-7000-8000-' || lpad(to_hex(id), 12, '0'))::uuid $$;
-- The data below is consistent, so skip foreign key checks and allow the entry <-> operation reference cycle.
SET LOCAL session_replication_role = replica;

INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
VALUES (1, pg_temp.public_id(1), 'sqlbench@example.com', 'SQLBENCH@EXAMPLE.COM', 'sqlbench', now(), now());
INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
VALUES (1, pg_temp.public_id(1), 1, 'sqlbench space', now(), now());
INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
VALUES (1, pg_temp.public_id(1), 1, 'sqlbench mount', 'PRIVATE', now(), now()),
       (2, pg_temp.public_id(2), 1, 'sqlbench other mount', 'PRIVATE', now(), now());

CREATE TEMP TABLE seed_entries (
    id bigint PRIMARY KEY, mount_id bigint NOT NULL, parent_id bigint, lvl int NOT NULL, tree int NOT NULL,
    is_file boolean NOT NULL, processed boolean NOT NULL) ON COMMIT DROP;
INSERT INTO seed_entries SELECT t * 1000000, 1, NULL, 1, t, false, false FROM generate_series(1, 8) t;
INSERT INTO seed_entries SELECT t * 1000000 + g, 1, t * 1000000, 2, t, false, false
FROM generate_series(1, 6) t CROSS JOIN generate_series(1, 50) g;
INSERT INTO seed_entries
SELECT t * 1000000 + 1000 + g, 1, t * 1000000 + 1 + (g - 1) * 50 / :folders_per_tree, 3, t, false, g <= :folders_per_tree / 2
FROM generate_series(1, 6) t CROSS JOIN generate_series(1, :folders_per_tree) g;
INSERT INTO seed_entries SELECT 100 + g, 1, NULL, 1, 0, false, false FROM generate_series(1, 10) g;
INSERT INTO seed_entries SELECT 1000 + g, 1, 101 + (g - 1) / 10, 2, 0, false, false FROM generate_series(1, 100) g;
INSERT INTO seed_entries SELECT 10000 + g, 1, 1001 + (g - 1) / 10, 3, 0, false, false FROM generate_series(1, 1000) g;
INSERT INTO seed_entries SELECT 50000 + g, 2, NULL, 1, 0, false, false FROM generate_series(1, 500) g;
INSERT INTO seed_entries
SELECT 10000000 + row_number() OVER (ORDER BY f.id, n), 1, f.id, 4, f.tree, true, f.processed
FROM seed_entries f CROSS JOIN generate_series(1, :files_per_folder) n WHERE f.tree > 0 AND f.lvl = 3;
INSERT INTO seed_entries
SELECT 15000000 + t * 1000000 + g, 1, t * 1000000, 2, t, true, g <= :wide_files * 0.8
FROM generate_series(7, 8) t CROSS JOIN generate_series(1, :wide_files) g;
INSERT INTO seed_entries
SELECT 30000000 + g, 1, 10001 + g % 1000, 4, 0, true, false FROM generate_series(1, :other_files) g;
INSERT INTO seed_entries
SELECT 40000000 + g, 2, 50001 + g % 500, 2, 0, true, false FROM generate_series(1, :other_mount_files) g;

INSERT INTO directory_entries (id, public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                               lifecycle_status, created_by_user_id, version, created_at, updated_at, trashed_at, purged_at,
                               trash_operation_id)
SELECT id, pg_temp.public_id(id), 1, mount_id, parent_id,
       CASE WHEN is_file THEN 'FILE' ELSE 'FOLDER' END::directory_entry_type_t, 'entry-' || id, 'ENTRY-' || id,
       status::content_lifecycle_status_t, 1, 1, now(), now(),
       CASE WHEN status IN ('TRASHED', 'RESTORING', 'PURGING', 'PURGED') THEN now() END,
       CASE WHEN status = 'PURGED' THEN now() END,
       CASE WHEN status <> 'ACTIVE'
            THEN (ARRAY[30001, 30002, 30003, 30004, 30006, 30007, 30008, 30009])[tree] END
FROM (
    SELECT s.*, CASE
        WHEN tree = 0 OR (tree = 1 AND lvl > 1) THEN 'ACTIVE'
        WHEN lvl = 1 THEN (ARRAY['TRASHING', 'TRASHING', 'TRASHING', 'RESTORING', 'PURGING', 'PURGING', 'TRASHING', 'PURGING'])[tree]
        WHEN tree IN (2, 7) THEN CASE WHEN NOT is_file OR processed THEN 'TRASHED' ELSE 'ACTIVE' END
        WHEN tree = 3 THEN 'TRASHED'
        WHEN tree = 4 THEN CASE WHEN NOT is_file OR processed THEN 'ACTIVE' ELSE 'TRASHED' END
        WHEN tree IN (5, 8) THEN CASE WHEN processed THEN 'PURGED' WHEN is_file THEN 'TRASHED' ELSE 'PURGING' END
        ELSE CASE WHEN is_file OR processed THEN 'PURGED' ELSE 'PURGING' END
    END AS status
    FROM seed_entries s) AS rows
ORDER BY id;
INSERT INTO folders (id, mount_id) SELECT id, mount_id FROM seed_entries WHERE NOT is_file ORDER BY id;
INSERT INTO files (id, mount_id, storage_provider, storage_object_key, size_bytes, scan_status)
SELECT id, mount_id, 'local', 'objects/' || id, 1000, 'SKIPPED' FROM seed_entries WHERE is_file ORDER BY id;

INSERT INTO trash_operations (id, public_id, space_id, mount_id, operation_type, target_type, file_id, status, attempt,
                              last_error_code, created_at, updated_at, started_at, completed_at)
SELECT g, pg_temp.public_id(g), 1, 1, 'TRASH', 'FILE', 30000000 + g,
       CASE WHEN g <= 20000 THEN 'COMPLETED' ELSE 'FAILED' END::trash_operation_status_t, 1,
       CASE WHEN g > 20000 THEN 'TRASH_RETRY_EXHAUSTED' END, now(), now(), now(), now()
FROM generate_series(1, 20200) g;
INSERT INTO trash_operations (id, public_id, space_id, mount_id, operation_type, target_type, folder_id, status, attempt,
                              worker_id, lease_expires_at, created_at, updated_at, started_at, completed_at)
SELECT 30000 + g, pg_temp.public_id(30000 + g), 1, 1,
       (ARRAY['TRASH', 'TRASH', 'TRASH', 'TRASH', 'RESTORE', 'PURGE', 'PURGE', 'TRASH', 'PURGE'])[g]::trash_operation_type_t,
       'FOLDER', (ARRAY[1, 2, 3, 4, 4, 5, 6, 7, 8])[g] * 1000000,
       CASE WHEN g = 4 THEN 'COMPLETED' ELSE 'PROCESSING' END::trash_operation_status_t, 1,
       'sqlbench', now() + interval '1 minute', now(), now(), now(), CASE WHEN g = 4 THEN now() END
FROM generate_series(1, 9) g;

INSERT INTO file_analyses (id, public_id, file_id, mount_id, analysis_type, status, schema_version, execution_sequence, attempt,
                           result_json, created_at, started_at, completed_at)
SELECT g, pg_temp.public_id(g), 30000000 + g, 1, 'METADATA', 'COMPLETED', 1, 1, 1, '{"magikaGroup":"code"}', now(), now(), now()
FROM generate_series(1, :other_files) g;

SELECT setval(pg_get_serial_sequence('directory_entries', 'id'), 50000000);
SELECT setval(pg_get_serial_sequence('trash_operations', 'id'), 40000);
SELECT setval(pg_get_serial_sequence('file_analyses', 'id'), 1 + :other_files);
COMMIT;
