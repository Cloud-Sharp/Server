using CloudSharp.Core.Domain.DirectoryEntries;
using CloudSharp.Core.Domain.Files;

namespace CloudSharp.Core.UseCases.Files.Dtos;

/// <summary>파일 상세다. Sha256Checksum은 서버가 확인한 SHA-256의 소문자 hex 표현이다.</summary>
public sealed record FileDto(
    Guid FilePublicId,
    Guid SpacePublicId,
    Guid MountPublicId,
    Guid? ParentFolderPublicId,
    string Name,
    long SizeBytes,
    string? MimeType,
    string? Sha256Checksum,
    ContentLifecycleStatus LifecycleStatus,
    FileScanDto Scan,
    FileAccessStatus AccessStatus,
    FilePreviewDto Preview,
    FileAiMetadataDto? AiMetadata,
    IReadOnlyList<FileTagDto> Tags,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
