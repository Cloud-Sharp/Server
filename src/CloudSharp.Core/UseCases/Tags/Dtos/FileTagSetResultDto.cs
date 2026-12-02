using CloudSharp.Core.UseCases.Files.Dtos;

namespace CloudSharp.Core.UseCases.Tags.Dtos;

/// <summary>교체된 태그 집합과 ETag에 사용할 파일 버전이다.</summary>
public sealed record FileTagSetResultDto(Guid FilePublicId, IReadOnlyList<FileTagDto> Tags, long Version);
