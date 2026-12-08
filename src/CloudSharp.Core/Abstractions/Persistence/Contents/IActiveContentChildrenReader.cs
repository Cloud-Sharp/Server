using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Contents;

/// <summary>
/// 공유 폴더의 한 위치에서 ACTIVE 항목을 대상으로 CT-01·02와 같은 정렬과 페이지 조회를 수행한다.
/// 조회 조건에 수명주기를 적용한 뒤 페이지를 자른다.
/// </summary>
public interface IActiveContentChildrenReader
{
    Task<Result<ContentEntryReadPage>> ReadActiveAsync(
        long spaceId,
        long mountId,
        long parentFolderId,
        string? cursor,
        int limit,
        ContentEntryTypeFilter type,
        ContentChildrenSort sort,
        bool descending,
        CancellationToken cancellationToken = default);
}
