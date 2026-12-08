using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.ShareLinks;

/// <summary>대상을 PURGED로 확정하는 트랜잭션에서 해당 공유 링크의 폐기를 등록한다.</summary>
public interface IShareLinkRevoker
{
    Task<Result> RevokeForPurgedTargetsAsync(
        IReadOnlyCollection<ShareLinkTarget> targets,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}
