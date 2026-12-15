using CloudSharp.Core.Abstractions.Persistence.Contents;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using CloudSharp.Core.UseCases.Contents.Searches;
using CloudSharp.Infrastructure.Persistence.DbContext;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Contents;

internal static class ContentReadQuery
{
    public static Task<Result<ContentEntryReadPage>> ReadChildrenAsync(
        AppDbContext dbContext,
        long spaceId,
        long mountId,
        long? parentFolderId,
        bool activeOnly,
        string? cursor,
        int limit,
        ContentEntryTypeFilter type,
        ContentChildrenSort sort,
        bool descending,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateLimit(limit);
        ValidateType(type);
        var readSort = ToReadSort(sort);
        if (!TryReadPosition(cursor, readSort, out var position))
        {
            return InvalidCursor();
        }

        var request = new QueryRequest(
            spaceId,
            [mountId],
            parentFolderId,
            activeOnly,
            null,
            type,
            readSort,
            descending,
            IncludeParentId: false);
        return dbContext.ExecuteReadAsync(
            (context, ct) => ReadPageAsync(context, request, position, limit, ct),
            cancellationToken);
    }

    public static Task<Result<ContentEntryReadPage>> ReadSearchAsync(
        AppDbContext dbContext,
        long spaceId,
        IReadOnlyCollection<long> mountIds,
        ContentSearchReadCriteria criteria,
        string? cursor,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mountIds);
        ArgumentNullException.ThrowIfNull(criteria);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateLimit(limit);
        ValidateType(criteria.Type);
        _ = LifecycleLabel(criteria.LifecycleStatus);
        var readSort = ToReadSort(criteria.Sort);
        if (readSort == ContentReadSort.Relevance && criteria.NormalizedText is null)
        {
            throw new ArgumentException("Relevance search requires normalized text.", nameof(criteria));
        }

        if (!TryReadPosition(cursor, readSort, out var position))
        {
            return InvalidCursor();
        }

