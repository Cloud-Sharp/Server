# migrations

Migration policy (expand-migrate-contract) and verification checklist.

## Content and tag listing indexes

For databases that already have `directory_entries` and `tags`, run [add_listing_indexes.sql](add_listing_indexes.sql) in the target schema during a maintenance window. The transaction blocks writes to the indexed tables while it builds the indexes. The script skips existing index names. Fresh databases get both indexes from the EF model.

## FILES_PREVIEW

Apply [add_files_preview.sql](add_files_preview.sql) to an existing CloudSharp PostgreSQL schema during the upgrade window. Run it after stopping the previous application version and before starting the updated version. Select the target database and schema in the PostgreSQL client and enable `ON_ERROR_STOP` when using `psql`.

The script updates the permission CHECK constraints and grants `FILES_PREVIEW` to existing active managed `MEMBER` and `VIEWER` roles in one transaction. The EF model and role templates supply the permissions for newly created databases and spaces.
