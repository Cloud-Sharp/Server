using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;
using CloudSharp.Core.UseCases.Files.Dtos;

namespace CloudSharp.Core.UseCases.Contents.Dtos;

public enum ContentEntryType
{
    Folder = 1,
    File,
}

public abstract record ContentEntryDto(
    Guid PublicId,
    Guid? ParentFolderPublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset UpdatedAt)
{
    public abstract ContentEntryType EntryType { get; }
}

public sealed record FolderEntryDto(
    Guid PublicId,
    Guid? ParentFolderPublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus,
    DateTimeOffset UpdatedAt)
    : ContentEntryDto(PublicId, ParentFolderPublicId, Name, LifecycleStatus, UpdatedAt)
{
    public override ContentEntryType EntryType => ContentEntryType.Folder;
}

public sealed record FileEntryDto(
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
    : ContentEntryDto(PublicId, ParentFolderPublicId, Name, LifecycleStatus, UpdatedAt)
{
    public override ContentEntryType EntryType => ContentEntryType.File;
}
