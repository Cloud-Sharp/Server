using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.UseCases.Contents.Dtos;

namespace CloudSharp.Core.UseCases.Trash.Dtos;

public sealed record TrashItemDto(
    ContentEntryType TargetType,
    Guid TargetPublicId,
    string Name,
    Guid? OriginalParentFolderPublicId,
    IReadOnlyList<ContentAncestorDto> Ancestors,
    long? SizeBytes,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset TrashedAt,
    DateTimeOffset PurgeEligibleAt);
