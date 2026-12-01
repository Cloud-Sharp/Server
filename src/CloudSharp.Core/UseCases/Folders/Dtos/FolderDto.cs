using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.UseCases.Contents.Dtos;

namespace CloudSharp.Core.UseCases.Folders.Dtos;

/// <summary>폴더 상세다. Ancestors는 Mount 최상위 폴더부터 부모 폴더까지의 위치다.</summary>
public sealed record FolderDto(
    Guid FolderPublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    Guid? ParentFolderPublicId,
    IReadOnlyList<ContentAncestorDto> Ancestors,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
