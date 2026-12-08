using CloudSharp.Core.Domain.ShareLinks;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.ShareLinks;

public interface IShareLinkWriter
{
    /// <summary>현재 트랜잭션에 신규 링크를 등록하고 내부 식별자를 반환한다.</summary>
    Task<Result<long>> AddAsync(ShareLink link, CancellationToken cancellationToken = default);

    /// <summary>관찰한 버전으로 정책·상태 변경을 등록한다. 다운로드 집계와 접근 시각은 쓰지 않는다.</summary>
    Task<Result> UpdateAsync(
        ShareLink link, long expectedVersion, CancellationToken cancellationToken = default);
}
