using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;

namespace CloudSharp.Core.UseCases.Files.Dtos;

public sealed record AdminFileListItemDto(
    Guid FilePublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    string Name,
    long SizeBytes,
    ContentLifecycleStatus LifecycleStatus,
    FileScanStatus ScanStatus,
    DateTimeOffset? MalwareReleasedAt,
    DateTimeOffset CreatedAt);
