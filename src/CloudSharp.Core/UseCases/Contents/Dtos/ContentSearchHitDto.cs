namespace CloudSharp.Core.UseCases.Contents.Dtos;

/// <summary>일치 항목과 소속 Mount, 최상위 폴더부터 부모 폴더까지의 위치다.</summary>
public sealed record ContentSearchHitDto(
    Guid MountPublicId,
    IReadOnlyList<ContentAncestorDto> Ancestors,
    ContentEntryDto Entry);
