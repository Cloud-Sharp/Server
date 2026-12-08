using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderAncestryBatchReader(AppDbContext dbContext) : IFolderAncestryBatchReader
{
    public Task<Result<IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>>> ReadAsync(
        long spaceId,
        IReadOnlyCollection<long> folderIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        var requestedIds = folderIds.Distinct().ToArray();

        return dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                if (requestedIds.Length == 0)
                {
                    return (IReadOnlyDictionary<long, IReadOnlyList<FolderAncestor>>)
                        new Dictionary<long, IReadOnlyList<FolderAncestor>>();
                }

                // 부모 FK(fk_entries_parent_folder)가 부모를 같은 Mount의 폴더로 보장하므로 재귀 단계는 folders를 다시 조인하지 않는다.
                // 빈 프런티어는 다음 단계의 cardinality(ancestry.ids) 조건이 멈춘다. next_frontier.ids를 WHERE에서 검사하면
                // PostgreSQL이 프런티어 하위 쿼리를 한 번 더 실행한다.
                var rows = await context.Database.SqlQuery<AncestryRow>($"""
                    WITH RECURSIVE ancestry(ids, visited, depth) AS (
                        SELECT ARRAY(
                                   SELECT DISTINCT entry.id
                                   FROM directory_entries AS entry
                                   JOIN folders AS folder
                                       ON folder.id = entry.id AND folder.mount_id = entry.mount_id
                                   WHERE entry.space_id = {spaceId} AND entry.id = ANY ({requestedIds})
                                   ORDER BY entry.id
                               ),
                               ARRAY[]::bigint[],
                               1
                        UNION ALL
                        SELECT next_frontier.ids,
                               ancestry.visited || ancestry.ids,
                               ancestry.depth + 1
                        FROM ancestry
                        CROSS JOIN LATERAL (
                            SELECT ARRAY(
                                       SELECT DISTINCT parent.id
                                       FROM directory_entries AS child
                                       JOIN directory_entries AS parent
                                           ON parent.id = child.parent_folder_id
                                          AND parent.mount_id = child.mount_id
                                          AND parent.space_id = {spaceId}
                                       WHERE child.id = ANY (ancestry.ids)
                                         AND child.space_id = {spaceId}
                                         AND parent.id <> ALL (ancestry.visited || ancestry.ids)
                                       ORDER BY parent.id
                                   ) AS ids
                        ) AS next_frontier
                        WHERE ancestry.depth < 100
                          AND cardinality(ancestry.ids) > 0
                    )
                    SELECT DISTINCT entry.id AS "Id", entry.public_id AS "PublicId", entry.name AS "Name",
                           entry.lifecycle_status AS "Status", entry.parent_folder_id AS "ParentFolderId",
                           entry.mount_id AS "MountId"
                    FROM ancestry
                    CROSS JOIN LATERAL UNNEST(ancestry.ids) AS frontier(id)
                    JOIN directory_entries AS entry ON entry.id = frontier.id
                    ORDER BY entry.id
                    """).ToArrayAsync(ct);

                var rowsById = rows.ToDictionary(row => row.Id);
                var chains = new Dictionary<long, IReadOnlyList<FolderAncestor>>();
                foreach (var requestedId in requestedIds)
                {
                    if (!rowsById.TryGetValue(requestedId, out var seed))
                    {
                        continue;
                    }

                    var chain = new List<FolderAncestor>();
                    var visited = new HashSet<long>();
                    var current = seed;
                    var reachedRoot = false;
                    for (var depth = 1; depth <= 100; depth++)
                    {
                        if (current.MountId != seed.MountId || !visited.Add(current.Id))
                        {
                            throw new InvalidOperationException(
                                "Folder ancestry must reach a root within 100 levels without cycles.");
                        }

                        chain.Add(new FolderAncestor(current.Id, current.PublicId, current.Name, current.Status));
                        if (current.ParentFolderId is null)
                        {
                            reachedRoot = true;
                            break;
                        }

                        if (depth == 100 || !rowsById.TryGetValue(current.ParentFolderId.Value, out current!))
                        {
                            throw new InvalidOperationException(
                                "Folder ancestry must reach a root within 100 levels.");
                        }
                    }

                    if (!reachedRoot)
                    {
                        throw new InvalidOperationException("Folder ancestry must reach a root within 100 levels.");
                    }

                    chains.Add(requestedId, chain);
                }

                return chains;
            },
            cancellationToken);
    }

    private sealed class AncestryRow
    {
        public long Id { get; set; }
        public Guid PublicId { get; set; }
        public string Name { get; set; } = null!;
        public ContentLifecycleStatus Status { get; set; }
        public long? ParentFolderId { get; set; }
        public long MountId { get; set; }
    }
}
