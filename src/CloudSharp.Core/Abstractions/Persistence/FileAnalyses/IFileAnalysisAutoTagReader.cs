using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.FileAnalyses;

/// <summary>
/// 자동 태그(TG-08)가 붙일 Tag를 반영 트랜잭션에서 잠금과 함께 지정 Space의 독립 snapshot으로 읽는다.
/// 찾지 못하면 성공한 null을 반환한다. 활성 트랜잭션 밖에서 호출하면 programmer error다.
/// </summary>
public interface IFileAnalysisAutoTagReader
{
    /// <summary>자동 태그 키를 가진 Tag를 상태와 관계없이 공유 잠금(<c>FOR SHARE</c>)으로 읽는다. DELETED Tag도 반환한다.</summary>
    Task<Result<Tag?>> FindByKeyForShareAsync(
        long spaceId,
        string autoTagKey,
        CancellationToken cancellationToken = default);

    /// <summary>비교 이름이 같은 ACTIVE Tag를 행 잠금(<c>FOR NO KEY UPDATE</c>)으로 읽는다.</summary>
    Task<Result<Tag?>> FindActiveByNameForUpdateAsync(
        long spaceId,
        string normalizedName,
        CancellationToken cancellationToken = default);
}
