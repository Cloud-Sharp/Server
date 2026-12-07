namespace CloudSharp.Core.UseCases.Shares.Dtos;

public sealed record ShareLinkPageDto(IReadOnlyList<ShareLinkDto> Items, string? NextCursor);

public sealed record ShareLinkResultDto(ShareLinkDto ShareLink, long Version);

public sealed record CreateShareLinkResultDto(
    ShareLinkDto ShareLink,
    string ShareToken,
    string ShareUrl,
    long Version)
{
    public override string ToString() =>
        $"CreateShareLinkResultDto {{ ShareToken = [redacted], ShareUrl = [redacted], Version = {Version} }}";
}

public sealed record RevokeShareLinkResultDto(long Version);
