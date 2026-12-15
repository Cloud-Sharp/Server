# Repositories

Repository contract tests with real PostgreSQL. Every suite below runs by default with `dotnet test`, and so in PR CI. Each suite has its own `TestCategory`, so `--filter 'TestCategory=<category>'` runs one suite alone. The tests use Docker `postgres:17-alpine` through `Testcontainers.PostgreSql`; Docker, PostgreSQL, or contract failures are reported rather than skipped or treated as success.

## Folder·Content repository contract suite

`Persistence/Repositories/Contents/` and `Persistence/Repositories/Folders/` hold the PostgreSQL contract tests for RP-29~35 from [`folder-repository-integration-test-cases.yaml`](../../../docs/tests/infrastructure/folder-repository-integration-test-cases.yaml). Test names carry the YAML case ID (`RP_29_DB_01`), and the variants a case specifies are `[TestCase]`s.

The suite carries `TestCategory=FolderRepositoryContract`. To run only these contracts:

```bash
dotnet test tests/CloudSharp.Infrastructure.Tests/CloudSharp.Infrastructure.Tests.csproj --filter 'TestCategory=FolderRepositoryContract'
```

All RP-29~35 ports are registered in `AddPostgreSqlPersistence`; the test database uses the production registrations without fallbacks.

## File repository contract suite

`Persistence/Repositories/Files/` holds the PostgreSQL contract tests for RP-36~44 from [`file-repository-integration-test-cases.yaml`](../../../docs/tests/infrastructure/file-repository-integration-test-cases.yaml). Test names carry the YAML case ID (`RP_36_DB_01`), and the variants a case specifies are `[TestCase]`s.

The suite carries `TestCategory=FileRepositoryContract`. To run only these contracts:

```bash
dotnet test tests/CloudSharp.Infrastructure.Tests/CloudSharp.Infrastructure.Tests.csproj --filter 'TestCategory=FileRepositoryContract'
```

## Tag repository contract suite

`Persistence/Repositories/Tags/` and `Persistence/Repositories/FileAnalyses/` hold the PostgreSQL contract tests for RP-48~57 from [`tag-repository-integration-test-cases.yaml`](../../../docs/tests/infrastructure/tag-repository-integration-test-cases.yaml). Test names carry the YAML case ID (`RP_48_DB_01`), and the variants a case specifies are `[TestCase]`s.

The suite carries `TestCategory=TagRepositoryContract`. To run only these contracts:

```bash
dotnet test tests/CloudSharp.Infrastructure.Tests/CloudSharp.Infrastructure.Tests.csproj --filter 'TestCategory=TagRepositoryContract'
```

Current implementation and registrations:

- All seven RP-48~57 production ports under `src/CloudSharp.Infrastructure/Persistence/Repositories/Tags/` and `FileAnalyses/` are implemented and registered as scoped in `AddPostgreSqlPersistence`. `FolderRepositoryTestDatabase.CreateServices` uses those production registrations without Tag-specific fallbacks.
- `EfCoreUnitOfWork` translates `ux_tags_space_name` → `TAG_NAME_CONFLICT`, `ux_tags_space_auto_tag_key` → `TAG_AUTO_TAG_KEY_CONFLICT`, and `ux_file_tags_file_tag_live` → `FILE_TAG_CONFLICT`.

## Content repository contract suite

`Persistence/Repositories/Contents/ContentChildrenReaderIntegrationTests.cs`, `ActiveContentChildrenReaderIntegrationTests.cs`, and `ContentSearchReaderIntegrationTests.cs` hold the PostgreSQL contract tests for RP-45~47 from [`content-repository-integration-test-cases.yaml`](../../../docs/tests/infrastructure/content-repository-integration-test-cases.yaml). The three fixtures cover 38 YAML cases (`RP-45-DB-01..11`, `RP-46-DB-01..10`, `RP-47-DB-01..17`) — one test method per ID, with the variants a case specifies as `[TestCase]`/`[TestCaseSource]` (71 executed test cases in total). Test names carry the YAML case ID (`RP_45_DB_01`).

The suite carries `TestCategory=ContentRepositoryContract`. To run only these contracts:

```bash
dotnet test tests/CloudSharp.Infrastructure.Tests/CloudSharp.Infrastructure.Tests.csproj --filter 'TestCategory=ContentRepositoryContract'
```

Current implementation and registrations:

- All three ports (`IContentChildrenReader`, `IActiveContentChildrenReader`, `IContentSearchReader`) have PostgreSQL implementations in `src/CloudSharp.Infrastructure/Persistence/Repositories/Contents/` and are registered as scoped in `AddPostgreSqlPersistence`. `FolderRepositoryTestDatabase.CreateServices` uses those production registrations without Content-specific fallbacks.
- The readers share parameterized, no-tracking SQL through `ExecuteReadAsync`; `ContentPositionCursor` owns the canonical version 1 cursor and `ContentReadQuery` owns filtering, keyset continuation, ordering, and snapshot projection.
- Fixtures share `FolderRepositoryTestDatabase` (isolated `ResetAsync` per case) plus Content helpers: `ContentRepositoryTestData` (deterministic UUIDv7 seeds, six-entry ordering, criteria builder), `ContentRepositoryAssertions` (bounded page traversal, cursor-invalid checks), `ContentCursorMutator` (production `version`·`sort`·`group`·`value`·`publicId` cursor edits), `ContentRepositoryLocking` (ACCESS EXCLUSIVE wait/cancel/terminate), and `ContentUnknownScanDatabase` (disposable DB with an unmapped `file_scan_status_t` label).
