namespace CloudSharp.Core.UseCases.Contents.Dtos;

/// <summary>검색 결과 한 페이지다. 마지막 페이지의 NextCursor는 null이다.</summary>
public sealed record ContentSearchPageDto(
    IReadOnlyList<ContentSearchHitDto> Items,
    string? NextCursor);
