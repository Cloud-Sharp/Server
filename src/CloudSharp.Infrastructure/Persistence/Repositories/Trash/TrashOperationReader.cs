using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

/// <summary>TR-06이 쓰는 세 조회를 제공한다. 작업의 앞뒤는 Mount 잠금 안에서 발급한 id 순서로 정한다.</summary>
internal sealed class TrashOperationReader(AppDbContext db) : ITrashOperationReader
{
    public Task<Result<TrashOperationSnapshot?>> ReadAsync(
        long spaceId, Guid operationPublicId, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<TrashOperationSnapshot?>> ReadAsync(
        Guid operationPublicId, CancellationToken cancellationToken = default) =>
        db.ExecuteReadAsync(async (context, ct) =>
            (await context.ReadSnapshotsAsync(
                context.TrashOperations.Where(x => x.PublicId == operationPublicId), ct)).SingleOrDefault(),
            cancellationToken);

    public Task<Result<TrashOperationSnapshot?>> FindUnfinishedAsync(
        long mountId, long targetEntryId, TrashOperationType operationType,
        CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    public Task<Result<bool>> HasEarlierUnfinishedDescendantAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.Target.Type != ContentEntryType.Folder) return Task.FromResult(Result.Ok(false));

        // 끝나지 않은 작업마다 조상을 따라 올라간다. 비용은 트리 크기가 아니라 작업 수에 비례한다.
        return db.ExecuteReadAsync((context, ct) => context.Database.SqlQuery<bool>($"""
            WITH RECURSIVE ancestry AS (
                SELECT entry.parent_folder_id AS folder_id
                FROM trash_operations AS earlier
                JOIN directory_entries AS entry
                    ON entry.id = COALESCE(earlier.file_id, earlier.folder_id) AND entry.mount_id = earlier.mount_id
                WHERE earlier.mount_id = {operation.MountId}
                  AND earlier.id < {operation.Id}
                  AND earlier.status IN ('PENDING', 'PROCESSING', 'FAILED')
                UNION
                SELECT parent.parent_folder_id
                FROM ancestry
                JOIN directory_entries AS parent
                    ON parent.id = ancestry.folder_id AND parent.mount_id = {operation.MountId}
                WHERE ancestry.folder_id <> {operation.TargetEntryId}
            )
            SELECT EXISTS (SELECT 1 FROM ancestry WHERE folder_id = {operation.TargetEntryId}) AS "Value"
            """).SingleAsync(ct), cancellationToken);
    }

    public Task<Result<IReadOnlyList<TrashOperationSnapshot>>> ReadWaitingOnAsync(
        TrashOperationSnapshot operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        db.RequireTransaction(cancellationToken);
        // TR-08과 같은 작업 행을 잠근다. 여러 하위 작업이 동시에 끝나도 잠금 순서는 같다.
        return db.ExecuteReadAsync<AppDbContext, IReadOnlyList<TrashOperationSnapshot>>(async (context, ct) =>
            await context.ReadSnapshotsAsync(context.TrashOperations.FromSql($"""
                WITH RECURSIVE ancestry AS (
                    SELECT entry.parent_folder_id AS folder_id
                    FROM directory_entries AS entry
                    WHERE entry.id = {operation.TargetEntryId} AND entry.mount_id = {operation.MountId}
                    UNION
                    SELECT parent.parent_folder_id
                    FROM ancestry
                    JOIN directory_entries AS parent
                        ON parent.id = ancestry.folder_id AND parent.mount_id = {operation.MountId}
                )
                SELECT later.*
                FROM trash_operations AS later
                WHERE later.mount_id = {operation.MountId}
                  AND later.id > {operation.Id}
                  AND later.status = 'PENDING'
                  AND later.folder_id IN (SELECT folder_id FROM ancestry)
                ORDER BY later.id
                FOR NO KEY UPDATE OF later
                """).OrderBy(x => x.Id), ct), cancellationToken);
    }

    public Task<Result<FailedTrashOperationReadPage>> ReadFailedPageAsync(
        string? cursor, int limit, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
