using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Common.Errors;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using CloudSharp.Infrastructure.Persistence.Transactions;
using FluentResults;
using Npgsql;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashOperationWriter(AppDbContext db, DapperDbSession session) : ITrashOperationWriter
{
    public async Task<Result<long>> AddAsync(TrashOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        db.RequireTransaction(cancellationToken);
        if (operation.Id != 0) throw new ArgumentException("Expected a new trash operation.", nameof(operation));

        var id = await db.ReserveIdentityAsync("trash_operations", cancellationToken);
        if (id.IsFailed) return id;

        var row = TrashOperationEntity.FromDomain(operation);
        row.Id = id.Value;
        db.TrashOperations.Add(row);
        db.Events.Capture(operation, row.Id);
        return id;
    }

    public async Task<Result<bool>> TryUpdateAsync(
        TrashOperation operation, TrashOperationSnapshot observed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(observed);
        db.RequireTransaction(cancellationToken);
        if (operation.Id <= 0 || operation.Id != observed.Id || operation.PublicId != observed.PublicId
            || operation.SpaceId != observed.SpaceId || operation.MountId != observed.MountId
            || operation.RequestedByUserId != observed.RequestedByUserId || operation.OperationType != observed.OperationType
            || operation.RootTarget != observed.ToDomainTarget() || operation.CreatedAt != observed.CreatedAt)
            throw new ArgumentException("The change must match the observed trash operation.", nameof(operation));

        // 같은 worker가 다시 선점하거나 진행 위치만 바꿔도 과거 snapshot은 쓸 수 없다.
        const string sql = """
            UPDATE trash_operations
               SET status = CAST(@Status AS trash_operation_status_t), cursor_json = CAST(@CursorJson AS jsonb),
                   processed_count = @ProcessedCount, attempt = @Attempt, worker_id = @WorkerId,
                   lease_expires_at = @LeaseExpiresAt, last_error_code = @LastErrorCode,
                   updated_at = @UpdatedAt, started_at = @StartedAt, completed_at = @CompletedAt
             WHERE id = @Id AND public_id = @PublicId AND space_id = @SpaceId AND mount_id = @MountId
               AND operation_type = CAST(@OperationType AS trash_operation_type_t)
               AND file_id IS NOT DISTINCT FROM @FileId AND folder_id IS NOT DISTINCT FROM @FolderId
               AND requested_by_user_id IS NOT DISTINCT FROM @RequestedByUserId
               AND status = CAST(@OldStatus AS trash_operation_status_t)
               AND attempt = @OldAttempt AND processed_count = @OldCount AND updated_at = @OldUpdatedAt
               AND worker_id IS NOT DISTINCT FROM @OldWorker
               AND lease_expires_at IS NOT DISTINCT FROM @OldLease
               AND cursor_json IS NOT DISTINCT FROM CAST(@OldCursor AS jsonb)
               AND last_error_code IS NOT DISTINCT FROM @OldError
               AND started_at IS NOT DISTINCT FROM @OldStartedAt
               AND completed_at IS NOT DISTINCT FROM @OldCompletedAt
            """;
        var row = TrashOperationEntity.FromDomain(operation);
        try
        {
            var count = await session.ExecuteMutationAsync(operation, sql, new
            {
                row.Id, row.PublicId, row.SpaceId, row.MountId, row.RequestedByUserId, row.FileId, row.FolderId,
                OperationType = row.OperationType.ToString().ToUpperInvariant(),
                Status = row.Status.ToString().ToUpperInvariant(),
                row.CursorJson, row.ProcessedCount, row.Attempt, row.WorkerId, row.LeaseExpiresAt,
                row.LastErrorCode, row.UpdatedAt, row.StartedAt, row.CompletedAt,
                OldStatus = observed.Status.ToString().ToUpperInvariant(),
                OldAttempt = observed.Attempt,
                OldCount = observed.ProcessedCount,
                OldUpdatedAt = observed.UpdatedAt,
                OldWorker = observed.WorkerId,
                OldLease = observed.LeaseExpiresAt,
                OldCursor = TrashOperationEntity.EncodeCursor(observed.Cursor),
                OldError = observed.LastErrorCode,
                OldStartedAt = observed.StartedAt,
                OldCompletedAt = observed.CompletedAt,
            }, cancellationToken);
            return Result.Ok(count == 1);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation
            && TrashOperationConflictError.IsActiveConstraint(exception.ConstraintName))
        {
            // 실패한 작업을 다시 대기시킬 때 다른 요청이 같은 대상을 선점할 수 있다.
            db.Events.SaveFailed();
            return Result.Fail<bool>(new TrashOperationConflictError());
        }
        catch (Exception exception) when (PostgresAvailabilityErrors.IsDependencyUnavailable(exception))
        {
            return Result.Fail<bool>(CommonError.DependencyUnavailable());
        }
    }
}
