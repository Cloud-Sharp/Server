namespace CloudSharp.Core.UseCases.Files.Dtos;

/// <summary>파일에 붙은 태그. 사용자가 붙인 태그와 AI가 붙인 태그를 구분하지 않는다.</summary>
public sealed record FileTagDto(
    Guid TagPublicId,
    string Name,
    string Color);
