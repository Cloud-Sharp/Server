using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.ShareLinks;

/// <summary>공유 링크 버전과 별도로 다운로드 집계와 마지막 접근 시각을 갱신한다.</summary>
public interface IShareLinkDownloadCounter
{
    /// <summary>Grant에 첫 시도 표시를 등록한 호출이 시도 횟수를 올린다.</summary>
    Task<Result> IncrementAttemptAsync(long shareLinkId, CancellationToken cancellationToken = default);

    /// <summary>Grant에 첫 완료 표시를 등록한 호출이 시도 횟수와 한도 범위 안에서 완료 횟수를 올린다.</summary>
    Task<Result<bool>> TryIncrementCompletedAsync(long shareLinkId, CancellationToken cancellationToken = default);

    /// <summary>첫 접근이거나 마지막 기록에서 5분 이상 지났을 때 접근 시각을 갱신한다.</summary>
    Task<Result> TouchAccessAsync(
        long shareLinkId,
        DateTimeOffset accessedAt,
        CancellationToken cancellationToken = default);
}
