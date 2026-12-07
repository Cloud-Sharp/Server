namespace CloudSharp.Core.Domain.ShareLinks;

public sealed record ShareLinkPolicy(
    string? Title = null,
    DateTimeOffset? ExpiresAt = null,
    bool AllowPreview = true,
    bool AllowDownload = true,
    long? MaxDownloadCount = null);
