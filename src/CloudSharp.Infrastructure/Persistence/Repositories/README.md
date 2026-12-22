# Repositories

Repository implementations of Core persistence ports.

## Layout

Folders mirror the Core port folders in `CloudSharp.Core/Abstractions/Persistence`, and each folder is its own namespace, `CloudSharp.Infrastructure.Persistence.Repositories.<Folder>`. A helper used by one domain stays with its repositories (`Mounts/MountSnapshotQuery`); a helper shared across domains stays at this root (`KeysetCursor`). Integration tests use the same folders under `tests/CloudSharp.Infrastructure.Tests/Persistence/Repositories`.

| Folder | State |
|---|---|
| `Users/`, `Spaces/`, `Memberships/`, `Invites/`, `Mounts/` | Implemented and registered in `AddPostgreSqlPersistence` |
| `Contents/` | `ContentTreeLock`, `ContentNameConflictReader`, and RP-45–47 readers implemented and registered; the rest are skeletons |
| `Folders/` | Implemented and registered in `AddPostgreSqlPersistence` |
| `FileAnalyses/` | Implemented and registered: `FileAnalysisReader` (including RP-66–67), `FileAnalysisWriter`, `FileAnalysisAutoTagReader` (RP-57), and `FileAnalysisResultPointerWriter` (RP-68) |
| `Tags/` | RP-48–57 readers and writers are implemented and registered |
| `Files/` | RP-36–44 are implemented and registered; RP-38 projects Tags, with FileAnalysis projection deferred |
| `ShareLinks/` | `ShareLinkWriter` and `ShareLinkRevoker` are implemented and registered; the rest are skeletons |
| `Trash/` | `TrashOperationWriter`, `TrashMaintenanceReader` (RP-65), and `TrashTreeReader` (RP-72) are implemented and registered. `TrashOperationReader` is registered with RP-69–71 only; its other methods still throw. The rest are skeletons |
| `Workers/` | `JobExecutionRepository` (RP-58–63) is implemented and registered; its PostgreSQL contract tests run in the normal suite |

## Skeletons

A skeleton implements its port, and every method throws `NotImplementedException`. Skeletons are not registered in DI. While a port is unregistered, the use cases that need it are built through their parameterless constructor and return `DEPENDENCY_UNAVAILABLE`; registering a skeleton would replace that result with an exception.

`TrashOperationReader` is the exception: TR-06 needs RP-69–71, so it is registered while its TR-02–05, TR-10, and TR-11 methods still throw. Those use cases keep their port constructors `internal`, so DI still uses the parameterless one. Implement the remaining methods before making those constructors public.

To implement one, inject `AppDbContext` (or `DapperDbSession` for Dapper commands), replace the method bodies, register the class as scoped for its port in `PersistenceServiceCollectionExtensions`, and add PostgreSQL integration tests.

`IShareDownloadGrantStore` has no skeleton here. Download grants are Redis-only ([transfer and sharing schema](../../../../.llm/database/transfer-sharing.md)), so its adapter belongs in [Downloads/Grants](../../Downloads/Grants/README.md).

## Contracts

- Queries return independent Core domain snapshots, not EF entities.
- Use `dbContext.ExecuteReadAsync((context, ct) => ..., cancellationToken)` from `DbContextReadExtensions` for shared read error handling. Known PostgreSQL outages become `DEPENDENCY_UNAVAILABLE`; cancellation and unexpected exceptions propagate. Materialize with `AsNoTracking` before calling the entity's `ToDomain()` method.
- Keep field-by-field domain mapping in the persistence entity's `ToDomain`, `FromDomain`, and `UpdateFrom` methods.
- `AddAsync` and `UpdateAsync(user, expectedVersion)` stage changes only. Update copies the domain state into an EF entity and retains the supplied original version for the save-time concurrency check, even for unchanged updates.
- Do not keep mutable current-user, save-target, or transaction fields. Use the shared scoped DbContext for EF tracking.
- UseCases call `IUnitOfWork.SaveChangesAsync`; repositories never save or commit. Saving errors are translated by the UnitOfWork.
- After inserting and saving, registration queries by PublicId within the same transaction to restore the DB-generated internal id.
- The executor clears EF tracking at the end of each transaction attempt. Do not clear tracking inside repository methods, which would discard changes staged by other repositories.

References: [Core persistence contracts](../../../CloudSharp.Core/Abstractions/Persistence/README.md), [User design](../../../../.llm/domains/user.md), [Identity schema](../../../../.llm/database/identity.md), and [transactions](../Transactions/README.md).
