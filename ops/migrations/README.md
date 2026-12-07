# migrations

Migration policy (expand-migrate-contract) and verification checklist.

## FILES_PREVIEW

Apply [add_files_preview.sql](add_files_preview.sql) to an existing CloudSharp PostgreSQL schema during the upgrade window. Run it after stopping the previous application version and before starting the updated version. Select the target database and schema in the PostgreSQL client and enable `ON_ERROR_STOP` when using `psql`.

The script updates the permission CHECK constraints and grants `FILES_PREVIEW` to existing active managed `MEMBER` and `VIEWER` roles in one transaction. The EF model and role templates supply the permissions for newly created databases and spaces.
