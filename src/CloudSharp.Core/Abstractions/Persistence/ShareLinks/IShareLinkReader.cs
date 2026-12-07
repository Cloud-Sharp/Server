using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.ShareLinks;

public sealed record ShareLinkTargetSnapshot(Guid PublicId, string Name, ContentLifecycleStatus Status);

public sealed record ShareLinkReadSnapshot(
    ShareLink Link,
    ShareLinkTargetSnapshot Target,
    Guid CreatedByPublicId,
    string? CreatedByDisplayName);

public interface IShareLinkReader
{
    /// <summary>지정 Mount에 속한 링크, 대상과 생성자의 독립 snapshot을 조회한다.</summary>
    Task<Result<ShareLinkReadSnapshot?>> ReadAsync(
        long mountId, Guid shareLinkPublicId, CancellationToken cancellationToken = default);
}
