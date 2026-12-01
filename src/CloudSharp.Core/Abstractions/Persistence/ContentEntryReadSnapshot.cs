using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;

namespace CloudSharp.Core.Abstractions.Persistence;

public abstract record ContentEntryReadSnapshot(
    long Id,
    long MountId,
    Guid PublicId,
    Guid? ParentFolderPublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset UpdatedAt);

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
