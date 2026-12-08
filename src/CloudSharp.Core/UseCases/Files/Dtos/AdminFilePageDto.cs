namespace CloudSharp.Core.UseCases.Files.Dtos;

/// <summary>관리자 파일 목록과 다음 페이지의 위치 토큰이다. 마지막 페이지의 NextCursor는 null이다.</summary>
public sealed record AdminFilePageDto(IReadOnlyList<AdminFileListItemDto> Items, string? NextCursor);
