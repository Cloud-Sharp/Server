using CloudSharp.Core.Abstractions.Persistence.Files;
using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CloudSharp.Infrastructure.Persistence.Repositories.Files;

internal sealed class FileAccessReader(AppDbContext dbContext) : IFileAccessReader
{
    private const string PublicIdLookup = "entry.mount_id = @mount_id AND entry.public_id = @public_id";
    private const string IdLookup = "entry.id = @file_id";

    private const string QueryPrefix = """
        WITH RECURSIVE target AS (
            SELECT entry.id, entry.public_id, entry.space_id, entry.mount_id, entry.parent_folder_id,
                   entry.name, entry.normalized_name, entry.lifecycle_status, entry.created_by_user_id,
                   entry.trash_operation_id, entry.version, entry.created_at, entry.updated_at,
                   entry.trashed_at, entry.purged_at,
                   storage.storage_provider, storage.storage_object_key, storage.size_bytes,
                   storage.mime_type, storage.checksum_sha256, storage.scan_status, storage.malware_released_at,
                   mount.status AS mount_status, space.status AS space_status
            FROM directory_entries AS entry
            JOIN files AS storage
                ON storage.id = entry.id AND storage.mount_id = entry.mount_id
            JOIN mounts AS mount
                ON mount.id = entry.mount_id AND mount.space_id = entry.space_id
            JOIN spaces AS space ON space.id = mount.space_id
            WHERE entry.entry_type = 'FILE'::directory_entry_type_t
              AND
        """;

    private const string QuerySuffix = """
        ),
        ancestry AS (
            SELECT parent.id, parent.public_id, parent.name, parent.lifecycle_status,
                   parent.parent_folder_id, parent.mount_id, 1 AS depth
            FROM target
            JOIN directory_entries AS parent
                ON parent.id = target.parent_folder_id AND parent.mount_id = target.mount_id
            JOIN folders AS parent_folder
                ON parent_folder.id = parent.id AND parent_folder.mount_id = parent.mount_id
            UNION ALL
            SELECT parent.id, parent.public_id, parent.name, parent.lifecycle_status,
                   parent.parent_folder_id, parent.mount_id, ancestry.depth + 1
            FROM ancestry
            JOIN directory_entries AS parent
                ON parent.id = ancestry.parent_folder_id AND parent.mount_id = ancestry.mount_id
            JOIN folders AS parent_folder
                ON parent_folder.id = parent.id AND parent_folder.mount_id = parent.mount_id
            WHERE ancestry.depth < 100
        )
        SELECT target.id AS "Id", target.public_id AS "PublicId", target.space_id AS "SpaceId",
               target.mount_id AS "MountId", target.parent_folder_id AS "ParentFolderId",
               target.name AS "Name", target.normalized_name AS "NormalizedName",
               target.lifecycle_status AS "LifecycleStatus", target.created_by_user_id AS "CreatedByUserId",
               target.trash_operation_id AS "TrashOperationId", target.version AS "Version",
               target.created_at AS "CreatedAt", target.updated_at AS "UpdatedAt",
               target.trashed_at AS "TrashedAt", target.purged_at AS "PurgedAt",
               target.storage_provider AS "StorageProvider", target.storage_object_key AS "StorageObjectKey",
               target.size_bytes AS "SizeBytes", target.mime_type AS "MimeType",
               target.checksum_sha256 AS "Sha256Checksum", target.scan_status AS "ScanStatus",
               target.malware_released_at AS "MalwareReleasedAt",
               target.mount_status AS "MountStatus", target.space_status AS "SpaceStatus",
               ancestry.id AS "AncestorId", ancestry.public_id AS "AncestorPublicId",
               ancestry.name AS "AncestorName", ancestry.lifecycle_status AS "AncestorStatus",
               ancestry.parent_folder_id AS "AncestorParentFolderId"
        FROM target
        LEFT JOIN ancestry ON TRUE
        ORDER BY ancestry.depth
        """;

    private const string PublicIdQuery = QueryPrefix + " " + PublicIdLookup + QuerySuffix;
    private const string IdQuery = QueryPrefix + " " + IdLookup + QuerySuffix;

    public Task<Result<FileAccessReadSnapshot?>> FindByPublicIdAsync(
        long mountId, Guid filePublicId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            byPublicId: true,
            [new NpgsqlParameter("mount_id", mountId), new NpgsqlParameter("public_id", filePublicId)],
            cancellationToken);

    public Task<Result<FileAccessReadSnapshot?>> FindByIdAsync(
        long fileId, CancellationToken cancellationToken = default) =>
        ReadAsync(byPublicId: false, [new NpgsqlParameter("file_id", fileId)], cancellationToken);

