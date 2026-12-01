namespace CloudSharp.Core.UseCases.Contents.Dtos;

/// <summary>
/// 항목의 위치를 이루는 상위 폴더 하나다. 위치 목록은 Mount 최상위 폴더부터 부모 폴더까지의 순서이며,
/// Mount 최상위 항목은 빈 목록이다.
/// </summary>
public sealed record ContentAncestorDto(Guid FolderPublicId, string Name);
