# Repositories

Repository contract tests with real PostgreSQL.

## Folder·Content repository contract suite

`Persistence/Repositories/Contents/` and `Persistence/Repositories/Folders/` hold the PostgreSQL contract tests for RP-29~35 from [`folder-repository-integration-test-cases.yaml`](../../../docs/tests/infrastructure/folder-repository-integration-test-cases.yaml). Test names carry the YAML case ID (`RP_29_DB_01`), and the variants a case specifies are `[TestCase]`s.

The suite is `[Explicit]` and carries `TestCategory=FolderRepositoryContract` until the ports and the Unit of Work name-conflict mapping are implemented. The ordinary `dotnet test` run skips it. Run it with:

```bash
dotnet test tests/CloudSharp.Infrastructure.Tests/CloudSharp.Infrastructure.Tests.csproj --filter 'TestCategory=FolderRepositoryContract'
```

Until the ports are registered in `AddPostgreSqlPersistence`, `FolderRepositoryTestDatabase` registers the skeletons as fallbacks so scopes can resolve the ports; a real registration takes precedence. Remove the `[Explicit]` attributes and the fallback registrations once the suite passes.
