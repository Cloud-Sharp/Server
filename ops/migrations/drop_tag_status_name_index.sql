-- RP-48 NAME listing and the tag name lookups (RP-52/57) use ux_tags_space_name, so no reader uses this index.
-- DROP INDEX CONCURRENTLY cannot run inside a transaction block.
DROP INDEX CONCURRENTLY IF EXISTS idx_tags_space_status_name;
