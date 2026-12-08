using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Tags;

/// <summary>지정 Space의 태그를 독립 snapshot으로 읽는다.</summary>
public interface ITagReader
{
    /// <summary>행 잠금 없이 읽는다. 지정 Space에 태그가 없으면 성공한 null을 반환한다.</summary>
    Task<Result<Tag?>> ReadAsync(
        long spaceId,
        Guid tagPublicId,
        CancellationToken cancellationToken = default);

    /// <summary>활성 트랜잭션에서 지정 태그를 내부 ID 순서로 갱신 잠금을 걸어 읽는다. 범위 밖이나 없는 태그는 목록에서 빠진다.</summary>
    Task<Result<IReadOnlyList<Tag>>> ReadForUpdateAsync(
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        CancellationToken cancellationToken = default);

    /// <summary>활성 트랜잭션에서 지정한 활성 태그를 내부 ID 순서로 공유 잠금을 걸어 읽는다.</summary>
    Task<Result<IReadOnlyList<Tag>>> ReadActiveForShareAsync(
        long spaceId,
        IReadOnlyCollection<Guid> tagPublicIds,
        CancellationToken cancellationToken = default);
}
