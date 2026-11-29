namespace CloudSharp.Core.UseCases.Folders.Dtos;

/// <summary>하위 항목과 다음 저장 계층 위치 토큰이다. 마지막 페이지의 NextCursor는 null이다.</summary>
public sealed record ContentChildrenPageDto(
    IReadOnlyList<ContentChildDto> Items,
    string? NextCursor);
