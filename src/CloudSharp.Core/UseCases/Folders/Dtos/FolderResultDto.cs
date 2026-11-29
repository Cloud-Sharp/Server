namespace CloudSharp.Core.UseCases.Folders.Dtos;

/// <summary>폴더 상세와 ETag로 변환할 버전이다.</summary>
public sealed record FolderResultDto(FolderDto Folder, long Version);
