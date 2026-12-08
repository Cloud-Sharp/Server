using CloudSharp.Core.Domain.Folders;

namespace CloudSharp.Infrastructure.Persistence.Entities;

/// <summary>A folder subtype row that shares its identity and Mount with its directory entry.</summary>
public sealed class FolderEntity
{
    public long Id { get; set; }
    public long MountId { get; set; }
    public DirectoryEntryEntity Entry { get; set; } = null!;

    public Folder ToDomain()
    {
        if (Entry is not { EntryType: DirectoryEntryType.Folder } entry)
        {
            throw new InvalidOperationException("A folder requires a materialized FOLDER directory entry.");
        }

        return Folder.Reconstitute(
            id: Id,
            publicId: entry.PublicId,
            spaceId: entry.SpaceId,
            mountId: MountId,
            parentFolderId: entry.ParentFolderId,
            createdByUserId: entry.CreatedByUserId,
            name: entry.Name,
            normalizedName: entry.NormalizedName,
            status: entry.Status,
            trashOperationId: entry.TrashOperationId,
            version: entry.Version,
            createdAt: entry.CreatedAt,
            updatedAt: entry.UpdatedAt,
            trashedAt: entry.TrashedAt,
            purgedAt: entry.PurgedAt);
    }

    public static FolderEntity FromDomain(Folder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var entity = new FolderEntity
        {
            Id = folder.Id,
            MountId = folder.MountId,
            Entry = new DirectoryEntryEntity
            {
                Id = folder.Id,
                MountId = folder.MountId,
                EntryType = DirectoryEntryType.Folder,
            },
        };
        entity.UpdateFrom(folder);
        return entity;
    }

    /// <summary>Copies domain state into the existing directory entry and retains the shared keys.</summary>
    public void UpdateFrom(Folder folder) => UpdateEntryFrom(Entry, folder);

    internal static void UpdateEntryFrom(DirectoryEntryEntity entry, Folder folder)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(folder);

        if (folder.MountId != entry.MountId)
        {
            throw new ArgumentException("The folder belongs to a different Mount.", nameof(folder));
        }

        entry.PublicId = folder.PublicId;
        entry.SpaceId = folder.SpaceId;
        entry.ParentFolderId = folder.ParentFolderId;
        entry.CreatedByUserId = folder.CreatedByUserId;
        entry.Name = folder.Name;
        entry.NormalizedName = folder.NormalizedName;
        entry.Status = folder.Status;
        entry.TrashOperationId = folder.TrashOperationId;
        entry.Version = folder.Version;
        entry.CreatedAt = folder.CreatedAt;
        entry.UpdatedAt = folder.UpdatedAt;
        entry.TrashedAt = folder.TrashedAt;
        entry.PurgedAt = folder.PurgedAt;
    }
}
