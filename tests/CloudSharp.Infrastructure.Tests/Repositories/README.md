# Repositories

Repository contract tests with real PostgreSQL.

## Folder·Content repository contract suite

`Persistence/Repositories/Contents/` and `Persistence/Repositories/Folders/` hold the PostgreSQL contract tests for RP-29~35 from [`folder-repository-integration-test-cases.yaml`](../../../docs/tests/infrastructure/folder-repository-integration-test-cases.yaml). Test names carry the YAML case ID (`RP_29_DB_01`), and the variants a case specifies are `[TestCase]`s.

The suite carries `TestCategory=FolderRepositoryContract` and runs by default with `dotnet test`. To run only these contracts:

```bash
dotnet test tests/CloudSharp.Infrastructure.Tests/CloudSharp.Infrastructure.Tests.csproj --filter 'TestCategory=FolderRepositoryContract'
```

All RP-29~35 ports are registered in `AddPostgreSqlPersistence`; the test database uses the production registrations without fallbacks.

## Tag repository contract suite

`Persistence/Repositories/Tags/` and `Persistence/Repositories/FileAnalyses/` hold the PostgreSQL contract tests for RP-48~57 from [`tag-repository-integration-test-cases.yaml`](../../../docs/tests/infrastructure/tag-repository-integration-test-cases.yaml). Test names carry the YAML case ID (`RP_48_DB_01`), and the variants a case specifies are `[TestCase]`s.

The suite carries `TestCategory=TagRepositoryContract` and is `[Explicit]`, so ordinary `dotnet test` does not run it. It also requires `CLOUDSHARP_RUN_TAG_REPOSITORY_CONTRACTS=1`; without it `OneTimeSetUp` ignores the fixture before starting PostgreSQL. To run only these contracts:

```bash
CLOUDSHARP_RUN_TAG_REPOSITORY_CONTRACTS=1 dotnet test tests/CloudSharp.Infrastructure.Tests/CloudSharp.Infrastructure.Tests.csproj --filter 'TestCategory=TagRepositoryContract'
```

or with the .NET CLI `--environment` option:

```bash
dotnet test tests/CloudSharp.Infrastructure.Tests/CloudSharp.Infrastructure.Tests.csproj --environment CLOUDSHARP_RUN_TAG_REPOSITORY_CONTRACTS=1 --filter 'TestCategory=TagRepositoryContract'
```

The tests use Docker `postgres:17-alpine` through `Testcontainers.PostgreSql`.

Current implementation prerequisites:

- The RP-48~57 production repositories under `src/CloudSharp.Infrastructure/Persistence/Repositories/Tags/` and `FileAnalyses/` are skeletons whose methods throw `NotImplementedException`, and they are not registered in `AddPostgreSqlPersistence`. `FolderRepositoryTestDatabase.CreateServices` adds test-only `TryAddScoped` registrations for the seven repository classes so the suite exercises the real ports before production registration; production registrations take precedence when added.
- `EfCoreUnitOfWork` does not yet translate the three Tag uniqueness violations (`ux_tags_space_name` → `TAG_NAME_CONFLICT`, `ux_tags_space_auto_tag_key` → `TAG_AUTO_TAG_KEY_CONFLICT`, `ux_file_tags_file_tag_live` → `FILE_TAG_CONFLICT`). The corresponding contract cases expect those error codes.
- Because the implementations are not complete, the Tag suite is expected to fail with `NotImplementedException` or missing error translations until those production changes land; failures are not skipped or treated as success.
