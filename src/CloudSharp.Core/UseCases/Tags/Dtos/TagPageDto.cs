namespace CloudSharp.Core.UseCases.Tags.Dtos;

/// <summary>태그 목록의 한 페이지다. 마지막 페이지의 NextCursor는 null이다.</summary>
public sealed record TagPageDto(IReadOnlyList<TagDto> Items, string? NextCursor);
