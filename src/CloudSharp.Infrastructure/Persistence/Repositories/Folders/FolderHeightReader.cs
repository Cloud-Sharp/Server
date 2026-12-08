using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderHeightReader(AppDbContext dbContext) : IFolderHeightReader
{
    public Task<Result<bool>> ExceedsAsync(
        long mountId,
        long folderId,
        int maxHeight,
        CancellationToken cancellationToken = default) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) => await context.Database.SqlQuery<bool>($"""
                WITH RECURSIVE descendants AS (
                    SELECT entry.id, 1 AS depth
                    FROM directory_entries AS entry
                    JOIN folders AS folder
                        ON folder.id = entry.id AND folder.mount_id = entry.mount_id
                    WHERE entry.mount_id = {mountId}
                      AND entry.id = {folderId}
                      AND entry.lifecycle_status NOT IN ('PURGING', 'PURGED')
                    UNION ALL
                    SELECT child.id, descendants.depth + 1
                    FROM descendants
                    JOIN directory_entries AS child
                        ON child.parent_folder_id = descendants.id AND child.mount_id = {mountId}
                    JOIN folders AS folder
                        ON folder.id = child.id AND folder.mount_id = child.mount_id
                    WHERE descendants.depth <= {maxHeight}
                      AND child.lifecycle_status NOT IN ('PURGING', 'PURGED')
                )
                SELECT EXISTS (
                    SELECT 1
                    FROM descendants
                    WHERE depth > {maxHeight}
                ) AS "Value"
                """).SingleAsync(ct),
            cancellationToken);
}
