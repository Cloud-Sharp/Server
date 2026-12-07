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
    public void UpdateFrom(Folder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        if (folder.MountId != MountId)
        {
            throw new ArgumentException("The folder belongs to a different Mount.", nameof(folder));
        }

        Entry.PublicId = folder.PublicId;
        Entry.SpaceId = folder.SpaceId;
        Entry.ParentFolderId = folder.ParentFolderId;
        Entry.CreatedByUserId = folder.CreatedByUserId;
        Entry.Name = folder.Name;
        Entry.NormalizedName = folder.NormalizedName;
        Entry.Status = folder.Status;
        Entry.TrashOperationId = folder.TrashOperationId;
        Entry.Version = folder.Version;
        Entry.CreatedAt = folder.CreatedAt;
        Entry.UpdatedAt = folder.UpdatedAt;
        Entry.TrashedAt = folder.TrashedAt;
        Entry.PurgedAt = folder.PurgedAt;
    }
}
