using CloudSharp.Core.Domain.DirectoryEntries;

namespace CloudSharp.Core.UseCases.Folders.Dtos;

public sealed record FolderDto(
    Guid FolderPublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    Guid? ParentFolderPublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
