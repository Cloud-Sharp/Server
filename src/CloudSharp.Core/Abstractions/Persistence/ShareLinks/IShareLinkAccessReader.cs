using CloudSharp.Core.Abstractions.Persistence.Folders;
using CloudSharp.Core.Common.Tokens;
using CloudSharp.Core.Domain.Mounts;
using CloudSharp.Core.Domain.ShareLinks;
using CloudSharp.Core.Domain.Spaces;
using FluentResults;
using File = CloudSharp.Core.Domain.Files.File;

namespace CloudSharp.Core.Abstractions.Persistence.ShareLinks;

/// <summary>공유 root와 부모부터 최상위까지의 조상 사슬을 함께 읽은 snapshot이다.</summary>
public sealed record ShareLinkAccessSnapshot(
    ShareLink Link,
    SpaceStatus SpaceStatus,
    MountStatus MountStatus,
    ShareLinkTargetSnapshot Target,
    IReadOnlyList<FolderAncestor> Ancestors,
    File? File);

public interface IShareLinkAccessReader
{
    Task<Result<ShareLinkAccessSnapshot?>> FindByTokenHashAsync(
        TokenHash tokenHash, CancellationToken cancellationToken = default);

    Task<Result<ShareLinkAccessSnapshot?>> FindByIdAsync(
        long shareLinkId, CancellationToken cancellationToken = default);
}
