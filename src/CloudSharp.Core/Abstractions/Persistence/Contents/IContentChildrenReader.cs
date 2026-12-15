using CloudSharp.Core.UseCases.Contents;
using CloudSharp.Core.UseCases.Contents.Listings;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence.Contents;

/// <summary>지정 Space·Mount 내 한 위치의 ACTIVE·TRASHING·RESTORING 항목을 필터링하고 정렬한 페이지를 읽는다.</summary>
public interface IContentChildrenReader
{
    /// <summary>부모 ID가 null이면 Mount 최상위다. Cursor는 저장 계층 위치 토큰이다.</summary>
    Task<Result<ContentEntryReadPage>> ReadAsync(
        long spaceId,
        long mountId,
        long? parentFolderId,
        string? cursor,
        int limit,
        ContentEntryTypeFilter type,
        ContentChildrenSort sort,
        bool descending,
        CancellationToken cancellationToken = default);
}
