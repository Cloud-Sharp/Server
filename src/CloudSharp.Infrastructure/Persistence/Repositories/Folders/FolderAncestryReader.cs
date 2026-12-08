using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderAncestryReader(AppDbContext dbContext) : IFolderAncestryReader
{
    public Task<Result<IReadOnlyList<FolderAncestor>>> ReadAsync(
        long mountId,
        long folderId,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var rows = await context.Database.SqlQuery<AncestryRow>($"""
                    WITH RECURSIVE ancestry AS (
                        SELECT entry.id, entry.public_id, entry.name, entry.lifecycle_status,
                               entry.parent_folder_id, 1 AS depth
                        FROM directory_entries AS entry
                        JOIN folders AS folder
                            ON folder.id = entry.id AND folder.mount_id = entry.mount_id
                        WHERE entry.mount_id = {mountId} AND entry.id = {folderId}
                        UNION ALL
                        SELECT parent.id, parent.public_id, parent.name, parent.lifecycle_status,
                               parent.parent_folder_id, ancestry.depth + 1
                        FROM ancestry
                        JOIN directory_entries AS parent
                            ON parent.id = ancestry.parent_folder_id AND parent.mount_id = {mountId}
                        JOIN folders AS folder
                            ON folder.id = parent.id AND folder.mount_id = parent.mount_id
                        WHERE ancestry.depth < 100
                    )
                    SELECT id AS "Id", public_id AS "PublicId", name AS "Name",
                           lifecycle_status AS "Status", parent_folder_id AS "ParentFolderId"
                    FROM ancestry
                    ORDER BY depth
                    """).ToArrayAsync(ct);

                if (rows.Length == 0)
                {
                    return (IReadOnlyList<FolderAncestor>)[];
                }

                if (rows[^1].ParentFolderId is not null)
                {
                    throw new InvalidOperationException("Folder ancestry must reach a root within 100 levels.");
                }

                IReadOnlyList<FolderAncestor> ancestors = rows
                    .Select(row => new FolderAncestor(row.Id, row.PublicId, row.Name, row.Status))
                    .ToArray();
                return ancestors;
            },
            cancellationToken);

    private sealed class AncestryRow
    {
        public long Id { get; set; }
        public Guid PublicId { get; set; }
        public string Name { get; set; } = null!;
        public ContentLifecycleStatus Status { get; set; }
        public long? ParentFolderId { get; set; }
    }
}