    public async Task<Result<FileAccessReadSnapshot?>> FindByIdForUpdateAsync(
        long fileId, CancellationToken cancellationToken = default)
    {
        dbContext.RequireTransaction(cancellationToken);
        var locked = await dbContext.ExecuteReadAsync((context, ct) => context.Database.SqlQuery<long>($"""
            SELECT e.id AS "Value"
            FROM directory_entries e JOIN spaces s ON s.id = e.space_id
            WHERE e.id = {fileId} AND e.entry_type = 'FILE'
            FOR NO KEY UPDATE OF e FOR SHARE OF s
            """).ToListAsync(ct), cancellationToken);
        if (locked.IsFailed) return Result.Fail<FileAccessReadSnapshot?>(locked.Errors);
        if (locked.Value.Count == 0) return Result.Ok<FileAccessReadSnapshot?>(null);

        // 잠금을 기다리는 동안 커밋된 검사 판정과 파일 버전을 같은 스냅샷으로 읽는다.
        return await FindByIdAsync(fileId, cancellationToken);
    }

    private Task<Result<FileAccessReadSnapshot?>> ReadAsync(
        bool byPublicId,
        object[] parameters,
        CancellationToken cancellationToken) =>
        dbContext.ExecuteReadAsync(
            async (context, ct) =>
            {
                var query = byPublicId
                    ? context.Database.SqlQueryRaw<FileAccessRow>(PublicIdQuery, parameters)
                    : context.Database.SqlQueryRaw<FileAccessRow>(IdQuery, parameters);
                var rows = await query.ToArrayAsync(ct);
                return Materialize(rows);
            },
            cancellationToken);

    private static FileAccessReadSnapshot? Materialize(IReadOnlyList<FileAccessRow> rows)
    {
        if (rows.Count == 0)
        {
            return null;
        }

        var first = rows[0];
        if (first.ParentFolderId is not null
            && (first.AncestorId is null || rows[^1].AncestorParentFolderId is not null))
        {
            throw new InvalidOperationException("File ancestry must reach a root within 100 ancestors.");
        }

        var file = new FileEntity
        {
            Id = first.Id,
            MountId = first.MountId,
            Entry = new DirectoryEntryEntity
            {
                Id = first.Id,
                PublicId = first.PublicId,
                SpaceId = first.SpaceId,
                MountId = first.MountId,
                ParentFolderId = first.ParentFolderId,
                EntryType = DirectoryEntryType.File,
                Name = first.Name,
                NormalizedName = first.NormalizedName,
                Status = first.LifecycleStatus,
                CreatedByUserId = first.CreatedByUserId,
                TrashOperationId = first.TrashOperationId,
                Version = first.Version,
                CreatedAt = first.CreatedAt,
                UpdatedAt = first.UpdatedAt,
                TrashedAt = first.TrashedAt,
                PurgedAt = first.PurgedAt,
            },
            StorageProvider = first.StorageProvider,
            StorageObjectKey = first.StorageObjectKey,
            SizeBytes = first.SizeBytes,
            MimeType = first.MimeType,
            Sha256Checksum = first.Sha256Checksum,
            ScanStatus = first.ScanStatus,
            MalwareReleasedAt = first.MalwareReleasedAt,
        }.ToDomain();
        IReadOnlyList<FolderAncestor> ancestors = rows
            .Where(row => row.AncestorId is not null)
            .Select(row => new FolderAncestor(
                row.AncestorId!.Value,
                row.AncestorPublicId!.Value,
                row.AncestorName!,
                row.AncestorStatus!.Value))
            .ToArray();
        return new FileAccessReadSnapshot(file, ancestors, first.SpaceStatus, first.MountStatus);
    }

    private sealed class FileAccessRow
    {
        public long Id { get; set; }
        public Guid PublicId { get; set; }
        public long SpaceId { get; set; }
        public long MountId { get; set; }
        public long? ParentFolderId { get; set; }
        public string Name { get; set; } = null!;
        public string NormalizedName { get; set; } = null!;
        public ContentLifecycleStatus LifecycleStatus { get; set; }
        public long CreatedByUserId { get; set; }
        public long? TrashOperationId { get; set; }
        public long Version { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public DateTimeOffset? TrashedAt { get; set; }
        public DateTimeOffset? PurgedAt { get; set; }
        public string StorageProvider { get; set; } = null!;
        public string StorageObjectKey { get; set; } = null!;
        public long SizeBytes { get; set; }
        public string? MimeType { get; set; }
        public string? Sha256Checksum { get; set; }
        public FileScanStatus ScanStatus { get; set; }
        public DateTimeOffset? MalwareReleasedAt { get; set; }
        public MountStatus MountStatus { get; set; }
        public SpaceStatus SpaceStatus { get; set; }
        public long? AncestorId { get; set; }
        public Guid? AncestorPublicId { get; set; }
        public string? AncestorName { get; set; }
        public ContentLifecycleStatus? AncestorStatus { get; set; }
        public long? AncestorParentFolderId { get; set; }
    }
}
