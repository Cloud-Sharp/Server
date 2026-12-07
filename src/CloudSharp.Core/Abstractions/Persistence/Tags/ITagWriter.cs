using CloudSharp.Core.Domain.Tags;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Tags;

/// <summary>활성 트랜잭션에서 태그 변경을 등록한다. 저장과 커밋은 호출자가 맡는다.</summary>
public interface ITagWriter
{
    Task<Result> AddAsync(Tag tag, CancellationToken cancellationToken = default);

    /// <summary>조회 시 관찰한 버전을 동시성 원본 값으로 사용한다. 자동 태그 키만 바뀐 태그에도 같은 규칙을 적용한다.</summary>
    Task<Result> UpdateAsync(Tag tag, long expectedVersion, CancellationToken cancellationToken = default);
}
