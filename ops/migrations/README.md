# migrations

Migration policy (expand-migrate-contract) and verification checklist.

## Event consumers

Apply [add_event_consumers.sql](add_event_consumers.sql) once to an existing CloudSharp schema with `users` and `spaces` before starting the updated API or [notification worker](../../src/CloudSharp.Api/Workers/README.md). It creates `worker_execution_status_t`, `worker_job_executions`, `notifications`, their constraints and indexes in one transaction. Select the target schema in the PostgreSQL client. If these objects already exist, compare their definitions with the EF model before upgrading. Fresh databases get them from the model.

## Content and tag listing indexes

For databases that already have `directory_entries` and `tags`, run [add_listing_indexes.sql](add_listing_indexes.sql) in the target schema during a maintenance window. The transaction blocks writes to the indexed tables while it builds the indexes. The script skips existing index names. Fresh databases get both indexes from the EF model.

## Tag status-name index

For databases created while the EF model still declared `idx_tags_space_status_name`, run [drop_tag_status_name_index.sql](drop_tag_status_name_index.sql) in the target schema. No reader uses the index, so it can run before or after the deployment. `DROP INDEX CONCURRENTLY` does not block reads or writes on `tags`, but it cannot run inside a transaction block: run the script with `psql` in autocommit mode. The script skips databases that never had the index.

## FILES_PREVIEW

Apply [add_files_preview.sql](add_files_preview.sql) to an existing CloudSharp PostgreSQL schema during the upgrade window. Run it after stopping the previous application version and before starting the updated version. Select the target database and schema in the PostgreSQL client and enable `ON_ERROR_STOP` when using `psql`.

The script updates the permission CHECK constraints and grants `FILES_PREVIEW` to existing active managed `MEMBER` and `VIEWER` roles in one transaction. The EF model and role templates supply the permissions for newly created databases and spaces.
