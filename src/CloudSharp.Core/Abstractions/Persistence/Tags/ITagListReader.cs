using CloudSharp.Core.Domain.Tags;
using CloudSharp.Core.UseCases.Tags.Listings;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Tags;

public sealed record TagReadPage(IReadOnlyList<Tag> Items, string? NextCursor);

public interface ITagListReader
{
    /// <summary>
    /// Space의 활성 태그를 행 잠금 없이 조회한다. 이름 정렬에는 비교 이름을 사용하고 동률이면 PublicId를 같은 방향으로 정렬한다.
    /// Cursor는 저장 계층의 위치 토큰이다.
    /// </summary>
    Task<Result<TagReadPage>> ReadPageAsync(
        long spaceId,
        string? cursor,
        int limit,
        TagListSort sort,
        bool descending,
        CancellationToken cancellationToken = default);
}
