-- RP-45/46 and RP-48. Requires the content and tag tables to exist.
BEGIN;

CREATE INDEX IF NOT EXISTS idx_entries_mount_parent_updated
    ON directory_entries (mount_id, parent_folder_id, entry_type, updated_at, public_id)
    WHERE lifecycle_status IN ('ACTIVE', 'TRASHING', 'RESTORING');

CREATE INDEX IF NOT EXISTS idx_tags_space_status_created
    ON tags (space_id, status, created_at, public_id);

COMMIT;
