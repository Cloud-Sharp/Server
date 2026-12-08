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
                                       JOIN folders AS parent_folder
                                           ON parent_folder.id = parent.id
                                          AND parent_folder.mount_id = parent.mount_id
                                       WHERE child.id = ANY (ancestry.ids)
                                         AND child.space_id = {spaceId}
                                         AND parent.id <> ALL (ancestry.visited || ancestry.ids)
                                       ORDER BY parent.id
                                   ) AS ids
                        ) AS next_frontier
                        WHERE ancestry.depth < 100
                          AND cardinality(ancestry.ids) > 0
                          AND cardinality(next_frontier.ids) > 0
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
