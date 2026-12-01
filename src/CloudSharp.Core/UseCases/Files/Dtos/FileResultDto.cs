namespace CloudSharp.Core.UseCases.Files.Dtos;

/// <summary>파일 상세와 같은 snapshot에서 읽은 ETag용 버전이다.</summary>
public sealed record FileResultDto(FileDto File, long Version);
