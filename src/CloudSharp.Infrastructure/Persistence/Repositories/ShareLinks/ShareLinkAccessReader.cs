using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Abstractions.Persistence.ShareLinks;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using CloudSharp.Infrastructure.Persistence.DbContext;
using CloudSharp.Infrastructure.Persistence.Entities;
using FluentResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Persistence.Repositories.ShareLinks;

internal sealed class ShareLinkAccessReader(AppDbContext dbContext) : IShareLinkAccessReader
{
    private const string TokenHashLookup = "link.token_hash = @token_hash";
    private const string IdLookup = "link.id = @share_link_id";

    private const string QueryPrefix = """
        WITH RECURSIVE target AS (
            SELECT link.id AS link_id, link.public_id AS link_public_id,
                   link.space_id AS link_space_id, link.mount_id AS link_mount_id,
                   link.created_by_user_id AS link_created_by_user_id, link.token_hash AS link_token_hash,
                   link.title AS link_title, link.password_hash AS link_password_hash,
                   link.target_type AS link_target_type, link.file_id AS link_file_id,
                   link.folder_id AS link_folder_id, link.status AS link_status,
                   link.allow_preview AS link_allow_preview, link.allow_download AS link_allow_download,
                   link.expires_at AS link_expires_at, link.max_download_count AS link_max_download_count,
                   link.download_attempt_count AS link_download_attempt_count,
                   link.download_completed_count AS link_download_completed_count,
                   link.version AS link_version, link.created_at AS link_created_at,
                   link.updated_at AS link_updated_at, link.last_accessed_at AS link_last_accessed_at,
                   link.disabled_at AS link_disabled_at, link.revoked_at AS link_revoked_at,
                   space.public_id AS space_public_id, space.status AS space_status,
                   mount.public_id AS mount_public_id, mount.status AS mount_status,
                   entry.id AS target_id, entry.public_id AS target_public_id,
                   entry.space_id AS target_space_id, entry.mount_id AS target_mount_id,
                   entry.parent_folder_id AS target_parent_folder_id, entry.name AS target_name,
                   entry.normalized_name AS target_normalized_name,
                   entry.lifecycle_status AS target_lifecycle_status,
                   entry.created_by_user_id AS target_created_by_user_id,
                   entry.trash_operation_id AS target_trash_operation_id, entry.version AS target_version,
                   entry.created_at AS target_created_at, entry.updated_at AS target_updated_at,
                   entry.trashed_at AS target_trashed_at, entry.purged_at AS target_purged_at,
                   storage.storage_provider, storage.storage_object_key, storage.size_bytes,
                   storage.mime_type, storage.checksum_sha256, storage.scan_status,
                   storage.malware_released_at
            FROM share_links AS link
            JOIN spaces AS space ON space.id = link.space_id
            JOIN mounts AS mount
                ON mount.id = link.mount_id AND mount.space_id = link.space_id
            JOIN directory_entries AS entry
                ON entry.id = COALESCE(link.file_id, link.folder_id)
               AND entry.mount_id = link.mount_id AND entry.space_id = link.space_id
            LEFT JOIN files AS storage
                ON storage.id = link.file_id AND storage.mount_id = link.mount_id
            WHERE
        """;

    private const string QuerySuffix = """
        ),
        ancestry AS (
            SELECT parent.id, parent.public_id, parent.name, parent.lifecycle_status,
                   parent.parent_folder_id, parent.mount_id, 1 AS depth
            FROM target
            JOIN directory_entries AS parent
                ON parent.id = target.target_parent_folder_id AND parent.mount_id = target.target_mount_id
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
        SELECT target.link_id AS "LinkId", target.link_public_id AS "LinkPublicId",
               target.link_space_id AS "LinkSpaceId", target.link_mount_id AS "LinkMountId",
               target.link_created_by_user_id AS "LinkCreatedByUserId",
               target.link_token_hash AS "LinkTokenHash", target.link_title AS "LinkTitle",
               target.link_password_hash AS "LinkPasswordHash", target.link_target_type AS "TargetType",
               target.link_file_id AS "LinkFileId", target.link_folder_id AS "LinkFolderId",
               target.link_status AS "LinkStatus", target.link_allow_preview AS "LinkAllowPreview",
               target.link_allow_download AS "LinkAllowDownload", target.link_expires_at AS "LinkExpiresAt",
               target.link_max_download_count AS "LinkMaxDownloadCount",
               target.link_download_attempt_count AS "LinkDownloadAttemptCount",
               target.link_download_completed_count AS "LinkDownloadCompletedCount",
               target.link_version AS "LinkVersion", target.link_created_at AS "LinkCreatedAt",
               target.link_updated_at AS "LinkUpdatedAt", target.link_last_accessed_at AS "LinkLastAccessedAt",
               target.link_disabled_at AS "LinkDisabledAt", target.link_revoked_at AS "LinkRevokedAt",
               target.space_public_id AS "SpacePublicId", target.space_status AS "SpaceStatus",
               target.mount_public_id AS "MountPublicId", target.mount_status AS "MountStatus",
               target.target_id AS "TargetId", target.target_public_id AS "TargetPublicId",
               target.target_space_id AS "TargetSpaceId", target.target_mount_id AS "TargetMountId",
               target.target_parent_folder_id AS "TargetParentFolderId", target.target_name AS "TargetName",
               target.target_normalized_name AS "TargetNormalizedName",
               target.target_lifecycle_status AS "TargetLifecycleStatus",
               target.target_created_by_user_id AS "TargetCreatedByUserId",
               target.target_trash_operation_id AS "TargetTrashOperationId",
               target.target_version AS "TargetVersion", target.target_created_at AS "TargetCreatedAt",
               target.target_updated_at AS "TargetUpdatedAt", target.target_trashed_at AS "TargetTrashedAt",
               target.target_purged_at AS "TargetPurgedAt",
               target.storage_provider AS "StorageProvider", target.storage_object_key AS "StorageObjectKey",
               target.size_bytes AS "SizeBytes", target.mime_type AS "MimeType",
               target.checksum_sha256 AS "Sha256Checksum", target.scan_status AS "ScanStatus",
               target.malware_released_at AS "MalwareReleasedAt",
               ancestry.id AS "AncestorId", ancestry.public_id AS "AncestorPublicId",
               ancestry.name AS "AncestorName", ancestry.lifecycle_status AS "AncestorStatus",
               ancestry.parent_folder_id AS "AncestorParentFolderId"
        FROM target
        LEFT JOIN ancestry ON TRUE
        ORDER BY ancestry.depth ASC
        """;