        var request = new QueryRequest(
            spaceId,
            mountIds.Distinct().ToArray(),
            ParentFolderId: null,
            ActiveOnly: false,
            criteria,
            criteria.Type,
            readSort,
            criteria.Descending,
            IncludeParentId: true);
        return dbContext.ExecuteReadAsync(
            (context, ct) => ReadPageAsync(context, request, position, limit, ct),
            cancellationToken);
    }

    private static async Task<ContentEntryReadPage> ReadPageAsync(
        AppDbContext context,
        QueryRequest request,
        ContentPositionCursor.Position? position,
        int limit,
        CancellationToken cancellationToken)
    {
        List<object> parameters = [new NpgsqlParameter<long>("space_id", request.SpaceId)];
        var filters = new List<string> { "entry.space_id = @space_id" };
        if (request.Search is null)
        {
            filters.Add("entry.mount_id = @mount_id");
            parameters.Add(new NpgsqlParameter<long>("mount_id", request.MountIds[0]));
            if (request.ParentFolderId is { } parentId)
            {
                filters.Add("entry.parent_folder_id = @parent_folder_id");
                parameters.Add(new NpgsqlParameter<long>("parent_folder_id", parentId));
            }
            else
            {
                filters.Add("entry.parent_folder_id IS NULL");
            }

            filters.Add(request.ActiveOnly
                ? "entry.lifecycle_status = 'ACTIVE'::content_lifecycle_status_t"
                : "entry.lifecycle_status IN ('ACTIVE', 'TRASHING', 'RESTORING')");
        }
        else
        {
            long[]? tagIds = null;
            if (request.Search.TagPublicIds.Count > 0)
            {
                tagIds = await ReadActiveTagIdsAsync(context, request.SpaceId, request.Search.TagPublicIds, cancellationToken);
                if (tagIds is null)
                {
                    return new ContentEntryReadPage([], null);
                }
            }

            filters.Add("entry.mount_id = ANY (@mount_ids)");
            parameters.Add(new NpgsqlParameter("mount_ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint)
            {
                Value = request.MountIds,
            });
            filters.Add("entry.lifecycle_status = @lifecycle_status::content_lifecycle_status_t");
            parameters.Add(new NpgsqlParameter("lifecycle_status", LifecycleLabel(request.Search.LifecycleStatus)));
            AddSearchFilters(filters, parameters, request.Search, tagIds);
        }

        AddTypeFilter(filters, parameters, request.Type);
        var relevanceStage = request.Sort == ContentReadSort.Relevance
            ? "CASE WHEN entry.normalized_name = @normalized_text THEN 1 WHEN strpos(entry.normalized_name, @normalized_text) = 1 THEN 2 ELSE 3 END"
            : "0";
        var continuation = position is { } cursor
            ? BuildContinuation(request.Sort, request.Descending, cursor, parameters)
            : string.Empty;
        parameters.Add(new NpgsqlParameter<int>("page_size", limit + 1));

        var sql = $"""
            WITH matches AS (
                SELECT entry.id, entry.mount_id, entry.public_id, entry.parent_folder_id,
                       parent.public_id AS parent_folder_public_id, entry.name, entry.normalized_name,
                       entry.entry_type::text AS entry_type, entry.lifecycle_status::text AS lifecycle_status,
                       entry.updated_at, storage.size_bytes, storage.mime_type,
                       storage.scan_status::text AS scan_status, storage.malware_released_at,
                       CASE entry.entry_type
                           WHEN 'FOLDER'::directory_entry_type_t THEN 0
                           WHEN 'FILE'::directory_entry_type_t THEN 1
                           ELSE 2
                       END AS group_order,
                       {relevanceStage} AS relevance_stage
                FROM directory_entries AS entry
                LEFT JOIN files AS storage
                    ON storage.id = entry.id AND storage.mount_id = entry.mount_id
                LEFT JOIN directory_entries AS parent
                    ON parent.id = entry.parent_folder_id AND parent.mount_id = entry.mount_id
                WHERE {string.Join("\n                  AND ", filters)}
            )
            SELECT id AS "Id", mount_id AS "MountId", public_id AS "PublicId",
                   parent_folder_id AS "ParentFolderId", parent_folder_public_id AS "ParentFolderPublicId",
                   name AS "Name", normalized_name AS "NormalizedName", entry_type AS "EntryType",
                   lifecycle_status AS "LifecycleStatus", updated_at AS "UpdatedAt",
                   size_bytes AS "SizeBytes", mime_type AS "MimeType", scan_status AS "ScanStatus",
                   malware_released_at AS "MalwareReleasedAt", group_order AS "GroupOrder",
                   relevance_stage AS "RelevanceStage"
            FROM matches
            {continuation}
            ORDER BY {BuildOrderBy(request.Sort, request.Descending)}
            LIMIT @page_size
            """;
        var rows = await context.Database
            .SqlQueryRaw<ContentEntryRow>(sql, parameters.ToArray())
            .ToArrayAsync(cancellationToken);
        return CreatePage(rows, request.Sort, request.IncludeParentId, limit);
    }

    // 태그 조건의 Tag를 먼저 내부 ID로 바꾼다. 하나라도 없거나 ACTIVE가 아니면 일치하는 파일이 없으므로 null이다.
    private static async Task<long[]?> ReadActiveTagIdsAsync(
        AppDbContext context,
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        CancellationToken cancellationToken)
    {
        var requested = tagPublicIds.Distinct().ToArray();
        var tagIds = await context.Tags.AsNoTracking()
            .Where(tag => tag.SpaceId == spaceId
                && tag.Status == TagStatus.Active
                && requested.Contains(tag.PublicId))
            .Select(tag => tag.Id)
            .ToArrayAsync(cancellationToken);
        return tagIds.Length == requested.Length ? tagIds : null;
    }

    private static void AddSearchFilters(
        ICollection<string> filters,
        ICollection<object> parameters,
        ContentSearchReadCriteria criteria,
        long[]? tagIds)
    {
        if (criteria.NormalizedText is not null)
        {
            parameters.Add(new NpgsqlParameter<string>("normalized_text", criteria.NormalizedText));
            var index = 0;
            foreach (var term in criteria.Terms)
            {
                var parameterName = $"term_{index}";
                filters.Add($"strpos(entry.normalized_name, @{parameterName}) > 0");
                parameters.Add(new NpgsqlParameter<string>(parameterName, term));
                index++;
            }
        }

        if (tagIds is null)
        {
            return;
        }

        // 항목마다 연결을 세지 않고, Tag 내부 ID로 idx_file_tags_tag_mount_file을 읽어 모은 파일의 항목만 남긴다.
        // 내부 ID를 값으로 넘겨야 PostgreSQL이 file_tags.tag_id 통계로 연결 수를 추정한다. HAVING을 지나는 행 수는
        // 추정하지 못하므로 Tag 하나는 묶지 않는다(Content Repository 기본값 4).
        filters.Add("entry.entry_type = 'FILE'::directory_entry_type_t");
        if (tagIds.Length == 1)
        {
            filters.Add("""
                entry.id IN (
                    SELECT link.file_id
                    FROM file_tags AS link
                    WHERE link.tag_id = @tag_id
                      AND link.mount_id = ANY (@mount_ids)
                      AND link.deleted_at IS NULL)
                """);
            parameters.Add(new NpgsqlParameter<long>("tag_id", tagIds[0]));
            return;
        }

        filters.Add("""
            entry.id IN (
                SELECT link.file_id
                FROM file_tags AS link
                WHERE link.tag_id = ANY (@tag_ids)
                  AND link.mount_id = ANY (@mount_ids)
                  AND link.deleted_at IS NULL
                GROUP BY link.file_id
                HAVING COUNT(DISTINCT link.tag_id) = @tag_count)
            """);
        parameters.Add(new NpgsqlParameter("tag_ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint)
        {
            Value = tagIds,
        });
        parameters.Add(new NpgsqlParameter<int>("tag_count", tagIds.Length));
    }

    private static string BuildContinuation(
        ContentReadSort sort,
        bool descending,
        ContentPositionCursor.Position position,
        ICollection<object> parameters)
    {
        parameters.Add(new NpgsqlParameter<int>("cursor_group", position.Group));
        parameters.Add(new NpgsqlParameter<Guid>("cursor_public_id", position.PublicId));
        if (sort == ContentReadSort.Relevance)
        {
            parameters.Add(TimestampParameter(position.UpdatedAt!.Value));
            return """
                WHERE relevance_stage > @cursor_group
                   OR (relevance_stage = @cursor_group
                       AND (updated_at, public_id) < (@cursor_timestamp, @cursor_public_id))
                """;
        }

        var comparison = descending ? "<" : ">";
        var key = sort switch
        {
            ContentReadSort.Name => "normalized_name",
            ContentReadSort.UpdatedAt => "updated_at",
            ContentReadSort.Size when position.Group == ContentPositionCursor.FolderGroup => "normalized_name",
            ContentReadSort.Size => "size_bytes",
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
        };
        var valueParameter = sort switch
        {
            ContentReadSort.Name => new NpgsqlParameter<string>(
                "cursor_value", position.NormalizedName!),
            ContentReadSort.UpdatedAt => TimestampParameter(position.UpdatedAt!.Value, "cursor_value"),
            ContentReadSort.Size when position.Group == ContentPositionCursor.FolderGroup =>
                new NpgsqlParameter<string>("cursor_value", position.NormalizedName!),
            ContentReadSort.Size => new NpgsqlParameter<long>("cursor_value", position.SizeBytes!.Value),
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
        };
        parameters.Add(valueParameter);
        return $"""
            WHERE group_order > @cursor_group
               OR (group_order = @cursor_group
                   AND ({key}, public_id) {comparison} (@cursor_value, @cursor_public_id))
            """;
    }

    private static string BuildOrderBy(ContentReadSort sort, bool descending)
    {
        if (sort == ContentReadSort.Relevance)
        {
            return "relevance_stage ASC, updated_at DESC, public_id DESC";
        }

        var direction = descending ? "DESC" : "ASC";
        return sort switch
        {
            ContentReadSort.Name =>
                $"group_order ASC, normalized_name {direction}, public_id {direction}",
            ContentReadSort.Size =>
                $"group_order ASC, CASE WHEN group_order = 0 THEN normalized_name ELSE '' END {direction}, " +
                $"CASE WHEN group_order = 1 THEN size_bytes ELSE 0 END {direction}, public_id {direction}",
            ContentReadSort.UpdatedAt =>
                $"group_order ASC, updated_at {direction}, public_id {direction}",
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
        };
    }

    private static ContentEntryReadPage CreatePage(
        IReadOnlyList<ContentEntryRow> rows,
        ContentReadSort sort,
        bool includeParentId,
        int limit)
    {
        var pageRows = rows.Take(limit).ToArray();
        var items = pageRows.Select(row => ToSnapshot(row, includeParentId)).ToArray();
        if (rows.Count <= limit)
        {
            return new ContentEntryReadPage(items, null);
        }

        var last = pageRows[^1];
        var nextCursor = sort switch
        {
            ContentReadSort.Name => ContentPositionCursor.IssueName(
                sort, last.GroupOrder, last.PublicId, last.NormalizedName),
            ContentReadSort.Size when last.GroupOrder == ContentPositionCursor.FolderGroup =>
                ContentPositionCursor.IssueName(
                    sort, last.GroupOrder, last.PublicId, last.NormalizedName),
            ContentReadSort.Size => ContentPositionCursor.IssueSize(
                last.PublicId,
                last.SizeBytes ?? throw new InvalidOperationException("A file entry must have a files row.")),
            ContentReadSort.UpdatedAt => ContentPositionCursor.IssueTimestamp(
                sort, last.GroupOrder, last.PublicId, last.UpdatedAt),
            ContentReadSort.Relevance => ContentPositionCursor.IssueTimestamp(
                sort, last.RelevanceStage, last.PublicId, last.UpdatedAt),
            _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
        };
        return new ContentEntryReadPage(items, nextCursor);
    }

    private static ContentEntryReadSnapshot ToSnapshot(ContentEntryRow row, bool includeParentId)
    {
        if (row.ParentFolderId is not null && row.ParentFolderPublicId is null)
        {
            throw new InvalidOperationException("A content entry's immediate parent must exist.");
        }

        var lifecycleStatus = ParseLifecycleStatus(row.LifecycleStatus);
        long? parentFolderId = includeParentId ? row.ParentFolderId : null;
        if (row.EntryType == "FOLDER")
        {
            return new FolderEntryReadSnapshot(
                row.Id,
                row.MountId,
                row.PublicId,
                row.ParentFolderPublicId,
                row.Name,
                lifecycleStatus,
                row.UpdatedAt)
            {
                ParentFolderId = parentFolderId,
            };
        }

        if (row.EntryType != "FILE")
        {
            throw new InvalidOperationException($"Unknown directory entry type '{row.EntryType}'.");
        }

        if (row.SizeBytes is null || row.ScanStatus is null)
        {
            throw new InvalidOperationException("A file entry must have a files row.");
        }

        return new FileEntryReadSnapshot(
            row.Id,
            row.MountId,
            row.PublicId,
            row.ParentFolderPublicId,
            row.Name,
            lifecycleStatus,
            row.UpdatedAt,
            row.SizeBytes.Value,
            row.MimeType,
            ParseScanStatus(row.ScanStatus),
            row.MalwareReleasedAt)
        {
            ParentFolderId = parentFolderId,
        };
    }

    private static ContentLifecycleStatus ParseLifecycleStatus(string label) => label switch
    {
        "ACTIVE" => ContentLifecycleStatus.Active,
        "TRASHING" => ContentLifecycleStatus.Trashing,
        "TRASHED" => ContentLifecycleStatus.Trashed,
        "PURGING" => ContentLifecycleStatus.Purging,
        "PURGED" => ContentLifecycleStatus.Purged,
        "RESTORING" => ContentLifecycleStatus.Restoring,
        _ => throw new InvalidOperationException($"Unknown content lifecycle status '{label}'."),
    };

    private static FileScanStatus ParseScanStatus(string label) => label switch
    {
        "PENDING" => FileScanStatus.Pending,
        "PASSED" => FileScanStatus.Passed,
        "FAILED" => FileScanStatus.Failed,
        "MALICIOUS" => FileScanStatus.Malicious,
        "SKIPPED" => FileScanStatus.Skipped,
        _ => throw new InvalidOperationException($"Unknown file scan status '{label}'."),
    };

    private static NpgsqlParameter TimestampParameter(DateTimeOffset value, string name = "cursor_timestamp") =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value };

    private static bool TryReadPosition(
        string? cursor,
        ContentReadSort sort,
        out ContentPositionCursor.Position? position)
    {
        position = null;
        if (cursor is null)
        {
            return true;
        }

        if (!ContentPositionCursor.TryRead(cursor, sort, out var parsed))
        {
            return false;
        }

        position = parsed;
        return true;
    }

    private static Task<Result<ContentEntryReadPage>> InvalidCursor() =>
        Task.FromResult(Result.Fail<ContentEntryReadPage>(ContentPositionCursor.Invalid()));

    private static void ValidateLimit(int limit)
    {
        if (limit is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
    }

    private static void ValidateType(ContentEntryTypeFilter type)
    {
        if (type is not (ContentEntryTypeFilter.All or ContentEntryTypeFilter.File or ContentEntryTypeFilter.Folder))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, null);
        }
    }

    private static void AddTypeFilter(
        ICollection<string> filters,
        ICollection<object> parameters,
        ContentEntryTypeFilter type)
    {
        var label = type switch
        {
            ContentEntryTypeFilter.All => null,
            ContentEntryTypeFilter.File => "FILE",
            ContentEntryTypeFilter.Folder => "FOLDER",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };
        if (label is null)
        {
            return;
        }

        filters.Add("entry.entry_type = @entry_type::directory_entry_type_t");
        parameters.Add(new NpgsqlParameter("entry_type", label));
    }

    private static ContentReadSort ToReadSort(ContentChildrenSort sort) => sort switch
    {
        ContentChildrenSort.Name => ContentReadSort.Name,
        ContentChildrenSort.Size => ContentReadSort.Size,
        ContentChildrenSort.UpdatedAt => ContentReadSort.UpdatedAt,
        _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
    };

    private static ContentReadSort ToReadSort(ContentSearchSort sort) => sort switch
    {
        ContentSearchSort.Relevance => ContentReadSort.Relevance,
        ContentSearchSort.Name => ContentReadSort.Name,
        ContentSearchSort.Size => ContentReadSort.Size,
        ContentSearchSort.UpdatedAt => ContentReadSort.UpdatedAt,
        _ => throw new ArgumentOutOfRangeException(nameof(sort), sort, null),
    };

    private static string LifecycleLabel(ContentLifecycleStatus status) => status switch
    {
        ContentLifecycleStatus.Active => "ACTIVE",
        ContentLifecycleStatus.Trashing => "TRASHING",
        ContentLifecycleStatus.Trashed => "TRASHED",
        ContentLifecycleStatus.Purging => "PURGING",
        ContentLifecycleStatus.Purged => "PURGED",
        ContentLifecycleStatus.Restoring => "RESTORING",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    private sealed record QueryRequest(
        long SpaceId,
        long[] MountIds,
        long? ParentFolderId,
        bool ActiveOnly,
        ContentSearchReadCriteria? Search,
        ContentEntryTypeFilter Type,
        ContentReadSort Sort,
        bool Descending,
        bool IncludeParentId);

    private sealed class ContentEntryRow
    {
        public long Id { get; set; }
        public long MountId { get; set; }
        public Guid PublicId { get; set; }
        public long? ParentFolderId { get; set; }
        public Guid? ParentFolderPublicId { get; set; }
        public string Name { get; set; } = null!;
        public string NormalizedName { get; set; } = null!;
        public string EntryType { get; set; } = null!;
        public string LifecycleStatus { get; set; } = null!;
        public DateTimeOffset UpdatedAt { get; set; }
        public long? SizeBytes { get; set; }
        public string? MimeType { get; set; }
        public string? ScanStatus { get; set; }
        public DateTimeOffset? MalwareReleasedAt { get; set; }
        public int GroupOrder { get; set; }
        public int RelevanceStage { get; set; }
    }
}
