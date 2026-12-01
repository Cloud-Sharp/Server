using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.Files.Dtos;

namespace CloudSharp.Core.UseCases.Folders.Dtos;

public enum ContentEntryType
{
    Folder = 1,
    File,
}

public abstract record ContentChildDto(
    Guid PublicId,
    Guid? ParentFolderPublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset UpdatedAt)
{
    public abstract ContentEntryType EntryType { get; }
}

public sealed record FolderChildDto(
    Guid PublicId,
    Guid? ParentFolderPublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset UpdatedAt)
    : ContentChildDto(PublicId, ParentFolderPublicId, Name, LifecycleStatus, UpdatedAt)
{
    public override ContentEntryType EntryType => ContentEntryType.Folder;
}

public sealed record FileChildDto(
    Guid PublicId,
    Guid? ParentFolderPublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset UpdatedAt,
    long SizeBytes,
    string? MimeType,
    FileScanStatus ScanStatus,
    FileAccessStatus AccessStatus,
    FilePreviewStatus PreviewStatus,
    IReadOnlyList<FileTagDto> Tags)
    : ContentChildDto(PublicId, ParentFolderPublicId, Name, LifecycleStatus, UpdatedAt)
{
    public override ContentEntryType EntryType => ContentEntryType.File;
}
