using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence;

public interface IShareLinkCleaner
{
    /// <summary>폐기 또는 만료 상태 시각이 보존 기준에 도달한 링크를 일괄 삭제한다.</summary>
    Task<Result<int>> DeleteEndedAsync(
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken cancellationToken = default);

    /// <summary>PURGED 메타데이터를 지우는 트랜잭션에서 해당 대상을 참조하는 링크를 먼저 삭제한다.</summary>
    Task<Result<int>> DeleteForPurgedTargetsAsync(
        IReadOnlyCollection<ShareLinkTarget> targets,
        CancellationToken cancellationToken = default);
}
