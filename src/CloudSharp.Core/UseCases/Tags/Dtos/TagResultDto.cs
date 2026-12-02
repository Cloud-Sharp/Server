namespace CloudSharp.Core.UseCases.Tags.Dtos;

/// <summary>태그와 ETag에 사용할 태그 버전이다.</summary>
public sealed record TagResultDto(TagDto Tag, long Version);
