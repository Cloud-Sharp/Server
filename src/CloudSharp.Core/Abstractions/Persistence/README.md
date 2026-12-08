# Persistence

Repository ports per aggregate. EF Core implementations live in Infrastructure.

## Layout

Ports are grouped by domain. Each folder is its own namespace, `CloudSharp.Core.Abstractions.Persistence.<Folder>`, and keeps the snapshot and page records its ports return.

| Folder | Scope |
|---|---|
| `Users/` | User aggregate |
| `Spaces/` | Space aggregate, authorization snapshot, list candidates, managed Role bootstrap on creation |
| `Memberships/` | SpaceMembership and SpaceRole, including the ownership transfer Membership changes |
| `Invites/` | SpaceInvite aggregate and the locked Space read on acceptance |
| `Mounts/` | Mount aggregate, permission overwrites, list and permission preview candidates |
| `Folders/` | Folder aggregate, ancestor chains, subtree height |
| `Files/` | File aggregate, file access snapshot, analysis annotations, malware scan policy |
| `Contents/` | Folders and files read together: children, search, name conflicts, Mount tree lock |
| `Tags/` | Tag aggregate and file–tag links |
| `ShareLinks/` | ShareLink aggregate, public access, download counters and grants, cleanup |
| `Trash/` | TrashOperation snapshot, trash list, retention, tree batches, purged content cleanup |

A new port goes in the folder of the aggregate it reads or writes. Ports that treat folders and files as one content tree go in `Contents/`, and ports of the trash workflow go in `Trash/`.

## User aggregate (`Users/IUserRepository`)

- `ExistsByNormalizedEmailAsync` / `ExistsByNormalizedUserNameAsync` take the domain-normalized (trim + uppercase) comparison value.
- Queries return independent domain snapshots. Missing accounts return `Ok(null)`; a domain mutation never implicitly stages an EF update.
- `AddAsync(user)` stages an insert. `UpdateAsync(user, expectedVersion)` stages an update with the version observed before domain mutation, including a version check for unchanged updates. Neither method saves or commits.
- Repository implementations hold no mutable save-target or transaction state between calls. EF change tracking belongs to the shared scoped DbContext.
- UseCases explicitly call `IUnitOfWork.SaveChangesAsync` inside `ITransactionExecutor`. The UnitOfWork saves all staged changes; the executor commits or rolls back and clears tracking when each transaction attempt ends.
- Registration reloads the saved user through `FindByPublicIdAsync` after saving and before commit to obtain its generated positive internal id. `AddAsync` does not mutate the input domain object.
- The Infrastructure UnitOfWork translates email/user name unique violations into `USER_EMAIL_CONFLICT` / `USER_NAME_CONFLICT`, concurrency into `PRECONDITION_FAILED`, and known save outages into `DEPENDENCY_UNAVAILABLE`. Unrelated integrity failure results remain unchanged.
- Queries return known dependency outages as `DEPENDENCY_UNAVAILABLE`; cancellation, unexpected exceptions, and programmer contract violations propagate.

References: [User design](../../../../.llm/domains/user.md), [Identity schema](../../../../.llm/database/identity.md), and [transaction contracts](../Transactions/README.md).
