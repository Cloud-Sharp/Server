using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Searches;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Contents;

/// <summary>정규화한 검색어와 기본값을 확정한 검색 조건이다. TagPublicIds에는 중복이 없다.</summary>
public sealed record ContentSearchReadCriteria(
    string? NormalizedText,
    IReadOnlyList<string> Terms,
    IReadOnlyList<Guid> TagPublicIds,
    ContentEntryTypeFilter Type,
    ContentLifecycleStatus LifecycleStatus,
    ContentSearchSort Sort,
    bool Descending);

/// <summary>인가된 Space와 읽을 수 있는 Mount ID 집합으로 범위를 제한해 콘텐츠를 검색한다.</summary>
public interface IContentSearchReader
{
    /// <summary>
    /// Cursor는 저장 계층의 위치 토큰이다. 부모가 있는 항목에는 부모 폴더의 내부 ID와 PublicId를 담는다.
    /// </summary>
    Task<Result<ContentEntryReadPage>> ReadAsync(
        long spaceId,
        IReadOnlyCollection<long> mountIds,
        ContentSearchReadCriteria criteria,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default);
}
