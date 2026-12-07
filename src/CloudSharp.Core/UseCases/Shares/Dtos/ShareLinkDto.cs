using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.ShareLinks;

namespace CloudSharp.Core.UseCases.Shares.Dtos;

public sealed record ShareLinkDto(
    Guid ShareLinkPublicId,
    string? Title,
    ShareLinkTargetDto Target,
    ShareLinkStatus Status,
    bool PasswordProtected,
    bool AllowPreview,
    bool AllowDownload,
    DateTimeOffset? ExpiresAt,
    long? MaxDownloadCount,
    long CompletedDownloadCount,
    ShareLinkCreatorDto CreatedBy,
    DateTimeOffset? LastAccessedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ShareLinkTargetDto(
    ShareLinkTargetType Type,
    Guid PublicId,
    string Name,
    ContentLifecycleStatus LifecycleStatus);

public sealed record ShareLinkCreatorDto(Guid UserPublicId, string? DisplayName);