    private const string TokenHashQuery = QueryPrefix + " " + TokenHashLookup + QuerySuffix;
    private const string IdQuery = QueryPrefix + " " + IdLookup + QuerySuffix;

    public Task<Result<ShareLinkAccessSnapshot?>> FindByTokenHashAsync(
        TokenHash tokenHash, CancellationToken cancellationToken = default) =>
        ReadAsync(
            byTokenHash: true,
            [new NpgsqlParameter<string>("token_hash", tokenHash.Value)],
            cancellationToken);

    public Task<Result<ShareLinkAccessSnapshot?>> FindByIdAsync(
        long shareLinkId, CancellationToken cancellationToken = default) =>
        ReadAsync(
            byTokenHash: false,
            [new NpgsqlParameter<long>("share_link_id", shareLinkId)],
            cancellationToken);

    private Task<Result<ShareLinkAccessSnapshot?>> ReadAsync(
        bool byTokenHash,
        object[] parameters,
        CancellationToken cancellationToken) =>
        dbContext.ExecuteReadAsync(async (context, ct) =>
        {
            var query = byTokenHash
                ? context.Database.SqlQueryRaw<ShareLinkAccessRow>(TokenHashQuery, parameters)
                : context.Database.SqlQueryRaw<ShareLinkAccessRow>(IdQuery, parameters);
            var rows = await query.ToArrayAsync(ct);
            return Materialize(rows);
        }, cancellationToken);

    private static ShareLinkAccessSnapshot? Materialize(IReadOnlyList<ShareLinkAccessRow> rows)
    {
        if (rows.Count == 0)
        {
            return null;
        }

        var first = rows[0];
        if (first.TargetParentFolderId is not null
            && (first.AncestorId is null || rows[^1].AncestorParentFolderId is not null))
        {
            throw new InvalidOperationException("Share link target ancestry must reach a root within 100 ancestors.");
        }

        var link = new ShareLinkEntity
        {
            Id = first.LinkId,
            PublicId = first.LinkPublicId,
            SpaceId = first.LinkSpaceId,
            MountId = first.LinkMountId,
            CreatedByUserId = first.LinkCreatedByUserId,
            TokenHash = first.LinkTokenHash,
            Title = first.LinkTitle,
            PasswordHash = first.LinkPasswordHash,
            TargetType = first.TargetType,
            FileId = first.LinkFileId,
            FolderId = first.LinkFolderId,
            Status = first.LinkStatus,
            AllowPreview = first.LinkAllowPreview,
            AllowDownload = first.LinkAllowDownload,
            ExpiresAt = first.LinkExpiresAt,
            MaxDownloadCount = first.LinkMaxDownloadCount,
            DownloadAttemptCount = first.LinkDownloadAttemptCount,
            DownloadCompletedCount = first.LinkDownloadCompletedCount,
            Version = first.LinkVersion,
            CreatedAt = first.LinkCreatedAt,
            UpdatedAt = first.LinkUpdatedAt,
            LastAccessedAt = first.LinkLastAccessedAt,
            DisabledAt = first.LinkDisabledAt,
            RevokedAt = first.LinkRevokedAt,
        }.ToDomain(new ContentLocation(first.SpacePublicId, first.MountPublicId));
        var target = new ShareLinkTargetSnapshot(
            first.TargetPublicId, first.TargetName, first.TargetLifecycleStatus);
        IReadOnlyList<FolderAncestor> ancestors = rows
            .Where(row => row.AncestorId is not null)
            .Select(row => new FolderAncestor(
                row.AncestorId!.Value,
                row.AncestorPublicId!.Value,
                row.AncestorName!,
                row.AncestorStatus!.Value))
            .ToArray();
        return new ShareLinkAccessSnapshot(
            link, first.SpaceStatus, first.MountStatus, target, ancestors, MaterializeFile(first));
    }

