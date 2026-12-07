using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.UseCases.Contents.Dtos;

namespace CloudSharp.Core.UseCases.Shares.Dtos;

public sealed record PublicShareDto(
    ShareLinkTargetType TargetType,
    string TargetName,
    bool PasswordProtected,
    bool AllowPreview,
    bool AllowDownload,
    DateTimeOffset? ExpiresAt,
    PublicShareFileEntryDto? File);

public sealed record PublicShareFolderPageDto(
    PublicShareLocationDto Folder,
    IReadOnlyList<PublicShareLocationDto> Ancestors,
    IReadOnlyList<PublicShareEntryDto> Items,
    string? NextCursor);

public sealed record PublicShareLocationDto(Guid PublicId, string Name);

public abstract record PublicShareEntryDto(Guid PublicId, string Name, DateTimeOffset UpdatedAt)
{
    public abstract ContentEntryType EntryType { get; }
}

public sealed record PublicShareFolderEntryDto(Guid PublicId, string Name, DateTimeOffset UpdatedAt)
    : PublicShareEntryDto(PublicId, Name, UpdatedAt)
{
    public override ContentEntryType EntryType => ContentEntryType.Folder;
}

public sealed record PublicShareFileEntryDto(
    Guid PublicId,
    string Name,
    DateTimeOffset UpdatedAt,
    long SizeBytes,
    string? MimeType,
    bool DownloadAvailable,
    bool PreviewAvailable,
    string? PreviewKind,
    bool MalwareWarning)
    : PublicShareEntryDto(PublicId, Name, UpdatedAt)
{
    public override ContentEntryType EntryType => ContentEntryType.File;
}

public sealed record ShareDownloadGrantDto(
    string DownloadToken,
    DateTimeOffset ExpiresAt,
    bool MalwareWarning)
{
    public override string ToString() =>
        $"ShareDownloadGrantDto {{ DownloadToken = [redacted], ExpiresAt = {ExpiresAt}, MalwareWarning = {MalwareWarning} }}";
}
