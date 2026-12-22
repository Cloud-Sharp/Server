using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.Domain.TrashOperations;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

/// <summary>
/// 작업 루트 아래에서 아직 바꾸지 않은 항목을 읽는다. 처리한 항목은 상태나 작업 참조가 바뀌어 조건에서 빠지므로
/// 따로 위치를 기억하지 않는다. cursor는 항상 null이고, 중단한 뒤 다시 읽어도 남은 항목만 나온다.
/// </summary>
internal sealed class TrashTreeReader(AppDbContext db, int batchSize) : ITrashTreeReader
{
    // 이동은 이 작업이, 복원은 루트를 휴지통에 넣은 작업이 @reference다. 복원한 폴더는 참조가 지워진 ACTIVE로 남는다.
    private const string SameOperationFolder =
        "(child.lifecycle_status = 'ACTIVE' OR (child.lifecycle_status = 'TRASHED' AND child.trash_operation_id = @reference))";

    private static readonly string TrashSql = RemainingSql(SameOperationFolder, "entry.lifecycle_status = 'ACTIVE'");

    private static readonly string RestoreSql = RemainingSql(
        SameOperationFolder, "entry.lifecycle_status = 'TRASHED' AND entry.trash_operation_id = @reference");

    // 첫 상태 조건은 뒤의 OR에도 있지만 따로 적어야 idx_entries_parent_status로 이미 지운 항목을 건너뛴다.
    private static readonly string PurgeSql = RemainingSql("child.lifecycle_status IN ('TRASHED', 'PURGING')", """
        entry.lifecycle_status IN ('TRASHED', 'PURGING')
          AND (entry.lifecycle_status = 'TRASHED'
               OR (entry.trash_operation_id = @reference
                   AND (entry.entry_type = 'FILE' OR NOT EXISTS (
                       SELECT 1 FROM directory_entries AS rest
                       WHERE rest.mount_id = @mount AND rest.parent_folder_id = entry.id
                         AND rest.lifecycle_status IN ('ACTIVE', 'TRASHING', 'TRASHED', 'RESTORING', 'PURGING')))))
        """);

    public Task<Result<TrashTreeBatch>> ReadBatchAsync(
        TrashOperationSnapshot operation, long? originalTrashOperationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var (sql, reference) = operation.OperationType switch
        {
            TrashOperationType.Trash => (TrashSql, operation.Id),
            TrashOperationType.Purge => (PurgeSql, operation.Id),
            TrashOperationType.Restore => (RestoreSql, originalTrashOperationId
                ?? throw new ArgumentNullException(nameof(originalTrashOperationId))),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), "Unsupported trash operation type."),
        };
        if (operation.Target.Type != ContentEntryType.Folder)
            return Task.FromResult(Result.Ok(new TrashTreeBatch([], [], null)));

        return db.ExecuteReadAsync(async (context, ct) =>
        {
            var rows = await context.Database.SqlQueryRaw<Row>(sql,
                new NpgsqlParameter<long>("root", operation.TargetEntryId),
                new NpgsqlParameter<long>("mount", operation.MountId),
                new NpgsqlParameter<long>("reference", reference),
                new NpgsqlParameter<int>("batch", batchSize)).ToListAsync(ct);
            var folderIds = rows.Where(x => x.EntryType == DirectoryEntryType.Folder).Select(x => x.Id).ToArray();
            var fileIds = rows.Where(x => x.EntryType == DirectoryEntryType.File).Select(x => x.Id).ToArray();

            var folders = folderIds.Length == 0 ? [] : await (
                from folder in context.Folders.AsNoTracking()
                join entry in context.DirectoryEntries.AsNoTracking()
                    on new { folder.Id, folder.MountId } equals new { entry.Id, entry.MountId }
                where folderIds.Contains(folder.Id)
                orderby folder.Id
                select new { Folder = folder, Entry = entry }).ToListAsync(ct);
            var files = fileIds.Length == 0 ? [] : await (
                from file in context.Files.AsNoTracking()
                join entry in context.DirectoryEntries.AsNoTracking()
                    on new { file.Id, file.MountId } equals new { entry.Id, entry.MountId }
                where fileIds.Contains(file.Id)
                orderby file.Id
                select new { File = file, Entry = entry }).ToListAsync(ct);

            foreach (var row in folders) row.Folder.Entry = row.Entry;
            foreach (var row in files) row.File.Entry = row.Entry;
            return new TrashTreeBatch(
                folders.Select(x => x.Folder.ToDomain()).ToArray(), files.Select(x => x.File.ToDomain()).ToArray(), null);
        }, cancellationToken);
    }

    // 재귀 단계는 폴더만 따라간다. entry_type 조건이 SQL에 그대로 있어야 부분 인덱스 idx_entries_child_folders를 쓴다.
    // 폴더는 100단계까지이므로 깊이 조건은 저장값이 손상돼 순환할 때만 걸린다.
    private static string RemainingSql(string openFolder, string remainingEntry) => $"""
        WITH RECURSIVE open_folders AS (
            SELECT @root AS id, 1 AS depth
            UNION ALL
            SELECT child.id, parent.depth + 1
            FROM open_folders AS parent
            JOIN directory_entries AS child ON child.mount_id = @mount AND child.parent_folder_id = parent.id
            WHERE parent.depth < 100 AND child.entry_type = 'FOLDER' AND {openFolder}
        )
        SELECT entry.id AS "Id", entry.entry_type AS "EntryType"
        FROM open_folders AS folder
        JOIN directory_entries AS entry ON entry.mount_id = @mount AND entry.parent_folder_id = folder.id
        WHERE {remainingEntry}
        LIMIT @batch
        """;

    private sealed class Row
    {
        public long Id { get; set; }
        public DirectoryEntryType EntryType { get; set; }
    }
}
