using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Infrastructure.Persistence.DbContext;
using Dapper;

namespace CloudSharp.Infrastructure.Tests.Persistence.Repositories.Trash;

internal sealed record SeededOperation(long Id, Guid PublicId);

/// <summary>휴지통 저장소 계약 테스트가 쓰는 작업 행과 항목의 작업 참조다. 작업의 앞뒤는 넣은 순서(id)로 정해진다.</summary>
internal sealed class TrashRepositoryTestData(FolderRepositoryTestDatabase database)
{
    public async Task<SeededOperation> InsertOperationAsync(
        TrashOperationType type,
        SeededEntry target,
        TrashOperationStatus status = TrashOperationStatus.Pending,
        long? requestedByUserId = FolderRepositoryTestDatabase.UserId,
        string? cursorJson = null)
    {
        var started = status is not TrashOperationStatus.Pending;
        var publicId = Guid.CreateVersion7();
        await using var sql = await database.OpenConnectionAsync();
        var id = await sql.QuerySingleAsync<long>("""
            INSERT INTO trash_operations
                (public_id, space_id, mount_id, requested_by_user_id, operation_type, target_type, file_id, folder_id,
                 status, attempt, worker_id, lease_expires_at, last_error_code, cursor_json,
                 created_at, updated_at, started_at, completed_at)
            SELECT @publicId, entry.space_id, entry.mount_id, @requestedByUserId, @type::trash_operation_type_t,
                   entry.entry_type::text::target_type_t,
                   CASE WHEN entry.entry_type = 'FILE' THEN entry.id END,
                   CASE WHEN entry.entry_type = 'FOLDER' THEN entry.id END,
                   @status::trash_operation_status_t, @attempt, @worker, @lease, @error, @cursorJson::jsonb,
                   @created, @updated, @startedAt, @completed
            FROM directory_entries AS entry WHERE entry.id = @entryId
            RETURNING id
            """, new
        {
            publicId,
            requestedByUserId,
            cursorJson,
            entryId = target.Id,
            type = Label(type),
            status = Label(status),
            attempt = started ? 1 : 0,
            worker = status == TrashOperationStatus.Processing ? "trash-worker" : null,
            lease = status == TrashOperationStatus.Processing
                ? FolderRepositoryTestDatabase.UpdatedAt.AddMinutes(1) : (DateTimeOffset?)null,
            error = status == TrashOperationStatus.Failed ? "TRASH_STORAGE_DELETE_FAILED" : null,
            created = FolderRepositoryTestDatabase.TrashedAt,
            updated = FolderRepositoryTestDatabase.UpdatedAt,
            startedAt = started ? FolderRepositoryTestDatabase.UpdatedAt : (DateTimeOffset?)null,
            completed = status is TrashOperationStatus.Completed or TrashOperationStatus.Failed
                ? FolderRepositoryTestDatabase.UpdatedAt : (DateTimeOffset?)null,
        });
        return new SeededOperation(id, publicId);
    }

    /// <summary>항목을 지정한 수명 주기로 바꾸고 작업 참조를 붙인다. 상태에 필요한 시각도 함께 채운다.</summary>
    public async Task SetStateAsync(
        ContentLifecycleStatus status, SeededOperation operation, params SeededEntry[] entries)
    {
        await using var sql = await database.OpenConnectionAsync();
        await sql.ExecuteAsync("""
            UPDATE directory_entries
            SET lifecycle_status = @status::content_lifecycle_status_t, trash_operation_id = @operationId,
                trashed_at = @trashedAt, purged_at = @purgedAt
            WHERE id = ANY(@ids)
            """, new
        {
            status = FolderRepositoryTestDatabase.ToLabel(status),
            operationId = operation.Id,
            trashedAt = FolderRepositoryTestDatabase.RequiresTrashedAt(status)
                ? FolderRepositoryTestDatabase.TrashedAt : (DateTimeOffset?)null,
            purgedAt = status == ContentLifecycleStatus.Purged
                ? FolderRepositoryTestDatabase.PurgedAt : (DateTimeOffset?)null,
            ids = entries.Select(entry => entry.Id).ToArray(),
        });
    }

    private static string Label(Enum value) => new PostgresEnumNameTranslator().TranslateMemberName(value.ToString());
}
