using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Abstractions.Persistence.Files;

public sealed record AdminFileReadSnapshot(
    File File,
    Guid SpacePublicId,
    Guid MountPublicId,
    Guid? ParentFolderPublicId);

public sealed record AdminFileReadItem(
    Guid FilePublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    string Name,
    long SizeBytes,
    ContentLifecycleStatus LifecycleStatus,
    FileScanStatus ScanStatus,
    DateTimeOffset? MalwareReleasedAt,
    DateTimeOffset CreatedAt);

public sealed record AdminFileReadPage(IReadOnlyList<AdminFileReadItem> Items, string? NextCursor);

public interface IAdminFileReader
{
    Task<Result<AdminFileReadSnapshot?>> FindByPublicIdAsync(
        Guid filePublicId,
        CancellationToken cancellationToken = default);

    Task<Result<AdminFileReadPage>> ReadAsync(
        FileScanStatus scanStatus,
        bool? released,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default);
}
