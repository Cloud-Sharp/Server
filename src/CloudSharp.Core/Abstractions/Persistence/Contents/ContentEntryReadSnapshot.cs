using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;

namespace CloudSharp.Core.Abstractions.Persistence.Contents;

public abstract record ContentEntryReadSnapshot(
    long Id,
    long MountId,
    Guid PublicId,
    Guid? ParentFolderPublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset UpdatedAt)
{
    /// <summary>검색 결과에 부모가 있으면 조상 일괄 조회에 쓰는 폴더 내부 ID다.</summary>
    public long? ParentFolderId { get; init; }
}

public sealed record FolderEntryReadSnapshot(
    long Id,
    long MountId,
    Guid PublicId,
    Guid? ParentFolderPublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset UpdatedAt)
    : ContentEntryReadSnapshot(Id, MountId, PublicId, ParentFolderPublicId, Name, LifecycleStatus, UpdatedAt);

public sealed record FileEntryReadSnapshot(
    long Id,
    long MountId,
    Guid PublicId,
    Guid? ParentFolderPublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset UpdatedAt,
    long SizeBytes,
    string? MimeType,
    FileScanStatus ScanStatus,
    DateTimeOffset? MalwareReleasedAt)
    : ContentEntryReadSnapshot(Id, MountId, PublicId, ParentFolderPublicId, Name, LifecycleStatus, UpdatedAt);
