using CloudSharp.Core.Domain.Common.Event;
using CloudSharp.Core.Domain.ShareLinks;

namespace CloudSharp.Infrastructure.Persistence.Entities;

public sealed class ShareLinkEntity
{
    public long Id { get; set; }
    public Guid PublicId { get; set; }
    public long SpaceId { get; set; }
    public long MountId { get; set; }
    public long CreatedByUserId { get; set; }
    public string TokenHash { get; set; } = null!;
    public string? Title { get; set; }
    public string? PasswordHash { get; set; }
    public ContentTargetType TargetType { get; set; }
    public long? FileId { get; set; }
    public long? FolderId { get; set; }
    public ShareLinkStatus Status { get; set; }
    public bool AllowPreview { get; set; }
    public bool AllowDownload { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public long? MaxDownloadCount { get; set; }
    public long DownloadAttemptCount { get; set; }
    public long DownloadCompletedCount { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LastAccessedAt { get; set; }
    public DateTimeOffset? DisabledAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }

    public ShareLink ToDomain(ContentLocation location)
    {
        var target = TargetType switch
        {
            ContentTargetType.File when FileId is { } id && FolderId is null => ShareLinkTarget.File(SpaceId, MountId, id),
            ContentTargetType.Folder when FolderId is { } id && FileId is null => ShareLinkTarget.Folder(SpaceId, MountId, id),
            _ => throw new InvalidOperationException("Invalid share link target.")
        };
        return ShareLink.Reconstitute(Id, PublicId, SpaceId, MountId, CreatedByUserId,
            Core.Common.Tokens.TokenHash.Reconstitute(TokenHash), target, Status,
            new ShareLinkPolicy(Title, ExpiresAt, AllowPreview, AllowDownload, MaxDownloadCount), PasswordHash,
            DownloadAttemptCount, DownloadCompletedCount, LastAccessedAt, Version, CreatedAt, UpdatedAt,
            DisabledAt, RevokedAt, location);
    }

    public static ShareLinkEntity FromDomain(ShareLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        var row = new ShareLinkEntity
        {
            Id = link.Id,
            PublicId = link.PublicId,
            SpaceId = link.SpaceId,
            MountId = link.MountId,
            CreatedByUserId = link.CreatedByUserId,
            TokenHash = link.TokenHash.Value,
            TargetType = link.Target.Type == ShareLinkTargetType.File ? ContentTargetType.File : ContentTargetType.Folder,
            FileId = link.Target.FileId,
            FolderId = link.Target.FolderId,
            CreatedAt = link.CreatedAt,
            DownloadAttemptCount = link.DownloadAttemptCount,
            DownloadCompletedCount = link.DownloadCompletedCount,
            LastAccessedAt = link.LastAccessedAt,
        };
        row.UpdateFrom(link);
        return row;
    }

    /// <summary>공개 요청에서 별도로 갱신하는 다운로드 통계와 접근 시각을 보존한다.</summary>
    public void UpdateFrom(ShareLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        Title = link.Title;
        PasswordHash = link.PasswordHash;
        Status = link.Status;
        AllowPreview = link.AllowPreview;
        AllowDownload = link.AllowDownload;
        ExpiresAt = link.ExpiresAt;
        MaxDownloadCount = link.MaxDownloadCount;
        Version = link.Version;
        UpdatedAt = link.UpdatedAt;
        DisabledAt = link.DisabledAt;
        RevokedAt = link.RevokedAt;
    }
}
