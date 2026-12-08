-- folder-ports seed. psql runs it with ON_ERROR_STOP; scenario parameters arrive as psql variables:
--   :hot_folder_files, :files_per_leaf_folder, :root_files, :second_mount_files_per_folder
-- Folder ids are fixed so cases can reference them. Folder PublicIds are deterministic:
--   00000000-0000-7000-8000-<id as 12 hex digits>  (FolderPortsScenario.FolderPublicId builds the same value)
--
-- Space 1, user 1.
-- Mount 1: 50 top-level folders (ids 1..50), 1,000 at level 2 (1001..2000), 10,000 at level 3 (10001..20000),
--          30,000 at level 4 (100001..130000), and a chain under folder 1 down to depth 100 (200001..200099).
--          Folder 10001 is a hot folder with :hot_folder_files files. Every level-4 folder holds :files_per_leaf_folder files,
--          and :root_files files sit at the Mount top level.
-- Mount 2: 100 top-level folders and 5,000 level-2 folders with :second_mount_files_per_folder files each.
-- Every 20th file is TRASHED, so live-only partial indexes differ from full ones.
BEGIN;

INSERT INTO users (id, public_id, email, normalized_email, password_hash, created_at, updated_at)
VALUES (1, gen_random_uuid(), 'sqlbench@example.com', 'SQLBENCH@EXAMPLE.COM', 'sqlbench', now(), now());
INSERT INTO spaces (id, public_id, owner_user_id, name, created_at, updated_at)
VALUES (1, gen_random_uuid(), 1, 'sqlbench space', now(), now());
INSERT INTO mounts (id, public_id, space_id, name, visibility, created_at, updated_at)
VALUES (1, gen_random_uuid(), 1, 'sqlbench mount', 'PRIVATE', now(), now()),
       (2, gen_random_uuid(), 1, 'sqlbench other mount', 'PRIVATE', now(), now());

CREATE TEMP TABLE seed_folders (id bigint PRIMARY KEY, mount_id bigint NOT NULL, parent_id bigint, lvl int NOT NULL);
INSERT INTO seed_folders SELECT g, 1, NULL, 1 FROM generate_series(1, 50) g;
INSERT INTO seed_folders SELECT g, 1, 1 + (g - 1001) / 20, 2 FROM generate_series(1001, 2000) g;
INSERT INTO seed_folders SELECT g, 1, 1001 + (g - 10001) / 10, 3 FROM generate_series(10001, 20000) g;
INSERT INTO seed_folders SELECT g, 1, 10001 + (g - 100001) / 3, 4 FROM generate_series(100001, 130000) g;
INSERT INTO seed_folders SELECT 200001, 1, 1, 2;
INSERT INTO seed_folders SELECT g, 1, g - 1, g - 200001 + 2 FROM generate_series(200002, 200099) g;
INSERT INTO seed_folders SELECT g, 2, NULL, 1 FROM generate_series(4000001, 4000100) g;
INSERT INTO seed_folders SELECT g, 2, 4000001 + (g - 4100001) / 50, 2 FROM generate_series(4100001, 4105000) g;

-- Parents first: the folders row must exist before a child entry references it.
DO $$
DECLARE level int;
BEGIN
    FOR level IN 1..100 LOOP
        INSERT INTO directory_entries (id, public_id, space_id, mount_id, parent_folder_id, entry_type, name,
                                       normalized_name, lifecycle_status, created_by_user_id, version, created_at, updated_at)
        SELECT id, ('00000000-0000-7000-8000-' || lpad(to_hex(id), 12, '0'))::uuid, 1, mount_id, parent_id, 'FOLDER',
               'folder-' || id, 'FOLDER-' || id, 'ACTIVE', 1, 1, now(), now()
        FROM seed_folders WHERE lvl = level;
        INSERT INTO folders (id, mount_id) SELECT id, mount_id FROM seed_folders WHERE lvl = level;
    END LOOP;
END $$;

-- Files take generated ids above every folder id.
SELECT setval(pg_get_serial_sequence('directory_entries', 'id'), 10000000);
INSERT INTO directory_entries (public_id, space_id, mount_id, parent_folder_id, entry_type, name, normalized_name,
                               lifecycle_status, created_by_user_id, version, created_at, updated_at, trashed_at)
SELECT gen_random_uuid(), 1, files.mount_id, files.parent_id, 'FILE',
       'file-' || coalesce(files.parent_id, 0) || '-' || files.n,
       'FILE-' || coalesce(files.parent_id, 0) || '-' || files.n,
       CASE WHEN files.n % 20 = 0 THEN 'TRASHED' ELSE 'ACTIVE' END::content_lifecycle_status_t,
       1, 1, now(), now(), CASE WHEN files.n % 20 = 0 THEN now() END
FROM (
    SELECT 1::bigint AS mount_id, 10001::bigint AS parent_id, g AS n FROM generate_series(1, :hot_folder_files) g
    UNION ALL
    SELECT 1, f.id, g FROM seed_folders f CROSS JOIN generate_series(1, :files_per_leaf_folder) g WHERE f.mount_id = 1 AND f.lvl = 4
    UNION ALL
    SELECT 1, NULL, g FROM generate_series(1, :root_files) g
    UNION ALL
    SELECT 2, f.id, g FROM seed_folders f CROSS JOIN generate_series(1, :second_mount_files_per_folder) g WHERE f.mount_id = 2 AND f.lvl = 2
) AS files;

COMMIT;
