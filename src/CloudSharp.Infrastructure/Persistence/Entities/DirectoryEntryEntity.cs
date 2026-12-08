using CloudSharp.Core.Domain.DirectoryEntries;

namespace CloudSharp.Infrastructure.Persistence.Entities;

/// <summary>Stores the identity, tree position, and lifecycle shared by files and folders.</summary>
public sealed class DirectoryEntryEntity
{
    public long Id { get; set; }
    public Guid PublicId { get; set; }
    public long SpaceId { get; set; }
    public long MountId { get; set; }
    public long? ParentFolderId { get; set; }
    public DirectoryEntryType EntryType { get; set; }
    public string Name { get; set; } = null!;
    public string NormalizedName { get; set; } = null!;
    public ContentLifecycleStatus Status { get; set; }
    public long CreatedByUserId { get; set; }
    public long? TrashOperationId { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? TrashedAt { get; set; }
    public DateTimeOffset? PurgedAt { get; set; }
}
