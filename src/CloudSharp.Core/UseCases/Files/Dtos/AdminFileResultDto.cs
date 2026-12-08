namespace CloudSharp.Core.UseCases.Files.Dtos;

/// <summary>파일 상세, 격리 해제 시각, 같은 snapshot에서 읽은 ETag용 버전이다.</summary>
public sealed record AdminFileResultDto(FileDto File, DateTimeOffset? MalwareReleasedAt, long Version);
