# Repositories

Repository contract tests use real PostgreSQL. The suites below run by default with `dotnet test` and in PR CI. Use `--filter 'TestCategory=<category>'` to run a suite alone. Setup and contract failures fail the test run.

## Database lifetime and isolation

By default, the first call to `RepositoryDatabase.CreateAsync` starts one `postgres:17-alpine` Testcontainer. The repository fixtures and `TagEntityPersistenceTests` share it. NUnit disposes it when the `Persistence` namespace finishes. GitHub Actions uses this mode even if a local connection string is present. Fixtures with their own servers, including the API tests, keep managing them independently.

Each fixture gets a database named `cs_repo_<run GUID>_<sequence>`. Cases that add enum labels get an extra database. Cleanup drops only databases created by that run. Concurrent `dotnet test` processes can use the same server. Cases within a fixture still share its database and keep their existing reset or seed logic. Keep these fixtures nonparallel because some tests record all Npgsql commands in the process.

## Optional local PostgreSQL

For repeated local runs, set `CLOUDSHARP_REPOSITORY_TEST_POSTGRES` in the test process environment. Use a **dedicated test server** on `127.0.0.1`, `localhost`, or `::1` with a role that can create databases. The configured database is used for administration only and defaults to `postgres`. Both `CI=true` and `GITHUB_ACTIONS=true` independently disable this option.

For example, run the following in PowerShell from the repository root. Start the container once and repeat the test command as needed.

```powershell
$password = [guid]::NewGuid().ToString('N')
docker run --detach --rm --name cloudsharp-repository-tests --publish 127.0.0.1:55432:5432 --env "POSTGRES_PASSWORD=$password" postgres:17-alpine
if ($LASTEXITCODE) { throw 'Could not start the repository test server' }
for ($attempt = 0; $attempt -lt 30; $attempt++) {
    docker exec cloudsharp-repository-tests pg_isready -q -h 127.0.0.1 -U postgres
    if ($LASTEXITCODE -eq 0) { break }
    Start-Sleep -Seconds 1
}
if ($LASTEXITCODE) { throw 'PostgreSQL is not ready' }
$env:CLOUDSHARP_REPOSITORY_TEST_POSTGRES = "Host=127.0.0.1;Port=55432;Database=postgres;Username=postgres;Password=$password"

dotnet test tests/CloudSharp.Infrastructure.Tests -c Release --filter 'TestCategory=FileRepositoryContract'
```

Unset the variable to return to Testcontainers. Stopping this disposable local server removes any databases left by a forcibly interrupted run. Wait for other runs using it to finish first.

```powershell
Remove-Item Env:CLOUDSHARP_REPOSITORY_TEST_POSTGRES
docker stop cloudsharp-repository-tests
```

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
