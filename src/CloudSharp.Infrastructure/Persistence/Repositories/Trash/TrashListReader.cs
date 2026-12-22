using CloudSharp.Core.Abstractions.Persistence.Trash;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Dtos;
using CloudSharp.Core.UseCases.Trash;
using CloudSharp.Core.UseCases.Trash.Listings;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Trash;

internal sealed class TrashListReader(AppDbContext db) : ITrashListReader
{
    public Task<Result<TrashListReadPage>> ReadPageAsync(
        long spaceId, long mountId, string? cursor, int limit, ContentEntryTypeFilter type, TrashListSort sort,
        bool descending, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        if (type is not (ContentEntryTypeFilter.All or ContentEntryTypeFilter.File or ContentEntryTypeFilter.Folder))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
        if (sort is not (TrashListSort.Name or TrashListSort.Size or TrashListSort.TrashedAt))
        {
            throw new ArgumentOutOfRangeException(nameof(sort), sort, null);
        }

        TrashPositionCursor.Position? position = null;
        if (cursor is not null)
        {
            if (!TrashPositionCursor.TryRead(cursor, sort, out var parsed))
            {
                return Task.FromResult(Result.Fail<TrashListReadPage>(TrashPositionCursor.Invalid()));
            }

            position = parsed;
        }

        return db.ExecuteReadAsync(
            (context, ct) => ReadPageAsync(context, spaceId, mountId, type, sort, descending, position, limit, ct),
            cancellationToken);
    }

    private static async Task<TrashListReadPage> ReadPageAsync(
        AppDbContext context,
        long spaceId,
        long mountId,
        ContentEntryTypeFilter type,
        TrashListSort sort,
        bool descending,
        TrashPositionCursor.Position? position,
        int limit,
        CancellationToken cancellationToken)
    {
        var parameters = new List<object>
        {
            new NpgsqlParameter<long>("space_id", spaceId),
            new NpgsqlParameter<long>("mount_id", mountId),
        };
        var typeFilter = type switch
        {
            ContentEntryTypeFilter.All => string.Empty,
            ContentEntryTypeFilter.File => "AND root.entry_type = 'FILE'::directory_entry_type_t",
            ContentEntryTypeFilter.Folder => "AND root.entry_type = 'FOLDER'::directory_entry_type_t",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };
        var continuation = position is { } cursor
            ? BuildContinuation(sort, descending, cursor, parameters)
            : string.Empty;
        parameters.Add(new NpgsqlParameter<int>("page_size", checked(limit + 1)));

        // 부모와 크기를 SELECT 절의 하위 조회로 두면 PostgreSQL이 정렬과 LIMIT 뒤에 계산하므로 한 페이지 분만 읽는다.
        // 크기로 정렬할 때만 모든 루트의 크기를 먼저 읽는다.
        var sortsBySize = sort == TrashListSort.Size;
        var sortSize = sortsBySize ? "storage.size_bytes," : string.Empty;
        var sortSizeJoin = sortsBySize
            ? "LEFT JOIN files AS storage ON storage.id = root.id AND storage.mount_id = root.mount_id"
            : string.Empty;
        var size = sortsBySize
            ? "size_bytes"
            : "(SELECT storage.size_bytes FROM files AS storage WHERE storage.id = matches.id AND storage.mount_id = matches.mount_id)";

        var sql = $"""
            WITH matches AS (
                SELECT root.id, root.mount_id, root.public_id, root.parent_folder_id,
                       root.name, root.normalized_name, root.entry_type::text AS entry_type,
                       {sortSize} root.trashed_at,
                       CASE root.entry_type
                           WHEN 'FOLDER'::directory_entry_type_t THEN 0
                           WHEN 'FILE'::directory_entry_type_t THEN 1
                           ELSE 2
                       END AS group_order
                FROM {TrashRootQuery.EligibleRoots}
                {sortSizeJoin}
                WHERE root.space_id = @space_id
                  AND root.mount_id = @mount_id
                  {typeFilter}
            )
            SELECT public_id AS "PublicId", parent_folder_id AS "ParentFolderId",
                   (SELECT parent.public_id FROM directory_entries AS parent
                    WHERE parent.id = matches.parent_folder_id AND parent.mount_id = matches.mount_id) AS "ParentFolderPublicId",
                   name AS "Name",
                   normalized_name AS "NormalizedName", entry_type AS "EntryType",
                   {size} AS "SizeBytes", trashed_at AS "TrashedAt", group_order AS "GroupOrder"
            FROM matches
            {continuation}
            ORDER BY {BuildOrderBy(sort, descending)}
            LIMIT @page_size
            """;
        var rows = await context.Database.SqlQueryRaw<Row>(sql, parameters.ToArray())
            .ToArrayAsync(cancellationToken);
        return CreatePage(rows, sort, limit);
    }

