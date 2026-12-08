using CloudSharp.Core.Domain.Files;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Infrastructure.Persistence.Entities;

/// <summary>A file subtype row that shares its identity and Mount with its directory entry.</summary>
public sealed class FileEntity
{
    public long Id { get; set; }
    public long MountId { get; set; }
    public DirectoryEntryEntity Entry { get; set; } = null!;
    public string StorageProvider { get; set; } = null!;
    public string StorageObjectKey { get; set; } = null!;
    public long SizeBytes { get; set; }
    public string? MimeType { get; set; }
    public string? Sha256Checksum { get; set; }
    public FileScanStatus ScanStatus { get; set; }
    public DateTimeOffset? MalwareReleasedAt { get; set; }
    public long? LatestMetadataAnalysisId { get; set; }
    public long? LatestThumbnailAnalysisId { get; set; }

    public File ToDomain()
    {
        var entry = GetFileEntry();
        return File.Reconstitute(
            id: Id,
            publicId: entry.PublicId,
            spaceId: entry.SpaceId,
            mountId: MountId,
            parentFolderId: entry.ParentFolderId,
            createdByUserId: entry.CreatedByUserId,
            name: entry.Name,
            normalizedName: entry.NormalizedName,
            storageProvider: StorageProvider,
            storageObjectKey: StorageObjectKey,
            sizeBytes: SizeBytes,
            mimeType: MimeType,
            sha256Checksum: Sha256Checksum,
            lifecycleStatus: entry.Status,
            scanStatus: ScanStatus,
            malwareReleasedAt: MalwareReleasedAt,
            trashOperationId: entry.TrashOperationId,
            version: entry.Version,
            createdAt: entry.CreatedAt,
            updatedAt: entry.UpdatedAt,
            trashedAt: entry.TrashedAt,
            purgedAt: entry.PurgedAt);
    }

    public static FileEntity FromDomain(File file)
    {
        ArgumentNullException.ThrowIfNull(file);

        var entity = new FileEntity
        {
            Id = file.Id,
            MountId = file.MountId,
            Entry = new DirectoryEntryEntity
            {
                Id = file.Id,
                MountId = file.MountId,
                EntryType = DirectoryEntryType.File,
            },
            StorageProvider = file.StorageProvider,
            StorageObjectKey = file.StorageObjectKey,
            SizeBytes = file.SizeBytes,
            MimeType = file.MimeType,
            Sha256Checksum = file.Sha256Checksum,
        };
        entity.UpdateFrom(file);
        return entity;
    }

    /// <summary>Copies directory and scan state while retaining both rows' keys, storage metadata, and analysis references.</summary>
    public void UpdateFrom(File file)
    {
        ArgumentNullException.ThrowIfNull(file);

        var entry = GetFileEntry();
        if (file.MountId != MountId)
        {
            throw new ArgumentException("The file belongs to a different Mount.", nameof(file));
        }

        entry.PublicId = file.PublicId;
        entry.SpaceId = file.SpaceId;
        entry.ParentFolderId = file.ParentFolderId;
        entry.CreatedByUserId = file.CreatedByUserId;
        entry.Name = file.Name;
        entry.NormalizedName = file.NormalizedName;
        entry.Status = file.LifecycleStatus;
        entry.TrashOperationId = file.TrashOperationId;
        entry.Version = file.Version;
        entry.CreatedAt = file.CreatedAt;
        entry.UpdatedAt = file.UpdatedAt;
        entry.TrashedAt = file.TrashedAt;
        entry.PurgedAt = file.PurgedAt;
        ScanStatus = file.ScanStatus;
        MalwareReleasedAt = file.MalwareReleasedAt;
    }

    private DirectoryEntryEntity GetFileEntry() =>
        Entry is { EntryType: DirectoryEntryType.File } entry
            ? entry
            : throw new InvalidOperationException("A file requires a materialized FILE directory entry.");
}
