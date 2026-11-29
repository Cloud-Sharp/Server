using CloudSharp.Core.UseCases.Folders.Dtos;
using CloudSharp.Core.UseCases.Folders.Listings;
using FluentResults;

namespace CloudSharp.Core.Abstractions.Persistence;

/// <summary>한 위치의 ACTIVE·TRASHING 항목에 유형 필터, 정렬, 페이지 제한을 적용한 Core 조회 결과를 반환한다.</summary>
public interface IContentChildrenReader
{
    /// <summary>부모 ID가 null이면 Mount 최상위다. Cursor는 저장 계층 위치 토큰이다.</summary>
    Task<Result<ContentChildrenPageDto>> ReadAsync(
        long mountId,
        long? parentFolderId,
        string? cursor,
        int limit,
        ContentChildrenType type,
        ContentChildrenSort sort,
        bool descending,
        CancellationToken cancellationToken = default);
}
