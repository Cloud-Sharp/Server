namespace CloudSharp.Core.UseCases.Trash.Dtos;

/// <summary>실패한 작업과 다음 저장 계층 위치 토큰이다. 마지막 페이지의 NextCursor는 null이다.</summary>
public sealed record AdminTrashOperationPageDto(IReadOnlyList<AdminTrashOperationDto> Items, string? NextCursor);
