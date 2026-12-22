using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

/// <summary>
/// 뒤 단계가 앞 단계의 결과를 봐야 하므로 집합 단위 SQL을 현재 트랜잭션에서 즉시 실행한다.
/// 외래 키 위반은 숨기지 않고 전파하며 호출자가 전체를 롤백한다.
/// </summary>
internal sealed class PurgedContentCleaner(AppDbContext db) : IPurgedContentCleaner
{
    // 남길 이유가 있는 항목에서 부모 방향으로 올라가며 함께 남길 폴더를 모은다. UNION이 중복을 없애므로 저장값이 손상돼
    // 부모가 순환해도 끝난다.
    private const string DeletableSql = """
        WITH RECURSIVE expired AS (
            SELECT id, mount_id, parent_folder_id
            FROM directory_entries
            WHERE lifecycle_status = 'PURGED' AND purged_at <= @cutoff
        ), retained AS (
            SELECT entry.id, entry.mount_id, entry.parent_folder_id
            FROM expired AS entry
            WHERE EXISTS (
                    SELECT 1 FROM trash_operations AS operation
                    WHERE operation.mount_id = entry.mount_id
                      AND (operation.file_id = entry.id OR operation.folder_id = entry.id))
               OR EXISTS (
                    SELECT 1 FROM share_links AS link
                    WHERE link.mount_id = entry.mount_id
                      AND (link.file_id = entry.id OR link.folder_id = entry.id))
               OR EXISTS (
                    SELECT 1 FROM directory_entries AS child
                    WHERE child.mount_id = entry.mount_id AND child.parent_folder_id = entry.id
                      AND (child.lifecycle_status <> 'PURGED' OR child.purged_at > @cutoff))
            UNION
            SELECT parent.id, parent.mount_id, parent.parent_folder_id
            FROM retained AS child
            JOIN expired AS parent ON parent.id = child.parent_folder_id AND parent.mount_id = child.mount_id
        )
        SELECT entry.id AS "Value"
        FROM expired AS entry
        WHERE NOT EXISTS (SELECT 1 FROM retained WHERE retained.id = entry.id)
        """;

    public Task<Result> DeleteExpiredContentAsync(
        DateTimeOffset purgedAtCutoff, CancellationToken cancellationToken = default) =>
        ExecuteAsync(async ct =>
        {
            var ids = await db.Database.SqlQueryRaw<long>(DeletableSql,
                new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = purgedAtCutoff }).ToArrayAsync(ct);
            if (ids.Length == 0) return;

            await db.Files
                .Where(file => ids.Contains(file.Id)
                    && (file.LatestMetadataAnalysisId != null || file.LatestThumbnailAnalysisId != null))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(file => file.LatestMetadataAnalysisId, (long?)null)
                    .SetProperty(file => file.LatestThumbnailAnalysisId, (long?)null), ct);
            await db.FileAnalyses.Where(analysis => ids.Contains(analysis.FileId)).ExecuteDeleteAsync(ct);
            await db.FileTags.Where(link => ids.Contains(link.FileId)).ExecuteDeleteAsync(ct);

            // files·folders 행은 CASCADE로 함께 지워진다. 부모 참조의 RESTRICT는 문장이 끝날 때 검사하므로 하위 항목이
            // 모두 들어 있는 한 문장으로 지우면 깊이별로 나누지 않아도 된다.
            await db.DirectoryEntries.Where(entry => ids.Contains(entry.Id)).ExecuteDeleteAsync(ct);
        }, cancellationToken);

    public Task<Result> DeleteCompletedOperationsAsync(
        DateTimeOffset completedAtCutoff, CancellationToken cancellationToken = default) =>
        ExecuteAsync(async ct =>
        {
            var expired = db.TrashOperations.Where(operation =>
                operation.Status == TrashOperationStatus.Completed && operation.CompletedAt <= completedAtCutoff);

            await db.DirectoryEntries
                .Where(entry => entry.Status == ContentLifecycleStatus.Purged
                    && expired.Any(operation =>
                        operation.Id == entry.TrashOperationId && operation.MountId == entry.MountId
                        && !db.DirectoryEntries.Any(other =>
                            other.TrashOperationId == operation.Id && other.MountId == operation.MountId
                            && other.Status != ContentLifecycleStatus.Purged)))
                .ExecuteUpdateAsync(set => set.SetProperty(entry => entry.TrashOperationId, (long?)null), ct);

            // 위에서 참조를 비우지 않은 작업에는 PURGED가 아닌 항목이 남아 있으므로 참조가 없는 작업만 지우면 된다.
            await expired
                .Where(operation => !db.DirectoryEntries.Any(entry =>
                    entry.TrashOperationId == operation.Id && entry.MountId == operation.MountId))
                .ExecuteDeleteAsync(ct);
        }, cancellationToken);

    private async Task<Result> ExecuteAsync(
        Func<CancellationToken, Task> cleanup, CancellationToken cancellationToken)
    {
        db.RequireTransaction(cancellationToken);
        try
        {
            await cleanup(cancellationToken);
            return Result.Ok();
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail(CommonError.DependencyUnavailable());
        }
    }
}