    private static File? MaterializeFile(ShareLinkAccessRow row)
    {
        if (row.TargetType == ContentTargetType.Folder)
        {
            return null;
        }

        if (row.StorageProvider is null
            || row.StorageObjectKey is null
            || row.SizeBytes is not long sizeBytes
            || row.ScanStatus is not FileScanStatus scanStatus)
        {
            throw new InvalidOperationException("Shared file storage information is missing.");
        }

        return new FileEntity
        {
            Id = row.TargetId,
            MountId = row.TargetMountId,
            Entry = new DirectoryEntryEntity
            {
                Id = row.TargetId,
                PublicId = row.TargetPublicId,
                SpaceId = row.TargetSpaceId,
                MountId = row.TargetMountId,
                ParentFolderId = row.TargetParentFolderId,
                EntryType = DirectoryEntryType.File,
                Name = row.TargetName,
                NormalizedName = row.TargetNormalizedName,
                Status = row.TargetLifecycleStatus,
                CreatedByUserId = row.TargetCreatedByUserId,
                TrashOperationId = row.TargetTrashOperationId,
                Version = row.TargetVersion,
                CreatedAt = row.TargetCreatedAt,
                UpdatedAt = row.TargetUpdatedAt,
                TrashedAt = row.TargetTrashedAt,
                PurgedAt = row.TargetPurgedAt,
            },
            StorageProvider = row.StorageProvider,
            StorageObjectKey = row.StorageObjectKey,
            SizeBytes = sizeBytes,
            MimeType = row.MimeType,
            Sha256Checksum = row.Sha256Checksum,
            ScanStatus = scanStatus,
            MalwareReleasedAt = row.MalwareReleasedAt,
        }.ToDomain();
    }

    private sealed class ShareLinkAccessRow
    {
        public long LinkId { get; set; }
        public Guid LinkPublicId { get; set; }
        public long LinkSpaceId { get; set; }
        public long LinkMountId { get; set; }
        public long LinkCreatedByUserId { get; set; }
        public string LinkTokenHash { get; set; } = null!;
        public string? LinkTitle { get; set; }
        public string? LinkPasswordHash { get; set; }
        public ContentTargetType TargetType { get; set; }
        public long? LinkFileId { get; set; }
        public long? LinkFolderId { get; set; }
        public ShareLinkStatus LinkStatus { get; set; }
        public bool LinkAllowPreview { get; set; }
        public bool LinkAllowDownload { get; set; }
        public DateTimeOffset? LinkExpiresAt { get; set; }
        public long? LinkMaxDownloadCount { get; set; }
        public long LinkDownloadAttemptCount { get; set; }
        public long LinkDownloadCompletedCount { get; set; }
        public long LinkVersion { get; set; }
        public DateTimeOffset LinkCreatedAt { get; set; }
        public DateTimeOffset LinkUpdatedAt { get; set; }
        public DateTimeOffset? LinkLastAccessedAt { get; set; }
        public DateTimeOffset? LinkDisabledAt { get; set; }
        public DateTimeOffset? LinkRevokedAt { get; set; }
        public Guid SpacePublicId { get; set; }
        public SpaceStatus SpaceStatus { get; set; }
        public Guid MountPublicId { get; set; }
        public MountStatus MountStatus { get; set; }
        public long TargetId { get; set; }
        public Guid TargetPublicId { get; set; }
        public long TargetSpaceId { get; set; }
        public long TargetMountId { get; set; }
        public long? TargetParentFolderId { get; set; }
        public string TargetName { get; set; } = null!;
        public string TargetNormalizedName { get; set; } = null!;
        public ContentLifecycleStatus TargetLifecycleStatus { get; set; }
        public long TargetCreatedByUserId { get; set; }
        public long? TargetTrashOperationId { get; set; }
        public long TargetVersion { get; set; }
        public DateTimeOffset TargetCreatedAt { get; set; }
        public DateTimeOffset TargetUpdatedAt { get; set; }
        public DateTimeOffset? TargetTrashedAt { get; set; }
        public DateTimeOffset? TargetPurgedAt { get; set; }
        public string? StorageProvider { get; set; }
        public string? StorageObjectKey { get; set; }
        public long? SizeBytes { get; set; }
        public string? MimeType { get; set; }
        public string? Sha256Checksum { get; set; }
        public FileScanStatus? ScanStatus { get; set; }
        public DateTimeOffset? MalwareReleasedAt { get; set; }
        public long? AncestorId { get; set; }
        public Guid? AncestorPublicId { get; set; }
        public string? AncestorName { get; set; }
        public ContentLifecycleStatus? AncestorStatus { get; set; }
        public long? AncestorParentFolderId { get; set; }
    }
}
