using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Folders;

internal sealed class FolderHeightReader(AppDbContext dbContext) : IFolderHeightReader
{
    // 재귀 단계의 entry_type 조건은 폴더 행만 담은 부분 인덱스 idx_entries_child_folders를 쓰게 한다. 조건이 SQL에
    // 그대로 있어야 플래너가 그 인덱스를 고른다. 파일을 읽지 않으므로 배타 잠금 시간이 하위 폴더 수에만 비례한다.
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
                    WHERE descendants.depth <= {maxHeight}
                      AND child.entry_type = 'FOLDER'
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