    private static string BuildContinuation(
        TrashListSort sort,
        bool descending,
        TrashPositionCursor.Position position,
        ICollection<object> parameters)
    {
        parameters.Add(new NpgsqlParameter<int>("cursor_group", position.Group));
        parameters.Add(new NpgsqlParameter<Guid>("cursor_public_id", position.PublicId));
        var comparison = descending ? "<" : ">";
        var key = sort switch
        {
            TrashListSort.Name => "normalized_name",
            TrashListSort.TrashedAt => "trashed_at",
            TrashListSort.Size when position.Group == TrashPositionCursor.FolderGroup => "normalized_name",
            TrashListSort.Size => "size_bytes",
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
        };
        var value = sort switch
        {
            TrashListSort.Name => new NpgsqlParameter<string>("cursor_value", position.NormalizedName!),
            TrashListSort.TrashedAt => new NpgsqlParameter("cursor_value", NpgsqlDbType.TimestampTz)
            {
                Value = position.TrashedAt!.Value,
            },
            TrashListSort.Size when position.Group == TrashPositionCursor.FolderGroup =>
                new NpgsqlParameter<string>("cursor_value", position.NormalizedName!),
            TrashListSort.Size => new NpgsqlParameter<long>("cursor_value", position.SizeBytes!.Value),
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
        };
        parameters.Add(value);
        return $"""
            WHERE group_order > @cursor_group
               OR (group_order = @cursor_group
                   AND ({key}, public_id) {comparison} (@cursor_value, @cursor_public_id))
            """;
    }

    private static string BuildOrderBy(TrashListSort sort, bool descending)
    {
        var direction = descending ? "DESC" : "ASC";
        return sort switch
        {
            TrashListSort.Name => $"group_order ASC, normalized_name {direction}, public_id {direction}",
            TrashListSort.Size =>
                $"group_order ASC, CASE WHEN group_order = 0 THEN normalized_name ELSE '' END {direction}, " +
                $"CASE WHEN group_order = 1 THEN size_bytes ELSE 0 END {direction}, public_id {direction}",
            TrashListSort.TrashedAt => $"group_order ASC, trashed_at {direction}, public_id {direction}",
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
        };
    }

    private static TrashListReadPage CreatePage(IReadOnlyList<Row> rows, TrashListSort sort, int limit)
    {
        var pageRows = rows.Take(limit).ToArray();
        var items = pageRows.Select(ToSnapshot).ToArray();
        if (rows.Count <= limit) return new TrashListReadPage(items, null);

        var last = pageRows[^1];
        var nextCursor = sort switch
        {
            TrashListSort.Name => TrashPositionCursor.IssueName(
                sort, last.GroupOrder, last.PublicId, last.NormalizedName),
            TrashListSort.Size when last.GroupOrder == TrashPositionCursor.FolderGroup =>
                TrashPositionCursor.IssueName(sort, last.GroupOrder, last.PublicId, last.NormalizedName),
            TrashListSort.Size => TrashPositionCursor.IssueSize(
                last.PublicId,
                last.SizeBytes ?? throw new InvalidOperationException("A file entry must have a files row.")),
            TrashListSort.TrashedAt => TrashPositionCursor.IssueTrashedAt(
                last.GroupOrder, last.PublicId, last.TrashedAt),
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
        };
        return new TrashListReadPage(items, nextCursor);
    }

    private static TrashRootReadSnapshot ToSnapshot(Row row)
    {
        if (row.ParentFolderId is not null && row.ParentFolderPublicId is null)
        {
            throw new InvalidOperationException("A trash root's immediate parent must exist.");
        }

        var targetType = row.EntryType switch
        {
            "FOLDER" => ContentEntryType.Folder,
            "FILE" => ContentEntryType.File,
            _ => throw new InvalidOperationException($"Unknown directory entry type '{row.EntryType}'."),
        };
        long? size = targetType == ContentEntryType.File
            ? row.SizeBytes ?? throw new InvalidOperationException("A file entry must have a files row.")
            : null;
        return new TrashRootReadSnapshot(
            new TrashTarget(targetType, row.PublicId),
            row.Name,
            row.ParentFolderId,
            row.ParentFolderPublicId,
            size,
            row.TrashedAt);
    }

    private sealed class Row
    {
        public Guid PublicId { get; set; }
        public long? ParentFolderId { get; set; }
        public Guid? ParentFolderPublicId { get; set; }
        public string Name { get; set; } = null!;
        public string NormalizedName { get; set; } = null!;
        public string EntryType { get; set; } = null!;
        public long? SizeBytes { get; set; }
        public DateTimeOffset TrashedAt { get; set; }
        public int GroupOrder { get; set; }
    }
}
